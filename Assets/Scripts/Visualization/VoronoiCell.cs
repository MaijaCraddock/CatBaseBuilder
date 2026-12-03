using System.Collections.Generic;
using UnityEngine;

// Sits on every cell object. It carries the cell's data, so anything attached to the same object
// (a noise component, interaction, spawning) can read it without going back to the diagram.
public class VoronoiCell : MonoBehaviour
{
    public int cellId;
    public Vector2 site;                 // the site, in diagram space. This object's origin sits on it
    public uint seed;                    // stable per-cell seed, for this cell's own noise
    public Color color;
    public int plateId = -1;             // tectonic plate this cell belongs to, -1 = none
    public Color plateColor = Color.gray;
    public Vector2[] corners;            // the cell's corners relative to this object, counter clockwise
                                         // (clipped to the play area)

    [System.NonSerialized] public Face face;   // the diagram face, for adjacency (walk incidentEdge / twin)

    public Vector2 plateVelocity;        // movement vector of this cell's plate (set by Tectonics)
    public float tectonicHeight;         // height produced by plate boundaries: + convergence (uplift), - divergence (rift), 0 = none
    public float fossilHeight;           // 0..1, strength of an old collision belt (fossil suture) at this cell, set by Tectonics
    public float area;                   // area of the (clipped) cell polygon
    public int tileCount;                // how many tiles of the TileMap this region owns (set by TileMap)
    public bool isStrait;                // a channel cut where two continents touch (forced ocean by Heightmap)
    public bool isPerimeter;             // the cell touches the edge of the board: always ocean
    public int continentId = -1;         // continent this cell's plate belongs to, -1 = oceanic crust
    public bool isContinental;           // the cell's plate has continental crust
    public float height;                 // final height (set by Heightmap), compare against Heightmap.SeaLevel
    public bool isLand;                  // above sea level and not perimeter
    public int landmassId = -1;          // connected land component this cell is in, -1 = ocean
    Color crustColor = Color.gray;       // crust view: continental or oceanic
    Color heightColor = Color.gray;      // heightmap view: ocean depth / land elevation
    Color tileColor = Color.gray;        // tiles view, zoomed far out: this region's dominant value of the shown tile layer
    bool fogged;                         // fog of war: the region shows flat fogColor instead of its tile color (see FogOfWar)
    Color fogColor = Color.gray;
    Color boundaryColor = Color.gray;    // what the tectonic boundary view shows: neutral lerped towards orange / navy by tectonicHeight

    MaterialPropertyBlock block;
    LineRenderer arrow;
    LineRenderer dot;
    static Material arrowMaterial;

    public void Init(int cellId, Face face, Vector2 site, List<Vector2> corners, Color color, uint seed)
    {
        this.cellId = cellId;
        this.face = face;
        this.site = site;
        this.corners = corners.ToArray();
        this.seed = seed;
        this.color = color;
        plateId = -1;
        continentId = -1; isContinental = false; isPerimeter = false; isLand = false; landmassId = -1; height = 0f;
        area = PolygonArea(this.corners);
        ApplyColors();
    }

    static float PolygonArea(Vector2[] c)
    {
        float a = 0f;
        for (int i = 0; i < c.Length; i++)
        {
            Vector2 p = c[i], q = c[(i + 1) % c.Length];
            a += p.x * q.y - q.x * p.y;
        }
        return Mathf.Abs(a) * 0.5f;
    }

    // crust view color (set by Tectonics)
    public void SetCrust(int continent, Color color)
    {
        continentId = continent;
        isContinental = continent >= 0;
        crustColor = color;
        ApplyColors();
    }

    // color shown for this region when the tile map is zoomed far out (set by TileMap)
    public void SetTileColor(Color color)
    {
        tileColor = color;
        ApplyColors();
    }

    // fog of war on or off for this region in the zoomed out tile view (set by FogOfWar)
    public void SetFogged(bool fogged, Color fogColor)
    {
        this.fogged = fogged;
        this.fogColor = fogColor;
        ApplyColors();
    }

    // heightmap view color (set by Heightmap)
    public void SetHeight(float height, bool land, int landmass, Color color)
    {
        this.height = height;
        isLand = land;
        landmassId = landmass;
        heightColor = color;
        ApplyColors();
    }

    public void SetPlate(int plate, Color plateColor)
    {
        plateId = plate;
        this.plateColor = plateColor;
        tectonicHeight = 0f;
        ApplyColors();
    }

    // Stores the boundary height and colors the boundary view: the neutral color lerps towards tint by amount (0..1).
    public void SetTectonicHeight(float height, Color neutral, Color tint, float amount)
    {
        tectonicHeight = height;
        boundaryColor = Color.Lerp(neutral, tint, Mathf.Clamp01(amount));
        ApplyColors();
    }

    // Draws the plate's movement vector as a plain line from the cell's middle, length = speed * scale.
    // Display only; hidden until SetArrowVisible(true) (tectonic view).
    public void SetVelocity(Vector2 velocity, float scale)
    {
        plateVelocity = velocity;
        if (arrow == null)
        {
            var go = new GameObject("Velocity");
            go.transform.SetParent(transform, false);
            arrow = go.AddComponent<LineRenderer>();
            arrow.useWorldSpace = false;
            arrow.sharedMaterial = ArrowMaterial();
            arrow.startColor = arrow.endColor = new Color(0.05f, 0.05f, 0.08f, 1f);
            arrow.startWidth = arrow.endWidth = 0.04f;
            arrow.numCapVertices = 0;
            arrow.numCornerVertices = 0;
            arrow.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            arrow.receiveShadows = false;
            arrow.enabled = false;
        }

        // thickness follows the length scale (which follows the cell width), so it looks the same at any site count
        arrow.startWidth = arrow.endWidth = Mathf.Max(0.13f * scale, 0.003f);

        // a plain two point line from the middle of the cell, in the direction of movement
        Vector2 start = CellClip.Center(new List<Vector2>(corners));
        Vector2 end = start + velocity * scale;
        const float z = -0.01f;
        arrow.positionCount = 2;
        arrow.SetPosition(0, new Vector3(start.x, start.y, z));
        arrow.SetPosition(1, new Vector3(end.x, end.y, z));

        // white dot marking where the line starts: a near zero length line with round caps
        if (dot == null)
        {
            var dotGo = new GameObject("VelocityOrigin");
            dotGo.transform.SetParent(transform, false);
            dot = dotGo.AddComponent<LineRenderer>();
            dot.useWorldSpace = false;
            dot.sharedMaterial = ArrowMaterial();
            dot.startColor = dot.endColor = Color.white;
            dot.startWidth = dot.endWidth = 0.07f;
            dot.numCapVertices = 8;
            dot.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            dot.receiveShadows = false;
            dot.positionCount = 2;
            dot.enabled = false;
        }
        dot.startWidth = dot.endWidth = Mathf.Max(0.23f * scale, 0.005f);
        dot.SetPosition(0, new Vector3(start.x, start.y, z - 0.01f));
        dot.SetPosition(1, new Vector3(start.x + 0.001f, start.y, z - 0.01f));
    }

    public void SetArrowVisible(bool visible)
    {
        if (arrow != null) arrow.enabled = visible;
        if (dot != null) dot.enabled = visible;
    }

    static Material ArrowMaterial()
    {
        if (arrowMaterial == null) arrowMaterial = new Material(Shader.Find("Sprites/Default"));
        return arrowMaterial;
    }

    void ApplyColors()
    {
        if (block == null) block = new MaterialPropertyBlock();
        block.SetColor("_Color", color);
        block.SetColor("_PlateColor", plateColor);
        block.SetColor("_BoundaryColor", boundaryColor);
        block.SetColor("_CrustColor", crustColor);
        block.SetColor("_HeightColor", heightColor);
        block.SetColor("_TileColor", fogged ? fogColor : tileColor);
        GetComponent<MeshRenderer>().SetPropertyBlock(block);
    }
}
