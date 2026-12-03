using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

// Path searches on the tile grid as Burst compiled jobs, so any number of robots can plan without stalling the game.
//
//  - CostSource: where a search reads tile costs from. A tile is a terrain class + a biome (TileClassMap, shared, 2 bytes per tile); the cost is the
//    robot's table entry for the class times its factor for the biome (MovementProfile); optionally unknown tiles (fog) are walls.
//  - SearchState: the buffers of one search: cost so far (float), the direction to the parent (one byte), which search touched a tile (two bytes),
//    and an indexed binary heap with decrease key (two ints). 15 bytes per tile; stamps mean nothing is cleared between searches.
//  - SearchCore.Run: A* (8 neighbours, no corner cutting, the cost of a step is the cost of the tile entered, octile heuristic) or, without a goal,
//    plain Dijkstra over the whole grid. Same rules as GridAStar (the managed reference version, kept for checking).
//  - MultiGoalJob: one search per candidate goal on the robot's known map, keeps the best path (explorers).
//  - DijkstraJob + CompactJob: one search from the ship over the whole map, squeezed to 5 bytes per tile (ProfileCache / FieldEntry).
//  - RobotPlanner runs the explorers' searches a few at a time; ProfileCache keeps the ship fields of the last 4 kinds of robot.

public struct CostSource
{
    public const float Blocked = 1e30f;                                    // costs at or above this are walls (infinity)

    [ReadOnly] public NativeArray<byte> cls, biome, known;
    [ReadOnly] public NativeArray<float> terrain, biomeFactor;
    public bool useKnown;                                                  // unknown (fog) tiles are walls

    public float Cost(int i)
    {
        if (useKnown && known[i] != 0) return float.PositiveInfinity;
        float c = terrain[cls[i]];
        return c >= Blocked ? c : c * biomeFactor[biome[i]];
    }
}

public struct SearchState
{
    public NativeArray<float> g;
    public NativeArray<byte> dir;                          // from a tile to its parent: (dy + 1) * 3 + (dx + 1), 255 = the start
    public NativeArray<ushort> stamp;
    public NativeArray<int> heap, pos;                     // pos: index in the heap, -2 = finished
    public int heapCount, res, goalX, goalY, cur;
    public float minCost;
    public bool useHeuristic;

    public const int NoParent = 255;

    public static SearchState Create(int n, int resolution)
    {
        return new SearchState
        {
            res = resolution,
            g = new NativeArray<float>(n, Allocator.Persistent),
            dir = new NativeArray<byte>(n, Allocator.Persistent),
            stamp = new NativeArray<ushort>(n, Allocator.Persistent),
            heap = new NativeArray<int>(n, Allocator.Persistent),
            pos = new NativeArray<int>(n, Allocator.Persistent)
        };
    }

    public void Dispose()
    {
        if (g.IsCreated) g.Dispose();
        if (dir.IsCreated) dir.Dispose();
        if (stamp.IsCreated) stamp.Dispose();
        if (heap.IsCreated) heap.Dispose();
        if (pos.IsCreated) pos.Dispose();
    }

    // `count` fresh stamps for the next jobs: returns the first one - 1. When the two byte stamps would run out they are cleared (nothing may be using them).
    public static int ReserveStamps(NativeArray<ushort> stamps, ref int counter, int count)
    {
        if (counter + count >= 65535)
        {
            for (int i = 0; i < stamps.Length; i++) stamps[i] = 0;
            counter = 0;
        }
        int first = counter;
        counter += count;
        return first;
    }

    float Key(int node)
    {
        float h = 0f;
        if (useHeuristic)
        {
            float dx = math.abs(node % res - goalX), dy = math.abs(node / res - goalY);
            h = (math.max(dx, dy) + 0.41421356f * math.min(dx, dy)) * minCost;
        }
        return g[node] + h;
    }

    void Place(int i, int node) { heap[i] = node; pos[node] = i; }

    void SiftUp(int i)
    {
        int node = heap[i];
        float k = Key(node);
        while (i > 0)
        {
            int p = (i - 1) >> 1;
            int pn = heap[p];
            if (Key(pn) <= k) break;
            Place(i, pn);
            i = p;
        }
        Place(i, node);
    }

    public void Push(int node)
    {
        int i = heapCount++;
        Place(i, node);
        SiftUp(i);
    }

    public void Decrease(int node) { SiftUp(pos[node]); }

    public int Pop()
    {
        int top = heap[0];
        heapCount--;
        pos[top] = -2;
        if (heapCount > 0)
        {
            int node = heap[heapCount];
            float k = Key(node);
            int i = 0;
            while (true)
            {
                int c = 2 * i + 1;
                if (c >= heapCount) break;
                if (c + 1 < heapCount && Key(heap[c + 1]) < Key(heap[c])) c++;
                if (Key(heap[c]) >= k) break;
                Place(i, heap[c]);
                i = c;
            }
            Place(i, node);
        }
        return top;
    }
}

public static class SearchCore
{
    public const float Sqrt2 = 1.41421356f;

    // the tile a direction byte points at
    public static int ParentOf(int tile, int direction, int res)
    {
        int x = tile % res + (direction % 3 - 1), y = tile / res + (direction / 3 - 1);
        return y * res + x;
    }

    // A* from start to goal (goal >= 0) or Dijkstra over everything reachable (goal < 0). True when the goal was reached / the search finished.
    public static bool Run(ref SearchState s, CostSource costs, int start, int goal, int maxExpansions)
    {
        int res = s.res;
        s.heapCount = 0;
        s.useHeuristic = goal >= 0;
        if (goal >= 0) { s.goalX = goal % res; s.goalY = goal / res; }
        if (costs.Cost(start) >= CostSource.Blocked) return false;
        ushort cur = (ushort)s.cur;

        s.stamp[start] = cur; s.g[start] = 0f; s.dir[start] = SearchState.NoParent; s.pos[start] = -1;
        s.Push(start);
        int expansions = 0;
        while (s.heapCount > 0)
        {
            int at = s.Pop();
            if (at == goal) return true;
            if (++expansions > maxExpansions) return false;
            int cx = at % res, cy = at / res;
            float gc = s.g[at];
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= res || ny >= res) continue;
                    int nb = ny * res + nx;
                    float c = costs.Cost(nb);
                    if (c >= CostSource.Blocked) continue;
                    bool diagonal = dx != 0 && dy != 0;
                    if (diagonal && (costs.Cost(cy * res + nx) >= CostSource.Blocked || costs.Cost(ny * res + cx) >= CostSource.Blocked)) continue;     // no cutting a corner
                    float ng = gc + c * (diagonal ? Sqrt2 : 1f);
                    byte towardsParent = (byte)((-dy + 1) * 3 + (-dx + 1));
                    if (s.stamp[nb] != cur)
                    {
                        s.stamp[nb] = cur; s.g[nb] = ng; s.dir[nb] = towardsParent; s.pos[nb] = -1;
                        s.Push(nb);
                    }
                    else if (s.pos[nb] == -2) continue;
                    else if (ng < s.g[nb])
                    {
                        s.g[nb] = ng; s.dir[nb] = towardsParent;
                        s.Decrease(nb);
                    }
                }
        }
        return goal < 0;
    }

    // the path from the start of the last search to `goal`, start first
    public static void Trace(ref SearchState s, int goal, NativeList<int> into)
    {
        int len = 0;
        for (int n = goal; ; )
        {
            len++;
            byte d = s.dir[n];
            if (d == SearchState.NoParent) break;
            n = ParentOf(n, d, s.res);
        }
        into.ResizeUninitialized(len);
        int idx = len - 1;
        for (int n = goal; ; )
        {
            into[idx--] = n;
            byte d = s.dir[n];
            if (d == SearchState.NoParent) break;
            n = ParentOf(n, d, s.res);
        }
    }
}

// One search per goal over the robot's known map. goal 0 can be "exact": if it is reachable it wins outright (a spot the robot can see and walk to).
// Otherwise the winner is the lowest (cost so far + extra), where `extra` is what the caller estimates the rest of the way to cost.
[BurstCompile(CompileSynchronously = true)]
public struct MultiGoalJob : IJob
{
    public CostSource costs;
    [ReadOnly] public NativeArray<int> goals;
    [ReadOnly] public NativeArray<float> extra;
    public SearchState state;
    public int start, goalCount, stampBase, maxExpansions;
    public bool firstIsExact;
    public float minCost;
    public NativeArray<float> outTotal;                    // [0] best total, or infinity
    public NativeArray<int> outInfo;                       // [0] index of the best goal (-1 none)
    public NativeList<int> outPath;
    // robots that share this search (see RobotPlanner): for each, the way from its tile back to `start` along the search tree, if the search reached it
    [ReadOnly] public NativeArray<int> followers;
    public int followerCount;
    public NativeArray<int> followerLen;                   // tiles of follower k's way (-1: not reached), stored one after the other in followerPath
    public NativeList<int> followerPath;

    public void Execute()
    {
        outTotal[0] = float.PositiveInfinity;
        outInfo[0] = -1;
        outPath.Clear();
        followerPath.Clear();
        for (int f = 0; f < followerCount; f++) followerLen[f] = -1;
        state.minCost = minCost;
        float best = float.PositiveInfinity;
        for (int k = 0; k < goalCount; k++)
        {
            state.cur = stampBase + k + 1;
            int goal = goals[k];
            if (!SearchCore.Run(ref state, costs, start, goal, maxExpansions)) continue;
            float total = state.g[goal] + extra[k];
            bool exact = firstIsExact && k == 0;
            if (exact || total < best)
            {
                best = total;
                outTotal[0] = total;
                outInfo[0] = k;
                SearchCore.Trace(ref state, goal, outPath);
                followerPath.Clear();
                for (int f = 0; f < followerCount; f++)
                {
                    int t = followers[f];
                    followerLen[f] = -1;
                    if (state.stamp[t] != (ushort)state.cur) continue;                        // this search never reached the follower's tile
                    int begin = followerPath.Length;
                    for (int n = t; ; )                                                        // follow the parents: follower -> start
                    {
                        followerPath.Add(n);
                        byte d = state.dir[n];
                        if (d == SearchState.NoParent) break;
                        n = SearchCore.ParentOf(n, d, state.res);
                    }
                    followerLen[f] = followerPath.Length - begin;
                }
                if (exact) break;
            }
        }
    }
}

[BurstCompile(CompileSynchronously = true)]
public struct DijkstraJob : IJob
{
    public CostSource costs;
    public SearchState state;
    public int start;

    public void Execute() { SearchCore.Run(ref state, costs, start, -1, int.MaxValue); }
}

// squeezes the finished search into the cache entry: cost from the start (infinity where it never got) and the direction to the parent
[BurstCompile(CompileSynchronously = true)]
public struct CompactJob : IJob
{
    [ReadOnly] public NativeArray<float> g;
    [ReadOnly] public NativeArray<byte> dirIn;
    [ReadOnly] public NativeArray<ushort> stamp;
    public int cur;
    public NativeArray<float> distOut;
    public NativeArray<byte> dirOut;

    public void Execute()
    {
        ushort c = (ushort)cur;
        for (int i = 0; i < g.Length; i++)
        {
            bool reached = stamp[i] == c;
            distOut[i] = reached ? g[i] : float.PositiveInfinity;
            dirOut[i] = reached ? dirIn[i] : (byte)SearchState.NoParent;
        }
    }
}

// The buffers one explorer search needs: the search state, a snapshot of the known mask and the robot's cost table. Allocated when needed, freed after a
// few idle seconds (RobotPlanner), so a game with no explorers holds none of it.
public class SearchSet
{
    public SearchState state;
    public NativeArray<byte> known;
    public NativeArray<float> terrain, biomeFactor, extra;
    public NativeArray<int> goals;
    public NativeArray<float> outTotal;
    public NativeArray<int> outInfo;
    public NativeList<int> outPath;
    public NativeArray<int> followers, followerLen;
    public NativeList<int> followerPath;
    public int stampCounter;
    public float idleSince;

    public const int MaxGoals = 8;
    public const int MaxFollowers = 3;

    public SearchSet(int res)
    {
        int n = res * res;
        state = SearchState.Create(n, res);
        known = new NativeArray<byte>(n, Allocator.Persistent);
        terrain = new NativeArray<float>(TileClassMap.Count, Allocator.Persistent);
        biomeFactor = new NativeArray<float>(256, Allocator.Persistent);
        goals = new NativeArray<int>(MaxGoals, Allocator.Persistent);
        extra = new NativeArray<float>(MaxGoals, Allocator.Persistent);
        outTotal = new NativeArray<float>(1, Allocator.Persistent);
        outInfo = new NativeArray<int>(2, Allocator.Persistent);
        outPath = new NativeList<int>(2048, Allocator.Persistent);
        followers = new NativeArray<int>(MaxFollowers, Allocator.Persistent);
        followerLen = new NativeArray<int>(MaxFollowers, Allocator.Persistent);
        followerPath = new NativeList<int>(256, Allocator.Persistent);
    }

    public void Dispose()
    {
        state.Dispose();
        if (known.IsCreated) known.Dispose();
        if (terrain.IsCreated) terrain.Dispose();
        if (biomeFactor.IsCreated) biomeFactor.Dispose();
        if (goals.IsCreated) goals.Dispose();
        if (extra.IsCreated) extra.Dispose();
        if (outTotal.IsCreated) outTotal.Dispose();
        if (outInfo.IsCreated) outInfo.Dispose();
        if (outPath.IsCreated) outPath.Dispose();
        if (followers.IsCreated) followers.Dispose();
        if (followerLen.IsCreated) followerLen.Dispose();
        if (followerPath.IsCreated) followerPath.Dispose();
    }
}

// Runs the explorers' path searches off the main thread, a few at a time; the rest wait in a queue. A robot asks, keeps standing where it is and is
// called back with the result a few frames later. Lives on the TileMap object (RobotManager adds it).
public class RobotPlanner : MonoBehaviour
{
    public class Result
    {
        public bool ok;
        public int goalIndex;
        public float total;
        public readonly List<int> path = new List<int>();
    }

    class Request
    {
        public TileClassMap classes;
        public MovementProfile profile;
        public NativeArray<byte> known;
        public int start;
        public int[] goals;
        public float[] extra;
        public bool firstIsExact, release;
        public System.Action<Result> done;
    }

    class Running { public Request request; public List<Request> followers = new List<Request>(); public SearchSet set; public JobHandle handle; }

    [Tooltip("Gatherers that ask for the same deposits from at most this many tiles apart share one search (the first one's); the others walk to its start first.")]
    [Min(0)] public int shareWithinTiles = 8;
    public int SharedSearches { get; private set; }                // requests answered by somebody else's search

    [Tooltip("How many searches run at the same time (each needs about 16 MB of buffers while it exists).")]
    [Range(1, 6)] public int maxConcurrent = 2;
    [Tooltip("A search gives up after examining this many tiles.")]
    public int maxExpansions = 1500000;
    [Tooltip("Buffers that nobody used for this many seconds are freed.")]
    [Min(0f)] public float freeIdleBuffersAfter = 8f;

    readonly List<Request> queue = new List<Request>();
    readonly List<Running> running = new List<Running>();
    readonly List<SearchSet> idle = new List<SearchSet>();
    int res;

    public int Waiting { get { return queue.Count; } }
    public int RunningCount { get { return running.Count; } }
    public int Completed { get; private set; }
    public int BufferSets { get { return running.Count + idle.Count; } }

    // `known`: the fog's mask (0 = known), copied when the search starts. The goals are tiles of the known map.
    // releaseBuffers: a one-off search (a gatherer looking for its next deposit): its ~16 MB of buffers are freed as soon as the path is copied out,
    // unless more work is waiting for them.
    public void RequestPlan(TileClassMap classes, MovementProfile profile, NativeArray<byte> known, int start, int[] goals, float[] extra, bool firstIsExact, System.Action<Result> done,
                            bool releaseBuffers = false)
    {
        res = classes.resolution;
        queue.Add(new Request { classes = classes, profile = profile, known = known, start = start, goals = goals, extra = extra, firstIsExact = firstIsExact, done = done, release = releaseBuffers });
    }

    void Update()
    {
        for (int i = running.Count - 1; i >= 0; i--)
        {
            Running r = running[i];
            if (!r.handle.IsCompleted) continue;
            r.handle.Complete();
            var result = new Result();
            int best = r.set.outInfo[0];
            if (best >= 0)
            {
                result.ok = true;
                result.goalIndex = best;
                result.total = r.set.outTotal[0];
                for (int k = 0; k < r.set.outPath.Length; k++) result.path.Add(r.set.outPath[k]);
            }
            // the robots that shared this search: their way to the start of the search, then the winner's path (loops cut out)
            var followerResults = new List<KeyValuePair<Request, Result>>();
            int offset = 0;
            for (int f = 0; f < r.followers.Count; f++)
            {
                int len = r.set.followerLen[f];
                if (len < 0 || !result.ok) { queue.Insert(0, r.followers[f]); continue; }          // never reached by the search: it searches for itself
                var fr = new Result { ok = true, goalIndex = result.goalIndex };
                var seen = new Dictionary<int, int>();
                for (int k = 0; k < len + result.path.Count - 1; k++)
                {
                    int tile = k < len ? r.set.followerPath[offset + k] : result.path[k - len + 1];
                    int at;
                    if (seen.TryGetValue(tile, out at))
                    {
                        for (int j = fr.path.Count - 1; j > at; j--) { seen.Remove(fr.path[j]); fr.path.RemoveAt(j); }
                    }
                    else { seen[tile] = fr.path.Count; fr.path.Add(tile); }
                }
                offset += len;
                fr.total = PathCost(r.followers[f], fr.path);
                followerResults.Add(new KeyValuePair<Request, Result>(r.followers[f], fr));
            }
            running.RemoveAt(i);
            if (r.request.release && queue.Count == 0) r.set.Dispose();                // the path is copied out: give the memory back at once
            else { r.set.idleSince = Time.unscaledTime; idle.Add(r.set); }
            Completed++;
            r.request.done(result);
            foreach (var pair in followerResults) { SharedSearches++; pair.Key.done(pair.Value); }
        }

        while (queue.Count > 0 && running.Count < maxConcurrent)
        {
            Request request = queue[0];
            queue.RemoveAt(0);
            // other one-off gatherer searches waiting for the same deposits from nearby share this one (see shareWithinTiles)
            var shared = new List<Request>();
            if (request.release && !request.firstIsExact && request.goals.Length > 0)
                for (int q = 0; q < queue.Count && shared.Count < SearchSet.MaxFollowers; q++)
                {
                    Request other = queue[q];
                    if (!other.release || other.firstIsExact || other.goals.Length == 0 || other.classes != request.classes || other.profile.Key != request.profile.Key) continue;
                    if (!other.known.Equals(request.known)) continue;                           // only searches over the same known map share
                    if (System.Array.IndexOf(request.goals, other.goals[0]) < 0) continue;       // its nearest deposit is one this search looks at too
                    int ox = other.start % res, oy = other.start / res, sx = request.start % res, sy = request.start / res;
                    if (Mathf.Max(Mathf.Abs(ox - sx), Mathf.Abs(oy - sy)) > shareWithinTiles) continue;
                    shared.Add(other);
                    queue.RemoveAt(q--);
                }
            SearchSet set = idle.Count > 0 ? idle[idle.Count - 1] : new SearchSet(res);
            if (idle.Count > 0) idle.RemoveAt(idle.Count - 1);
            if (set.known.Length != res * res) { set.Dispose(); set = new SearchSet(res); }

            int count = Mathf.Min(request.goals.Length, SearchSet.MaxGoals);
            for (int k = 0; k < count; k++) { set.goals[k] = request.goals[k]; set.extra[k] = request.extra[k]; }
            NativeArray<byte>.Copy(request.known, set.known);                          // the snapshot the job reads while the game goes on
            set.terrain.CopyFrom(request.profile.terrain);
            set.biomeFactor.CopyFrom(request.profile.biomeFactor);
            int stampBase = SearchState.ReserveStamps(set.state.stamp, ref set.stampCounter, count + 1);
            var job = new MultiGoalJob
            {
                costs = new CostSource { cls = request.classes.cls, biome = request.classes.biome, known = set.known, terrain = set.terrain, biomeFactor = set.biomeFactor, useKnown = true },
                goals = set.goals, extra = set.extra, state = set.state, start = request.start, goalCount = count,
                stampBase = stampBase, maxExpansions = maxExpansions, firstIsExact = request.firstIsExact, minCost = request.profile.MinCost,
                outTotal = set.outTotal, outInfo = set.outInfo, outPath = set.outPath,
                followers = set.followers, followerCount = shared.Count, followerLen = set.followerLen, followerPath = set.followerPath
            };
            for (int f = 0; f < shared.Count; f++) set.followers[f] = shared[f].start;
            running.Add(new Running { request = request, followers = shared, set = set, handle = job.Schedule() });
        }

        // storage first: buffers that sat idle are given back
        for (int i = idle.Count - 1; i >= 0; i--)
            if (queue.Count == 0 && Time.unscaledTime - idle[i].idleSince > freeIdleBuffersAfter) { idle[i].Dispose(); idle.RemoveAt(i); }
    }

    // what a route costs for the robot that asked (each tile entered at its own cost, a deposit it cannot enter priced at 1)
    static float PathCost(Request request, List<int> path)
    {
        int res = request.classes.resolution;
        float total = 0f;
        for (int i = 0; i + 1 < path.Count; i++)
        {
            int a = path[i], b = path[i + 1];
            float c = request.profile.CostOf(request.classes, b);
            if (float.IsPositiveInfinity(c)) c = 1f;
            total += ((a % res != b % res) && (a / res != b / res) ? SearchCore.Sqrt2 : 1f) * c;
        }
        return total;
    }

    // the world is being rebuilt: nobody may keep a reference to the old class map
    public void Cancel()
    {
        queue.Clear();
        foreach (Running r in running) r.handle.Complete();
        foreach (Running r in running) { r.set.idleSince = Time.unscaledTime; idle.Add(r.set); }
        running.Clear();
    }

    void OnDestroy()
    {
        foreach (Running r in running) r.handle.Complete();
        foreach (Running r in running) r.set.Dispose();
        foreach (SearchSet s in idle) s.Dispose();
        running.Clear(); idle.Clear();
    }
}

// The cheapest way from the ship to every tile for ONE kind of robot (one MovementProfile), computed by a Dijkstra job on a worker thread and kept in
// 5 bytes per tile. A route to a deposit is then just a walk back along the parent directions. The goal tile itself may be terrain the robot cannot
// enter (a deposit on a mountain slope): it is reached from the cheapest walkable neighbour and entered at goalCost, exactly as GridAStar does.
public class FieldEntry
{
    public MovementProfile profile;
    public NativeArray<float> dist;
    public NativeArray<byte> dir;
    public JobHandle handle;
    public bool Pending { get; private set; }
    public int Uses;

    TileClassMap classes;
    int res, start;
    NativeArray<float> terrainN, factorN;
    NativeArray<byte> blockedN;                            // only for a robot that avoids contested land: non-zero tiles are walls during the search

    public FieldEntry(MovementProfile profile, TileClassMap classes, int start, int[] owner)
    {
        this.profile = profile; this.classes = classes; res = classes.resolution; this.start = start;
        int n = res * res;
        if (profile.AvoidsContested && owner != null && owner.Length == n)
        {
            int top = 0;
            foreach (int c in profile.ContestedCells) top = Mathf.Max(top, c);
            var cellBlocked = new bool[top + 1];
            foreach (int c in profile.ContestedCells) cellBlocked[c] = true;
            blockedN = new NativeArray<byte>(n, Allocator.Persistent);
            for (int i = 0; i < n; i++) { int o = owner[i]; if (o <= top && cellBlocked[o]) blockedN[i] = 1; }
            blockedN[start] = 0;                                                       // the ship's own tile is always open
        }
        dist = new NativeArray<float>(n, Allocator.Persistent);
        dir = new NativeArray<byte>(n, Allocator.Persistent);
        terrainN = new NativeArray<float>(profile.terrain, Allocator.Persistent);
        factorN = new NativeArray<float>(profile.biomeFactor, Allocator.Persistent);
    }

    // queues the computation behind `after` (the scratch buffers are shared, so builds run one after another)
    public JobHandle Schedule(ref SearchState scratch, JobHandle after)
    {
        scratch.minCost = 1f;
        var search = new DijkstraJob
        {
            costs = new CostSource { cls = classes.cls, biome = classes.biome, known = blockedN.IsCreated ? blockedN : classes.cls, terrain = terrainN, biomeFactor = factorN, useKnown = blockedN.IsCreated },
            state = scratch, start = start
        };
        JobHandle h = search.Schedule(after);
        var compact = new CompactJob { g = scratch.g, dirIn = scratch.dir, stamp = scratch.stamp, cur = scratch.cur, distOut = dist, dirOut = dir };
        handle = compact.Schedule(h);
        Pending = true;
        return handle;
    }

    public void Finish()
    {
        if (!Pending) return;
        handle.Complete();
        Pending = false;
        if (terrainN.IsCreated) terrainN.Dispose();
        if (factorN.IsCreated) factorN.Dispose();
        if (blockedN.IsCreated) blockedN.Dispose();
    }

    public void Dispose()
    {
        if (Pending) handle.Complete();
        Pending = false;
        if (dist.IsCreated) dist.Dispose();
        if (dir.IsCreated) dir.Dispose();
        if (terrainN.IsCreated) terrainN.Dispose();
        if (factorN.IsCreated) factorN.Dispose();
        if (blockedN.IsCreated) blockedN.Dispose();
    }

    // the cheapest route from the ship to the deposit; false if it cannot be reached
    public bool TryRoute(int goal, float goalCost, List<int> path, out float total)
    {
        Finish();
        Uses++;
        path.Clear();
        total = float.PositiveInfinity;
        int gx = goal % res, gy = goal / res, bestNeighbour = -1;
        for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
            {
                if (dx == 0 && dy == 0) continue;
                int nx = gx + dx, ny = gy + dy;
                if (nx < 0 || ny < 0 || nx >= res || ny >= res) continue;
                int nb = ny * res + nx;
                if (float.IsPositiveInfinity(dist[nb])) continue;
                bool diagonal = dx != 0 && dy != 0;
                if (diagonal)
                {
                    int a = gy * res + nx, b = ny * res + gx;
                    if ((a != goal && float.IsPositiveInfinity(profile.CostOf(classes, a))) || (b != goal && float.IsPositiveInfinity(profile.CostOf(classes, b)))) continue;
                }
                float t = dist[nb] + goalCost * (diagonal ? SearchCore.Sqrt2 : 1f);
                if (t < total) { total = t; bestNeighbour = nb; }
            }
        if (goal == start) { path.Add(goal); total = 0f; return true; }
        if (!float.IsPositiveInfinity(dist[goal]) && dist[goal] <= total) { total = dist[goal]; bestNeighbour = -1; }    // an ordinary walkable tile: the field knows it
        if (bestNeighbour < 0 && float.IsPositiveInfinity(total)) return false;
        int from = bestNeighbour < 0 ? goal : bestNeighbour;
        for (int n = from; ; )
        {
            path.Add(n);
            byte d = dir[n];
            if (d == SearchState.NoParent) break;
            n = SearchCore.ParentOf(n, d, res);
        }
        path.Reverse();
        if (bestNeighbour >= 0) path.Add(goal);
        return true;
    }
}

// The ship fields of the last Capacity kinds of robot, keyed by their movement profile (the numbers that decide a route, not the whole design: robots that
// only differ in fuel ratio, tank or load share an entry). The least recently used entry is dropped when a 17th kind turns up. All entries are for the
// current world; a new world clears the cache. One scratch search state serves every build (they run one after another) and is freed when none is pending.
public class ProfileCache
{
    public const int Capacity = 4;

    readonly Dictionary<ulong, FieldEntry> entries = new Dictionary<ulong, FieldEntry>();
    readonly List<ulong> order = new List<ulong>();           // least recently used first
    SearchState scratch;
    bool scratchAlive;
    JobHandle chain;
    int stampCounter;
    TileClassMap classes;
    int start;
    int[] owner;                                              // tile -> region, for the robots that avoid contested regions

    public int Count { get { return entries.Count; } }
    public int Builds { get; private set; }
    public int Evictions { get; private set; }
    public int Hits { get; private set; }
    public bool ScratchAllocated { get { return scratchAlive; } }

    // a new world: every field is for the old one
    public void Reset(TileClassMap newClasses, int startTile, int[] ownerOfTile = null)
    {
        DisposeAll();
        classes = newClasses;
        start = startTile;
        owner = ownerOfTile;
    }

    // Throws away the cached fields of the same movement that avoided a DIFFERENT set of contested cells (they are stale now), keeping `keepKey`.
    public int DropVariants(ulong baseKey, ulong keepKey)
    {
        var stale = new List<ulong>();
        foreach (var pair in entries)
            if (pair.Value.profile.BaseKey == baseKey && pair.Value.profile.AvoidsContested && pair.Key != keepKey) stale.Add(pair.Key);
        foreach (ulong key in stale)
        {
            chain.Complete();
            entries[key].Dispose();
            entries.Remove(key);
            order.Remove(key);
        }
        return stale.Count;
    }

    public FieldEntry Get(MovementProfile profile)
    {
        FieldEntry entry;
        if (entries.TryGetValue(profile.Key, out entry))
        {
            Hits++;
            order.Remove(profile.Key);
            order.Add(profile.Key);
            return entry;
        }

        int n = classes.resolution * classes.resolution;
        if (!scratchAlive) { scratch = SearchState.Create(n, classes.resolution); scratchAlive = true; stampCounter = 0; }
        chain.Complete();                                                         // the stamps may be cleared and nothing is using them
        scratch.cur = SearchState.ReserveStamps(scratch.stamp, ref stampCounter, 1) + 1;
        entry = new FieldEntry(profile, classes, start, owner);
        chain = entry.Schedule(ref scratch, chain);
        Builds++;
        entries[profile.Key] = entry;
        order.Add(profile.Key);

        while (entries.Count > Capacity)
        {
            ulong oldest = order[0];
            order.RemoveAt(0);
            entries[oldest].Dispose();
            entries.Remove(oldest);
            Evictions++;
        }
        return entry;
    }

    // frees the scratch buffers once no build is waiting
    public void Tick()
    {
        bool anyPending = false;
        foreach (FieldEntry e in entries.Values)
        {
            if (e.Pending && e.handle.IsCompleted) e.Finish();
            if (e.Pending) anyPending = true;
        }
        if (!anyPending && scratchAlive) { chain.Complete(); scratch.Dispose(); scratchAlive = false; }
    }

    public void DisposeAll()
    {
        chain.Complete();
        foreach (FieldEntry e in entries.Values) e.Dispose();
        entries.Clear();
        order.Clear();
        if (scratchAlive) { scratch.Dispose(); scratchAlive = false; }
    }

    // bytes of native memory held by the cache right now
    public long Bytes
    {
        get
        {
            long n = classes != null ? (long)classes.resolution * classes.resolution : 0;
            return entries.Count * n * 5 + (scratchAlive ? n * 15 : 0);
        }
    }
}
