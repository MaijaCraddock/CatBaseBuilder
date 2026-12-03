using System.Collections.Generic;
using UnityEngine;

// Which terrain a resource may sit on (bit = 1 << TileTerrainType).
[System.Flags]
public enum TerrainMask { Water = 1, Grass = 2, Wood = 4, Mountain = 8, Sand = 16, Snow = 32 }

// The resources of the world (trees, minerals ...): objects that sit on top of the terrain, each tile holding at most one,
// with an amount. Like the BiomeTable it is data: add or retune a resource by editing the asset (Assets/Data/ResourceTable.asset).
//
// For every land tile the resources are tried from the top and the first that fits wins, so put the rare ones first. A resource
// fits a tile when the terrain is allowed, the elevation (feet above sea level) is in range, and its own noise field is at
// least `threshold` there. The noise gives veins and clumps, so a higher threshold means rarer and smaller deposits; the amount
// grows from amountMin where the noise just passes the threshold to amountMax where it peaks.
[CreateAssetMenu(fileName = "ResourceTable", menuName = "World/Resource Table")]
public class ResourceTable : ScriptableObject
{
    public enum Kind { Tree, Mineral, Liquid }

    [System.Serializable]
    public class ResourceDef
    {
        public string name = "Resource";
        [Tooltip("What robots (and the stock) call this resource. Several entries can share one: Tree and Scattered Tree are both \"Wood\" to a robot, they only differ in where they grow and how much they hold. Empty = the name.")]
        public string group = "";
        public string RobotName { get { return string.IsNullOrEmpty(group) ? name : group; } }
        public Kind kind = Kind.Mineral;
        [Tooltip("Off = the player cannot gather or spend it (robots never go for it, it is not in the stock). Barbarian gatherers still use it: like trees, but never below half of what the tile held at the start. It regrows the way trees do. Oasis is like this.")]
        public bool consumable = true;
        public Color color = Color.white;
        [Tooltip("Draw the letter below on this resource's tiles (in its color, over the terrain color) when zoomed in close. Off for trees: a letter on every forest tile would drown the map.")]
        public bool showGlyph = true;
        [Tooltip("The letter drawn for this resource (the first character is used).")]
        public string glyph = "?";
        public TerrainMask terrains = TerrainMask.Mountain;
        [Tooltip("Lowest and highest elevation in feet above sea level.")]
        public float minFeet = 0f;
        public float maxFeet = 6000f;
        [Tooltip("Size of the clumps: noise features across the board. Higher = smaller, more scattered deposits.")]
        [Range(2f, 200f)] public float noiseScale = 40f;
        [Tooltip("0..1. The noise field must be at least this to hold the resource: 0 = everywhere it is allowed, 0.8 = rare.")]
        [Range(0f, 1f)] public float threshold = 0.6f;
        [Tooltip("Only in these biomes (names from the BiomeTable, e.g. Desert). Empty = any biome the terrain allows.")]
        public List<string> biomes = new List<string>();
        [Tooltip("Share of the qualifying tiles that actually get the resource, picked tile by tile (not in clumps). 1 = all of them, 0.5 = every other tile on average: use it to thin a resource out without changing where it is.")]
        [Range(0f, 1f)] public float density = 1f;
        public int amountMin = 50;
        public int amountMax = 500;
        [Tooltip("A tile holding at least this much shows the capital letter, below it the lowercase letter (the letter follows the amount as it is consumed or replenished).")]
        public int largeAmount = 275;
    }

    public List<ResourceDef> resources = new List<ResourceDef>();

    public const int MaxResources = 120;                       // feature ids are bytes: 1..120 resources, 128.. points of interest

    public static ResourceTable CreateDefault()
    {
        var t = CreateInstance<ResourceTable>();
        t.name = "Default Resource Table";
        const TerrainMask Rock = TerrainMask.Mountain | TerrainMask.Snow;
        t.resources = new List<ResourceDef>
        {
            // Special desert resources first: the first entry that fits a tile wins, and copper would otherwise take the sand
            Liquid("Oasis", '\u2248', new Color(0.25f, 0.60f, 1.00f), TerrainMask.Sand, 0f, 3000f, 34f, 0.94f, 100, 600, "Desert"),
            Liquid("Oil",   'O',      new Color(0.20f, 0.12f, 0.25f), TerrainMask.Sand, 0f, 3500f, 20f, 0.92f, 300, 3000, "Desert"),
            // minerals (the rarest first), then trees
            Mineral("Gold",   'G', new Color(1.00f, 0.84f, 0.10f), Rock,                                       3200f, 6000f, 70f, 0.89f, 20, 200),
            Mineral("Iron",   'I', new Color(0.62f, 0.30f, 0.20f), Rock | TerrainMask.Grass,                    2300f, 6000f, 38f, 0.86f, 100, 1000),
            Mineral("Copper", 'C', new Color(0.85f, 0.52f, 0.25f), Rock | TerrainMask.Grass | TerrainMask.Sand, 600f,  4000f, 45f, 0.90f, 80, 700),
            Mineral("Coal",   'K', new Color(0.12f, 0.12f, 0.14f), Rock | TerrainMask.Grass | TerrainMask.Wood, 100f,  3200f, 27f, 0.88f, 100, 900),
            Mineral("Stone",  'S', new Color(0.68f, 0.68f, 0.70f), TerrainMask.Mountain,                        0f,    6000f, 50f, 0.54f, 200, 2000),
            Tree("Tree",           't', new Color(0.35f, 0.80f, 0.30f), TerrainMask.Wood,  40f, 0f,    0.5f, 40, 120),
            Tree("Scattered Tree", 't', new Color(0.10f, 0.42f, 0.14f), TerrainMask.Grass, 45f, 0.87f, 0.5f, 10, 40),
        };
        return t;
    }

    static ResourceDef Mineral(string name, char glyph, Color color, TerrainMask terrains, float minFeet, float maxFeet, float scale, float threshold, int amountMin, int amountMax)
    {
        return new ResourceDef { name = name, kind = Kind.Mineral, color = color, showGlyph = true, glyph = glyph.ToString(), terrains = terrains,
            minFeet = minFeet, maxFeet = maxFeet, noiseScale = scale, threshold = threshold, amountMin = amountMin, amountMax = amountMax, largeAmount = (amountMin + amountMax) / 2 };
    }

    // oil, water: resources that sit in particular biomes
    static ResourceDef Liquid(string name, char glyph, Color color, TerrainMask terrains, float minFeet, float maxFeet, float scale, float threshold, int amountMin, int amountMax, params string[] biomes)
    {
        var def = Mineral(name, glyph, color, terrains, minFeet, maxFeet, scale, threshold, amountMin, amountMax);
        def.kind = Kind.Liquid;
        def.consumable = name != "Oasis";
        def.biomes = new List<string>(biomes);
        return def;
    }

    static ResourceDef Tree(string name, char glyph, Color color, TerrainMask terrains, float scale, float threshold, float density, int amountMin, int amountMax)
    {
        return new ResourceDef { name = name, group = "Wood", kind = Kind.Tree, color = color, showGlyph = true, glyph = glyph.ToString(), terrains = terrains, density = density,
            minFeet = 0f, maxFeet = 6000f, noiseScale = scale, threshold = threshold, amountMin = amountMin, amountMax = amountMax, largeAmount = (amountMin + amountMax) / 2 };
    }
    void OnValidate()
    {
        if (resources.Count > MaxResources) resources.RemoveRange(MaxResources, resources.Count - MaxResources);
    }
}
