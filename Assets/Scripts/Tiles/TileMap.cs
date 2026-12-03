using System.Collections.Generic;
using System.Threading.Tasks;
using UnityEngine;

// The playable surface: a square grid of resolution x resolution tiles laid over the board (0..worldSize on both axes).
// Every tile is owned by one Voronoi region.
//
// Ownership: the region whose site is nearest to the tile's CENTER. That is the region the center lies in. It matches
// "the region that holds most of the tile's area" for every tile cut by a single region edge (the side with the tile's
// center always holds at least half of it), and only differs for the rare tile where three regions meet. It needs one
// nearest-site lookup per tile, no polygon clipping.
//
// This component only builds the ownership map and a view of it. Tile values (water / grass / wood / mountain) come in the
// next step and are indexed the same way as Owner.
//
// Lives on the same GameObject as VoronoiCellObjects (which calls Generate after the cells and heightmap exist).
public class TileMap : MonoBehaviour
{
    [Tooltip("Tiles along each side of the board.")]
    [Min(16)] public int resolution = 1028;

    public enum TileLayer { Owners, Height, Temperature, Precipitation, Biome, Terrain }
    [Tooltip("Which tile layer the Tiles view shows. Y cycles it in play mode.")]
    public TileLayer layer = TileLayer.Terrain;

    [Header("Biomes")]
    [Tooltip("The biomes and the rules that pick one for each land tile. Leave empty to use the built-in default, which is the same as Assets/Data/BiomeTable.asset.")]
    public BiomeTable biomeTable;
    BiomeTable defaultBiomeTable;

    // the table in use: the assigned asset, or the default built in code
    public BiomeTable ActiveBiomeTable
    {
        get
        {
            if (biomeTable != null) return biomeTable;
            if (defaultBiomeTable == null) defaultBiomeTable = BiomeTable.CreateDefault();
            return defaultBiomeTable;
        }
    }

    [Header("Features (resources and points of interest)")]
    [Tooltip("Trees and minerals. Leave empty to use the built-in default, the same as Assets/Data/ResourceTable.asset.")]
    public ResourceTable resourceTable;
    [Tooltip("The kinds of point of interest to place. Leave empty to use the four built-in kinds (tomb, ruins, dungeon, archive).")]
    public List<PointOfInterestType> pointOfInterestTypes = new List<PointOfInterestType>();
    [Tooltip("The board is split into this many cells per side (4 = sixteenths) and every cell gets one point of interest.")]
    [Range(1, 8)] public int poiGridSide = 4;
    [Tooltip("The free points of interest (the ones that are not required per continent or in the ocean) are placed again until at least this share of them lies mostly on land. The others may stand at sea.")]
    [Range(0f, 1f)] public float freePoiLandShare = 0.65f;
    ResourceTable defaultResourceTable;
    List<PointOfInterestType> defaultPoiTypes;

    [Header("Player start")]
    [Tooltip("The player's crash site must be at least this many tiles from any water, in every direction.")]
    [Min(1)] public int spawnClearanceTiles = 15;
    [Tooltip("The crater is this many tiles on a side.")]
    [Min(2)] public int craterSize = 6;
    [Tooltip("The spaceship in the middle of the crater is this many tiles on a side.")]
    [Min(1)] public int shipSize = 2;
    [Tooltip("When a map has no valid crash site, it is thrown away and the next seed is tried, up to this many times.")]
    [Min(1)] public int spawnDiscardLimit = 40;

    public const int PoiFeatureBase = 128;                          // feature ids from here on are points of interest
    public const int CraterFeature = 250;                           // the player's crash crater
    public const int ShipFeature = 251;                             // the player's spaceship, in the middle of the crater

    // the player's crash site, null if the map has none (the map is then discarded, see VoronoiCellObjects.Generate)
    public PlayerBase PlayerBase { get; private set; }
    public bool SpawnFound { get { return PlayerBase != null; } }
    public string SpawnReport { get; private set; } = "";

    public ResourceTable ActiveResourceTable
    {
        get
        {
            if (resourceTable != null) return resourceTable;
            if (defaultResourceTable == null) defaultResourceTable = ResourceTable.CreateDefault();
            return defaultResourceTable;
        }
    }

    public IList<PointOfInterestType> ActivePointOfInterestTypes
    {
        get
        {
            var assigned = new List<PointOfInterestType>();
            foreach (PointOfInterestType t in pointOfInterestTypes) if (t != null) assigned.Add(t);
            if (assigned.Count > 0) return assigned;
            if (defaultPoiTypes == null) defaultPoiTypes = PointOfInterestType.CreateDefaults();
            return defaultPoiTypes;
        }
    }

    // ---- feature layer (same index as Owner): what stands on the terrain ----
    public byte[] Feature { get; private set; } = new byte[0];             // 0 none, 1.. resource (ResourceTable index + 1), PoiFeatureBase + n point of interest
    public ushort[] FeatureAmount { get; private set; } = new ushort[0];   // amount of a resource tile now (changes as it is consumed or replenished)
    public ushort[] FeatureCapacity { get; private set; } = new ushort[0]; // what the tile held when the world was made: replenishing never goes above it
    public List<PointOfInterest> PointsOfInterest { get; private set; } = new List<PointOfInterest>();
    public string FeatureSummary { get; set; } = "";
    public float FeatureMilliseconds { get; set; }
    public void EnsureFeatureArrays(int n)
    {
        if (Feature.Length != n) { Feature = new byte[n]; FeatureAmount = new ushort[n]; FeatureCapacity = new ushort[n]; }
    }

    // name, color and whether the feature's color replaces the terrain color, for a feature id
    public string FeatureName(int id)
    {
        if (id <= 0) return "";
        if (id == CraterFeature) return "Crash crater";
        if (id == ShipFeature) return "Spaceship";
        if (id >= PoiFeatureBase)
        {
            var types = ActivePointOfInterestTypes;
            return id - PoiFeatureBase < types.Count ? types[id - PoiFeatureBase].displayName : "?";
        }
        var defs = ActiveResourceTable.resources;
        return id - 1 < defs.Count ? defs[id - 1].name : "?";
    }
    public Color FeatureColor(int id)
    {
        if (id == CraterFeature) return new Color(0.16f, 0.11f, 0.09f);        // scorched earth
        if (id == ShipFeature) return new Color(0.78f, 0.86f, 0.95f);          // bare metal
        if (id >= PoiFeatureBase)
        {
            var types = ActivePointOfInterestTypes;
            return id - PoiFeatureBase < types.Count ? types[id - PoiFeatureBase].color : Color.magenta;
        }
        var defs = ActiveResourceTable.resources;
        return id >= 1 && id - 1 < defs.Count ? defs[id - 1].color : Color.magenta;
    }
    // Points of interest replace the terrain color of their tiles. Resources do not: they are letters drawn on top (TileGlyphs).
    public bool FeatureDrawsOverTerrain(int id) { return id >= PoiFeatureBase; }

    // ---- resource amounts: consumed and replenished while playing, the letter on the map follows ----

    // amount level shown by the letter: 0 = nothing left, 1 = below the resource's largeAmount (lowercase), 2 = at or above it (uppercase)
    public int AmountLevel(int featureId, int amount)
    {
        if (amount <= 0) return 0;
        var defs = ActiveResourceTable.resources;
        if (featureId < 1 || featureId - 1 >= defs.Count) return 2;
        return amount >= defs[featureId - 1].largeAmount ? 2 : 1;
    }

    public bool IsResource(int i) { return i >= 0 && i < Feature.Length && Feature[i] > 0 && Feature[i] < PoiFeatureBase; }

    // Sets the amount of a resource tile (clamped to 0..capacity). Returns the amount now. The map letter updates this frame.
    public int SetResourceAmount(int i, int amount)
    {
        if (!IsResource(i)) return 0;
        ushort now = (ushort)Mathf.Clamp(amount, 0, FeatureCapacity[i]);
        if (now == FeatureAmount[i]) return now;
        FeatureAmount[i] = now;
        UpdateFeatureTexel(i);
        return now;
    }

    // takes up to `amount` from the tile, returns how much was actually taken
    public int ConsumeResource(int i, int amount)
    {
        if (!IsResource(i) || amount <= 0) return 0;
        int before = FeatureAmount[i];
        return before - SetResourceAmount(i, before - amount);
    }

    // adds up to `amount` (never above the tile's capacity), returns how much was actually added
    public int ReplenishResource(int i, int amount)
    {
        if (!IsResource(i) || amount <= 0) return 0;
        int before = FeatureAmount[i];
        return SetResourceAmount(i, before + amount) - before;
    }

    public int ConsumeResource(int x, int y, int amount) { return ConsumeResource(IndexOf(x, y), amount); }
    public int ReplenishResource(int x, int y, int amount) { return ReplenishResource(IndexOf(x, y), amount); }

    // the shader reads the feature id (r) and the amount level (g) of every tile from a small two channel texture
    Texture2D featureTexture;
    byte[] featureTexData;
    bool featureTexDirty;
    TileGlyphs glyphs;

    void UpdateFeatureTexel(int i)
    {
        if (featureTexData == null || featureTexData.Length != 2 * Feature.Length) return;
        int f = Feature[i];
        featureTexData[2 * i] = (byte)f;
        featureTexData[2 * i + 1] = f > 0 && f < PoiFeatureBase ? (byte)(AmountLevel(f, FeatureAmount[i]) * 127 + (AmountLevel(f, FeatureAmount[i]) == 2 ? 1 : 0)) : (byte)0;
        featureTexDirty = true;
    }

    void RebuildFeatureTexture()
    {
        int res = Resolution, n = res * res;
        if (material == null || Feature.Length != n) return;
        if (featureTexture == null || featureTexture.width != res)
        {
            if (featureTexture != null) Destroy(featureTexture);
            featureTexture = new Texture2D(res, res, TextureFormat.RG16, false, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "Tile Features" };
        }
        featureTexData = new byte[2 * n];
        for (int i = 0; i < n; i++) UpdateFeatureTexel(i);
        featureTexture.LoadRawTextureData(featureTexData);
        featureTexture.Apply(false);
        featureTexDirty = false;
        material.SetTexture("_FeatureTex", featureTexture);

        if (glyphs == null) glyphs = new TileGlyphs();
        glyphs.Build(ActiveResourceTable, GlyphFont, GlyphFontStyle, GlyphFontSize);
        material.SetTexture("_GlyphAtlas", glyphs.Atlas);
        material.SetFloat("_GlyphCoverageRed", glyphs.CoverageInRed ? 1f : 0f);
        material.SetVectorArray("_GlyphRect", glyphs.AtlasRect);
        material.SetVectorArray("_GlyphUp", glyphs.AtlasUp);
        material.SetVectorArray("_GlyphColor", glyphs.Colors);
    }

    void FlushFeatureTexture()
    {
        if (!featureTexDirty || featureTexture == null || featureTexData == null) return;
        featureTexture.LoadRawTextureData(featureTexData);
        featureTexture.Apply(false);
        featureTexDirty = false;
    }

    [Header("Letters")]
    [Tooltip("The font of the resource letters and the robots. Assign a pixel font (Assets/Fonts/Px437_IBM_VGA_9x16.ttf); empty = Unity's built-in font.")]
    public Font glyphFont;
    // The font of the letters on tiles (resources, robots): the Tile Occupants choice of FontSettings, else glyphFont, else the built-in font.
    public Font GlyphFont
    {
        get
        {
            if (FontSettings.Instance != null) return FontSettings.Instance.Get(FontSettings.Kind.TileOccupants).font;
            return glyphFont != null ? glyphFont : Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        }
    }
    // a pixel font must not be emboldened (it would smear); the smooth built-in font looks better bold
    public FontStyle GlyphFontStyle
    {
        get
        {
            if (FontSettings.Instance != null) return FontSettings.StyleOf(FontSettings.Instance.Get(FontSettings.Kind.TileOccupants));
            return glyphFont != null ? FontStyle.Normal : FontStyle.Bold;
        }
    }
    public int GlyphFontSize
    {
        get
        {
            FontSettings fonts = FontSettings.Instance;
            return fonts != null ? fonts.AtlasSize(fonts.Get(FontSettings.Kind.TileOccupants)) : 48;
        }
    }
    // the textures the letters come from: Glyphs for the tile occupants (and the tile shader), DescriptorGlyphs for text drawn by the GPU (fog labels)
    public TileGlyphs Glyphs { get { if (glyphs == null) glyphs = new TileGlyphs(); return glyphs; } }
    public TileGlyphs DescriptorGlyphs { get { if (descriptorGlyphs == null) descriptorGlyphs = new TileGlyphs(); return descriptorGlyphs; } }
    TileGlyphs descriptorGlyphs;

    void OnEnable() { FontSettings.Changed += OnFontsChanged; }
    void OnDisable() { FontSettings.Changed -= OnFontsChanged; }

    // the font of a kind of text was changed in the settings: the letters are rendered again
    void OnFontsChanged()
    {
        if (HasMap) RefreshView();                                       // rebuilds the occupant glyphs and the tile layer
        RebuildDescriptorGlyphs();
    }

    public void RebuildDescriptorGlyphs()
    {
        FontSettings fonts = FontSettings.Instance;
        if (fonts == null) { DescriptorGlyphs.Build(null, GlyphFont, GlyphFontStyle, GlyphFontSize); return; }
        FontSettings.Option option = fonts.Get(FontSettings.Kind.Descriptors);
        DescriptorGlyphs.Build(null, option.font, FontSettings.StyleOf(option), fonts.AtlasSize(option));
    }

    [Header("Level of detail (zoom)")]
    [Tooltip("Tiles are drawn at full detail while each covers at least this many screen pixels. Below that the map is drawn from coarser, pooled mip levels.")]
    [Min(1f)] public float lodFullDetailPixelsPerTile = 8f;
    [Tooltip("How many mip levels coarser the map gets each time the zoom halves. Above 1 means the whole-world view is already aggregated.")]
    [Range(0.5f, 3f)] public float lodMipsPerHalving = 1.5f;
    [Tooltip("Zooming out, stage 1: at this mip level the tiles start to crossfade into the Voronoi regions behind them (flat colored, no outlines yet).")]
    [Range(0f, 10f)] public float tileFadeStartLod = 2.5f;
    [Tooltip("The tiles are gone at this mip level: only the flat colored regions are shown (each in the dominant value of the layer).")]
    [Range(0f, 10f)] public float tileFadeEndLod = 3.5f;
    [Tooltip("Zooming out, stage 2: the region outlines start to fade in at this mip level (keep it at or above the end of the tile fade, so tiles are never blended against outlines)...")]
    [Range(0f, 10f)] public float borderFadeStartLod = 3.5f;
    [Tooltip("... and are fully visible at this mip level: the whole-world view, regions with borders.")]
    [Range(0f, 10f)] public float borderFadeEndLod = 4.5f;
    [Tooltip("The tile grid lines start to show at this many screen pixels per tile...")]
    public float gridFadeStart = 6f;
    [Tooltip("... and are fully shown at this many.")]
    public float gridFadeFull = 12f;
    public Color gridColor = new Color(0f, 0f, 0f, 0.35f);
    [Tooltip("Resource letters start to show at this many screen pixels per tile...")]
    public float glyphFadeStart = 8f;
    [Tooltip("... and are fully shown at this many.")]
    public float glyphFadeFull = 14f;

    [Header("Height")]
    [Tooltip("How far each region's height reaches into the tiles around it, as a fraction of the spacing between regions. Low = visible region patches, high = smooth.")]
    [Range(0.15f, 1f)] public float blendSigma = 0.45f;
    [Tooltip("Height of the hills added to every tile (simplex noise).")]
    public float detailAmplitude = 0.04f;
    [Tooltip("Height of the sharp ridges added where mountains are being, or were, built.")]
    public float ridgeAmplitude = 0.12f;
    [Tooltip("Noise features across the board for the hills and ridges.")]
    public float detailScale = 24f;
    [Tooltip("A tile is forced to water where more than this share of the nearby region weight belongs to strait regions (channels cut between continents). Lower = wider straits.")]
    [Range(0.1f, 0.9f)] public float straitThreshold = 0.4f;
    [Tooltip("Water near a strait blends from its natural depth to the shelf depth over this much strait weight below the threshold, so the depth has no step where forced strait water meets natural water.")]
    [Range(0.02f, 0.6f)] public float straitSoftness = 0.25f;
    [Tooltip("How fast the water can get deeper with distance from land (height units per world unit). Water is never deeper than this slope allows, so shallow and deep water are never neighbours: narrow channels stay shallow, open ocean far from land is deep. Lower = a wider shallow shelf.")]
    [Range(0.05f, 3f)] public float shelfSlope = 0.5f;
    [Tooltip("Radius in tiles of a light blur of the water depth (water only, land and coasts are not touched). 0 = off.")]
    [Range(0, 12)] public int waterSmoothingRadius = 3;
    [Tooltip("The highest this share of the land is mountain.")]
    [Range(0f, 0.4f)] public float mountainShare = 0.08f;
    [Tooltip("A landmass only counts if it holds at least this share of the land.")]
    [Range(0f, 0.5f)] public float minLandmassShare = 0.05f;

    [Header("Climate: temperature")]
    [Tooltip("How much noise bends the latitude bands (the isotherms), as a fraction of the world size. 0 = straight strips parallel to the equator.")]
    [Range(0f, 0.5f)] public float latitudeWarp = 0.18f;
    [Tooltip("Strength of the independent noise added to temperature. The latitude gradient runs 0..1, so this is how much latitude is overruled: 0 = pure latitude strips, 0.3 = latitude is a bias.")]
    [Range(0f, 0.8f)] public float temperatureNoise = 0.28f;
    [Tooltip("Noise features across the board for the temperature noise.")]
    [Range(1f, 12f)] public float temperatureNoiseScale = 2.5f;
    [Tooltip("Cooling at the highest peak (temperature units, 0..1).")]
    [Range(0f, 1f)] public float lapseRate = 0.35f;

    [Header("Climate: rainfall (weights add up to about 1)")]
    [Tooltip("Weight of the independent multi-octave moisture noise.")]
    [Range(0f, 1f)] public float rainNoiseWeight = 0.55f;
    [Tooltip("Weight of the moisture carried inland from the water: the water mask blurred outward.")]
    [Range(0f, 1f)] public float coastMoistureWeight = 0.35f;
    [Tooltip("Weight of a weak latitude bias (wetter at the equator, drier at the pole). The old three wet and dry bands are gone.")]
    [Range(0f, 1f)] public float latitudeRainBias = 0.08f;
    [Tooltip("Noise features across the board for the moisture noise.")]
    [Range(1f, 12f)] public float rainNoiseScale = 3f;
    [Tooltip("How far moisture spreads from the water, as a fraction of the world size.")]
    [Range(0.02f, 0.4f)] public float moistureReach = 0.10f;
    [Tooltip("Extra rain on high ground.")]
    [Range(0f, 0.6f)] public float orographicRain = 0.3f;
    [Tooltip("Stretches rainfall away from the middle: above 1 gives drier deserts and wetter jungles, 1 leaves the blended range as it is.")]
    [Range(0.5f, 3f)] public float rainContrast = 1.6f;

    [Header("Climate: per region patchwork")]
    [Tooltip("Each region gets a random temperature shift of up to this much. Neighbouring regions then differ, which breaks the strips up and puts biome borders on region edges.")]
    [Range(0f, 0.4f)] public float regionTemperatureOffset = 0.10f;
    [Tooltip("Each region gets a random rainfall shift of up to this much.")]
    [Range(0f, 0.5f)] public float regionRainOffset = 0.15f;
    [Tooltip("0 = the offset changes sharply at every region edge (polygonal borders). Higher blends the offsets of neighbouring regions: 1 = smooth over about one region spacing.")]
    [Range(0f, 1f)] public float regionOffsetSoftness = 0f;

    // ---- tile values (index = y * Resolution + x, same as Owner) ----
    public float[] Height { get; private set; } = new float[0];            // same scale as the region heights
    public float[] Temperature { get; private set; } = new float[0];       // 0 cold .. 1 hot
    public float[] Precipitation { get; private set; } = new float[0];     // 0 dry .. 1 wet
    public byte[] Biome { get; private set; } = new byte[0];               // an id in the BiomeTable (0 = ocean)
    public byte[] Terrain { get; private set; } = new byte[0];             // TileTerrainType
    public int[] LandmassOf { get; private set; } = new int[0];            // landmass id of each land tile, -1 for water
    public float SeaLevel { get; set; }

    // Heights are stored in height units. For people they are shown in feet: the highest land tile of the world is always
    // MaxElevationFeet, sea level is 0, and water depth uses the same scale (feet per height unit).
    public const float MaxElevationFeet = 6000f;
    public float LandHeightRange { get; set; } = 1f;          // highest land minus sea level, in height units
    public float MountainLevel { get; set; }                  // height where mountains begin (the top mountainShare of the land)
    public float FeetPerHeightUnit { get { return MaxElevationFeet / Mathf.Max(LandHeightRange, 1e-4f); } }
    // signed feet above sea level of tile i (negative under water)
    public float ElevationFeet(int i) { return (Height[i] - SeaLevel) * FeetPerHeightUnit; }
    public int LandmassCount { get; set; }                                 // landmasses holding at least minLandmassShare of the land
    public float LandShare { get; set; }                                   // land tiles / playable tiles
    public int GenerationAttempts { get; set; }
    public int[] TerrainCounts { get; set; } = new int[6];
    public int[] BiomeCounts { get; set; } = new int[10];
    public string TerrainSummary { get; set; } = "";
    public float TerrainMilliseconds { get; set; }

    public void EnsureTileArrays(int n)
    {
        if (Height.Length != n)
        {
            Height = new float[n]; Temperature = new float[n]; Precipitation = new float[n];
            Biome = new byte[n]; Terrain = new byte[n];
        }
    }
    public void SetLandmassLabels(int[] labels) { LandmassOf = (int[])labels.Clone(); }

    // for the terrain jobs
    public int[] BucketStart { get { return bucketStart; } }
    public int[] BucketItems { get { return bucketItems; } }
    public int BucketsPerSide { get { return bucketsPerSide; } }
    public float BucketSize { get { return bucketSize; } }

    public void CycleLayer()
    {
        layer = (TileLayer)(((int)layer + 1) % System.Enum.GetValues(typeof(TileLayer)).Length);
        if (HasMap) RefreshView();
    }

    // tile index (y * resolution + x) -> index into Cells. x grows with world x, y with world y (row 0 is the bottom).
    public int[] Owner { get; private set; } = new int[0];
    // the regions, in the order Owner refers to them
    public IReadOnlyList<VoronoiCell> Cells => cells;
    // how many tiles each region owns (same order as Cells)
    public int[] TilesPerCell { get; private set; } = new int[0];
    public int Resolution { get; private set; }
    public float WorldSize { get; private set; }
    public float TileSize => Resolution > 0 ? WorldSize / Resolution : 0f;    // world units per tile side
    public float LastGenerateMilliseconds { get; private set; }
    public string Timings { get; private set; } = "";                  // how long each stage of the last tile map took

    List<VoronoiCell> cells = new List<VoronoiCell>();

    // nearest site lookup: sites bucketed on a grid (compressed rows: bucketStart / bucketItems)
    float[] siteX = new float[0], siteY = new float[0];
    int[] bucketStart = new int[0], bucketItems = new int[0];
    int bucketsPerSide;
    float bucketSize;

    // view
    GameObject view;
    Texture2D texture;
    Mesh quad;
    Material material;

    public Material TileMaterial { get { return material; } }
    public bool ViewVisible => view != null && view.activeSelf;
    public bool HasMap => Owner.Length == Resolution * Resolution && Resolution > 0;

    public void Clear()
    {
        cells.Clear();
        Owner = new int[0];
        TilesPerCell = new int[0];
        PointsOfInterest.Clear();
        Resolution = 0;
    }

    public void Generate(List<VoronoiCell> regions, float worldSize)
    {
        var timer = System.Diagnostics.Stopwatch.StartNew();
        var stages = new StageTimer();
        cells = new List<VoronoiCell>(regions);
        WorldSize = worldSize;
        Resolution = Mathf.Max(16, resolution);
        int res = Resolution;
        int n = cells.Count;
        Owner = new int[res * res];
        TilesPerCell = new int[n];
        if (n == 0) return;

        BuildSiteBuckets(worldSize);

        // each row is independent and only reads the site data, so rows run in parallel
        float tile = worldSize / res;
        Parallel.For(0, res, y =>
        {
            float py = (y + 0.5f) * tile;
            int row = y * res;
            for (int x = 0; x < res; x++) Owner[row + x] = NearestSite((x + 0.5f) * tile, py);
        });

        foreach (VoronoiCell c in cells) c.tileCount = 0;
        for (int i = 0; i < Owner.Length; i++) TilesPerCell[Owner[i]]++;
        for (int i = 0; i < n; i++) cells[i].tileCount = TilesPerCell[i];

        stages.Lap("owner map");
        TileTerrain.Generate(this);
        stages.Lap("terrain");
        PlayerBase found;
        string spawnReport;
        PlayerSpawn.Find(this, out found, out spawnReport);
        PlayerBase = found;
        SpawnReport = spawnReport;
        stages.Lap("spawn");
        FeatureGenerator.Generate(this);
        stages.Lap("features");

        BuildView();
        stages.Lap("view");
        RebuildDescriptorGlyphs();
        FogOfWar fog = GetComponent<FogOfWar>();
        if (fog != null) fog.Initialize(this);                  // everything back into fog, the crash site cleared
        stages.Lap("fog");
        Timings = stages.ToString();
        LastGenerateMilliseconds = (float)timer.Elapsed.TotalMilliseconds;
    }

    // ---- lookups for whatever comes next ----

    public int IndexOf(int x, int y) { return y * Resolution + x; }
    public int OwnerIndex(int x, int y) { return Owner[y * Resolution + x]; }
    public VoronoiCell OwnerCell(int x, int y) { return cells[Owner[y * Resolution + x]]; }

    public Vector2 TileCenter(int x, int y) { return new Vector2((x + 0.5f) * TileSize, (y + 0.5f) * TileSize); }

    // the tile holding a point in diagram space; false if the point is off the board
    public bool TryWorldToTile(Vector2 p, out int x, out int y)
    {
        x = Mathf.FloorToInt(p.x / TileSize);
        y = Mathf.FloorToInt(p.y / TileSize);
        return x >= 0 && y >= 0 && x < Resolution && y < Resolution;
    }

    // the region owning a point (the nearest site), whether or not a map has been built
    public VoronoiCell CellAt(Vector2 p)
    {
        return cells.Count == 0 ? null : cells[NearestSite(p.x, p.y)];
    }

    // ---- nearest site ----

    void BuildSiteBuckets(float worldSize)
    {
        int n = cells.Count;
        siteX = new float[n];
        siteY = new float[n];
        bucketsPerSide = Mathf.Max(1, Mathf.CeilToInt(Mathf.Sqrt(n)));      // about one site per bucket
        bucketSize = worldSize / bucketsPerSide;
        var counts = new int[bucketsPerSide * bucketsPerSide + 1];
        var bucketOf = new int[n];
        for (int i = 0; i < n; i++)
        {
            Vector2 s = cells[i].site;
            siteX[i] = s.x;
            siteY[i] = s.y;
            int bx = Mathf.Clamp((int)(s.x / bucketSize), 0, bucketsPerSide - 1);
            int by = Mathf.Clamp((int)(s.y / bucketSize), 0, bucketsPerSide - 1);
            bucketOf[i] = by * bucketsPerSide + bx;
            counts[bucketOf[i] + 1]++;
        }
        for (int b = 0; b < bucketsPerSide * bucketsPerSide; b++) counts[b + 1] += counts[b];
        bucketStart = counts;
        bucketItems = new int[n];
        var fill = new int[bucketsPerSide * bucketsPerSide];
        for (int i = 0; i < n; i++) bucketItems[bucketStart[bucketOf[i]] + fill[bucketOf[i]]++] = i;
    }

    // index of the site nearest to (px, py). Scans the buckets in growing square rings around the point and stops once no
    // unscanned bucket can hold anything closer than the best site found. Reads only, so it is safe to call from threads.
    int NearestSite(float px, float py)
    {
        int bx = Mathf.Clamp((int)(px / bucketSize), 0, bucketsPerSide - 1);
        int by = Mathf.Clamp((int)(py / bucketSize), 0, bucketsPerSide - 1);
        int best = -1;
        float bestSq = float.MaxValue;
        for (int ring = 0; ring <= bucketsPerSide; ring++)
        {
            int x0 = bx - ring, x1 = bx + ring, y0 = by - ring, y1 = by + ring;
            for (int y = Mathf.Max(y0, 0); y <= Mathf.Min(y1, bucketsPerSide - 1); y++)
            {
                bool edgeRow = y == y0 || y == y1;
                for (int x = Mathf.Max(x0, 0); x <= Mathf.Min(x1, bucketsPerSide - 1); x++)
                {
                    if (!edgeRow && x != x0 && x != x1) { x = x1 - 1; continue; }   // inside the ring: already scanned, jump to its right edge
                    int b = y * bucketsPerSide + x;
                    for (int k = bucketStart[b]; k < bucketStart[b + 1]; k++)
                    {
                        int i = bucketItems[k];
                        float dx = siteX[i] - px, dy = siteY[i] - py;
                        float d = dx * dx + dy * dy;
                        if (d < bestSq || (d == bestSq && i < best)) { bestSq = d; best = i; }   // ties go to the lower index, so it is deterministic
                    }
                }
            }
            // everything outside the rings scanned so far is at least ring * bucketSize away
            if (best >= 0 && bestSq <= (ring * bucketSize) * (ring * bucketSize)) break;
        }
        return best;
    }

    // ---- view: one pixel per tile, with a mip pyramid for the level of detail ----

    void BuildView()
    {
        int res = Resolution;
        if (view == null)
        {
            view = new GameObject("Tile Map View");
            view.AddComponent<MeshFilter>();
            view.AddComponent<MeshRenderer>().shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            material = new Material(Shader.Find("Unlit/TileMap"));
            view.GetComponent<MeshRenderer>().sharedMaterial = material;
            view.SetActive(false);
        }
        if (texture == null || texture.width != res)
        {
            if (texture != null) Destroy(texture);
            // a mip chain, but every level is filled by BuildMips (pooled), never by the engine's averaging
            texture = new Texture2D(res, res, TextureFormat.RGBA32, true) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "Tile Layer" };
            material.mainTexture = texture;
        }
        PushLodSettings();
        RefreshView();

        // a quad over the board, a little in front of the cells
        if (quad == null) quad = new Mesh { name = "Tile Map Quad" };
        float s = WorldSize;
        quad.Clear();
        quad.vertices = new[] { new Vector3(0, 0, -0.2f), new Vector3(s, 0, -0.2f), new Vector3(s, s, -0.2f), new Vector3(0, s, -0.2f) };
        quad.uv = new[] { new Vector2(0, 0), new Vector2(1, 0), new Vector2(1, 1), new Vector2(0, 1) };
        quad.triangles = new[] { 0, 2, 1, 0, 3, 2 };
        quad.RecalculateBounds();
        view.GetComponent<MeshFilter>().sharedMesh = quad;
        view.transform.SetPositionAndRotation(transform.position, transform.rotation);
        view.transform.localScale = transform.lossyScale;
    }

    void PushLodSettings()
    {
        material.SetFloat("_Resolution", Resolution);
        material.SetFloat("_MaxLod", texture.mipmapCount - 1);
        material.SetFloat("_LodFullDetailPPT", lodFullDetailPixelsPerTile);
        material.SetFloat("_LodMipsPerHalving", lodMipsPerHalving);
        material.SetFloat("_TileFadeStart", tileFadeStartLod);
        material.SetFloat("_TileFadeEnd", Mathf.Max(tileFadeEndLod, tileFadeStartLod + 0.01f));
        material.SetFloat("_GridFadeStart", gridFadeStart);
        material.SetFloat("_GridFadeFull", Mathf.Max(gridFadeFull, gridFadeStart + 0.01f));
        material.SetColor("_GridColor", gridColor);
        material.SetFloat("_GlyphFadeStart", glyphFadeStart);
        material.SetFloat("_GlyphFadeFull", Mathf.Max(glyphFadeFull, glyphFadeStart + 0.01f));
    }

    // live tweaking of the level of detail settings from the inspector while playing
    void OnValidate()
    {
        if (material != null && texture != null) PushLodSettings();
    }

    // Builds the texture for the selected layer: level 0 is one pixel per tile, and each coarser level pools 2x2 blocks of the
    // level below it. A layer is made of category ids (terrain, biome, owner), continuous values (height, temperature,
    // rainfall), or both (terrain also keeps the height, to shade the water). Pooling takes the most common id and the mean value.
    // Region colors for the far zoom are computed from the same data.
    public void RefreshView()
    {
        if (texture == null || !HasMap) return;
        var timer = System.Diagnostics.Stopwatch.StartNew();
        int n = Owner.Length;
        RebuildFeatureTexture();
        bool haveValues = Terrain.Length == n;

        int[] ids = null;
        int[] regionIds = null;                                    // what the flat region colors are made from (no features: a coal field must not turn a region black)
        float[] values = null;
        bool waterIsZero = false;                                  // terrain and biome both use id 0 for water
        System.Func<int, float, Color32> colorOf;

        if (layer == TileLayer.Owners || !haveValues)
        {
            var regionColor = new Color32[cells.Count];
            for (int i = 0; i < cells.Count; i++) regionColor[i] = cells[i].color;
            ids = Owner;
            colorOf = (id, v) => regionColor[id];
        }
        else
        {
            float deepest = SeaLevel;
            for (int i = 0; i < n; i++) if (Height[i] > -5f && Height[i] < deepest) deepest = Height[i];   // skip any forced strait sentinel
            float seaRange = Mathf.Max(SeaLevel - deepest, 1e-3f);
            float top = SeaLevel;
            for (int i = 0; i < n; i++) if (Height[i] > top) top = Height[i];
            float landRange = Mathf.Max(top - SeaLevel, 1e-3f);
            float sea = SeaLevel;
            Color32 shallow = new Color(0.30f, 0.62f, 0.86f), deep = new Color(0.04f, 0.13f, 0.42f);

            switch (layer)
            {
                case TileLayer.Height:
                    values = Height;
                    colorOf = (id, h) => h < sea
                        ? Color.Lerp(shallow, deep, Mathf.Sqrt(Mathf.Clamp01((sea - Mathf.Max(h, deepest)) / seaRange)))
                        : Color.Lerp(new Color(0.36f, 0.62f, 0.30f), Color.white, Mathf.Clamp01((h - sea) / landRange));
                    break;
                case TileLayer.Temperature:
                    values = Temperature;
                    colorOf = (id, t) => Color.HSVToRGB(0.66f * (1f - t), 0.85f, 0.95f);                      // blue (cold) to red (hot)
                    break;
                case TileLayer.Precipitation:
                    values = Precipitation;
                    colorOf = (id, p) => Color.Lerp(new Color(0.87f, 0.76f, 0.5f), new Color(0.08f, 0.3f, 0.8f), p);   // sand (dry) to blue (wet)
                    break;
                case TileLayer.Biome:
                    ids = new int[n];
                    for (int i = 0; i < n; i++) ids[i] = Biome[i];
                    waterIsZero = true;
                    BiomeTable table = ActiveBiomeTable;
                    colorOf = (id, v) => table.ColorOf(id);
                    break;
                default:
                    // The look of a tile is its terrain tinted by its biome (id = biome * 8 + terrain), so a tundra, a taiga, a
                    // rainforest and a savanna no longer share two greens. More than 31 biomes would overflow the byte ids.
                    BiomeTable lookTable = ActiveBiomeTable;
                    bool tinted = lookTable.Count <= 31;
                    ids = new int[n];
                    regionIds = new int[n];
                    bool haveFeatures = Feature.Length == n;
                    var over = new bool[256];
                    for (int f = 1; f < 256; f++) over[f] = FeatureDrawsOverTerrain(f);
                    for (int i = 0; i < n; i++)
                    {
                        int look = tinted ? Biome[i] * 8 + Terrain[i] : Terrain[i];
                        if (haveFeatures && Feature[i] != 0 && over[Feature[i]]) look = 256 + Feature[i];
                        regionIds[i] = tinted ? Biome[i] * 8 + Terrain[i] : Terrain[i];
                        ids[i] = look;
                    }
                    values = Height;                                                                          // for the depth shading of the water
                    waterIsZero = true;
                    colorOf = (id, h) => id >= 256 ? FeatureColor(id - 256) : tinted
                        ? TintedTerrainColor(lookTable, id >> 3, (TileTerrainType)(id & 7), h, seaRange, deepest)
                        : TerrainColor((TileTerrainType)id, h, seaRange, deepest);
                    break;
            }
        }

        BuildMips(ids, values, waterIsZero, colorOf);
        ApplyRegionColors(regionIds ?? ids, values, waterIsZero, colorOf);
        material.SetFloat("_GlyphOn", layer == TileLayer.Terrain ? 1f : 0f);
        LastViewMilliseconds = (float)timer.Elapsed.TotalMilliseconds;
    }

    public float LastViewMilliseconds { get; private set; }

    void BuildMips(int[] ids, float[] values, bool waterIsZero, System.Func<int, float, Color32> colorOf)
    {
        int w = Resolution;
        int levels = texture.mipmapCount;
        int[] curIds = ids;
        float[] curValues = values;
        for (int level = 0; level < levels; level++)
        {
            var colors = new Color32[w * w];
            for (int i = 0; i < colors.Length; i++) colors[i] = colorOf(curIds != null ? curIds[i] : 0, curValues != null ? curValues[i] : 0f);
            texture.SetPixels32(colors, level);
            if (level == levels - 1) break;

            // pool 2x2 blocks into the next level (its size is the engine's: half, rounded down, at least 1)
            int nw = Mathf.Max(1, w / 2);
            int[] nextIds = curIds != null ? new int[nw * nw] : null;
            float[] nextValues = curValues != null ? new float[nw * nw] : null;
            for (int y = 0; y < nw; y++)
            {
                int y0 = Mathf.Min(2 * y, w - 1) * w, y1 = Mathf.Min(2 * y + 1, w - 1) * w;
                for (int x = 0; x < nw; x++)
                {
                    int x0 = Mathf.Min(2 * x, w - 1), x1 = Mathf.Min(2 * x + 1, w - 1);
                    int a = y0 + x0, b = y0 + x1, c = y1 + x0, d = y1 + x1;
                    int o = y * nw + x;
                    if (nextIds != null) nextIds[o] = PoolIds(curIds[a], curIds[b], curIds[c], curIds[d], waterIsZero);
                    if (nextValues != null) nextValues[o] = 0.25f * (curValues[a] + curValues[b] + curValues[c] + curValues[d]);
                }
            }
            curIds = nextIds;
            curValues = nextValues;
            w = nw;
        }
        texture.Apply(false);                                      // false: keep these levels, do not regenerate them
    }

    // The id that stands for four tiles: the most common one, the smallest on a tie. With waterIsZero (terrain, biome) water
    // wins only if at least three of the four are water (else the most common land id), so coasts are not eaten by the sea
    // or built up by land as the levels get coarser.
    static int PoolIds(int a, int b, int c, int d, bool waterIsZero)
    {
        if (waterIsZero)
        {
            int water = (a == 0 ? 1 : 0) + (b == 0 ? 1 : 0) + (c == 0 ? 1 : 0) + (d == 0 ? 1 : 0);
            if (water >= 3) return 0;
            if (water == 0) return Mode(a, b, c, d);
            // 1 or 2 water tiles: the commonest land id, ignoring the water
            int best = -1, bestCount = 0;
            int[] ids = { a, b, c, d };
            for (int i = 0; i < 4; i++)
            {
                if (ids[i] == 0) continue;
                int count = 0;
                for (int j = 0; j < 4; j++) if (ids[j] == ids[i]) count++;
                if (count > bestCount || (count == bestCount && ids[i] < best)) { best = ids[i]; bestCount = count; }
            }
            return best;
        }
        return Mode(a, b, c, d);
    }

    static int Mode(int a, int b, int c, int d)
    {
        int best = a, bestCount = 1 + (b == a ? 1 : 0) + (c == a ? 1 : 0) + (d == a ? 1 : 0);
        int cb = 1 + (a == b ? 1 : 0) + (c == b ? 1 : 0) + (d == b ? 1 : 0);
        if (cb > bestCount || (cb == bestCount && b < best)) { best = b; bestCount = cb; }
        int cc = 1 + (a == c ? 1 : 0) + (b == c ? 1 : 0) + (d == c ? 1 : 0);
        if (cc > bestCount || (cc == bestCount && c < best)) { best = c; bestCount = cc; }
        int cd = 1 + (a == d ? 1 : 0) + (b == d ? 1 : 0) + (c == d ? 1 : 0);
        if (cd > bestCount || (cd == bestCount && d < best)) { best = d; }
        return best;
    }

    // The coarsest level of detail: each region is shown by the dominant value of the layer over the tiles it owns (the same
    // water rule as the pooling: a region is water if more than half of its tiles are), seen when the tile quad fades out.
    void ApplyRegionColors(int[] ids, float[] values, bool waterIsZero, System.Func<int, float, Color32> colorOf)
    {
        int regions = cells.Count, n = Owner.Length;
        if (ids == Owner)                                          // the owner layer: a region is simply its own color
        {
            for (int r = 0; r < regions; r++) cells[r].SetTileColor(colorOf(r, 0f));
            return;
        }
        const int K = 512;                                         // look ids: below 256 terrain / biome, 256 + feature id for a feature drawn over the terrain
        int[] counts = ids != null ? new int[regions * K] : null;
        var sum = values != null ? new float[regions] : null;
        var total = new int[regions];
        for (int i = 0; i < n; i++)
        {
            int r = Owner[i];
            total[r]++;
            if (counts != null) counts[r * K + ids[i]]++;
            if (sum != null) sum[r] += values[i];
        }
        for (int r = 0; r < regions; r++)
        {
            int id = 0;
            if (counts != null)
            {
                if (waterIsZero && counts[r * K] * 2 > total[r]) id = 0;
                else
                {
                    int best = waterIsZero ? 1 : 0, bestCount = -1;
                    for (int k = waterIsZero ? 1 : 0; k < K; k++) if (counts[r * K + k] > bestCount) { bestCount = counts[r * K + k]; best = k; }
                    id = best;
                }
            }
            float mean = sum != null && total[r] > 0 ? sum[r] / total[r] : 0f;
            cells[r].SetTileColor(colorOf(id, mean));
        }
    }
    // The terrain's color pulled towards the biome's own color, so tiles of one terrain in different biomes look different:
    // grass is pale in tundra, golden in savanna and bright in grassland; woods are dark teal in taiga and deep green in rainforest.
    public Color TintedTerrainColor(BiomeTable table, int biome, TileTerrainType t, float height, float seaRange, float deepest)
    {
        Color baseColor = TerrainColor(t, height, seaRange, deepest);
        if (t == TileTerrainType.Water || biome <= 0) return baseColor;
        Color tint = table.ColorOf(biome);
        switch (t)
        {
            case TileTerrainType.Wood: return Color.Lerp(baseColor, tint * 0.75f, 0.75f);
            case TileTerrainType.Grass: return Color.Lerp(baseColor, tint, 0.8f);
            case TileTerrainType.Snow: return Color.Lerp(baseColor, tint, 0.4f);
            case TileTerrainType.Mountain: return Color.Lerp(baseColor, tint, 0.5f);
            default: return Color.Lerp(baseColor, tint, 0.5f);
        }
    }

    public Color TerrainColor(TileTerrainType t, float height, float seaRange, float deepest)
    {
        switch (t)
        {
            case TileTerrainType.Water:
                return Color.Lerp(new Color(0.30f, 0.62f, 0.86f), new Color(0.04f, 0.13f, 0.42f), Mathf.Sqrt(Mathf.Clamp01((SeaLevel - Mathf.Max(height, deepest)) / seaRange)));
            case TileTerrainType.Grass: return new Color(0.50f, 0.72f, 0.30f);          // (a biome tints these, see TintedTerrainColor)
            case TileTerrainType.Wood: return new Color(0.13f, 0.42f, 0.20f);
            case TileTerrainType.Mountain: return new Color(0.50f, 0.48f, 0.46f);
            case TileTerrainType.Sand: return new Color(0.89f, 0.80f, 0.55f);
            default: return new Color(0.95f, 0.97f, 1f);
        }
    }

    public void SetViewVisible(bool visible)
    {
        if (view != null) view.SetActive(visible);
        if (!visible) SetRegionOutlineVisibility(1f);                 // the other views want their normal outlines
    }

    // ---- level of detail, as seen from the camera (the same numbers the tile shader works out per pixel) ----

    public float CurrentLod { get; private set; }                  // mip level the camera is looking at (fractional)
    public float TileAlpha { get; private set; }                   // 1 = tiles only, 0 = only the regions behind them
    public float OutlineVisibility { get; private set; } = 1f;     // 1 = region outlines fully shown

    void Update()
    {
        FlushFeatureTexture();
        if (view == null || !view.activeSelf || texture == null) return;
        Camera cam = Camera.main;
        if (cam == null || !cam.orthographic || cam.pixelHeight <= 0 || TileSize <= 0f) return;

        // tiles per screen pixel, then the mip level: full detail down to lodFullDetailPixelsPerTile pixels per tile, then
        // lodMipsPerHalving levels per halving of the zoom
        float tilesPerPixel = (2f * cam.orthographicSize / cam.pixelHeight) / TileSize;
        CurrentLod = Mathf.Clamp(Mathf.Log(lodFullDetailPixelsPerTile * tilesPerPixel, 2f) * lodMipsPerHalving, 0f, texture.mipmapCount - 1);

        TileAlpha = 1f - SmoothStep(tileFadeStartLod, Mathf.Max(tileFadeEndLod, tileFadeStartLod + 0.01f), CurrentLod);
        SetRegionOutlineVisibility(SmoothStep(borderFadeStartLod, Mathf.Max(borderFadeEndLod, borderFadeStartLod + 0.01f), CurrentLod));
    }

    // the outlines of the region meshes: they share one material, so this is one number for all of them
    void SetRegionOutlineVisibility(float visibility)
    {
        OutlineVisibility = visibility;
        VoronoiCellObjects regions = GetComponent<VoronoiCellObjects>();
        Material cellMaterial = regions != null ? regions.CellMaterial : null;
        if (cellMaterial != null) cellMaterial.SetFloat("_EdgeFade", visibility);
    }

    static float SmoothStep(float a, float b, float x)
    {
        float t = Mathf.Clamp01((x - a) / (b - a));
        return t * t * (3f - 2f * t);
    }

    void OnDestroy()
    {
        if (view != null) Destroy(view);
        if (texture != null) Destroy(texture);
        if (featureTexture != null) Destroy(featureTexture);
        if (glyphs != null) glyphs.Release();
        if (descriptorGlyphs != null) descriptorGlyphs.Release();
        if (quad != null) Destroy(quad);
        if (material != null) Destroy(material);
        if (defaultBiomeTable != null) Destroy(defaultBiomeTable);
        if (defaultResourceTable != null) Destroy(defaultResourceTable);
        if (defaultPoiTypes != null) foreach (PointOfInterestType t in defaultPoiTypes) if (t != null) Destroy(t);
    }
}
