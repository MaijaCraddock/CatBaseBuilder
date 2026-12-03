using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

// The exploration robot. It does not know the world: it only knows what is outside the fog of war (FogOfWar.IsKnown), and it clears the fog
// around itself as it walks. It keeps choosing a random spot in the fog and heads for it:
//
//  1. CHOOSING A SPOT. A random tile in the fog is picked, and it must look walkable. The robot cannot see it, so it assumes the fog is a
//     continuation of the closest known block: a fog tile is believed to be whatever the nearest known tile is. If that tile is water or a high
//     mountain, the spot is rejected and another is drawn. The belief can be wrong, and that is how a robot ends up with a bad target.
//  2. WALKING TOWARDS IT. A* only runs over tiles that are known (fog tiles are walls). It never plans through the fog. The robot picks the
//     best few walkable known tiles that touch the fog, scores each as (A* cost to get there) + (straight line from there to the spot, priced
//     at that tile's own terrain, i.e. assuming the fog beyond looks like the tile next to it), and walks the cheapest. At its end the fog
//     around it has been cleared and it plans again from there. If the spot itself is known and reachable it simply goes there.
//  3. FAILING. When the robot can see the spot and it is water or a mountain, the spot is dropped on the spot, mid route, and a new one is chosen.
//     When it makes no progress for two plans in a row (a lake, a mountain range or a coast between it and the spot, and no known way round) or no known
//     walkable tile leads on, it gives up on that spot too. The planning is naive on purpose: it never backtracks out of a dead end by itself, it
//     just chooses again.
//  4. NO RETURN. An explorer is a one way scout: it never goes home, it keeps choosing spots and walking until its fuel runs out (it dies where it stands)
//     or there is nowhere left to go.
//
// The path searches run as Burst jobs on worker threads (RobotPlanner) over a snapshot of the shared known map, so any number of explorers can
// think at once. While its plan is being computed the explorer stands still on its tile.
public class ExplorerRobot : Robot
{
    public int TargetsReached { get; private set; }
    public int TargetsFailed { get; private set; }
    public int PlannedContestedTiles { get; private set; }       // tiles of its plans that lay in the contested land it knew of when planning (0 when it avoids it)
    public int PlansMade { get; private set; }
    public int TargetTile { get { return target; } }
    public string LastEvent { get; private set; } = "";
    public bool Thinking { get { return awaitingPlan; } }

    FogOfWar fog;
    RobotPlanner planner;
    int res;
    int target = -1;
    float bestEstimate;
    int stall;
    bool awaitingPlan, planHasExactGoal;

    const int MaxCandidates = 4, CandidateSpacing = 8, StallLimit = 2;

    // A new spot is chosen at least this many tiles from the spot every other living explorer is heading for, so the explorers fan out instead of all going
    // the same way. It relaxes as the draws fail (a crowded map still gets a spot), and 0 turns it off.
    public static float TargetSpacingTiles = 200f;
    static readonly List<ExplorerRobot> active = new List<ExplorerRobot>();

    RobotManager owner;
    RobotConfig config;
    HashSet<int> contested;                                   // regions it keeps out of (avoidContestedLand), refreshed at every plan
    NativeArray<byte> pendingMask;

    public void Setup(FogOfWar fog, MovementProfile profile, RobotPlanner planner, RobotManager owner = null, RobotConfig config = null)
    {
        this.fog = fog; this.planner = planner; this.owner = owner; this.config = config;
        if (profile != null && profile.AvoidsContested) contested = new HashSet<int>(profile.ContestedCells);
        res = map.Resolution;
        state = State.Exploring;
        if (!active.Contains(this)) active.Add(this);
    }

    void OnDestroy() { active.Remove(this); }

    // ---- the two hooks of Robot ----

    protected override void OnReachedPathEnd()
    {
        if (awaitingPlan) return;
        if (target >= 0 && CurrentTileIndex == target)
        {
            TargetsReached++;
            Say("reached its spot " + Describe(target));
            target = -1;
        }
        PlanTowardsTarget();
    }

    protected override void OnStepped(int tile)
    {
        if (Finished) return;
        // the spot has just come into view: is it really walkable?
        if (target >= 0 && fog.IsKnown(target) && float.IsPositiveInfinity(CostOf(target)))
        {
            Fail("its spot " + Describe(target) + " turned out to be " + TerrainName(target) + ", not walkable");
            PlanTowardsTarget();
        }
    }

    protected override string DeathMessage()
    {
        return "Explorer ran out of fuel at " + CurrentTile + " after " + travelled.ToString("F0") + " cost: " + Summary();
    }

    public override string Describe()
    {
        string spot = target >= 0 ? "spot " + Describe(target) : "no spot";
        return "Explorer: " + (Finished ? state.ToString() : awaitingPlan ? "thinking" : "walking") + ", " + spot
               + "\nreached " + TargetsReached + ", given up " + TargetsFailed + "\nfuel " + fuel.ToString("F0") + " / " + fuelCapacity.ToString("F0");
    }

    // ---- planning ----

    // Looks at what it knows and asks the planner for a route. The answer arrives in OnPlan a few frames later.
    void PlanTowardsTarget()
    {
        if (awaitingPlan || Finished) return;
        if (owner != null && config != null && config.avoidContestedLand)                    // the barbarians move: use the contested regions known now
        {
            profile = owner.BuildProfile(config);
            contested = profile.AvoidsContested ? new HashSet<int>(profile.ContestedCells) : null;
        }
        for (int attempt = 0; attempt < 8; attempt++)
        {
            if (target < 0 && !ChooseTarget()) { Conclude(State.Delivered, "Explorer has nowhere left to go (no fog it can aim for): " + Summary()); return; }
            bool known = fog.IsKnown(target);
            if (contested != null && contested.Contains(map.Owner[target])) { Fail("its spot " + Describe(target) + " lies in contested land"); continue; }
            if (known && float.IsPositiveInfinity(CostOf(target))) { Fail("its spot " + Describe(target) + " turned out to be " + TerrainName(target) + ", not walkable"); continue; }

            int start = CurrentTileIndex;
            var goals = new List<int>(MaxCandidates + 1);
            var extra = new List<float>(MaxCandidates + 1);
            planHasExactGoal = false;
            if (known) { goals.Add(target); extra.Add(0f); planHasExactGoal = true; }      // the spot is in view: first choice, if there is a known way

            // the walkable known tiles at the edge of the fog, scored as: straight line to get there + straight line on to the spot, the latter priced
            // at that very tile (the fog beyond is assumed to continue it). The best few that are not next to each other become the goals.
            IReadOnlyList<int> edge = fog.EdgeAll;                                           // known tiles touching the fog; the walkable ones are picked below
            int tx = target % res, ty = target / res, sx = start % res, sy = start / res;
            float minCost = profile.MinCost;
            var picks = new List<int>(MaxCandidates);
            for (int round = 0; round < MaxCandidates; round++)
            {
                int best = -1;
                float bestEst = float.MaxValue;
                for (int k = 0; k < edge.Count; k++)
                {
                    int f = edge[k];
                    int fx = f % res, fy = f / res;
                    float own = CostOf(f);
                    if (float.IsPositiveInfinity(own)) continue;                                 // this robot cannot walk there
                    if (contested != null && contested.Contains(map.Owner[f])) continue;           // known barbarian land: not a place to head for
                    float est = Octile(sx, sy, fx, fy) * minCost + Octile(fx, fy, tx, ty) * own;
                    if (est >= bestEst) continue;
                    bool apart = true;
                    foreach (int p in picks)
                        if (Mathf.Max(Mathf.Abs(p % res - fx), Mathf.Abs(p / res - fy)) < CandidateSpacing) { apart = false; break; }
                    if (apart) { best = f; bestEst = est; }
                }
                if (best < 0) break;
                picks.Add(best);
            }
            // each frontier goal also carries what it will cost to go on from there
            foreach (int p in picks) { goals.Add(p); extra.Add(Octile(p % res, p / res, tx, ty) * CostOf(p)); }
            if (goals.Count == 0) { Fail("it knows no walkable edge of the fog to head for"); continue; }

            awaitingPlan = true;
            pendingMask = owner != null ? owner.KnownMaskFor(profile, start) : fog.FogData;       // the fog map, with contested regions walled off if it avoids them
            planner.RequestPlan(classes, profile, pendingMask, start, goals.ToArray(), extra.ToArray(), planHasExactGoal, OnPlan);
            return;
        }
        if (!Finished) Conclude(State.Delivered, "Explorer is stuck, no spot it can plan a route to: " + Summary());
    }

    // the planner's answer
    void OnPlan(RobotPlanner.Result result)
    {
        if (owner != null) owner.ReleaseMask(pendingMask);
        pendingMask = default;
        awaitingPlan = false;
        if (this == null || Finished) return;
        if (!result.ok)
        {
            Fail("no known way leads on towards " + Describe(target));
            PlanTowardsTarget();
            return;
        }
        if (contested != null) foreach (int tile in result.path) if (contested.Contains(map.Owner[tile])) PlannedContestedTiles++;    // diagnostics: stays 0
        PlansMade++;
        bool exact = planHasExactGoal && result.goalIndex == 0;
        if (exact) stall = 0;
        else
        {
            if (result.total > bestEstimate - 3f) stall++; else stall = 0;
            bestEstimate = Mathf.Min(bestEstimate, result.total);
            if (stall >= StallLimit) { Fail("it is stuck: nothing it can see gets closer to " + Describe(target)); PlanTowardsTarget(); return; }
            if (result.path.Count < 2)                                                     // already standing on the best tile it can see
            {
                stall++;
                if (stall >= StallLimit) { Fail("it is stuck at the edge of what it knows"); }
                PlanTowardsTarget();
                return;
            }
        }
        SetPath(new List<int>(result.path));
    }

    // ---- choosing a spot ----

    // A random tile in the fog that LOOKS walkable: believed to be like the nearest known tile. False when no fog is left.
    bool ChooseTarget()
    {
        IReadOnlyList<int> edge = fog.EdgeAll;
        for (int attempt = 0; attempt < 300; attempt++)
        {
            int t = Random.Range(0, res * res);
            if (fog.IsKnown(t)) continue;
            if (!FarFromOthers(t, TargetSpacingTiles * (1f - attempt / 300f))) continue;
            if (contested != null && contested.Contains(map.Owner[t])) continue;
            int nearest = NearestKnown(t, edge);
            if (nearest < 0 || float.IsPositiveInfinity(CostOf(nearest))) continue;       // the block next to it is water or a mountain: it would be too
            return SetTarget(t, nearest);
        }
        // luck ran out: look for any fog tile that looks walkable, starting from a random place so it is not always the same corner of the map
        NativeArray<byte> f = fog.FogData;
        int begin = Random.Range(0, f.Length);
        for (int k = 0; k < f.Length; k += 7)                                              // every 7th tile is plenty to find one
        {
            int i = (begin + k) % f.Length;
            if (f[i] == 0) continue;
            int nearest = NearestKnown(i, edge);
            if (nearest >= 0 && !float.IsPositiveInfinity(CostOf(nearest))) return SetTarget(i, nearest);
        }
        return false;
    }

    // true when the tile is at least minDistance tiles from the spot of every other explorer that is still going
    bool FarFromOthers(int tile, float minDistance)
    {
        if (minDistance <= 1f) return true;
        float limit = minDistance * minDistance;
        int x = tile % res, y = tile / res;
        foreach (ExplorerRobot other in active)
        {
            if (other == this || other == null || other.Finished || other.target < 0) continue;
            float dx = other.target % res - x, dy = other.target / res - y;
            if (dx * dx + dy * dy < limit) return false;
        }
        return true;
    }

    bool SetTarget(int tile, int nearest)
    {
        target = tile;
        bestEstimate = float.MaxValue;
        stall = 0;
        Say("chose a spot " + Describe(tile) + " in the fog; it looks like " + TerrainName(nearest) + " (the nearest known tile)");
        return true;
    }

    // the known tile closest to a fog tile (only tiles at the edge of the fog can be the closest)
    int NearestKnown(int tile, IReadOnlyList<int> edge)
    {
        int x = tile % res, y = tile / res, best = -1;
        long bestD = long.MaxValue;
        for (int k = 0; k < edge.Count; k++)
        {
            int f = edge[k];
            long dx = f % res - x, dy = f / res - y, d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = f; }
        }
        return best;
    }

    // ---- bookkeeping ----

    void Fail(string why)
    {
        TargetsFailed++;
        Say(why + "; choosing a new spot");
        target = -1;
    }

    void Say(string what)
    {
        LastEvent = what;
        Debug.Log("Explorer " + what);
    }

    string Describe(int tile) { return "(" + tile % res + ", " + tile / res + ")"; }

    string TerrainName(int tile)
    {
        return TileClassMap.NameOf(classes.cls[tile]);                                    // water, grass, wood, sand, snow, foothills or mountain
    }

    string Summary()
    {
        int known = 0;
        NativeArray<byte> f = fog.FogData;
        for (int i = 0; i < f.Length; i++) if (f[i] == 0) known++;
        return TargetsReached + " spots reached, " + TargetsFailed + " given up, " + travelled.ToString("F0") + " cost travelled, " + (100f * known / f.Length).ToString("F1") + "% of the map known";
    }

    static float Octile(int x0, int y0, int x1, int y1)
    {
        float dx = Mathf.Abs(x0 - x1), dy = Mathf.Abs(y0 - y1);
        return Mathf.Max(dx, dy) + 0.41421356f * Mathf.Min(dx, dy);
    }
}
