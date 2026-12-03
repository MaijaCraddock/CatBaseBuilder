using System.Collections.Generic;
using UnityEngine;

// A* over the tile grid. Eight neighbours (a diagonal step costs sqrt 2 times the cost of the tile entered, and may not cut the
// corner of a blocked tile), the cost of a step is the cost of the tile entered (see RobotTraversal), and the heuristic is the
// octile distance times the cheapest tile cost, so it never overestimates and the path found is the cheapest there is.
//
// The buffers are static and reused (1M tiles), so a search allocates nothing. Not thread safe: one search at a time.
public static class GridAStar
{
    const float Sqrt2 = 1.41421356f;

    static int size;
    static float[] g;
    static int[] parent, openStamp, closedStamp;
    static int stamp;
    static int[] heapNode = new int[1024];
    static float[] heapKey = new float[1024];
    static int heapCount;

    public static int LastExpansions { get; private set; }

    // Cheapest path from start to goal (tile indices y * res + x). The path includes both ends. `goalCost` is what entering the goal
    // tile costs: the goal is always enterable, even when it is terrain the robot cannot cross (a deposit on a mountain slope is
    // reached from its edge, so the goal tile itself is free of the terrain rule). Returns false if there is no path, or more than
    // maxExpansions tiles had to be examined.
    public static bool FindPath(int res, float[] cost, int start, int goal, float minCost, float goalCost, int maxExpansions, List<int> path, out float totalCost)
    {
        path.Clear();
        totalCost = 0f;
        LastExpansions = 0;
        int n = res * res;
        if (start < 0 || goal < 0 || start >= n || goal >= n) return false;
        if (float.IsPositiveInfinity(cost[start])) return false;
        if (size != n) { size = n; g = new float[n]; parent = new int[n]; openStamp = new int[n]; closedStamp = new int[n]; stamp = 0; }
        if (++stamp == int.MaxValue) { System.Array.Clear(openStamp, 0, n); System.Array.Clear(closedStamp, 0, n); stamp = 1; }

        int goalX = goal % res, goalY = goal / res;
        heapCount = 0;
        g[start] = 0f; parent[start] = -1; openStamp[start] = stamp;
        Push(start, Heuristic(start % res, start / res, goalX, goalY, minCost));

        int expansions = 0;
        while (heapCount > 0)
        {
            int cur = Pop();
            if (closedStamp[cur] == stamp) continue;                    // a stale duplicate in the heap
            closedStamp[cur] = stamp;
            if (cur == goal)
            {
                totalCost = g[cur];
                for (int at = cur; at >= 0; at = parent[at]) path.Add(at);
                path.Reverse();
                LastExpansions = expansions;
                return true;
            }
            if (++expansions > maxExpansions) break;

            int cx = cur % res, cy = cur / res;
            for (int dy = -1; dy <= 1; dy++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    if (dx == 0 && dy == 0) continue;
                    int nx = cx + dx, ny = cy + dy;
                    if (nx < 0 || ny < 0 || nx >= res || ny >= res) continue;
                    int next = ny * res + nx;
                    if (closedStamp[next] == stamp) continue;
                    float stepCost = next == goal ? goalCost : cost[next];
                    if (float.IsPositiveInfinity(stepCost)) continue;
                    if (dx != 0 && dy != 0)                              // no cutting the corner of a blocked tile
                    {
                        if (float.IsPositiveInfinity(cost[cy * res + nx]) && cy * res + nx != goal) continue;
                        if (float.IsPositiveInfinity(cost[ny * res + cx]) && ny * res + cx != goal) continue;
                    }
                    float ng = g[cur] + stepCost * (dx != 0 && dy != 0 ? Sqrt2 : 1f);
                    if (openStamp[next] == stamp && ng >= g[next]) continue;
                    openStamp[next] = stamp;
                    g[next] = ng;
                    parent[next] = cur;
                    Push(next, ng + Heuristic(nx, ny, goalX, goalY, minCost));
                }
        }
        LastExpansions = expansions;
        return false;
    }

    static float Heuristic(int x, int y, int gx, int gy, float minCost)
    {
        float dx = Mathf.Abs(x - gx), dy = Mathf.Abs(y - gy);
        return (Mathf.Max(dx, dy) + (Sqrt2 - 1f) * Mathf.Min(dx, dy)) * minCost;
    }

    // ---- binary min heap on the key ----

    static void Push(int node, float key)
    {
        if (heapCount == heapNode.Length) { System.Array.Resize(ref heapNode, heapCount * 2); System.Array.Resize(ref heapKey, heapCount * 2); }
        int i = heapCount++;
        while (i > 0)
        {
            int p = (i - 1) >> 1;
            if (heapKey[p] <= key) break;
            heapNode[i] = heapNode[p]; heapKey[i] = heapKey[p];
            i = p;
        }
        heapNode[i] = node; heapKey[i] = key;
    }

    static int Pop()
    {
        int top = heapNode[0];
        heapCount--;
        if (heapCount > 0)
        {
            int node = heapNode[heapCount];
            float key = heapKey[heapCount];
            int i = 0;
            while (true)
            {
                int c = 2 * i + 1;
                if (c >= heapCount) break;
                if (c + 1 < heapCount && heapKey[c + 1] < heapKey[c]) c++;
                if (heapKey[c] >= key) break;
                heapNode[i] = heapNode[c]; heapKey[i] = heapKey[c];
                i = c;
            }
            heapNode[i] = node; heapKey[i] = key;
        }
        return top;
    }
}
