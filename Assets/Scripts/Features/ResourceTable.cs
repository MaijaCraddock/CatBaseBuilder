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
    public enum Kind { Tree, Mineral }

    [System.Serializable]
    public class ResourceDef
    {
        public string name = "Resource";
        public Kind kind = Kind.Mineral;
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
            // minerals first (the rarest at the top), then trees
            Mineral("Gold",   'G', new Color(1.00f, 0.84f, 0.10f), Rock,                                       3200f, 6000f, 70f, 0.85f, 20, 200),
            Mineral("Iron",   'I', new Color(0.62f, 0.30f, 0.20f), Rock | TerrainMask.Grass,                    2300f, 6000f, 38f, 0.78f, 100, 1000),
            Mineral("Copper", 'C', new Color(0.85f, 0.52f, 0.25f), Rock | TerrainMask.Grass | TerrainMask.Sand, 600f,  4000f, 45f, 0.82f, 80, 700),
            Mineral("Coal",   'K', new Color(0.12f, 0.12f, 0.14f), Rock | TerrainMask.Grass | TerrainMask.Wood, 100f,  3200f, 34f, 0.80f, 100, 900),
            Mineral("Stone",  'S', new Color(0.68f, 0.68f, 0.70f), TerrainMask.Mountain,                        0f,    6000f, 50f, 0.45f, 200, 2000),
            Tree("Tree",           TerrainMask.Wood,  40f, 0f,    40, 120),
            Tree("Scattered Tree", TerrainMask.Grass, 45f, 0.78f, 10, 40),
        };
        return t;
    }

    static ResourceDef Mineral(string name, char glyph, Color color, TerrainMask terrains, float minFeet, float maxFeet, float scale, float threshold, int amountMin, int amountMax)
    {
        return new ResourceDef { name = name, kind = Kind.Mineral, color = color, showGlyph = true, glyph = glyph.ToString(), terrains = terrains,
            minFeet = minFeet, maxFeet = maxFeet, noiseScale = scale, threshold = threshold, amountMin = amountMin, amountMax = amountMax, largeAmount = (amountMin + amountMax) / 2 };
    }

    static ResourceDef Tree(string name, TerrainMask terrains, float scale, float threshold, int amountMin, int amountMax)
    {
        return new ResourceDef { name = name, kind = Kind.Tree, color = new Color(0.10f, 0.35f, 0.12f), showGlyph = false, glyph = "T", terrains = terrains,
            minFeet = 0f, maxFeet = 6000f, noiseScale = scale, threshold = threshold, amountMin = amountMin, amountMax = amountMax, largeAmount = (amountMin + amountMax) / 2 };
    }

    void OnValidate()
    {
        if (resources.Count > MaxResources) resources.RemoveRange(MaxResources, resources.Count - MaxResources);
    }
}
