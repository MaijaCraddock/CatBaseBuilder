using Unity.Collections;
using UnityEngine;

// What every tile is, for movement: a terrain class and the biome. Two bytes per tile for the whole world, shared by every robot. A robot's own
// speeds then live in a tiny table (MovementProfile), and the search jobs look the cost of a tile up from its class and biome instead of reading a
// 4 MB cost array per kind of robot.
//
// The classes are the terrains robots care about. Mountain is both the Mountain terrain and any tile at or above HighMountainStart of the way up
// between the mountain line and the highest peak (the Alpine and Peaks tiers of the default biome table, snow caps included); the foothills below
// are walkable hill country.
public class TileClassMap : System.IDisposable
{
    public const byte Water = 0, Grass = 1, Wood = 2, Sand = 3, Snow = 4, Foothills = 5, Mountain = 6;
    public const int Count = 7;
    public const float HighMountainStart = 0.25f;

    public NativeArray<byte> cls;                    // one of the classes above, per tile
    public NativeArray<byte> biome;                  // the BiomeTable id, per tile
    public int resolution;
    public float worldStamp;                         // TileMap.TerrainMilliseconds of the world this was built for

    public static string NameOf(int c)
    {
        switch (c) { case Water: return "water"; case Grass: return "grass"; case Wood: return "wood"; case Sand: return "sand"; case Snow: return "snow"; case Foothills: return "foothills"; default: return "mountain"; }
    }

    public static TileClassMap Build(TileMap map)
    {
        int res = map.Resolution, n = res * res;
        var result = new TileClassMap
        {
            resolution = res,
            worldStamp = map.TerrainMilliseconds,
            cls = new NativeArray<byte>(n, Allocator.Persistent),
            biome = new NativeArray<byte>(n, Allocator.Persistent)
        };
        byte[] terrain = map.Terrain, biomes = map.Biome;
        float[] height = map.Height;
        float line = map.MountainLevel;
        float top = map.SeaLevel + map.LandHeightRange;
        float highMountain = line + HighMountainStart * Mathf.Max(top - line, 1e-4f);
        for (int i = 0; i < n; i++)
        {
            var t = (TileTerrainType)terrain[i];
            byte c;
            if (t == TileTerrainType.Water) c = Water;
            else if (t == TileTerrainType.Mountain || height[i] >= highMountain) c = Mountain;       // includes snow capped peaks
            else if (t == TileTerrainType.Sand) c = Sand;
            else if (t == TileTerrainType.Wood) c = Wood;
            else if (t == TileTerrainType.Snow) c = Snow;
            else c = height[i] >= line ? Foothills : Grass;                                          // grass, and the foothills above the mountain line
            result.cls[i] = c;
            result.biome[i] = biomes[i];
        }
        return result;
    }

    public void Dispose()
    {
        if (cls.IsCreated) cls.Dispose();
        if (biome.IsCreated) biome.Dispose();
    }
}
