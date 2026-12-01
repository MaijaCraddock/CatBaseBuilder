using UnityEngine;

// A dungeon: a single entrance tile that opens an underground map. One per continent and one in the ocean.
// The underground map itself is not built yet; it will occupy up to maxUndergroundCells Voronoi cells around the entrance.
[CreateAssetMenu(fileName = "Dungeon", menuName = "World/Point of Interest/Dungeon")]
public class DungeonType : PointOfInterestType
{
    [Tooltip("The underground map will cover up to this many Voronoi cells (not used yet).")]
    [Min(1)] public int maxUndergroundCells = 3;

    public override void ApplyDefaults() { Setup("Dungeon", new Color(0.55f, 0.10f, 0.45f), Vector2Int.one, Vector2Int.one, 1, 1, 1, 0f); }

    public override string Describe(PointOfInterest poi)
    {
        return "Dungeon entrance (underground up to " + maxUndergroundCells + " regions)";
    }
}
