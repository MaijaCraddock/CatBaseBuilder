using System.Collections.Generic;
using UnityEngine;

// One robot walking a path across the tile map. This base class is the gathering robot: a round trip, out along its A* path to the deposit
// (see GridAStar, RobotManager.Launch), a short stop to take the resource, and back along the same tiles to the ship, where it hands the cargo
// over. ExplorerRobot derives from it and steers it with SetPath and the two hooks (OnStepped, OnReachedPathEnd).
//
// It moves tile by tile, never between two tiles: it always stands on exactly one tile and jumps to the next. Entering a tile
// costs fuel (length * the tile's terrain cost * fuelPerCost; a diagonal is sqrt 2 long) and then the robot stays on that tile for
// (length * cost / speed) seconds before jumping on, so rough terrain holds it longer and burns more fuel. If the fuel does not cover
// the next jump it dies where it stands, on the way out (nothing lost) or on the way back (the cargo is lost).
//
// It is drawn as a letter ('@' while it works, 'x' once it is dead) by RobotRenderer, which draws all robots as one batched mesh, in the same font
// as the resource letters; this class only says which letter, where and what color (GlyphChar, WorldPosition, Tint). The color goes from red (empty)
// to cyan (full) with the fuel. Its route is a faint line, made only while the robot is selected (or RobotManager.showPaths is on).
public class Robot : MonoBehaviour
{
    public enum State { Outbound, Gathering, Returning, Delivered, Dead, Exploring, Seeking }

    // Fuel the robot has but the player does not see: it is added when the robot turns for home, so it does not die a tile or two short of the ship
    // on an edge case (rounding, a step that costs a little more than estimated). Only a barbarian, not the fuel gauge, should end a trip.
    public const float ReturnReserve = 15f;

    // the part of its launch price this robot brings back to the stock when it returns to the ship (set by RobotManager at launch)
    public ResourceCost[] Refund { get; set; }

    // ---- combat: barbarian soldiers hit robots (BarbarianManager) ----
    public const int MaxHits = 5;                      // a robot is destroyed by its 5th hit
    public const float StunSeconds = 1f;               // a hit stops the robot for this long
    public int hits { get; private set; }
    public bool Stunned { get { return stunLeft > 0f; } }
    float stunLeft;

    // A hit: the robot stops for StunSeconds, and the fifth hit destroys it (cargo lost). Returns true when it destroyed the robot.
    public bool TakeHit(string by)
    {
        if (Finished) return false;
        hits++;
        stunLeft = StunSeconds;
        if (hits < MaxHits) return false;
        fuel = 0f; reserve = 0f;
        Conclude(State.Dead, "Robot (" + resourceName + ") was destroyed by " + by + " at " + CurrentTile + (carried > 0 ? "; the " + carried + " it carried is lost" : ""));
        return true;
    }

    // the tile `steps` tiles further along the current route (the last tile when the route is shorter): where the robot is heading
    public int PeekAhead(int steps) { return path[Mathf.Min(step + Mathf.Max(steps, 0), path.Count - 1)]; }

    public RobotConfig Config { get; set; }                    // the design this robot was launched with (a snapshot), for the robot list
    public State state { get; protected set; } = State.Outbound;
    public float fuel { get; protected set; }
    public float fuelCapacity { get; private set; }
    public int carried { get; private set; }
    public string resourceName { get; private set; }
    public int goalTile { get; private set; }
    public float travelled { get; protected set; }             // path cost covered so far, both legs together
    public float pathCost { get; private set; }                // cost of the way out (the fuel needed to get there)
    public float returnCost { get; private set; }              // cost of the way back
    public float roundTripCost { get { return pathCost + returnCost; } }
    public int stepsDone { get { return step; } }              // steps made on the current leg
    public int stepsTotal { get { return path.Count - 1; } }   // steps of the current leg
    public int CurrentTileIndex { get { return path[Mathf.Min(step, path.Count - 1)]; } }
    public Vector2Int CurrentTile { get { int t = CurrentTileIndex; return new Vector2Int(t % map.Resolution, t / map.Resolution); } }
    public bool Finished { get { return state == State.Delivered || state == State.Dead; } }

    protected TileMap map;
    protected MovementProfile profile;                          // how this robot moves (the cost of each terrain class and biome)
    protected TileClassMap classes;                             // what every tile is, shared by all robots
    protected float speed, fuelRatio;                           // fuelRatio: fuel burned per cost unit, as a ratio of normal (1 = standard)
    protected float CostOf(int tile) { return profile.CostOf(classes, tile); }
    protected List<int> path;                                   // the current leg; the robot stands on path[step]
    protected int step;
    float dwell;                                                // seconds left on the current tile before the next jump
    List<int> outbound;
    float goalCost;
    int capacity;
    float linger, gatherSeconds;
    float gatherLeft;
    float reserve;                                              // the hidden return fuel, see ReturnReserve
    RobotManager manager;
    public int Capacity { get { return capacity; } }
    float finishedAt;
    System.Action<Robot> onDelivered;
    System.Action<int> onStep;                                  // told every tile the robot stands on (the fog of war is cleared around it)
    string glyph = "@", deadGlyph = "x";
    LineRenderer line;
    bool routeVisible;
    static Material lineMaterial;                               // one material for every route line

    public char GlyphChar { get { return state == State.Dead ? deadGlyph[0] : glyph[0]; } }
    public Vector3 WorldPosition { get { return WorldOf(CurrentTileIndex); } }
    public bool RouteVisible { get { return routeVisible; } }

    // the color of the letter: fuel from red (empty) to cyan (full), amber while gathering, green when done, dark red when dead
    public Color Tint
    {
        get
        {
            if (state == State.Dead) return new Color(0.55f, 0.05f, 0.05f);
            if (state == State.Delivered) return new Color(0.2f, 0.9f, 0.3f);
            if (stunLeft > 0f) return new Color(1f, 1f, 1f);                  // flashes white when hit
            if (state == State.Gathering) return new Color(1f, 0.75f, 0.1f);
            return Color.Lerp(new Color(1f, 0.15f, 0.1f), new Color(0.2f, 0.95f, 1f), Mathf.Clamp01(fuel / Mathf.Max(fuelCapacity, 1f)));
        }
    }

    // shows or hides the line along the robot's route
    public void SetRouteVisible(bool visible)
    {
        routeVisible = visible;
        if (visible && line == null)
        {
            if (lineMaterial == null) lineMaterial = new Material(Shader.Find("Sprites/Default"));
            line = gameObject.AddComponent<LineRenderer>();
            line.useWorldSpace = true;
            line.sharedMaterial = lineMaterial;
            line.sortingOrder = 150;
            line.numCapVertices = 2;
            RebuildLine();
        }
        if (line != null) line.enabled = visible;
    }

    public void Init(TileMap map, List<int> path, MovementProfile profile, TileClassMap classes, float goalCost, float pathCost, float returnCost, string resourceName,
                     float fuelCapacity, float speed, float fuelRatio, int capacity, float gatherSeconds, float lingerSeconds,
                     bool showPath, System.Action<Robot> onDelivered, string glyph, string deadGlyph, System.Action<int> onStep, RobotManager manager = null)
    {
        this.manager = manager;
        this.map = map; this.path = path; outbound = path; this.profile = profile; this.classes = classes; this.goalCost = goalCost; this.pathCost = pathCost; this.returnCost = returnCost;
        this.resourceName = resourceName;
        this.fuelCapacity = fuelCapacity; fuel = fuelCapacity; this.speed = speed; this.fuelRatio = fuelRatio;
        this.capacity = capacity; this.gatherSeconds = gatherSeconds; linger = lingerSeconds; this.onDelivered = onDelivered; this.onStep = onStep;
        if (!string.IsNullOrEmpty(glyph)) this.glyph = glyph.Substring(0, 1);
        if (!string.IsNullOrEmpty(deadGlyph)) this.deadGlyph = deadGlyph.Substring(0, 1);
        goalTile = path[path.Count - 1];

        if (showPath) SetRouteVisible(true);
        Refresh();
        if (onStep != null) onStep(path[0]);
    }

    void Update()
    {
        if (!Finished) Advance(Time.deltaTime);
        else if (Time.time - finishedAt > linger) { Destroy(gameObject); return; }
        Refresh();
    }

    // ---- hooks for the explorer ----

    // called after every jump, once the robot stands on `tile` (its fog is already cleared); the hook may SetPath a new route
    protected virtual void OnStepped(int tile) { }

    // called when the robot stands at the end of its path (and at the very start when the path is a single tile)
    protected virtual void OnReachedPathEnd() { Arrive(); dwell = 0f; }

    // what the inspector shows when this robot is selected
    public virtual string Describe()
    {
        return "Robot (" + resourceName + "): " + state + "\ncarrying " + carried + " / " + capacity + "\nhits " + hits + " / " + MaxHits + "\nfuel " + fuel.ToString("F0") + " / " + fuelCapacity.ToString("F0") + "\nstep " + stepsDone + " of " + stepsTotal;
    }

    // the log line of a robot that ran out of fuel
    protected virtual string DeathMessage()
    {
        bool outboundLeg = state == State.Outbound;
        return "Robot (" + resourceName + ") ran out of fuel on the way " + (outboundLeg ? "out" : "back") + " at " + CurrentTile + ", step " + stepsDone + " of " + stepsTotal
               + ", " + travelled.ToString("F0") + " of " + roundTripCost.ToString("F0") + " cost" + (carried > 0 && !outboundLeg ? "; the " + carried + " it carried is lost" : "");
    }

    // a new route: the robot stands on its first tile
    protected void SetPath(List<int> newPath)
    {
        path = newPath;
        step = 0;
        RebuildLine();
    }

    // the robot's story is over (arrived home, or out of fuel)
    protected void Conclude(State result, string message)
    {
        state = result;
        finishedAt = Time.time;
        if (!string.IsNullOrEmpty(message)) Debug.Log(message);
    }

    // Lets the robot act for dt seconds: wait out the time on the current tile, then jump to the next one.
    void Advance(float dt)
    {
        if (stunLeft > 0f)                                                   // hit: everything stops for a moment
        {
            if (stunLeft > dt) { stunLeft -= dt; return; }
            dt -= stunLeft;
            stunLeft = 0f;
        }
        while (dt > 0f && !Finished)
        {
            if (state == State.Gathering)
            {
                if (gatherLeft > dt) { gatherLeft -= dt; return; }
                dt -= gatherLeft;
                gatherLeft = 0f;
                AfterGathering();
                continue;
            }
            if (state == State.Seeking) return;                              // standing still while the planner looks for the next deposit

            if (dwell > dt) { dwell -= dt; return; }
            dt -= dwell;
            dwell = 0f;

            if (step >= path.Count - 1)                                      // nothing left to walk: a new explorer, or the end of a leg
            {
                OnReachedPathEnd();
                if (step >= path.Count - 1 && !Finished) return;             // still nothing to do, try again next frame
                continue;
            }

            // the jump onto the next tile
            int a = path[step], b = path[step + 1];
            bool diagonal = (a % map.Resolution != b % map.Resolution) && (a / map.Resolution != b / map.Resolution);
            float work = (diagonal ? 1.41421356f : 1f) * StepCost(b);        // cost units of this step
            float fuelNeeded = work * fuelRatio;
            if (fuel + reserve < fuelNeeded)                                 // not enough fuel (the hidden reserve counts) to get onto the next tile
            {
                fuel = 0f; reserve = 0f;
                Conclude(State.Dead, DeathMessage());
                return;
            }
            float fromTank = Mathf.Min(fuel, fuelNeeded);
            fuel -= fromTank;
            reserve -= fuelNeeded - fromTank;
            travelled += work;
            step++;
            if (onStep != null) onStep(path[step]);
            dwell = work / speed;                                            // the time this terrain takes to get across
            OnStepped(path[step]);
            if (!Finished && step >= path.Count - 1) { OnReachedPathEnd(); }
        }
    }

    // entering the deposit costs goalCost (it may be terrain the robot cannot cross, see GridAStar); everywhere else the map's cost
    float StepCost(int tile) { return state == State.Outbound && tile == goalTile ? goalCost : CostOf(tile); }

    void Arrive()
    {
        if (state == State.Outbound)
        {
            int got = map.ConsumeResource(goalTile, capacity - carried);       // whatever the deposit still holds, up to the room left
            carried += got;
            state = State.Gathering;
            gatherLeft = got > 0 ? gatherSeconds : 0f;
        }
        else
        {
            state = State.Delivered;
            finishedAt = Time.time;
            if (onDelivered != null) onDelivered(this);
            Debug.Log("Robot (" + resourceName + ") is back at the ship and delivered " + carried + " (" + travelled.ToString("F0") + " of " + roundTripCost.ToString("F0") + " cost, " + fuel.ToString("F0") + " fuel left)");
        }
    }

    // ---- gathering until full, out of fuel for more, or out of deposits ----

    // the time at a deposit is over: go home when full, otherwise look for the nearest deposit of the same resource that is in sight
    void AfterGathering()
    {
        if (carried >= capacity) { StartReturn("full"); return; }
        if (manager == null) { StartReturn("no planner"); return; }
        int[] goals = manager.FindDeposits(resourceName, CurrentTileIndex, profile);
        if (goals.Length == 0) { StartReturn("no more " + resourceName + " in sight"); return; }
        state = State.Seeking;
        // computed on a worker thread over the known map only (and, for a robot that avoids contested land, without those regions), never cached:
        // its buffers are freed as soon as the path comes back
        pendingMask = manager.KnownMaskFor(profile, CurrentTileIndex);
        manager.Planner.RequestPlan(classes, profile, pendingMask, CurrentTileIndex, goals, new float[goals.Length], false, OnNextDeposit, true);
    }

    Unity.Collections.NativeArray<byte> pendingMask;

    void OnNextDeposit(RobotPlanner.Result result)
    {
        manager.ReleaseMask(pendingMask);
        pendingMask = default;
        if (this == null || Finished) return;
        if (!result.ok || result.path.Count < 2) { StartReturn("no reachable " + resourceName + " in sight"); return; }
        int goal = result.path[result.path.Count - 1];
        var home = new List<int>();
        float homeCost = 0f;
        if (manager.RouteHome(profile, goal, home)) homeCost = RouteCost(home);
        else { StartReturn("no way home from the next deposit"); return; }
        // go on only if there is fuel to get there and back: the trip home may use up the whole tank, but not more
        if ((result.total + homeCost) * fuelRatio > fuel) { StartReturn("not enough fuel for the next deposit"); return; }

        float own = CostOf(goal);
        goalCost = float.IsPositiveInfinity(own) ? 1f : own;
        goalTile = goal;
        pathCost += result.total;
        outbound = result.path;
        state = State.Outbound;
        dwell = 0f;
        SetPath(new List<int>(result.path));
    }

    // cost of walking a route, each tile entered at its own cost
    float RouteCost(List<int> route)
    {
        int res = map.Resolution;
        float total = 0f;
        for (int i = 0; i + 1 < route.Count; i++)
        {
            int a = route[i], b = route[i + 1];
            bool diagonal = (a % res != b % res) && (a / res != b / res);
            total += (diagonal ? 1.41421356f : 1f) * CostOf(b);
        }
        return total;
    }

    // turns for home from wherever the robot stands: the cheapest way back to the ship, from the cached ship field of this kind of robot
    void StartReturn(string why = "")
    {
        var home = new List<int>();
        if (manager == null || !manager.RouteHome(profile, CurrentTileIndex, home))
        {
            home = new List<int>(path.GetRange(0, Mathf.Min(step, path.Count - 1) + 1));          // no field: the way it came
            home.Reverse();
        }
        reserve = ReturnReserve;
        returnCost = RouteCost(home);
        path = home;
        step = 0;
        dwell = 0f;
        state = State.Returning;
        RebuildLine();
        if (!string.IsNullOrEmpty(why)) Debug.Log("Robot (" + resourceName + ") heads home with " + carried + " / " + capacity + ": " + why);
    }

    Vector3 WorldOf(int tile)
    {
        int res = map.Resolution;
        Vector2 local = map.TileCenter(tile % res, tile / res);
        return map.transform.TransformPoint(new Vector3(local.x, local.y, -0.5f));
    }

    // the line along the current path
    void RebuildLine()
    {
        if (line == null) return;
        int stride = Mathf.Max(1, path.Count / 600);            // long paths are drawn with a point every few tiles
        var points = new List<Vector3>();
        for (int i = 0; i < path.Count; i += stride) points.Add(WorldOf(path[i]));
        if ((path.Count - 1) % stride != 0) points.Add(WorldOf(path[path.Count - 1]));
        line.positionCount = points.Count;
        line.SetPositions(points.ToArray());
    }

    // position (the middle of its tile) and the width and color of its route line, if it has one
    void Refresh()
    {
        transform.position = WorldOf(path[Mathf.Min(step, path.Count - 1)]);
        if (line == null || !routeVisible) return;
        Camera cam = Camera.main;
        float pixelWorld = cam != null && cam.orthographic && cam.pixelHeight > 0 ? 2f * cam.orthographicSize / cam.pixelHeight : map.TileSize;
        line.widthMultiplier = Mathf.Max(map.TileSize * 0.3f, pixelWorld * 1.6f);
        Color lc = state == State.Dead ? new Color(1f, 0.3f, 0.2f, 0.55f) : new Color(1f, 0.95f, 0.3f, 0.55f);
        line.startColor = lc; line.endColor = lc;
    }
}
