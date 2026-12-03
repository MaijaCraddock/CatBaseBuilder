using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.InputSystem.UI;
using UnityEngine.UI;

// Builds and launches the robots. Lives on the TileMap object (VoronoiCellObjects adds it).
//
// A robot is described by a RobotConfig: how it moves (a RobotTraversal: terrain costs, what it may cross, speed in particular biomes), its fuel ratio,
// tank, speed and load. Movement is turned into a MovementProfile (a few numbers) and every robot walks and plans over the same two bytes per tile
// (TileClassMap), so any number of different robots share the world's data:
//  - Launch(resource, config) finds the cheapest route from the ship to the nearest deposits of the resource in the SHIP FIELD of the robot's movement
//    profile: one Dijkstra job from the ship over the whole map, kept in a cache of the last 16 profiles (ProfileCache, 5 bytes per tile each).
//    Robots whose designs move alike (whatever their fuel ratio, tank or load) share one entry.
//  - LaunchExplorer(config) sends a one way scout that plans for itself (ExplorerRobot, RobotPlanner).
//
// TEMPORARY UI: Unity UI buttons at the bottom right of the screen send a gatherer after the current target resource, send an explorer, and cycle the
// target. They are built at startup if the scene has none. Clicks on them do not select tiles.
public class RobotManager : MonoBehaviour
{
    [Header("Robot designs")]
    [Tooltip("The standard gathering robot. fuelRatio 1 is the baseline: below 1 is efficient, above 1 thirsty.")]
    public RobotConfig gatherer = RobotConfig.Gatherer();
    [Tooltip("The exploration robot: it never comes back, it walks until its fuel runs out.")]
    public RobotConfig explorer = RobotConfig.Explorer();
    [Tooltip("Seconds a robot spends at the deposit taking the resource, before it turns round.")]
    [Min(0f)] public float gatherSeconds = 1.5f;
    [Tooltip("Seconds a robot stays on the map after it arrived or died.")]
    [Min(0f)] public float lingerSeconds = 8f;
    [Tooltip("The letter a robot turns into when it dies.")]
    public string deadRobotGlyph = "x";
    [Tooltip("Draw every robot's route as a line. Off by default: only the robot you click on shows its route (hundreds of lines cost a lot).")]
    public bool showPaths = false;
    [Min(1)] public int maxRobots = 60;

    [Header("Search")]
    [Tooltip("How many separate deposits are searched for. The cheapest route wins.")]
    [Range(1, 12)] public int candidateDeposits = 5;
    [Tooltip("Candidate deposits are at least this many tiles apart, so they are not all the same patch.")]
    [Min(1)] public int candidateSpacing = 12;

    [Header("Temporary UI")]
    public string targetResource = "Iron";
    public bool buildUi = true;

    public IReadOnlyList<Robot> Robots { get { return robots; } }
    // what the robots have delivered to the ship so far, by resource name
    public IReadOnlyDictionary<string, int> Stock { get { return stock; } }
    readonly Dictionary<string, int> stock = new Dictionary<string, int>();
    DeliveryPopups popups;
    RobotPlanner planner;
    FogOfWar fog;
    public string LastMessage { get; private set; } = "";
    public float LastSearchMilliseconds { get; private set; }

    readonly List<Robot> robots = new List<Robot>();
    TileMap map;

    // the world's movement data, shared by every robot, and the fields of the robot kinds seen so far
    TileClassMap classes;
    float classesStamp = -1f;
    readonly ProfileCache fieldCache = new ProfileCache();
    readonly Dictionary<string, MovementProfile> profiles = new Dictionary<string, MovementProfile>();
    public TileClassMap Classes { get { EnsureWorld(); return classes; } }
    public ProfileCache FieldCache { get { return fieldCache; } }

    Text sendLabel, targetLabel, exploreLabel, avoidLabel;
    float messageUntil;

    void Start()
    {
        map = GetComponent<TileMap>();
        if (GetComponent<RobotRenderer>() == null) gameObject.AddComponent<RobotRenderer>();       // all the robot letters in one batched mesh
        planner = GetComponent<RobotPlanner>();
        if (planner == null) planner = gameObject.AddComponent<RobotPlanner>();
        popups = GetComponent<DeliveryPopups>();
        if (popups == null) popups = gameObject.AddComponent<DeliveryPopups>();
        if (buildUi) BuildUi();
        FontSettings.Changed += RefreshLabels;
    }

    // ---------------------------------------------------------------- the world's movement data

    // The class map belongs to one world: a new world throws it, the cached fields and the planner's work away.
    void EnsureWorld()
    {
        if (map == null) map = GetComponent<TileMap>();
        if (map == null || !map.HasMap || map.PlayerBase == null) return;
        if (classes != null && classesStamp == map.TerrainMilliseconds) return;
        if (planner == null) planner = GetComponent<RobotPlanner>();
        if (planner != null) planner.Cancel();
        fieldCache.DisposeAll();
        if (classes != null) classes.Dispose();
        classes = TileClassMap.Build(map);
        classesStamp = map.TerrainMilliseconds;
        profiles.Clear();
        Vector2Int ship = map.PlayerBase.Center;
        fieldCache.Reset(classes, ship.y * map.Resolution + ship.x, map.Owner);
    }

    // the movement profile of a traversal (made once per distinct set of numbers)
    public MovementProfile ProfileOf(RobotTraversal traversal)
    {
        EnsureWorld();
        string signature = JsonUtility.ToJson(traversal) + "|" + map.ActiveBiomeTable.Count;
        MovementProfile profile;
        if (!profiles.TryGetValue(signature, out profile))
        {
            profile = MovementProfile.Create(traversal, map.ActiveBiomeTable);
            if (profiles.Count > 64) profiles.Clear();
            profiles[signature] = profile;
        }
        return profile;
    }

    readonly Dictionary<ulong, ulong> lastContested = new Dictionary<ulong, ulong>();       // movement -> the profile key it was last launched with

    // The profile a robot of this design plans with. A robot that avoids contested land plans with a variant of its movement that keeps out of the regions
    // KNOWN to hold a barbarian (outside the fog). It is cached on its own; when the known barbarians are not the same as when the last robot of this movement
    // was sent, its stale fields are dropped and the new one is made on demand. With no known barbarian there is no contested land: the plain profile.
    public MovementProfile ProfileFor(RobotConfig config)
    {
        MovementProfile plain = ProfileOf(config.traversal);
        MovementProfile result = BuildProfile(config);
        if (!config.avoidContestedLand) return result;
        ulong before;
        if (lastContested.TryGetValue(plain.BaseKey, out before) && before != result.Key)
        {
            int dropped = fieldCache.DropVariants(plain.BaseKey, result.Key);
            Debug.Log("Contested land changed since the last robot of this design: " + (result.AvoidsContested ? result.ContestedCells.Length : 0) + " region(s) now known to hold barbarians, " + dropped + " stale route cache(s) dropped");
        }
        lastContested[plain.BaseKey] = result.Key;
        return result;
    }

    // The profile of a design right now (the contested regions known at this moment), with no cache bookkeeping: explorers ask for it at every plan.
    public MovementProfile BuildProfile(RobotConfig config)
    {
        MovementProfile plain = ProfileOf(config.traversal);
        if (!config.avoidContestedLand) return plain;
        BarbarianManager barbarians = GetComponent<BarbarianManager>();
        if (barbarians == null || Fog == null || !Fog.Ready || map.PlayerBase == null) return plain;
        Vector2Int ship = map.PlayerBase.Center;
        int[] cells = barbarians.KnownContestedCells(Fog, map.Owner[ship.y * map.Resolution + ship.x]);
        return cells.Length == 0 ? plain : plain.WithContested(cells);
    }

    // the regions a profile keeps out of as a set, null when none
    static HashSet<int> ContestedSet(MovementProfile profile)
    {
        return profile != null && profile.AvoidsContested ? new HashSet<int>(profile.ContestedCells) : null;
    }

    readonly List<NativeArray<byte>> tempMasks = new List<NativeArray<byte>>();

    // The fog's known mask for a search, or, for a robot that avoids contested land, a copy of it with those regions walled off (the robot's own tile stays
    // open). A copy must be given back with ReleaseMask when the search is done.
    public NativeArray<byte> KnownMaskFor(MovementProfile profile, int ownTile)
    {
        if (profile == null || !profile.AvoidsContested) return Fog.FogData;
        int n = map.Resolution * map.Resolution;
        var mask = new NativeArray<byte>(n, Allocator.Persistent);
        NativeArray<byte>.Copy(Fog.FogData, mask);
        int top = 0;
        foreach (int c in profile.ContestedCells) top = Mathf.Max(top, c);
        var blocked = new bool[top + 1];
        foreach (int c in profile.ContestedCells) blocked[c] = true;
        int[] owner = map.Owner;
        for (int i = 0; i < n; i++) { int o = owner[i]; if (o <= top && blocked[o]) mask[i] = 255; }
        mask[ownTile] = 0;
        tempMasks.Add(mask);
        return mask;
    }

    public void ReleaseMask(NativeArray<byte> mask)
    {
        if (!mask.IsCreated) return;
        if (tempMasks.Remove(mask)) mask.Dispose();
    }

    void DisposeMasks()
    {
        foreach (NativeArray<byte> m in tempMasks) if (m.IsCreated) m.Dispose();
        tempMasks.Clear();
    }

    // a moment after each new world, and every frame after: the gatherer's field is ready before the first click, the cache frees its scratch buffers
    void Update()
    {
        if (map != null && map.HasMap && map.PlayerBase != null)
        {
            EnsureWorld();
            if (classes != null) fieldCache.Get(ProfileOf(gatherer.traversal));
        }
        fieldCache.Tick();

        // the Send Robot button is greyed out while no deposit of the target resource is in sight (checked a few times a second, not every frame)
        if (sendButton != null && Time.unscaledTime >= nextVisibleCheck)
        {
            nextVisibleCheck = Time.unscaledTime + 0.25f;
            bool can = HasVisibleDeposit(targetResource);
            if (sendButton.interactable != can) sendButton.interactable = can;
            if (sendLabel != null) sendLabel.color = can ? Color.white : new Color(1f, 1f, 1f, 0.45f);
        }
    }

    Button sendButton;
    float nextVisibleCheck;

    // ---------------------------------------------------------------- launching

    // Sends a robot after `resourceName` from the player's ship. Returns the robot, or null (see LastMessage) if there is no route.
    public Robot Launch(string resourceName, RobotConfig config = null)
    {
        ResourceCost[] price = LaunchPrice(resourceName);
        if (!CanAfford(price)) return Say("Not enough resources to launch (" + UpgradeSO.CostText(price) + ").");
        if (config == null) config = gatherer;
        if (Upgrades != null) config = Upgrades.Apply(config, resourceName);          // bought upgrades, dealt out by their frequency and targets
        if (map == null) map = GetComponent<TileMap>();
        if (map == null || !map.HasMap || map.PlayerBase == null) return Say("No player base to launch from.");

        bool[] featureIds = FeatureIdsOf(resourceName);
        if (featureIds == null) return Say("Unknown resource '" + resourceName + "'.");

        int res = map.Resolution;
        Vector2Int shipTile = map.PlayerBase.Center;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        MovementProfile profile = ProfileFor(config);
        FieldEntry field = fieldCache.Get(profile);

        // the nearest deposits the player can SEE (outside the fog), each a different patch
        List<int> candidates = PickDeposits(featureIds, shipTile.y * res + shipTile.x, candidateDeposits, candidateSpacing, ContestedSet(profile));
        if (candidates.Count == 0) return Say("No " + resourceName + " in sight: explore the fog first.");

        // The ship field (computed once per kind of robot on a worker thread) already knows the cheapest way to every tile, so a route to a deposit is
        // just a walk back along its parents, whatever the number of robots. Keep the cheapest of the candidate deposits.
        List<int> best = null;
        float bestCost = float.MaxValue, bestGoalCost = 1f;
        var path = new List<int>();
        foreach (int goal in candidates)
        {
            float own = profile.CostOf(classes, goal);
            float goalCost = float.IsPositiveInfinity(own) ? 1f : own;                       // a deposit on a mountain slope is entered from its edge
            float total;
            if (!field.TryRoute(goal, goalCost, path, out total)) continue;
            if (total < bestCost) { bestCost = total; best = new List<int>(path); bestGoalCost = goalCost; }
        }
        LastSearchMilliseconds = (float)timer.Elapsed.TotalMilliseconds;
        if (best == null)
            return Say("No route to " + resourceName + " (" + candidates.Count + " deposit(s) checked, none reachable: mountains and water block the way).");

        // `best` leads to the NEAREST deposit. Every deposit of the same resource within ClusterSteps traversable, out of fog steps of that one is just as
        // good a target: the robot is sent to one of them chosen at random, every one with the same chance.
        List<int> cluster = DepositsAround(best[best.Count - 1], featureIds, profile, ContestedSet(profile), ClusterSteps);
        int clusterSize = cluster.Count;
        while (cluster.Count > 1)
        {
            int pick = Random.Range(0, cluster.Count);
            int goal = cluster[pick];
            float own = profile.CostOf(classes, goal);
            float goalCost = float.IsPositiveInfinity(own) ? 1f : own;
            float total;
            if (field.TryRoute(goal, goalCost, path, out total)) { bestCost = total; best = new List<int>(path); bestGoalCost = goalCost; break; }
            cluster.RemoveAt(pick);                                         // not reachable for this robot: draw again among the rest (the nearest one still stands)
        }

        var go = new GameObject("Robot (" + resourceName + ")");
        go.transform.SetParent(transform, false);
        var robot = go.AddComponent<Robot>();
        float returnCost = ReturnCost(best, profile);
        robot.Init(map, best, profile, classes, bestGoalCost, bestCost, returnCost, resourceName, config.fuelCapacity, config.speedTilesPerSecond, config.fuelRatio,
                   config.capacity, gatherSeconds, lingerSeconds, showPaths, Deliver, config.glyph, deadRobotGlyph, RevealAround, this);
        robot.Config = config.Snapshot();
        TrySpend(price);                                                    // the launch is paid when the robot leaves
        robot.Refund = Upgrades != null ? Upgrades.Refund(config, price) : null;     // and a share of it comes back with the robot
        robots.Add(robot);
        while (robots.Count > maxRobots) { if (robots[0] != null) Destroy(robots[0].gameObject); robots.RemoveAt(0); }

        float fuelNeeded = (bestCost + returnCost) * config.fuelRatio;
        string outlook = fuelNeeded <= config.fuelCapacity ? "" : bestCost * config.fuelRatio <= config.fuelCapacity ? " - it can get there but not back" : " - it will not make it there";
        Say("Robot sent for " + resourceName + " (one of " + clusterSize + " deposit tile(s) near the closest): " + (best.Count - 1) + " tiles each way, round trip cost " + (bestCost + returnCost).ToString("F0") + ", fuel " + fuelNeeded.ToString("F0")
            + " of " + config.fuelCapacity.ToString("F0") + outlook + " (" + LastSearchMilliseconds.ToString("F0") + " ms)");
        return robot;
    }

    public RobotPlanner Planner { get { return planner; } }
    public FogOfWar Fog { get { if (fog == null) fog = GetComponent<FogOfWar>(); return fog; } }

    // The feature ids a robot resource name stands for (a flag per id), or null when there is none. Entries of the table that share a group are one
    // resource to a robot: "Wood" covers Tree and Scattered Tree.
    bool[] FeatureIdsOf(string resourceName)
    {
        List<ResourceTable.ResourceDef> defs = map.ActiveResourceTable.resources;
        bool[] ids = null;
        for (int i = 0; i < defs.Count && i + 1 < 256; i++)
            if (defs[i].consumable && string.Equals(defs[i].RobotName, resourceName, System.StringComparison.OrdinalIgnoreCase)) { if (ids == null) ids = new bool[256]; ids[i + 1] = true; }
        return ids;
    }

    // the resource names robots know, one per group, in table order
    public List<string> RobotResourceNames()
    {
        var names = new List<string>();
        if (map == null) map = GetComponent<TileMap>();
        if (map == null) return names;
        foreach (ResourceTable.ResourceDef def in map.ActiveResourceTable.resources)
            if (def.consumable && !names.Exists(n => string.Equals(n, def.RobotName, System.StringComparison.OrdinalIgnoreCase))) names.Add(def.RobotName);
        return names;
    }

    bool Seen(int tile) { FogOfWar f = Fog; return f == null || !f.Ready || f.IsKnown(tile); }

    // Up to `count` deposits of a resource that are in sight (outside the fog), nearest to fromTile first, each at least `spacing` tiles from the others so
    // they are different patches: K quick scans for the closest one not too near a chosen one (a full sort of 100,000 tree tiles would be far slower).
    List<int> PickDeposits(bool[] featureIds, int fromTile, int count, int spacing, HashSet<int> avoidCells = null)
    {
        int res = map.Resolution;
        int fx = fromTile % res, fy = fromTile / res;
        var deposits = new List<int>();
        var distance = new List<float>();
        for (int i = 0; i < map.Feature.Length; i++)
        {
            if (!featureIds[map.Feature[i]] || map.FeatureAmount[i] == 0 || !Seen(i)) continue;
            if (avoidCells != null && avoidCells.Contains(map.Owner[i])) continue;                // deposits in contested land are not reachable for this robot
            float dx = i % res - fx, dy = i / res - fy;
            deposits.Add(i);
            distance.Add(dx * dx + dy * dy);
        }
        var picked = new List<int>();
        float spacingSq = (float)spacing * spacing;
        for (int round = 0; round < count; round++)
        {
            int pick = -1;
            float pickDistance = float.MaxValue;
            for (int k = 0; k < deposits.Count; k++)
            {
                if (distance[k] >= pickDistance) continue;
                bool apart = true;
                foreach (int c in picked)
                {
                    float dx = c % res - deposits[k] % res, dy = c / res - deposits[k] / res;
                    if (dx * dx + dy * dy < spacingSq) { apart = false; break; }
                }
                if (apart) { pick = deposits[k]; pickDistance = distance[k]; }
            }
            if (pick < 0) break;
            picked.Add(pick);
        }
        return picked;
    }

    // for a gatherer whose deposit ran dry: the nearest deposits of the same resource in sight (as many as one search takes)
    public int[] FindDeposits(string resourceName, int fromTile, MovementProfile profile = null)
    {
        bool[] ids = FeatureIdsOf(resourceName);
        if (ids == null) return new int[0];
        return PickDeposits(ids, fromTile, SearchSet.MaxGoals, 3, ContestedSet(profile)).ToArray();
    }

    // The way home: the route from `tile` to the ship, the cheapest one for this kind of robot, read from the cached ship field (reversed).
    public bool RouteHome(MovementProfile profile, int tile, List<int> path)
    {
        EnsureWorld();
        if (classes == null) return false;
        float own = profile.CostOf(classes, tile);
        float total;
        if (!fieldCache.Get(profile).TryRoute(tile, float.IsPositiveInfinity(own) ? 1f : own, path, out total)) return false;
        path.Reverse();                                                      // the field's route runs ship -> tile
        return true;
    }

    // true when a robot could be sent for this resource right now: some deposit of it is in sight
    public bool HasVisibleDeposit(string resourceName)
    {
        if (map == null || !map.HasMap || map.Feature == null) return false;
        bool[] ids = FeatureIdsOf(resourceName);
        if (ids == null) return false;
        for (int i = 0; i < map.Feature.Length; i++)
            if (ids[map.Feature[i]] && map.FeatureAmount[i] > 0 && Seen(i)) return true;
        return false;
    }

    [Tooltip("A robot is sent to a random one of the deposits within this many traversable, out of fog steps of the nearest deposit of the resource.")]
    [Min(0)] public int ClusterSteps = 15;

    // Every deposit tile (of the given feature ids, with something left, out of the fog, not in avoided regions) reachable from `origin` in at most `steps`
    // steps over tiles this robot can walk (8 neighbours, no corner cutting, out of the fog, not in avoided regions), `origin` included. A deposit on
    // impassable ground (a mountain slope) counts but is not walked through, like the searches treat a goal tile.
    List<int> DepositsAround(int origin, bool[] featureIds, MovementProfile profile, HashSet<int> avoidCells, int steps)
    {
        int res = map.Resolution;
        var found = new List<int>();
        var dist = new Dictionary<int, int> { { origin, 0 } };
        var queue = new Queue<int>();
        queue.Enqueue(origin);
        while (queue.Count > 0)
        {
            int t = queue.Dequeue();
            int d = dist[t];
            if (featureIds[map.Feature[t]] && map.FeatureAmount[t] > 0) found.Add(t);
            bool walkable = t == origin || !float.IsPositiveInfinity(profile.CostOf(classes, t));
            if (!walkable || d >= steps) continue;
            int x = t % res, y = t / res;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = x + dx, ny = y + dy;
                    if (nx < 0 || ny < 0 || nx >= res || ny >= res) continue;
                    int n = ny * res + nx;
                    if (dist.ContainsKey(n) || !Seen(n)) continue;
                    if (avoidCells != null && avoidCells.Contains(map.Owner[n])) continue;
                    bool isDeposit = featureIds[map.Feature[n]] && map.FeatureAmount[n] > 0;
                    if (float.IsPositiveInfinity(profile.CostOf(classes, n)) && !isDeposit) continue;      // a wall: only a deposit may stand in it
                    if (dx != 0 && dy != 0)                                                                  // no corner cutting
                    {
                        int a = y * res + nx, b = ny * res + x;
                        if (float.IsPositiveInfinity(profile.CostOf(classes, a)) || float.IsPositiveInfinity(profile.CostOf(classes, b))) continue;
                    }
                    dist[n] = d + 1;
                    queue.Enqueue(n);
                }
        }
        return found;
    }

    public const string ExplorerKind = "Explorer";

    UpgradeManager upgrades;
    UpgradeManager Upgrades { get { if (upgrades == null) upgrades = FindAnyObjectByType<UpgradeManager>(); return upgrades; } }

    // ---- the stock as a purse (upgrades are paid from it) ----

    public bool CanAfford(ResourceCost[] costs)
    {
        if (costs == null) return true;
        foreach (ResourceCost c in costs)
        {
            int have;
            stock.TryGetValue(c.resource, out have);
            if (have < c.amount) return false;
        }
        return true;
    }

    // puts items straight into the stock (the ship's own production)
    public void AddToStock(string resource, int amount)
    {
        int have;
        stock.TryGetValue(resource, out have);
        stock[resource] = have + amount;
    }

    // takes the costs from the stock all together, or takes nothing and returns false
    public bool TrySpend(ResourceCost[] costs)
    {
        if (!CanAfford(costs)) return false;
        if (costs != null) foreach (ResourceCost c in costs) stock[c.resource] = stock[c.resource] - c.amount;
        return true;
    }

    // Every kind of robot that can be sent right now: an explorer (once the fog is up) and a gatherer for each resource that has a deposit in sight
    // (outside the fog). The names are "Explorer" or a resource name. Scans the map once per resource, so ask a few times a second at most.
    public List<string> LaunchableKinds(bool affordableOnly = true)
    {
        var kinds = new List<string>();
        if (map == null) map = GetComponent<TileMap>();
        if (fog == null) fog = GetComponent<FogOfWar>();
        if (map == null || !map.HasMap || map.PlayerBase == null) return kinds;
        if (fog != null && fog.Ready && (!affordableOnly || CanAfford(LaunchPrice(ExplorerKind)))) kinds.Add(ExplorerKind);
        foreach (string name in RobotResourceNames())
            if ((!affordableOnly || CanAfford(LaunchPrice(name))) && HasVisibleDeposit(name)) kinds.Add(name);
        return kinds;
    }

    // what launching a robot of this kind costs now (base price from the LaunchCostSO, raised by the upgrades it receives)
    public ResourceCost[] LaunchPrice(string kind) { return Upgrades != null ? Upgrades.LaunchCost(kind) : new ResourceCost[0]; }

    // Sends a random launchable robot (the Ship screen's big button): the kinds are tried in random order until one actually leaves, so a resource that
    // is in sight but cannot be reached does not waste the click. `what` says what was sent (or why nothing was).
    public Robot LaunchRandom(out string what)
    {
        List<string> kinds = LaunchableKinds();
        for (int i = kinds.Count - 1; i > 0; i--)                          // shuffle
        {
            int j = Random.Range(0, i + 1);
            string t = kinds[i]; kinds[i] = kinds[j]; kinds[j] = t;
        }
        foreach (string kind in kinds)
        {
            Robot robot = kind == ExplorerKind ? LaunchExplorer() : Launch(kind);
            if (robot != null) { what = kind == ExplorerKind ? "Explorer sent out." : "Robot sent for " + kind + "."; return robot; }
        }
        what = kinds.Count == 0 ? "Nothing can be launched yet." : "No route found for any robot.";
        return null;
    }

    // the cost of walking the route back: the same tiles in the other direction, each entered at its own cost
    float ReturnCost(List<int> route, MovementProfile profile)
    {
        int res = map.Resolution;
        float total = 0f;
        for (int i = route.Count - 1; i >= 1; i--)
        {
            int from = route[i], to = route[i - 1];
            bool diagonal = (from % res != to % res) && (from / res != to / res);
            total += (diagonal ? 1.41421356f : 1f) * profile.CostOf(classes, to);
        }
        return total;
    }

    // Sends an exploration robot out from the ship. It picks its own spots in the fog (see ExplorerRobot) and does not come back.
    public ExplorerRobot LaunchExplorer(RobotConfig config = null)
    {
        ResourceCost[] price = LaunchPrice(ExplorerKind);
        if (!CanAfford(price)) { Say("Not enough resources to launch (" + UpgradeSO.CostText(price) + ")."); return null; }
        if (config == null) config = explorer;
        if (Upgrades != null) config = Upgrades.Apply(config, ExplorerKind);
        if (map == null) map = GetComponent<TileMap>();
        if (fog == null) fog = GetComponent<FogOfWar>();
        if (map == null || !map.HasMap || map.PlayerBase == null || fog == null || !fog.Ready) { Say("No player base or fog to explore from."); return null; }

        int res = map.Resolution;
        Vector2Int shipTile = map.PlayerBase.Center;
        int start = shipTile.y * res + shipTile.x;
        MovementProfile profile = BuildProfile(config);
        var go = new GameObject("Robot (Explorer)");
        go.transform.SetParent(transform, false);
        var scout = go.AddComponent<ExplorerRobot>();
        scout.Init(map, new List<int> { start }, profile, classes, 1f, 0f, 0f, "Explorer", config.fuelCapacity, config.speedTilesPerSecond, config.fuelRatio, 0, 0f, lingerSeconds,
                   showPaths, null, config.glyph, deadRobotGlyph, RevealAround, this);
        scout.Setup(fog, profile, planner, this, config);
        scout.Config = config.Snapshot();
        TrySpend(price);
        robots.Add(scout);
        while (robots.Count > maxRobots) { if (robots[0] != null) Destroy(robots[0].gameObject); robots.RemoveAt(0); }
        Say("Explorer sent out with " + config.fuelCapacity.ToString("F0") + " fuel. It does not come back.");
        return scout;
    }

    // ---- selection: the robot you clicked shows its route and its details ----

    public Robot Selected { get; private set; }

    // takes a robot off the map for good (barbarians carried its wreck away)
    public void Remove(Robot robot)
    {
        robots.Remove(robot);
        if (Selected == robot) Selected = null;
        if (robot != null) Destroy(robot.gameObject);
    }

    public void Select(Robot robot)
    {
        if (Selected != null && Selected != robot) Selected.SetRouteVisible(showPaths);
        Selected = robot;
        if (robot != null) robot.SetRouteVisible(true);
    }

    // the robot standing within radiusTiles of a tile (the nearest one), or null
    public Robot FindRobotNear(int tileX, int tileY, float radiusTiles)
    {
        Robot best = null;
        float bestD = radiusTiles * radiusTiles;
        foreach (Robot r in robots)
        {
            if (r == null) continue;
            Vector2Int t = r.CurrentTile;
            float dx = t.x - tileX, dy = t.y - tileY, d = dx * dx + dy * dy;
            if (d <= bestD) { bestD = d; best = r; }
        }
        return best;
    }

    // a robot stands on a new tile: the fog around it is cleared
    void RevealAround(int tile)
    {
        if (fog == null) fog = GetComponent<FogOfWar>();
        if (fog != null) fog.Reveal(tile);
    }

    // a robot is back at the ship: its cargo goes into the stock
    void Deliver(Robot robot)
    {
        // the share of the launch price that comes back with the robot, even when it carries nothing
        if (robot.Refund != null)
        {
            foreach (ResourceCost c in robot.Refund)
            {
                if (c.amount <= 0) continue;
                AddToStock(c.resource, c.amount);
                if (popups != null) popups.Add("+" + c.amount + " " + c.resource + " (refund)", new Color(0.85f, 0.85f, 0.6f));
            }
            robot.Refund = null;
        }
        if (robot.carried <= 0) return;
        int have;
        stock.TryGetValue(robot.resourceName, out have);
        stock[robot.resourceName] = have + robot.carried;

        // "+4 Iron" floats up above the ship, in the resource's color
        if (popups != null)
        {
            Color color = Color.white;
            foreach (ResourceTable.ResourceDef def in map.ActiveResourceTable.resources)
                if (string.Equals(def.RobotName, robot.resourceName, System.StringComparison.OrdinalIgnoreCase)) { color = Color.Lerp(def.color, Color.white, 0.25f); break; }
            popups.Add("+" + robot.carried + " " + robot.resourceName, color);
        }
    }

    Robot Say(string message)
    {
        LastMessage = message;
        messageUntil = Time.unscaledTime + 5f;
        Debug.Log(message);
        return null;
    }

    // removes every robot (the world is being rebuilt)
    public void Clear()
    {
        if (planner != null) planner.Cancel();
        DisposeMasks();
        foreach (Robot r in robots) if (r != null) Destroy(r.gameObject);
        robots.Clear();
        Selected = null;
        stock.Clear();
        if (popups != null) popups.Clear();
    }

    // ---------------------------------------------------------------- temporary UI

    void BuildUi()
    {
        if (GameObject.Find("Robot Spawn Canvas") != null) return;       // the scene already has one

        if (EventSystem.current == null && FindAnyObjectByType<EventSystem>() == null)
        {
            var es = new GameObject("EventSystem", typeof(EventSystem), typeof(InputSystemUIInputModule));
            es.GetComponent<InputSystemUIInputModule>().AssignDefaultActions();
        }

        var canvasObject = new GameObject("Robot Spawn Canvas", typeof(Canvas), typeof(CanvasScaler), typeof(GraphicRaycaster));
        canvasObject.GetComponent<Canvas>().renderMode = RenderMode.ScreenSpaceOverlay;
        var scaler = canvasObject.GetComponent<CanvasScaler>();
        scaler.uiScaleMode = CanvasScaler.ScaleMode.ScaleWithScreenSize;
        scaler.referenceResolution = new Vector2(1920f, 1080f);
        scaler.matchWidthOrHeight = 0.5f;

        sendLabel = MakeButton(canvasObject.transform, "Send Robot Button", new Vector2(-20f, 20f), new Vector2(300f, 64f), new Color(0.12f, 0.45f, 0.2f, 0.95f), 26, SendFromButton);
        sendButton = sendLabel.GetComponentInParent<Button>();
        targetLabel = MakeButton(canvasObject.transform, "Robot Target Button", new Vector2(-20f, 96f), new Vector2(300f, 44f), new Color(0.15f, 0.25f, 0.45f, 0.95f), 20, CycleTargetFromButton);
        exploreLabel = MakeButton(canvasObject.transform, "Send Explorer Button", new Vector2(-20f, 148f), new Vector2(300f, 56f), new Color(0.40f, 0.25f, 0.55f, 0.95f), 22, ExploreFromButton);
        avoidLabel = MakeButton(canvasObject.transform, "Avoid Contested Land Button", new Vector2(-20f, 216f), new Vector2(300f, 44f), new Color(0.55f, 0.30f, 0.15f, 0.95f), 18, ToggleAvoid);
        RefreshLabels();
    }

    static Text MakeButton(Transform parent, string name, Vector2 anchoredFromBottomRight, Vector2 size, Color color, int fontSize, UnityEngine.Events.UnityAction onClick)
    {
        var buttonObject = new GameObject(name, typeof(RectTransform), typeof(Image), typeof(Button));
        buttonObject.transform.SetParent(parent, false);
        var rect = (RectTransform)buttonObject.transform;
        rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 0f);       // bottom right
        rect.anchoredPosition = new Vector2(anchoredFromBottomRight.x, anchoredFromBottomRight.y);
        rect.sizeDelta = size;
        var image = buttonObject.GetComponent<Image>();
        image.color = color;
        var button = buttonObject.GetComponent<Button>();
        button.targetGraphic = image;
        button.onClick.AddListener(onClick);

        var textObject = new GameObject("Label", typeof(RectTransform), typeof(Text));
        textObject.transform.SetParent(buttonObject.transform, false);
        var textRect = (RectTransform)textObject.transform;
        textRect.anchorMin = Vector2.zero; textRect.anchorMax = Vector2.one; textRect.offsetMin = textRect.offsetMax = Vector2.zero;
        var text = textObject.GetComponent<Text>();
        text.font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        text.fontSize = fontSize;
        text.alignment = TextAnchor.MiddleCenter;
        text.color = Color.white;
        text.raycastTarget = false;
        return text;
    }

    void SendFromButton() { Launch(targetResource); }
    void ToggleAvoid() { gatherer.avoidContestedLand = !gatherer.avoidContestedLand; explorer.avoidContestedLand = gatherer.avoidContestedLand; RefreshLabels(); }
    void ExploreFromButton() { LaunchExplorer(); }

    // cycles through the resources of the table
    void CycleTargetFromButton()
    {
        if (map == null) map = GetComponent<TileMap>();
        List<string> names = RobotResourceNames();
        if (names.Count == 0) return;
        int at = names.FindIndex(n => string.Equals(n, targetResource, System.StringComparison.OrdinalIgnoreCase));
        targetResource = names[(at + 1) % names.Count];
        nextVisibleCheck = 0f;
        RefreshLabels();
    }

    void RefreshLabels()
    {
        FontSettings fonts = FontSettings.Instance;
        if (fonts != null)
        {
            if (sendLabel != null) fonts.StyleDescriptor(sendLabel, 26);
            if (targetLabel != null) fonts.StyleDescriptor(targetLabel, 20);
            if (exploreLabel != null) fonts.StyleDescriptor(exploreLabel, 22);
            if (avoidLabel != null) fonts.StyleDescriptor(avoidLabel, 18);
        }
        if (sendLabel != null) sendLabel.text = "Send Robot  >  " + targetResource;
        if (exploreLabel != null) exploreLabel.text = "Send Explorer  (one way)";
        if (avoidLabel != null) avoidLabel.text = "Avoid Contested Land: " + (gatherer.avoidContestedLand ? "ON" : "off");
        if (targetLabel != null) targetLabel.text = "Target: " + targetResource + "  (click to change)";
    }

    GUIStyle stockStyle, stockShadow, messageStyle, messageShadow;
    int textStyleVersion = -1;

    void EnsureTextStyles()
    {
        if (stockStyle != null && textStyleVersion == FontSettings.Version) return;
        stockStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.LowerRight, normal = { textColor = new Color(0.8f, 1f, 0.8f) } };
        messageStyle = new GUIStyle(GUI.skin.label) { alignment = TextAnchor.LowerRight, wordWrap = true, normal = { textColor = Color.white } };
        if (FontSettings.Instance != null)
        {
            FontSettings.Instance.StyleDescriptor(stockStyle, 16);
            FontSettings.Instance.StyleDescriptor(messageStyle, 16);
        }
        stockShadow = new GUIStyle(stockStyle) { normal = { textColor = Color.black } };
        messageShadow = new GUIStyle(messageStyle) { normal = { textColor = Color.black } };
        textStyleVersion = FontSettings.Version;
    }

    void OnGUI()
    {
        if (ShipScreen.IsOpen) return;
        EnsureTextStyles();
        if (stock.Count > 0)
        {
            var parts = new List<string>();
            foreach (var kv in stock) parts.Add(kv.Key + " " + kv.Value);
            string line = "Stock: " + string.Join(", ", parts.ToArray());
            var stockRect = new Rect(Screen.width - 640f, Screen.height - 236f, 620f, 28f);
            GUI.Label(new Rect(stockRect.x + 1, stockRect.y + 1, stockRect.width, stockRect.height), line, stockShadow);
            GUI.Label(stockRect, line, stockStyle);
        }
        if (string.IsNullOrEmpty(LastMessage) || Time.unscaledTime > messageUntil) return;
        var rect = new Rect(Screen.width - 640f, Screen.height - 300f, 620f, 80f);
        GUI.Label(new Rect(rect.x + 1, rect.y + 1, rect.width, rect.height), LastMessage, messageShadow);
        GUI.Label(rect, LastMessage, messageStyle);
    }

    void OnDestroy()
    {
        FontSettings.Changed -= RefreshLabels;
        Clear();
        fieldCache.DisposeAll();
        if (classes != null) classes.Dispose();
    }
}
