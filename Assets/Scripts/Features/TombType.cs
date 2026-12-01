using UnityEngine;

// A tomb: a small burial site, 1 x 2 tiles. Only ever a filler, so it can turn up on land or in the sea.
[CreateAssetMenu(fileName = "Tomb", menuName = "World/Point of Interest/Tomb")]
public class TombType : PointOfInterestType
{
    public override void ApplyDefaults() { Setup("Tomb", new Color(0.78f, 0.74f, 0.86f), new Vector2Int(1, 2), new Vector2Int(1, 2), 0, 0, 0, 1f); }
}
