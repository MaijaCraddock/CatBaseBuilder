using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

// Wandering barbarian tribes. Each tribe lives in one Voronoi cell (a region) on a continent: a settlement of 8 buildings (5 of 2x2, 2 of 3x3, one 4x4)
// and a few units that stay inside that cell:
//  - Gatherers cut the cell's trees slowly and carry the wood to the settlement. The trees grow back at regrowRatio (60%) of the rate the tribe could cut
//    them. When the cell's trees are down to haltFraction (half) the whole tribe takes a break (a "waiting period") until they have grown back to
//    resumeFraction. Every nomadEveryWaits (10) waiting periods the tribe packs up and roams to a new cell (same landmass, 3+ cells from any other tribe,
//    never one of the 8 cells nearest the player). The settlement it leaves decays and is deleted once the tribe has finished 2 waiting periods in the new cell.
//  - Scouts wander. A scout that sees a robot tells the tribe, and the soldiers move to where the robot is heading (a tile of its route within 8 tiles ahead).
//  - Soldiers attack a robot on sight, chase it inside the cell, and give up when it is more than loseAggroTiles away. A hit stuns the robot for a second
//    (Robot.TakeHit) and the soldier must wait hitDelayMin..Max seconds for its next one, so one robot (5 hits) needs several soldiers to die. Range is 1 tile
//    (adjacent or the same tile). A soldier walks at half the speed of a basic robot.
// Everything moves tile by tile like the robots. Units are plain objects (no GameObjects), drawn by BarbarianRenderer in two batched meshes; they and
// their settlements are hidden by the fog of war. Lives on the TileMap object (VoronoiCellObjects adds it, and calls Generate after the tile map).
public class BarbarianManager : MonoBehaviour
{
    [Header("Tribes")]
    [Tooltip("Tribes per continent, a random number between these (inclusive).")]
    public Vector2Int tribesPerContinent = new Vector2Int(3, 5);
    [Tooltip("A tribe is at least this many cells (neighbour steps) away from every other tribe.")]
    [Min(1)] public int minCellsApart = 3;
    [Tooltip("The cells nearest the player's crash site that no tribe ever lives in.")]
    [Min(0)] public int protectedCellsNearPlayer = 8;
    [Min(0)] public int gatherers = 3, scouts = 2, soldiers = 3;
    [Tooltip("A cell needs at least this many tree tiles to host a tribe.")]
    [Min(1)] public int minTreeTiles = 30;

    [Header("Trees")]
    [Tooltip("Seconds a gatherer needs for one swing of the axe.")]
    [Min(0.1f)] public float chopSeconds = 2f;
    [Tooltip("Wood taken from the tree per swing.")]
    [Min(1)] public int chopAmount = 12;
    [Tooltip("What a gatherer carries to the settlement per trip.")]
    [Min(1)] public int carryCapacity = 72;
    [Tooltip("The cell's trees grow back at this share of the rate the tribe could cut them.")]
    [Range(0f, 2f)] public float regrowRatio = 0.6f;
    [Tooltip("The tribe takes a break when the cell's trees are down to this share of what they were.")]
    [Range(0f, 1f)] public float haltFraction = 0.5f;
    [Tooltip("...and goes back to work when they are back up to this share.")]
    [Range(0f, 1f)] public float resumeFraction = 0.75f;

    [Header("Nomads")]
    [Tooltip("Every this many waiting periods the tribe moves to a new cell.")]
    [Min(1)] public int nomadEveryWaits = 10;
    [Tooltip("An abandoned settlement is deleted when the tribe has finished this many waiting periods in its new cell.")]
    [Min(1)] public int decayWaits = 2;
    [Tooltip("Seconds an abandoned settlement takes to fall apart (it is deleted when the waiting periods are over, whichever is later it stays as a ruin).")]
    [Min(10f)] public float decaySeconds = 300f;

    [Header("Units")]
    public float gathererSpeed = 2f;                    // tiles per second on ground of cost 1
    public float scoutSpeed = 3f;
    [Tooltip("A soldier's speed as a share of a basic robot's: a robot travels twice as fast as a soldier.")]
    [Range(0.1f, 1f)] public float soldierSpeedRatio = 0.5f;
    public float scoutSight = 12f, soldierSight = 10f;
    [Tooltip("A soldier loses a robot when it is farther than this many tiles.")]
    public float loseAggroTiles = 15f;
    [Tooltip("Soldiers go and wait this many tiles ahead of a robot a scout has seen, at most.")]
    [Min(1)] public int predictTiles = 8;
    public float hitDelayMin = 1.5f, hitDelayMax = 2f;
    [Tooltip("How long a scout's report stays fresh after it last saw the robot.")]
    public float alertSeconds = 3f;

    public enum Kind { Gatherer, Scout, Soldier }
    internal enum Mode { Idle, Wander, ToTree, Chop, ToBase, Chase, Intercept, Caravan, Haul }

    // a robot destroyed by a soldier: the soldier carries the wreck to the settlement, where the tribe keeps it and everything the robot carried
    public class Wreck
    {
        public string resource;
        public int amount;
        public int tile;
        public Unit carrier;                    // the soldier hauling it, null once it lies at the settlement
        public int Tile { get { return carrier != null ? carrier.tile : tile; } }
    }
    public enum Phase { Working, Waiting, Moving }

    public class Building { public int x, y, size; public float decayAt; }

    public class Settlement
    {
        public int cell, anchor;
        public readonly List<Building> buildings = new List<Building>();
        public bool abandoned;
        public int waitsLeft;                    // abandoned: waiting periods the owner still has to finish in its new cell
        public float decay;                      // 0..1, the settlement falls apart as it grows
    }

    public class Unit
    {
        public Kind kind;
        public Tribe tribe;
        public int tile;
        public int index;
        public float speed;
        internal Mode mode;
        internal readonly List<int> path = new List<int>();
        internal int step;
        internal float dwell, timer, think, repath, cooldown;
        internal int carry, guardTile = -1;
        internal Wreck wreck;
        internal Robot target;
        internal bool arrived;
        public bool Aggro { get { return target != null; } }
        public char Glyph { get { return kind == Kind.Gatherer ? 'b' : kind == Kind.Scout ? 's' : 'S'; } }
    }

    public class Tribe
    {
        public int id, cell, landmass;
        public Settlement settlement;
        public CellNav nav;
        public readonly List<Unit> units = new List<Unit>();
        public Phase phase = Phase.Working;
        public int waitsTotal, waitsSinceMove, waitsInCell;
        public int wood;
        public readonly List<Wreck> wrecks = new List<Wreck>();              // kept through moves
        public readonly Dictionary<string, int> loot = new Dictionary<string, int>();   // what the robots carried, kept through moves
        public int LootTotal { get { int n = 0; foreach (int v in loot.Values) n += v; return n; } }
        public float treesInitial, treesNow;
        internal readonly List<int> treeTiles = new List<int>();
        internal float regrowCredit, recount, cutTotal, workSeconds;
        internal Robot alertRobot;
        internal float alertUntil;
        // migration
        internal List<int> candidates = new List<int>();
        internal int candidateAt;
        internal CellNav destNav;
        internal Settlement destSettlement;
        internal List<int> route;
        public int DestinationCell { get { return destSettlement != null ? destSettlement.cell : -1; } }
        public string Status
        {
            get
            {
                return "Tribe " + id + " in cell " + cell + ": " + phase + ", trees " + (treesInitial > 0 ? (100f * treesNow / treesInitial).ToString("F0") : "0") + "%, waits "
                       + waitsTotal + ", wood " + wood + ", robots captured " + wrecks.Count + ", loot " + LootTotal;
            }
        }
    }

    // walkability of one cell's tiles (a small grid over the cell's bounding box), with a breadth first search that stays inside the cell
    public class CellNav
    {
        public int cell, x0, y0, w, h, res;
        public bool[] walk;
        int[] parent, stamp, queue;
        int cur;

        public CellNav(int cell, int x0, int y0, int w, int h, int res)
        {
            this.cell = cell; this.x0 = x0; this.y0 = y0; this.w = w; this.h = h; this.res = res;
            walk = new bool[w * h];
            parent = new int[w * h]; stamp = new int[w * h]; queue = new int[w * h];
        }

        public bool Contains(int x, int y) { return x >= x0 && y >= y0 && x < x0 + w && y < y0 + h; }
        public bool IsWalk(int tile)
        {
            int x = tile % res, y = tile / res;
            return Contains(x, y) && walk[(y - y0) * w + (x - x0)];
        }
        public void Set(int tile, bool value) { int x = tile % res, y = tile / res; if (Contains(x, y)) walk[(y - y0) * w + (x - x0)] = value; }

        // the walkable tile closest to (x, y) (anywhere in the box), or -1
        public int NearestWalkable(int x, int y)
        {
            int best = -1; long bestD = long.MaxValue;
            for (int ly = 0; ly < h; ly++)
                for (int lx = 0; lx < w; lx++)
                {
                    if (!walk[ly * w + lx]) continue;
                    long dx = x0 + lx - x, dy = y0 + ly - y, d = dx * dx + dy * dy;
                    if (d < bestD) { bestD = d; best = (y0 + ly) * res + x0 + lx; }
                }
            return best;
        }

        // 8 neighbour breadth first search, no cutting corners. `into` gets the tiles from `from` to `to`. False when there is no way.
        public bool Path(int from, int to, List<int> into)
        {
            into.Clear();
            int fx = from % res, fy = from / res, tx = to % res, ty = to / res;
            if (!Contains(fx, fy) || !Contains(tx, ty) || !walk[(ty - y0) * w + (tx - x0)]) return false;
            int s = (fy - y0) * w + (fx - x0), g = (ty - y0) * w + (tx - x0);
            cur++;
            int head = 0, tail = 0;
            queue[tail++] = s; stamp[s] = cur; parent[s] = -1;
            bool found = s == g;
            while (head < tail && !found)
            {
                int at = queue[head++];
                int ax = at % w, ay = at / w;
                for (int dy = -1; dy <= 1 && !found; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int nx = ax + dx, ny = ay + dy;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        int n = ny * w + nx;
                        if (!walk[n] || stamp[n] == cur) continue;
                        if (dx != 0 && dy != 0 && (!walk[ay * w + nx] || !walk[ny * w + ax])) continue;
                        stamp[n] = cur; parent[n] = at; queue[tail++] = n;
                        if (n == g) { found = true; break; }
                    }
            }
            if (!found) return false;
            for (int n = g; n >= 0; n = parent[n]) into.Add((y0 + n / w) * res + x0 + n % w);
            into.Reverse();
            return true;
        }

        // the share of the walkable tiles that can be reached from a tile
        public float ReachableShare(int from)
        {
            int total = 0;
            for (int i = 0; i < walk.Length; i++) if (walk[i]) total++;
            int fx = from % res, fy = from / res;
            if (total == 0 || !Contains(fx, fy) || !walk[(fy - y0) * w + (fx - x0)]) return 0f;
            int s = (fy - y0) * w + (fx - x0);
            cur++;
            int head = 0, tail = 0;
            queue[tail++] = s; stamp[s] = cur;
            while (head < tail)
            {
                int at = queue[head++];
                int ax = at % w, ay = at / w;
                for (int dy = -1; dy <= 1; dy++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        if (dx == 0 && dy == 0) continue;
                        int nx = ax + dx, ny = ay + dy;
                        if (nx < 0 || ny < 0 || nx >= w || ny >= h) continue;
                        int n = ny * w + nx;
                        if (!walk[n] || stamp[n] == cur) continue;
                        stamp[n] = cur; queue[tail++] = n;
                    }
            }
            return tail / (float)total;
        }
    }

    // ---- state ----

    public IReadOnlyList<Tribe> Tribes { get { return tribes; } }
    public IReadOnlyList<Settlement> Abandoned { get { return abandoned; } }
    public int UnitCount { get { int n = 0; foreach (Tribe t in tribes) n += t.units.Count; return n; } }
    public string Summary { get; private set; } = "";

    readonly List<Tribe> tribes = new List<Tribe>();
    readonly List<Settlement> abandoned = new List<Settlement>();
    readonly Dictionary<Settlement, Tribe> abandonedOwner = new Dictionary<Settlement, Tribe>();
    TileMap map;
    RobotManager robots;
    TileClassMap classes;
    MovementProfile profile;
    int res;
    // per cell facts, computed once per world
    List<int>[] adjacency;
    int[] landCount, treeCount, boxMinX, boxMinY, boxMaxX, boxMaxY, cellLandmass;
    bool[] eligible, nearPlayer;
    bool[] treeFeature;
    bool[] gatherFeature, reserveFeature;       // what gatherers cut: trees and non-consumables; the latter are never cut below half their capacity

    // how much a gatherer may still take from a tile (a reserve tile such as an Oasis keeps half of what it held at the start)
    int Gatherable(int tile)
    {
        int keep = reserveFeature[map.Feature[tile]] ? map.FeatureCapacity[tile] / 2 : 0;
        return Mathf.Max(0, map.FeatureAmount[tile] - keep);
    }
    NativeArray<byte> allKnown;
    int maskUsers;
    readonly List<int> scratch = new List<int>();
    int nextTribeId;

    void Awake()
    {
        map = GetComponent<TileMap>();
        robots = GetComponent<RobotManager>();
    }

    void OnDestroy() { Clear(); }

    public void Clear()
    {
        tribes.Clear(); abandoned.Clear(); abandonedOwner.Clear();
        maskUsers = 0;
        if (allKnown.IsCreated) allKnown.Dispose();
        adjacency = null; nextTribeId = 0; Summary = "";
    }

    // The regions (cell ids, sorted) holding a barbarian the player can SEE: only units standing outside the fog count, so a tribe that is all in the fog
    // makes no contested land. The cell `exceptCell` (the ship's) is never contested.
    public int[] KnownContestedCells(FogOfWar fog, int exceptCell)
    {
        var cells = new SortedSet<int>();
        if (fog == null || !fog.Ready || map == null || !map.HasMap) return new int[0];
        foreach (Tribe t in tribes)
            foreach (Unit u in t.units)
            {
                if (!fog.IsKnown(u.tile)) continue;
                int cell = map.Owner[u.tile];
                if (cell != exceptCell) cells.Add(cell);
            }
        var result = new int[cells.Count];
        cells.CopyTo(result);
        return result;
    }

    // ---- generation ----

    public void Generate()
    {
        Clear();
        if (map == null) map = GetComponent<TileMap>();
        if (robots == null) robots = GetComponent<RobotManager>();
        if (map == null || robots == null || !map.HasMap || map.PlayerBase == null) return;
        classes = robots.Classes;
        profile = robots.ProfileOf(RobotTraversal.Default());
        if (classes == null) return;
        res = map.Resolution;

        Tectonics tectonics = GetComponent<Tectonics>();
        if (tectonics == null) return;
        int n = map.Cells.Count;
        BuildAdjacency(tectonics, n);
        BuildCellFacts(n);

        // the cells nearest the crash site are never settled
        Vector2 player = map.TileCenter(map.PlayerBase.Center.x, map.PlayerBase.Center.y);
        var byDistance = new List<int>();
        for (int c = 0; c < n; c++) byDistance.Add(c);
        byDistance.Sort((a, b) => ((Vector2)map.Cells[a].site - player).sqrMagnitude.CompareTo(((Vector2)map.Cells[b].site - player).sqrMagnitude));
        nearPlayer = new bool[n];
        for (int i = 0; i < Mathf.Min(protectedCellsNearPlayer, n); i++) nearPlayer[byDistance[i]] = true;

        // per continent: 3-5 tribes on cells that hold land and trees, 3+ cells from each other
        var perContinent = new SortedDictionary<int, List<int>>();
        for (int c = 0; c < n; c++)
        {
            if (!eligible[c] || nearPlayer[c]) continue;
            int continent = map.Cells[c].continentId;
            List<int> list;
            if (!perContinent.TryGetValue(continent, out list)) { list = new List<int>(); perContinent[continent] = list; }
            list.Add(c);
        }
        var blocked = new bool[n];
        foreach (var pair in perContinent)
        {
            List<int> candidates = pair.Value;
            for (int i = candidates.Count - 1; i > 0; i--) { int j = Random.Range(0, i + 1); int t = candidates[i]; candidates[i] = candidates[j]; candidates[j] = t; }
            int want = Random.Range(tribesPerContinent.x, tribesPerContinent.y + 1);
            int made = 0;
            foreach (int c in candidates)
            {
                if (made >= want) break;
                if (blocked[c]) continue;
                CellNav nav;
                Settlement settlement;
                if (!PlanSettlement(c, out nav, out settlement)) continue;
                CreateTribe(c, nav, settlement);
                MarkNear(blocked, c, minCellsApart - 1);
                made++;
            }
        }
        Summary = tribes.Count + " barbarian tribes, " + UnitCount + " units";
    }

    void BuildAdjacency(Tectonics tectonics, int n)
    {
        adjacency = new List<int>[n];
        for (int i = 0; i < n; i++) adjacency[i] = new List<int>();
        var index = new Dictionary<VoronoiCell, int>();
        for (int i = 0; i < n; i++) index[map.Cells[i]] = i;
        foreach (var pair in tectonics.Neighbors)
        {
            int a;
            if (!index.TryGetValue(pair.Key, out a)) continue;
            foreach (VoronoiCell other in pair.Value) { int b; if (index.TryGetValue(other, out b)) adjacency[a].Add(b); }
        }
    }

    void BuildCellFacts(int n)
    {
        landCount = new int[n]; treeCount = new int[n]; cellLandmass = new int[n];
        boxMinX = new int[n]; boxMinY = new int[n]; boxMaxX = new int[n]; boxMaxY = new int[n];
        for (int c = 0; c < n; c++) { boxMinX[c] = boxMinY[c] = int.MaxValue; boxMaxX[c] = boxMaxY[c] = -1; cellLandmass[c] = -1; }
        treeFeature = new bool[256];
        List<ResourceTable.ResourceDef> defs = map.ActiveResourceTable.resources;
        gatherFeature = new bool[256]; reserveFeature = new bool[256];
        for (int i = 0; i < defs.Count && i + 1 < 256; i++)
        {
            treeFeature[i + 1] = defs[i].kind == ResourceTable.Kind.Tree;
            reserveFeature[i + 1] = !defs[i].consumable;                       // the player's non-consumables (Oasis): barbarians only take half
            gatherFeature[i + 1] = treeFeature[i + 1] || reserveFeature[i + 1];
        }

        byte water = (byte)TileTerrainType.Water;
        for (int y = 0; y < res; y++)
            for (int x = 0; x < res; x++)
            {
                int i = y * res + x;
                int c = map.Owner[i];
                if (x < boxMinX[c]) boxMinX[c] = x;
                if (x > boxMaxX[c]) boxMaxX[c] = x;
                if (y < boxMinY[c]) boxMinY[c] = y;
                if (y > boxMaxY[c]) boxMaxY[c] = y;
                if (map.Terrain[i] != water)
                {
                    landCount[c]++;
                    if (cellLandmass[c] < 0) cellLandmass[c] = map.LandmassOf[i];
                    if (treeFeature[map.Feature[i]] && map.FeatureAmount[i] > 0) treeCount[c]++;
                }
            }
        eligible = new bool[n];
        for (int c = 0; c < n; c++)
        {
            VoronoiCell cell = map.Cells[c];
            eligible[c] = !cell.isPerimeter && !cell.isStrait && cell.continentId >= 0 && map.TilesPerCell[c] > 0
                          && landCount[c] >= 0.9f * map.TilesPerCell[c] && treeCount[c] >= minTreeTiles && cellLandmass[c] >= 0;
        }
    }

    // marks `cell` and every cell within `hops` neighbour steps
    void MarkNear(bool[] marks, int cell, int hops)
    {
        var frontier = new List<int> { cell };
        marks[cell] = true;
        for (int d = 0; d < hops; d++)
        {
            var next = new List<int>();
            foreach (int c in frontier)
                foreach (int o in adjacency[c]) if (!marks[o]) { marks[o] = true; next.Add(o); }
            frontier = next;
        }
    }

    // The walkable tiles of a cell, or (zone) of the cell and every cell next to it: a tribe roams one cell beyond its base.
    CellNav BuildNav(int cell, bool zone)
    {
        var inZone = new bool[map.Cells.Count];
        inZone[cell] = true;
        if (zone) foreach (int o in adjacency[cell]) inZone[o] = true;
        int minX = int.MaxValue, minY = int.MaxValue, maxX = -1, maxY = -1;
        for (int c = 0; c < inZone.Length; c++)
        {
            if (!inZone[c] || boxMaxX[c] < 0) continue;
            minX = Mathf.Min(minX, boxMinX[c]); minY = Mathf.Min(minY, boxMinY[c]);
            maxX = Mathf.Max(maxX, boxMaxX[c]); maxY = Mathf.Max(maxY, boxMaxY[c]);
        }
        int w = maxX - minX + 1, h = maxY - minY + 1;
        var nav = new CellNav(cell, minX, minY, w, h, res);
        for (int ly = 0; ly < h; ly++)
            for (int lx = 0; lx < w; lx++)
            {
                int tile = (minY + ly) * res + minX + lx;
                nav.walk[ly * w + lx] = inZone[map.Owner[tile]] && !float.IsPositiveInfinity(profile.CostOf(classes, tile));
            }
        return nav;
    }

    // Plans the settlement of a cell: 5 buildings of 2x2, 2 of 3x3 and one of 4x4 close together around a free tile near the site. False when they do not fit.
    bool PlanSettlement(int cell, out CellNav navOut, out Settlement settlementOut)
    {
        navOut = null; settlementOut = null;
        for (int attempt = 0; attempt < 6; attempt++)
        {
            CellNav nav = BuildNav(cell, false);                                                 // the settlement stands inside the base cell itself
            VoronoiCell c = map.Cells[cell];
            float ts = map.TileSize;
            int anchor = nav.NearestWalkable((int)(c.site.x / ts), (int)(c.site.y / ts));
            if (anchor < 0) return false;
            int ax = anchor % res, ay = anchor / res;
            var s = new Settlement { cell = cell, anchor = anchor };
            int[] sizes = { 4, 3, 3, 2, 2, 2, 2, 2 };
            var taken = new HashSet<int>();
            for (int b = 0; b < sizes.Length; b++)
            {
                int size = sizes[b];
                for (int tries = 0; tries < 120; tries++)
                {
                    int r = Mathf.Min(14, 4 + tries / 10 + b);
                    int x = ax + Random.Range(-r, r + 1) - size / 2, y = ay + Random.Range(-r, r + 1) - size / 2;
                    int gapX = Mathf.Max(0, Mathf.Max(x - ax, ax - (x + size - 1))), gapY = Mathf.Max(0, Mathf.Max(y - ay, ay - (y + size - 1)));
                    if (Mathf.Max(gapX, gapY) < 2) continue;                                    // the tiles around the doorway stay free
                    if (!Fits(nav, taken, x, y, size)) continue;
                    s.buildings.Add(new Building { x = x, y = y, size = size, decayAt = Random.Range(0.3f, 1f) });
                    for (int yy = y - 1; yy <= y + size; yy++) for (int xx = x - 1; xx <= x + size; xx++) taken.Add(yy * res + xx);
                    break;
                }
            }
            if (s.buildings.Count < 6) continue;
            foreach (Building b in s.buildings)
                for (int yy = b.y; yy < b.y + b.size; yy++) for (int xx = b.x; xx < b.x + b.size; xx++) nav.Set(yy * res + xx, false);
            if (nav.ReachableShare(anchor) < 0.8f) continue;                                     // the buildings must not wall the doorway in
            CellNav zoneNav = BuildNav(cell, true);                                               // the tribe walks the base cell and its neighbours
            foreach (Building b in s.buildings)
                for (int yy = b.y; yy < b.y + b.size; yy++) for (int xx = b.x; xx < b.x + b.size; xx++) zoneNav.Set(yy * res + xx, false);
            navOut = zoneNav; settlementOut = s;
            return true;
        }
        return false;
    }

    bool Fits(CellNav nav, HashSet<int> taken, int x, int y, int size)
    {
        for (int yy = y; yy < y + size; yy++)
            for (int xx = x; xx < x + size; xx++)
                if (!nav.Contains(xx, yy) || !nav.walk[(yy - nav.y0) * nav.w + (xx - nav.x0)] || taken.Contains(yy * res + xx)) return false;
        return true;
    }

    // ---- tribes ----

    Tribe CreateTribe(int cell, CellNav nav, Settlement settlement)
    {
        var tribe = new Tribe { id = nextTribeId++, cell = cell, nav = nav, settlement = settlement, landmass = cellLandmass[cell] };
        AdoptCell(tribe, nav, settlement);
        AddUnits(tribe, Kind.Gatherer, gatherers);
        AddUnits(tribe, Kind.Scout, scouts);
        AddUnits(tribe, Kind.Soldier, soldiers);
        tribes.Add(tribe);
        return tribe;
    }

    // the tribe now lives in this cell: its trees, and its first count
    void AdoptCell(Tribe tribe, CellNav nav, Settlement settlement)
    {
        tribe.cell = nav.cell; tribe.nav = nav; tribe.settlement = settlement; tribe.landmass = cellLandmass[nav.cell];
        tribe.treeTiles.Clear();
        float total = 0f;
        for (int ly = 0; ly < nav.h; ly++)
            for (int lx = 0; lx < nav.w; lx++)
            {
                int tile = (nav.y0 + ly) * res + nav.x0 + lx;
                if (!nav.walk[ly * nav.w + lx] || !gatherFeature[map.Feature[tile]]) continue;
                tribe.treeTiles.Add(tile);
                total += map.FeatureCapacity[tile];
            }
        tribe.treesInitial = total;
        tribe.treesNow = SumTrees(tribe);
        tribe.waitsInCell = 0;
        tribe.phase = Phase.Working;
    }

    void AddUnits(Tribe tribe, Kind kind, int count)
    {
        for (int i = 0; i < count; i++)
        {
            var u = new Unit { kind = kind, tribe = tribe, index = tribe.units.Count };
            u.tile = RandomWalkNear(tribe.nav, tribe.settlement.anchor, 6);
            u.path.Add(u.tile);
            u.think = Random.Range(0f, 0.3f);
            u.timer = Random.Range(0f, 2f);
            tribe.units.Add(u);
        }
    }

    int RandomWalkNear(CellNav nav, int center, int radius)
    {
        int cx = center % res, cy = center / res;
        for (int t = 0; t < 30; t++)
        {
            int x = cx + Random.Range(-radius, radius + 1), y = cy + Random.Range(-radius, radius + 1);
            if (nav.Contains(x, y) && nav.walk[(y - nav.y0) * nav.w + (x - nav.x0)]) return y * res + x;
        }
        return center;
    }

    float SumTrees(Tribe tribe)
    {
        float sum = 0f;
        foreach (int tile in tribe.treeTiles) sum += map.FeatureAmount[tile];
        return sum;
    }

    // ---- the game loop ----

    void Update()
    {
        if (tribes.Count == 0 && abandoned.Count == 0) return;
        float dt = Time.deltaTime;
        if (dt <= 0f) return;
        for (int i = 0; i < tribes.Count; i++) TickTribe(tribes[i], dt);
        for (int i = abandoned.Count - 1; i >= 0; i--) abandoned[i].decay = Mathf.Min(0.97f, abandoned[i].decay + dt / decaySeconds);
    }

    float CostOf(int tile)
    {
        float c = profile.CostOf(classes, tile);
        return float.IsPositiveInfinity(c) ? 1.5f : Mathf.Max(c, 0.5f);
    }

    void TickTribe(Tribe t, float dt)
    {
        // the trees: they grow back at regrowRatio of the rate the tribe actually cuts them (wood cut per second of work, walking included), working or not
        if (t.phase == Phase.Working) t.workSeconds += dt;
        float cutRate = t.workSeconds > 10f ? t.cutTotal / t.workSeconds : 0f;
        t.regrowCredit += dt * regrowRatio * cutRate;
        int guard = 0;
        while (t.regrowCredit >= 1f && guard++ < 40 && t.treeTiles.Count > 0)
        {
            int start = Random.Range(0, t.treeTiles.Count), grown = 0;
            for (int k = 0; k < 12 && grown == 0; k++)
            {
                int tile = t.treeTiles[(start + k) % t.treeTiles.Count];
                if (map.FeatureAmount[tile] < map.FeatureCapacity[tile]) grown = map.ReplenishResource(tile, Mathf.Min(Mathf.FloorToInt(t.regrowCredit), 8));
            }
            t.regrowCredit -= grown > 0 ? grown : 1f;                                   // nothing to grow back: the credit is not hoarded
        }
        t.recount -= dt;
        if (t.recount <= 0f) { t.recount = 1f; t.treesNow = SumTrees(t); }

        if (t.phase == Phase.Working && t.treesNow <= t.treesInitial * haltFraction) EnterWaiting(t);
        else if (t.phase == Phase.Waiting && t.treesNow >= t.treesInitial * resumeFraction) FinishWaiting(t);

        if (t.phase == Phase.Moving) TickCaravan(t, dt);
        for (int i = 0; i < t.units.Count; i++)
        {
            Unit u = t.units[i];
            if (t.phase == Phase.Moving) continue;
            if (u.kind == Kind.Gatherer) TickGatherer(u, dt);
            else if (u.kind == Kind.Scout) TickScout(u, dt);
            else TickSoldier(u, dt);
        }
    }

    // ---- waiting periods and nomads ----

    void EnterWaiting(Tribe t)
    {
        t.waitsTotal++; t.waitsSinceMove++;
        if (t.waitsSinceMove >= nomadEveryWaits) { BeginMigration(t); return; }
        t.phase = Phase.Waiting;
    }

    void FinishWaiting(Tribe t)
    {
        t.phase = Phase.Working;
        t.waitsInCell++;
        // the settlements this tribe left behind are deleted after decayWaits waiting periods in its new cell
        for (int i = abandoned.Count - 1; i >= 0; i--)
        {
            Settlement s = abandoned[i];
            Tribe owner;
            if (!abandonedOwner.TryGetValue(s, out owner) || owner != t) continue;
            if (--s.waitsLeft <= 0) { abandoned.RemoveAt(i); abandonedOwner.Remove(s); }
        }
    }

    bool CellOccupied(int cell)
    {
        foreach (Tribe t in tribes) if (t.cell == cell || t.DestinationCell == cell) return true;
        foreach (Settlement s in abandoned) if (s.cell == cell) return true;
        return false;
    }

    void BeginMigration(Tribe t)
    {
        // cells within minCellsApart-1 hops of any OTHER tribe (or of where it is heading) are out
        var blocked = new bool[map.Cells.Count];
        foreach (Tribe o in tribes)
        {
            if (o == t) continue;
            MarkNear(blocked, o.cell, minCellsApart - 1);
            if (o.DestinationCell >= 0) MarkNear(blocked, o.DestinationCell, minCellsApart - 1);
        }
        // a move takes the tribe 2-3 cells away (neighbour steps), to a random fitting cell of the same landmass
        int[] hops = HopsFrom(t.cell, 3);
        var found = new List<int>();
        for (int c = 0; c < blocked.Length; c++)
            if (hops[c] >= 2 && hops[c] <= 3 && eligible[c] && !blocked[c] && !nearPlayer[c] && cellLandmass[c] == t.landmass && !CellOccupied(c)) found.Add(c);
        for (int i = found.Count - 1; i > 0; i--) { int j = Random.Range(0, i + 1); int swap = found[i]; found[i] = found[j]; found[j] = swap; }
        t.candidates = found.GetRange(0, Mathf.Min(6, found.Count));
        t.candidateAt = 0;
        t.phase = Phase.Moving;
        t.route = null;
        TryNextCandidate(t);
    }

    // neighbour steps from a cell to every other cell, up to `max` (-1 farther away)
    int[] HopsFrom(int cell, int max)
    {
        var dist = new int[map.Cells.Count];
        for (int i = 0; i < dist.Length; i++) dist[i] = -1;
        dist[cell] = 0;
        var frontier = new List<int> { cell };
        for (int d = 1; d <= max; d++)
        {
            var next = new List<int>();
            foreach (int c in frontier)
                foreach (int o in adjacency[c]) if (dist[o] < 0) { dist[o] = d; next.Add(o); }
            frontier = next;
        }
        return dist;
    }

    // plans the settlement of the next candidate cell and asks for the way there; when none is left the tribe stays
    void TryNextCandidate(Tribe t)
    {
        while (t.candidateAt < t.candidates.Count)
        {
            int cell = t.candidates[t.candidateAt++];
            CellNav nav; Settlement s;
            if (!PlanSettlement(cell, out nav, out s)) continue;
            t.destNav = nav; t.destSettlement = s;
            if (!allKnown.IsCreated) allKnown = new NativeArray<byte>(res * res, Allocator.Persistent);   // everything known: barbarians do not care about the fog
            maskUsers++;
            robots.Planner.RequestPlan(classes, profile, allKnown, t.settlement.anchor, new[] { s.anchor }, new[] { 0f }, false, result => OnRoute(t, result), true);
            return;
        }
        t.destNav = null; t.destSettlement = null;
        t.waitsSinceMove = 0;                                                                // nowhere to go: stay and try again after another 10 waits
        t.phase = Phase.Waiting;
    }

    void OnRoute(Tribe t, RobotPlanner.Result result)
    {
        if (--maskUsers <= 0 && allKnown.IsCreated) { allKnown.Dispose(); maskUsers = 0; }
        if (!tribes.Contains(t)) return;
        if (!result.ok || result.path.Count < 2) { TryNextCandidate(t); return; }
        t.route = new List<int>(result.path);
        foreach (Unit u in t.units)
        {
            u.mode = Mode.Caravan; u.arrived = false; u.target = null;
            // first to the old doorway, then along the route
            var way = new List<int>();
            if (!t.nav.Path(u.tile, t.settlement.anchor, way)) { way.Clear(); way.Add(u.tile); }
            u.path.Clear(); u.path.AddRange(way);
            for (int i = 1; i < t.route.Count; i++) u.path.Add(t.route[i]);
            u.step = 0; u.dwell = 0f;
        }
    }

    void TickCaravan(Tribe t, float dt)
    {
        if (t.route == null) return;                                                          // still waiting for the planner
        bool all = true;
        foreach (Unit u in t.units)
        {
            if (!u.arrived && Step(u, dt)) u.arrived = true;
            if (!u.arrived) all = false;
        }
        if (!all) return;

        // arrived: the old settlement is left to decay, the tribe settles in the new cell
        Settlement old = t.settlement;
        old.abandoned = true; old.waitsLeft = decayWaits;
        abandoned.Add(old); abandonedOwner[old] = t;
        AdoptCell(t, t.destNav, t.destSettlement);
        t.destNav = null; t.destSettlement = null; t.route = null;
        t.waitsSinceMove = 0;
        foreach (Unit u in t.units)
        {
            u.mode = Mode.Idle; u.path.Clear(); u.path.Add(u.tile); u.step = 0; u.timer = Random.Range(0f, 2f);
            if (u.wreck != null) DeliverWreck(u);                                              // a wreck still being hauled arrives with the tribe
        }
        // the captured robots and their loot move with the tribe and lie by the new doorway
        foreach (Wreck w in t.wrecks) if (w.carrier == null) w.tile = RandomWalkNear(t.nav, t.settlement.anchor, 3);
    }

    // ---- captured robots ----

    // the soldier that destroyed a robot hauls the wreck to the settlement
    void CaptureWreck(Unit u, Robot victim)
    {
        Tribe t = u.tribe;
        var wreck = new Wreck { resource = victim.resourceName, amount = victim.carried, tile = victim.CurrentTileIndex, carrier = u };
        t.wrecks.Add(wreck);
        u.wreck = wreck;
        u.target = null;
        robots.Remove(victim);
        if (t.nav.Path(u.tile, t.settlement.anchor, scratch)) { SetPath(u, scratch); u.mode = Mode.Haul; }
        else DeliverWreck(u);
    }

    void DeliverWreck(Unit u)
    {
        Wreck w = u.wreck;
        u.wreck = null;
        if (w == null) return;
        Tribe t = u.tribe;
        w.carrier = null;
        w.tile = RandomWalkNear(t.nav, t.settlement.anchor, 3);
        if (w.amount > 0)
        {
            int have;
            t.loot.TryGetValue(w.resource, out have);
            t.loot[w.resource] = have + w.amount;
        }
        u.mode = Mode.Idle;
        u.timer = Random.Range(0.5f, 1.5f);
        Debug.Log("Barbarians of tribe " + t.id + " brought a destroyed robot home" + (w.amount > 0 ? " and kept its " + w.amount + " " + w.resource : ""));
    }

    // ---- movement ----

    void SetPath(Unit u, List<int> tiles)
    {
        u.path.Clear(); u.path.AddRange(tiles);
        u.step = 0; u.dwell = 0f;
    }

    // moves the unit along its path for dt seconds, one tile at a time (it is always on one tile); true when it stands at the end
    bool Step(Unit u, float dt)
    {
        while (true)
        {
            if (u.dwell > dt) { u.dwell -= dt; return false; }
            dt -= u.dwell;
            u.dwell = 0f;
            if (u.step >= u.path.Count - 1) return true;
            int a = u.path[u.step], b = u.path[u.step + 1];
            bool diagonal = (a % res != b % res) && (a / res != b / res);
            u.step++;
            u.tile = b;
            u.dwell = (diagonal ? 1.41421356f : 1f) * CostOf(b) / u.speed;
        }
    }

    // wanders: pauses, then walks to a random walkable tile within `radius` of `center`
    void Wander(Unit u, float dt, int center, int radius)
    {
        if (u.mode == Mode.Wander)
        {
            if (Step(u, dt)) { u.mode = Mode.Idle; u.timer = Random.Range(0.5f, 2.5f); }
            return;
        }
        u.timer -= dt;
        if (u.timer > 0f) return;
        CellNav nav = u.tribe.nav;
        int cx = center % res, cy = center / res;
        for (int tries = 0; tries < 12; tries++)
        {
            int x = cx + Random.Range(-radius, radius + 1), y = cy + Random.Range(-radius, radius + 1);
            if (!nav.Contains(x, y) || !nav.walk[(y - nav.y0) * nav.w + (x - nav.x0)] || y * res + x == u.tile) continue;
            if (!nav.Path(u.tile, y * res + x, scratch)) continue;
            SetPath(u, scratch);
            u.mode = Mode.Wander;
            return;
        }
        u.timer = 1f;
    }

    // ---- the three kinds of unit ----

    void TickGatherer(Unit u, float dt)
    {
        u.speed = gathererSpeed;
        Tribe t = u.tribe;
        switch (u.mode)
        {
            case Mode.ToTree:
                if (Step(u, dt)) { u.mode = Mode.Chop; u.timer = chopSeconds; }
                return;
            case Mode.Chop:
                u.timer -= dt;
                if (u.timer > 0f) return;
                int took = map.ConsumeResource(u.tile, Mathf.Min(chopAmount, Gatherable(u.tile)));
                u.carry += took;
                t.cutTotal += took;
                u.timer = chopSeconds;
                if (u.carry >= carryCapacity || t.phase != Phase.Working) { GoToBase(u); return; }
                if (Gatherable(u.tile) == 0 && !GoToNextTree(u)) GoToBase(u);        // this tree is used up: the next one, home when there is none
                return;
            case Mode.ToBase:
                if (Step(u, dt)) { t.wood += u.carry; u.carry = 0; u.mode = Mode.Idle; u.timer = Random.Range(0.2f, 1f); }
                return;
        }
        // idle: go to the nearest tree with wood left (not while the tribe is on a break)
        if (t.phase != Phase.Working) return;
        u.timer -= dt;
        if (u.timer > 0f) return;
        if (!GoToNextTree(u)) u.timer = 2f;
    }

    // walks to the nearest tree of the cell that still has wood; false when there is none
    bool GoToNextTree(Unit u)
    {
        Tribe t = u.tribe;
        int best = -1; long bestD = long.MaxValue;
        int ux = u.tile % res, uy = u.tile / res;
        foreach (int tile in t.treeTiles)
        {
            if (Gatherable(tile) == 0) continue;
            long dx = tile % res - ux, dy = tile / res - uy, d = dx * dx + dy * dy;
            if (d < bestD) { bestD = d; best = tile; }
        }
        if (best < 0 || !t.nav.Path(u.tile, best, scratch)) return false;
        SetPath(u, scratch);
        u.mode = Mode.ToTree;
        return true;
    }

    void GoToBase(Unit u)
    {
        if (u.tribe.nav.Path(u.tile, u.tribe.settlement.anchor, scratch)) { SetPath(u, scratch); u.mode = Mode.ToBase; }
        else { u.carry = 0; u.mode = Mode.Idle; }
    }

    void TickScout(Unit u, float dt)
    {
        u.speed = scoutSpeed;
        u.think -= dt;
        if (u.think <= 0f)
        {
            u.think = 0.3f;
            Robot seen = NearestRobot(u.tile, scoutSight);
            if (seen != null) { u.tribe.alertRobot = seen; u.tribe.alertUntil = Time.time + alertSeconds; }
        }
        Wander(u, dt, u.tile, 10);
    }

    void TickSoldier(Unit u, float dt)
    {
        u.speed = robots.gatherer.speedTilesPerSecond * soldierSpeedRatio;
        Tribe t = u.tribe;
        u.cooldown -= dt;
        if (u.mode == Mode.Haul)                                                            // carrying a wreck home: nothing else matters until it is there
        {
            if (Step(u, dt)) DeliverWreck(u);
            return;
        }
        u.think -= dt;
        if (u.think <= 0f)
        {
            u.think = 0.2f;
            if (u.target != null && (u.target.Finished || Distance(u.tile, u.target.CurrentTileIndex) > loseAggroTiles)) { u.target = null; u.mode = Mode.Idle; }
            if (u.target == null) { u.target = NearestRobot(u.tile, soldierSight); if (u.target != null) { u.mode = Mode.Chase; u.repath = 0f; } }
        }

        if (u.target != null)
        {
            int goal = u.target.CurrentTileIndex;
            if (Cheb(u.tile, goal) <= 1)                                                    // in range (adjacent or the same tile)
            {
                if (u.cooldown <= 0f)
                {
                    Robot victim = u.target;
                    bool destroyed = victim.TakeHit("barbarians");
                    u.cooldown = Random.Range(hitDelayMin, hitDelayMax);
                    if (destroyed) CaptureWreck(u, victim);
                }
                return;
            }
            u.repath -= dt;
            if (u.repath <= 0f || u.step >= u.path.Count - 1)
            {
                u.repath = 0.4f;
                int gx = goal % res, gy = goal / res;
                int to = t.nav.IsWalk(goal) ? goal : t.nav.NearestWalkable(gx, gy);          // the robot may be outside the cell: the nearest tile of it
                if (to >= 0 && t.nav.Path(u.tile, to, scratch)) SetPath(u, scratch);
            }
            Step(u, dt);
            return;
        }

        // a scout has seen a robot: wait for it ahead on its route
        Robot alert = t.alertRobot;
        if (alert != null && !alert.Finished && Time.time < t.alertUntil)
        {
            u.repath -= dt;
            if (u.repath <= 0f)
            {
                u.repath = 0.5f;
                int goal = -1;
                for (int k = predictTiles - 2 * (u.index % 3); k >= 1 && goal < 0; k--)
                {
                    int tile = alert.PeekAhead(k);
                    if (t.nav.IsWalk(tile)) goal = tile;
                }
                if (goal >= 0 && goal != u.guardTile && t.nav.Path(u.tile, goal, scratch)) { SetPath(u, scratch); u.guardTile = goal; u.mode = Mode.Intercept; }
            }
            if (u.mode == Mode.Intercept) { Step(u, dt); return; }
        }
        else if (u.mode == Mode.Intercept) { u.mode = Mode.Idle; u.guardTile = -1; }

        Wander(u, dt, t.settlement.anchor, 6);                                              // on guard around the settlement
    }

    Robot NearestRobot(int tile, float radius)
    {
        Robot best = null;
        float bestD = radius * radius;
        int x = tile % res, y = tile / res;
        foreach (Robot r in robots.Robots)
        {
            if (r == null || r.Finished) continue;
            int rt = r.CurrentTileIndex;
            float dx = rt % res - x, dy = rt / res - y, d = dx * dx + dy * dy;
            if (d <= bestD) { bestD = d; best = r; }
        }
        return best;
    }

    float Distance(int a, int b)
    {
        float dx = a % res - b % res, dy = a / res - b / res;
        return Mathf.Sqrt(dx * dx + dy * dy);
    }

    int Cheb(int a, int b) { return Mathf.Max(Mathf.Abs(a % res - b % res), Mathf.Abs(a / res - b / res)); }
}
