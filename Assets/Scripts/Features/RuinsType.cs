using UnityEngine;

// Ruins: a collapsed settlement, between 4 x 4 and 8 x 8 tiles. Only ever a filler.
[CreateAssetMenu(fileName = "Ruins", menuName = "World/Point of Interest/Ruins")]
public class RuinsType : PointOfInterestType
{
    public override void ApplyDefaults() { Setup("Ruins", new Color(0.72f, 0.45f, 0.30f), new Vector2Int(4, 4), new Vector2Int(8, 8), 0, 0, 0, 1f); }
}
