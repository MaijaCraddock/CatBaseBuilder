using UnityEngine;

// How one kind of robot moves: the cost of entering a tile of each terrain class, times a factor for the biome (1 = normal travel, 0.5 = twice as
// fast through that biome, 2 = half as fast). 1 cost unit is the time a plain grass tile takes at the robot's base speed.
//
// A profile is about movement only. Fuel is separate: the robot burns (cost * its fuel ratio) per step, so an efficient robot (ratio below 1) and a
// thirsty one (above 1) share the same routes and the same cached distance field. Key identifies a profile by its numbers (not its name or any
// other part of the robot design), so designs that move alike share one cache entry (ProfileCache).
public class MovementProfile
{
    public readonly float[] terrain = new float[TileClassMap.Count];       // cost per terrain class, infinity = cannot enter
    public readonly float[] biomeFactor = new float[256];                  // cost multiplier per biome id
    public float MinCost { get; private set; }                             // the cheapest tile there is: the A* heuristic may not assume less
    public ulong Key { get; private set; }                                 // identifies the profile in the cache (BaseKey, mixed with the contested cells if any)
    public ulong BaseKey { get; private set; }                             // the numbers of the movement alone
    public string Name { get; private set; }
    // the cells (region ids, sorted) this robot keeps out of because a barbarian is known to be in them; null = it does not avoid contested land
    public int[] ContestedCells { get; private set; }
    public bool AvoidsContested { get { return ContestedCells != null; } }

    // the same movement, avoiding these cells: a separate profile with a separate key, so it gets its own cached field
    public MovementProfile WithContested(int[] sortedCells)
    {
        var p = new MovementProfile { Name = Name + " (avoids contested land)", MinCost = MinCost, BaseKey = BaseKey, ContestedCells = sortedCells };
        System.Array.Copy(terrain, p.terrain, terrain.Length);
        System.Array.Copy(biomeFactor, p.biomeFactor, biomeFactor.Length);
        ulong h = Mix(BaseKey ^ 0x9E3779B97F4A7C15UL, sortedCells.Length);
        foreach (int c in sortedCells) h = Mix(h, c);
        p.Key = h;
        return p;
    }

    public static MovementProfile Create(RobotTraversal t, BiomeTable biomes)
    {
        var p = new MovementProfile { Name = t.name };
        p.terrain[TileClassMap.Water] = t.canCrossWater ? t.waterCost : float.PositiveInfinity;
        p.terrain[TileClassMap.Grass] = t.grass;
        p.terrain[TileClassMap.Wood] = t.wood;
        p.terrain[TileClassMap.Sand] = t.sand;
        p.terrain[TileClassMap.Snow] = t.snow;
        p.terrain[TileClassMap.Foothills] = t.foothills;
        p.terrain[TileClassMap.Mountain] = t.canCrossMountains ? t.mountainCost : float.PositiveInfinity;
        for (int i = 0; i < 256; i++) p.biomeFactor[i] = 1f;
        float minFactor = 1f;
        if (t.biomeSpeeds != null && biomes != null)
            foreach (RobotTraversal.BiomeSpeed bs in t.biomeSpeeds)
                for (int b = 0; b < biomes.Count; b++)
                    if (string.Equals(biomes.biomes[b].name, bs.biome, System.StringComparison.OrdinalIgnoreCase))
                    {
                        p.biomeFactor[b] = 1f / Mathf.Max(bs.speed, 0.05f);
                        minFactor = Mathf.Min(minFactor, p.biomeFactor[b]);
                    }
        float minTerrain = float.PositiveInfinity;
        foreach (float c in p.terrain) if (!float.IsPositiveInfinity(c)) minTerrain = Mathf.Min(minTerrain, c);
        p.MinCost = Mathf.Max(minTerrain * minFactor, 0.01f);

        // the key: FNV-1a over the numbers that decide a route
        ulong h = 14695981039346656037UL;
        foreach (float c in p.terrain) h = Mix(h, System.BitConverter.SingleToInt32Bits(c));
        int used = biomes != null ? biomes.Count : 0;
        for (int b = 0; b < used; b++) h = Mix(h, System.BitConverter.SingleToInt32Bits(p.biomeFactor[b]));
        p.Key = h; p.BaseKey = h;
        return p;
    }

    static ulong Mix(ulong h, int value)
    {
        for (int k = 0; k < 4; k++) { h ^= (uint)(value >> (8 * k)) & 0xFFu; h *= 1099511628211UL; }
        return h;
    }

    // cost of entering a tile, infinity if the robot cannot
    public float CostOf(TileClassMap classes, int tile)
    {
        float c = terrain[classes.cls[tile]];
        return float.IsPositiveInfinity(c) ? c : c * biomeFactor[classes.biome[tile]];
    }

    // the whole map as a plain array (for the reference A* in tests; the game itself never builds this)
    public float[] ToCostArray(TileClassMap classes)
    {
        var cost = new float[classes.cls.Length];
        for (int i = 0; i < cost.Length; i++) cost[i] = CostOf(classes, i);
        return cost;
    }
}
