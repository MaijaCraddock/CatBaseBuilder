using System.Collections.Generic;
using UnityEngine;

// A kind of point of interest (tomb, ruins, dungeon, archive ...). Each kind is a ScriptableObject asset, so its size, color and
// how many of it a world gets are data; a subclass adds whatever else that kind needs (a dungeon, for example, will own an
// underground map later). To add a kind: subclass this, add a [CreateAssetMenu], create the asset and put it in
// TileMap.pointOfInterestTypes. The placer (PointOfInterestPlacer) only knows this base class.
//
// How many are placed (the world is split into grid x grid cells, one point of interest per cell):
//  - perContinentMin..Max of this kind on EVERY continent (placed on that continent's land),
//  - inOceanCount of this kind in the ocean (only on water tiles),
//  - every cell that is left over gets a kind picked by fillerWeight (0 = never a filler). Fillers may land on land or water.
public abstract class PointOfInterestType : ScriptableObject
{
    [Header("Look")]
    public string displayName = "Point of interest";
    [Tooltip("Color of its tiles and of its map marker.")]
    public Color color = Color.white;

    [Header("Footprint (tiles)")]
    [Tooltip("Smallest width and height. The size is rolled between min and max for every placement.")]
    public Vector2Int minSize = Vector2Int.one;
    public Vector2Int maxSize = Vector2Int.one;
    [Tooltip("The footprint may be turned a quarter turn (swapping width and height).")]
    public bool canRotate = true;

    [Header("How many")]
    [Min(0)] public int perContinentMin = 0;
    [Min(0)] public int perContinentMax = 0;
    [Min(0)] public int inOceanCount = 0;
    [Tooltip("Weight when a cell has no required kind and is filled by a random one. 0 = never a filler.")]
    [Min(0f)] public float fillerWeight = 0f;

    // the footprint of one placement (uses UnityEngine.Random, so a seed gives the same world)
    public virtual Vector2Int RollSize()
    {
        int w = Random.Range(minSize.x, Mathf.Max(minSize.x, maxSize.x) + 1);
        int h = Random.Range(minSize.y, Mathf.Max(minSize.y, maxSize.y) + 1);
        if (canRotate && Random.value < 0.5f) return new Vector2Int(h, w);
        return new Vector2Int(w, h);
    }

    // called once for every placed instance, after its tiles are stamped
    public virtual void OnPlaced(PointOfInterest poi) { }

    // one line for the tile inspector
    public virtual string Describe(PointOfInterest poi)
    {
        return displayName + " (" + poi.width + "x" + poi.height + ")";
    }

    // the values of the built-in kind (also what a newly created asset starts with)
    public abstract void ApplyDefaults();
    void Reset() { ApplyDefaults(); }

    protected void Setup(string name, Color c, Vector2Int min, Vector2Int max, int perMin, int perMax, int ocean, float filler)
    {
        displayName = name; color = c; minSize = min; maxSize = max;
        perContinentMin = perMin; perContinentMax = perMax; inOceanCount = ocean; fillerWeight = filler;
    }

    // The built-in kinds, used when TileMap has none assigned (and to create the assets in Assets/Data/PointsOfInterest).
    public static List<PointOfInterestType> CreateDefaults()
    {
        var list = new List<PointOfInterestType> { CreateInstance<TombType>(), CreateInstance<RuinsType>(), CreateInstance<DungeonType>(), CreateInstance<ArchiveType>() };
        foreach (PointOfInterestType t in list) t.ApplyDefaults();
        return list;
    }
}

// One placed point of interest.
public class PointOfInterest
{
    public PointOfInterestType type;
    public int typeIndex;                // index in TileMap.pointOfInterestTypes (its feature id is TileMap.PoiFeatureBase + typeIndex)
    public int x, y;                     // bottom left tile
    public int width, height;            // footprint in tiles
    public int gridCell;                 // which cell of the placement grid it belongs to
    public int continentId = -1;         // continent it stands on, -1 = none (ocean, or land of oceanic crust)
    public bool inOcean;                 // its center tile is water
    public bool Contains(int tx, int ty) { return tx >= x && tx < x + width && ty >= y && ty < y + height; }
    public Vector2Int Center { get { return new Vector2Int(x + width / 2, y + height / 2); } }
}
