using System.Collections.Generic;
using UnityEngine;

// The biomes of the world and the rules that pick one for a land tile. It replaces the if / else chain that used to be hard
// coded in the climate job, so biomes can be added, tuned or made rare by editing data. TileMap uses an asset of this type
// (Assets/Data/BiomeTable.asset) and falls back to CreateDefault() if none is assigned.
//
// How a tile gets its biome: the rules are tried from the top, and the first rule whose conditions all hold names the biome. The
// conditions are ranges of the tile's temperature and rainfall (both 0..1) and whether it is on mountain height. If no rule
// matches, fallbackBiome is used. Water tiles are always biome 0 (the ocean); the rules never see them.
//
// A biome decides what its tiles look like: a base terrain, patches of trees (treeDensity), and an optional snow line.
// The ids are the positions in the biomes list. Keep biome 0 as the ocean.
[CreateAssetMenu(fileName = "BiomeTable", menuName = "World/Biome Table")]
public class BiomeTable : ScriptableObject
{
    public enum MountainMode { Any, OnlyMountain, NeverMountain }

    [System.Serializable]
    public class BiomeDef
    {
        public string name = "Biome";
        [Tooltip("Color in the biome layer of the tile view, and for the region in the zoomed out view.")]
        public Color color = Color.gray;
        [Tooltip("What the tiles of this biome are (except where trees grow, or above the snow line).")]
        public TileTerrainType terrain = TileTerrainType.Grass;
        [Tooltip("Share of the area covered by patches of trees (0 = none, 1 = all of it). The patches come from noise, so they are clumps and clearings.")]
        [Range(0f, 1f)] public float treeDensity = 0f;
        [Tooltip("Where the temperature is below this the tiles are the cold terrain instead, a snow line. 0 = never.")]
        [Range(0f, 1f)] public float coldBelowTemperature = 0f;
        public TileTerrainType coldTerrain = TileTerrainType.Snow;
    }

    [System.Serializable]
    public class Rule
    {
        [Tooltip("Free text, only for reading.")]
        public string note = "";
        [Tooltip("Index in the biomes list.")]
        public int biome = 0;
        [Tooltip("The tile's temperature must be at least this...")]
        [Range(0f, 1f)] public float temperatureMin = 0f;
        [Tooltip("... and below this (a value of 1 includes 1).")]
        [Range(0f, 1f)] public float temperatureMax = 1f;
        [Tooltip("The tile's rainfall must be at least this...")]
        [Range(0f, 1f)] public float rainfallMin = 0f;
        [Tooltip("... and below this (a value of 1 includes 1).")]
        [Range(0f, 1f)] public float rainfallMax = 1f;
        [Tooltip("Whether the rule applies to tiles on mountain height (the highest share of the land), off it, or both.")]
        public MountainMode mountain = MountainMode.Any;
        [Tooltip("How far up a mountain, from 0 at the mountain line to 1 at the highest peak of the world. Tiles off the mountains count as 0.")]
        [Range(0f, 1f)] public float mountainElevationMin = 0f;
        [Range(0f, 1f)] public float mountainElevationMax = 1f;
    }

    public List<BiomeDef> biomes = new List<BiomeDef>();
    [Tooltip("Tried from the top, the first rule that fits wins.")]
    public List<Rule> rules = new List<Rule>();
    [Tooltip("The biome for a land tile that no rule fits.")]
    public int fallbackBiome = 6;

    public const int OceanBiome = 0;

    public int Count { get { return biomes.Count; } }

    public Color32 ColorOf(int id)
    {
        return id >= 0 && id < biomes.Count ? (Color32)biomes[id].color : (Color32)Color.magenta;       // magenta: an id with no biome
    }

    public string NameOf(int id)
    {
        return id >= 0 && id < biomes.Count ? biomes[id].name : "?";
    }

    // The table the world has always used: ten biomes picked by temperature and rainfall, with mountains on top. Building the
    // default in code means a world made with no asset assigned is the same as one made with the asset.
    public static BiomeTable CreateDefault()
    {
        var t = CreateInstance<BiomeTable>();
        t.name = "Default Biome Table";
        t.biomes = new List<BiomeDef>
        {
            Def("Ocean",           new Color(0.10f, 0.30f, 0.65f), TileTerrainType.Water, 0f),
            Def("Polar",           new Color(0.92f, 0.95f, 1.00f), TileTerrainType.Snow,  0f),
            Def("Tundra",          new Color(0.72f, 0.70f, 0.60f), TileTerrainType.Grass, 0.02f),
            Def("Taiga",           new Color(0.14f, 0.38f, 0.44f), TileTerrainType.Grass, 0.65f),
            Def("TemperateForest", new Color(0.30f, 0.62f, 0.18f), TileTerrainType.Grass, 0.75f),
            Def("Rainforest",      new Color(0.00f, 0.30f, 0.16f), TileTerrainType.Grass, 0.92f),
            Def("Grassland",       new Color(0.62f, 0.78f, 0.34f), TileTerrainType.Grass, 0.04f),
            Def("Savanna",         new Color(0.80f, 0.72f, 0.30f), TileTerrainType.Grass, 0.12f),
            Def("Desert",          new Color(0.92f, 0.82f, 0.52f), TileTerrainType.Sand,  0f),
            Def("Alpine",          new Color(0.50f, 0.48f, 0.46f), TileTerrainType.Mountain, 0f),
            Def("Foothills",       new Color(0.45f, 0.55f, 0.32f), TileTerrainType.Grass, 0.35f),
            Def("Peaks",           new Color(0.68f, 0.72f, 0.92f), TileTerrainType.Mountain, 0f),
        };
        t.biomes[9].coldBelowTemperature = 0.22f;                  // the snow line: cold mountains are snow
        t.biomes[9].coldTerrain = TileTerrainType.Snow;
        t.biomes[11].coldBelowTemperature = 0.5f;                  // the summits keep snow in all but the hottest climates
        t.biomes[11].coldTerrain = TileTerrainType.Snow;

        const int Polar = 1, Tundra = 2, Taiga = 3, TemperateForest = 4, Rainforest = 5, Grassland = 6, Savanna = 7, Desert = 8, Alpine = 9, Foothills = 10, Peaks = 11;
        t.fallbackBiome = Grassland;
        t.rules = new List<Rule>
        {
            R("Summits, whatever the climate",         Peaks,           0f,    1f,    0f,    1f,    MountainMode.OnlyMountain, 0.65f, 1f),
            R("High mountains",                        Alpine,          0f,    1f,    0f,    1f,    MountainMode.OnlyMountain, 0.25f, 0.65f),
            R("Foothills, the lowest slopes",          Foothills,       0f,    1f,    0f,    1f,    MountainMode.OnlyMountain, 0f, 0.25f),
            R("Polar: the coldest",                    Polar,           0f,    0.09f, 0f,    1f),
            R("Cold and dry",                          Tundra,          0.09f, 0.30f, 0f,    0.20f),
            R("Cold and wet",                          Taiga,           0.09f, 0.30f, 0.20f, 1f),
            R("Temperate and very dry",                Desert,          0.30f, 0.66f, 0f,    0.16f),
            R("Temperate and dry",                     Grassland,       0.30f, 0.66f, 0.16f, 0.36f),
            R("Temperate and wet",                     TemperateForest, 0.30f, 0.66f, 0.36f, 1f),
            R("Hot and dry",                           Desert,          0.66f, 1f,    0f,    0.25f),
            R("Hot and seasonal",                      Savanna,         0.66f, 1f,    0.25f, 0.46f),
            R("Warm and wet",                          TemperateForest, 0.66f, 0.72f, 0.46f, 1f),
            R("Hot and wet",                           Rainforest,      0.72f, 1f,    0.46f, 1f),
        };
        return t;
    }

    static BiomeDef Def(string name, Color color, TileTerrainType terrain, float treeDensity)
    {
        return new BiomeDef { name = name, color = color, terrain = terrain, treeDensity = treeDensity };
    }

    static Rule R(string note, int biome, float tMin, float tMax, float rMin, float rMax, MountainMode mountain = MountainMode.Any, float eMin = 0f, float eMax = 1f)
    {
        return new Rule { note = note, biome = biome, temperatureMin = tMin, temperatureMax = tMax, rainfallMin = rMin, rainfallMax = rMax, mountain = mountain, mountainElevationMin = eMin, mountainElevationMax = eMax };
    }

    void OnValidate()
    {
        for (int i = 0; i < rules.Count; i++) rules[i].biome = Mathf.Clamp(rules[i].biome, 0, Mathf.Max(biomes.Count - 1, 0));
        fallbackBiome = Mathf.Clamp(fallbackBiome, 1, Mathf.Max(biomes.Count - 1, 1));
        if (biomes.Count > 255) biomes.RemoveRange(255, biomes.Count - 255);                       // ids are stored in a byte
    }
}
