using UnityEngine;

// An archive: a library of old knowledge, from 2 x 3 up to 4 x 5 tiles. One or two on every continent.
[CreateAssetMenu(fileName = "Archive", menuName = "World/Point of Interest/Archive")]
public class ArchiveType : PointOfInterestType
{
    public override void ApplyDefaults() { Setup("Archive", new Color(0.20f, 0.75f, 0.85f), new Vector2Int(2, 3), new Vector2Int(4, 5), 1, 2, 0, 0f); }
}
