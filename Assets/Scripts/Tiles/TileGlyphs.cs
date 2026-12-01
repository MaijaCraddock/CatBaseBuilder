using UnityEngine;

// The letters drawn on resource tiles. No bitmap font ships with the project, so this borrows Unity's built-in font (a
// stand-in for a Dwarf Fortress style tileset: swap it for one later by changing FontToUse). The glyphs are rendered into
// the engine's font atlas, copied into a texture of our own (so IMGUI text drawing, which shares that font, can never move the
// glyphs under us) and sampled point-filtered by the Unlit/TileMap shader, one letter per tile.
//
// Per feature id (resource index + 1) the shader gets: where the glyph sits in the atlas, its aspect, its color, and whether it
// is shown at all (ResourceTable.showGlyph).
public class TileGlyphs
{
    public const int Ids = 128;                                // feature ids below TileMap.PoiFeatureBase
    public const int Slots = 256;                              // glyph slots: id = the lowercase glyph, id + 128 = the uppercase one

    public RenderTexture Atlas { get; private set; }
    public readonly Vector4[] AtlasRect = new Vector4[Slots];  // xy = bottom left uv, zw = uv step along the glyph's x axis
    public readonly Vector4[] AtlasUp = new Vector4[Slots];    // xy = uv step along the glyph's y axis, z = aspect (width / height), w = shown (0 / 1)
    public readonly Vector4[] Colors = new Vector4[Ids];       // per feature id
    public bool CoverageInRed { get; private set; }            // the atlas stores glyph coverage in red (R8) instead of alpha (Alpha8 / RGBA)

    const int FontSize = 48;
    const FontStyle Style = FontStyle.Bold;

    static Font FontToUse() { return Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"); }

    public void Build(ResourceTable table)
    {
        for (int i = 0; i < Slots; i++) { AtlasRect[i] = Vector4.zero; AtlasUp[i] = Vector4.zero; }
        for (int i = 0; i < Ids; i++) Colors[i] = Vector4.zero;
        Font font = FontToUse();
        if (font == null || table == null) return;

        // ask for every letter at once, so the engine lays them all into one atlas
        var chars = new System.Text.StringBuilder();
        int count = Mathf.Min(table.resources.Count, ResourceTable.MaxResources);
        for (int d = 0; d < count; d++)
        {
            ResourceTable.ResourceDef def = table.resources[d];
            if (def.showGlyph && !string.IsNullOrEmpty(def.glyph)) chars.Append(char.ToLowerInvariant(def.glyph[0])).Append(char.ToUpperInvariant(def.glyph[0]));
        }
        if (chars.Length == 0) return;
        font.RequestCharactersInTexture(chars.ToString(), FontSize, Style);

        Texture src = font.material.mainTexture;
        if (src == null) return;
        TextureFormat format = src is Texture2D t2 ? t2.format : TextureFormat.RGBA32;
        CoverageInRed = format == TextureFormat.R8 || format == TextureFormat.R16 || format == TextureFormat.RHalf;

        for (int d = 0; d < count; d++)
        {
            ResourceTable.ResourceDef def = table.resources[d];
            if (!def.showGlyph || string.IsNullOrEmpty(def.glyph)) continue;
            int id = d + 1;
            Color c = def.color;
            Colors[id] = new Vector4(c.r, c.g, c.b, 1f);
            SetSlot(font, id, char.ToLowerInvariant(def.glyph[0]));                 // below the large amount
            SetSlot(font, id + Ids, char.ToUpperInvariant(def.glyph[0]));           // at or above it
        }
        // snapshot the atlas
        if (Atlas != null) Object.Destroy(Atlas);
        Atlas = new RenderTexture(src.width, src.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "Tile Glyph Atlas" };
        Graphics.Blit(src, Atlas);
    }

    void SetSlot(Font font, int slot, char ch)
    {
        CharacterInfo info;
        if (!font.GetCharacterInfo(ch, out info, FontSize, Style) || info.glyphHeight <= 0) return;
        Vector2 bl = info.uvBottomLeft, br = info.uvBottomRight, tl = info.uvTopLeft;
        AtlasRect[slot] = new Vector4(bl.x, bl.y, br.x - bl.x, br.y - bl.y);
        AtlasUp[slot] = new Vector4(tl.x - bl.x, tl.y - bl.y, info.glyphWidth / (float)info.glyphHeight, 1f);
    }

    public void Release()
    {
        if (Atlas != null) Object.Destroy(Atlas);
        Atlas = null;
    }
}
