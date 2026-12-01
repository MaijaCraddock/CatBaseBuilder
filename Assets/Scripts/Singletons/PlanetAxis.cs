using UnityEngine;

// The world's pole and equator, shared by anything that needs them (tectonics, climate, visualization).
// The pole is a point on the board. The axis runs from the pole through the center of the board, and the
// equator is the straight line perpendicular to that axis, a fixed distance from the pole.
// All positions are in diagram space (0..worldSize on both axes).
public class PlanetAxis : MonoBehaviour
{
    [Header("Pole placement")]
    [Tooltip("Radius of the circle (centered on the board) whose corner arcs the pole is placed on, as a fraction of the world size. Above 0.5 the circle is cut off by the board edges, leaving only its corner arcs.")]
    public float poleCircleRadiusFraction = 0.485f;
    [Tooltip("Each corner arc spans this many degrees to either side of its diagonal. The rest of the circle (towards the north/east/south/west edges) is cut off.")]
    [Range(1f, 45f)] public float cornerArcHalfAngle = 30f;

    [Header("Equator")]
    [Tooltip("Distance from the pole to the equator, along the axis, as a fraction of the world size.")]
    public float equatorDistanceFraction = 0.95f;

    public static PlanetAxis Instance { get; private set; }

    void Awake() { Instance = this; }

    float Size => WorldSettings.Instance.worldSize;

    [System.NonSerialized] Vector2 pole;
    [System.NonSerialized] bool poleGenerated;

    // the pole's position on the board. Re-rolled by GeneratePole (once per world).
    public Vector2 Pole
    {
        get { if (!poleGenerated) GeneratePole(); return pole; }
    }

    // Picks a random point on the corner arcs of the circle: one of the four diagonals, then an angle within
    // cornerArcHalfAngle of it. Points that fall outside the board (radius above half the world size) are re-rolled.
    // Uses UnityEngine.Random, so the same seed gives the same pole.
    public void GeneratePole()
    {
        float size = Size;
        Vector2 center = new Vector2(size, size) * 0.5f;
        float radius = poleCircleRadiusFraction * size;

        Vector2 p = center;
        for (int attempt = 0; attempt < 64; attempt++)
        {
            float diagonal = 45f + 90f * Random.Range(0, 4);
            float angle = (diagonal + Random.Range(-cornerArcHalfAngle, cornerArcHalfAngle)) * Mathf.Deg2Rad;
            p = center + new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
            if (p.x >= 0f && p.x <= size && p.y >= 0f && p.y <= size) break;
        }
        pole = new Vector2(Mathf.Clamp(p.x, 0f, size), Mathf.Clamp(p.y, 0f, size));   // only matters if every attempt missed
        poleGenerated = true;
    }

    // unit vector from the pole towards the center of the board (the pole's axis)
    public Vector2 AxisDirection
    {
        get
        {
            Vector2 toCenter = new Vector2(Size, Size) * 0.5f - Pole;
            return toCenter.sqrMagnitude > 1e-8f ? toCenter.normalized : Vector2.down;
        }
    }

    public float EquatorDistance => equatorDistanceFraction * Size;

    // the point of the equator closest to the pole
    public Vector2 EquatorPoint => Pole + AxisDirection * EquatorDistance;

    // unit direction the equator line runs along (perpendicular to the axis)
    public Vector2 EquatorDirection
    {
        get { Vector2 a = AxisDirection; return new Vector2(-a.y, a.x); }
    }

    // the equator clipped to the board. False if it misses the board entirely.
    public bool TryGetEquatorSegment(out Vector2 start, out Vector2 end)
    {
        Vector2 o = EquatorPoint, d = EquatorDirection;
        float tMin = float.NegativeInfinity, tMax = float.PositiveInfinity;
        for (int axis = 0; axis < 2; axis++)
        {
            if (Mathf.Abs(d[axis]) < 1e-6f)
            {
                if (o[axis] < 0f || o[axis] > Size) { start = end = o; return false; }
                continue;
            }
            float t0 = (0f - o[axis]) / d[axis], t1 = (Size - o[axis]) / d[axis];
            tMin = Mathf.Max(tMin, Mathf.Min(t0, t1));
            tMax = Mathf.Min(tMax, Mathf.Max(t0, t1));
        }
        start = o + d * tMin;
        end = o + d * tMax;
        return tMin <= tMax;
    }
}
