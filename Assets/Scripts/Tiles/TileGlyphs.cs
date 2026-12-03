using System.Collections.Generic;
using UnityEngine;

// A font turned into a texture the GPU can draw from. No bitmap font ships with the project, so this renders the glyphs with the engine's font
// system (TileMap.glyphFont / FontSettings), copies the engine's font atlas into a texture of our own (so IMGUI text drawing, which shares the
// font, can never move the glyphs under us) and keeps, per character, where it is in that atlas and how big it is.
//
// Two of these exist (TileMap.Glyphs for the tile occupants, TileMap.DescriptorGlyphs for the text) and both serve:
//  - the tile shader (Unlit/TileMap): one letter per resource tile, from the arrays below (indexed by feature id; id + 128 is the uppercase slot),
//  - RobotRenderer and FogLabelRenderer: one batched mesh of quads, from the character table (Chars).
public class TileGlyphs
{
    public const int Ids = 128;                                // feature ids below TileMap.PoiFeatureBase
    public const int Slots = 256;                              // glyph slots: id = the lowercase glyph, id + 128 = the uppercase one

    // one character in the atlas, sizes in pixels at the size the atlas was rendered at (AtlasFontSize)
    public struct CharGlyph
    {
        public Vector2 uvBL, uvDU, uvDV;                       // uv of the bottom left corner and the steps along the glyph's x and y axes
        public float width, height;                            // the visible box of the glyph
        public float minX, maxX, minY, maxY;                   // that box relative to the pen position on the baseline
        public float advance;
        public float Aspect { get { return height > 0f ? width / height : 1f; } }
    }

    public RenderTexture Atlas { get; private set; }
    public readonly Vector4[] AtlasRect = new Vector4[Slots]; // xy = bottom left uv, zw = uv step along the glyph's x axis
    public readonly Vector4[] AtlasUp = new Vector4[Slots];    // xy = uv step along the glyph's y axis, z = aspect (width / height), w = shown (0 / 1)
    public readonly Vector4[] Colors = new Vector4[Ids];       // per feature id
    public readonly Dictionary<char, CharGlyph> Chars = new Dictionary<char, CharGlyph>();
    public bool CoverageInRed { get; private set; }            // the atlas stores glyph coverage in red (R8) instead of alpha (Alpha8 / RGBA)
    public int Version { get; private set; }                   // goes up with every Build: anything holding uvs must refresh
    public int AtlasFontSize { get; private set; }
    public float CapHeight { get; private set; }               // height of a capital letter in pixels at AtlasFontSize

    FontStyle style = FontStyle.Normal;

    // Renders the glyphs: the resources' letters (both cases, when a table is given) and every printable ASCII character.
    public void Build(ResourceTable table, Font font, FontStyle fontStyle, int fontSize)
    {
        style = fontStyle;
        AtlasFontSize = fontSize;
        for (int i = 0; i < Slots; i++) { AtlasRect[i] = Vector4.zero; AtlasUp[i] = Vector4.zero; }
        for (int i = 0; i < Ids; i++) Colors[i] = Vector4.zero;
        Chars.Clear();
        Version++;
        if (font == null) return;

        // ask for every letter at once, so the engine lays them all into one atlas
        var chars = new System.Text.StringBuilder();
        for (char c = ' '; c <= '~'; c++) chars.Append(c);
        int count = table != null ? Mathf.Min(table.resources.Count, ResourceTable.MaxResources) : 0;
        for (int d = 0; d < count; d++)
        {
            ResourceTable.ResourceDef def = table.resources[d];
            if (def.showGlyph && !string.IsNullOrEmpty(def.glyph)) chars.Append(char.ToLowerInvariant(def.glyph[0])).Append(char.ToUpperInvariant(def.glyph[0]));
        }
        font.RequestCharactersInTexture(chars.ToString(), fontSize, style);

        Texture src = font.material.mainTexture;
        if (src == null) return;
        TextureFormat format = src is Texture2D t2 ? t2.format : TextureFormat.RGBA32;
        CoverageInRed = format == TextureFormat.R8 || format == TextureFormat.R16 || format == TextureFormat.RHalf;

        for (char c = ' '; c <= '~'; c++) AddChar(font, c);
        CharGlyph h;
        CapHeight = Chars.TryGetValue('H', out h) ? h.maxY : fontSize * 0.7f;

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
        Atlas = new RenderTexture(src.width, src.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.Linear) { filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp, name = "Glyph Atlas" };
        Graphics.Blit(src, Atlas);
    }

    void AddChar(Font font, char ch)
    {
        CharacterInfo info;
        if (!font.GetCharacterInfo(ch, out info, AtlasFontSize, style)) return;
        Vector2 bl = info.uvBottomLeft, br = info.uvBottomRight, tl = info.uvTopLeft;
        Chars[ch] = new CharGlyph
        {
            uvBL = bl, uvDU = br - bl, uvDV = tl - bl,
            width = info.glyphWidth, height = info.glyphHeight,
            minX = info.minX, maxX = info.maxX, minY = info.minY, maxY = info.maxY, advance = info.advance
        };
    }

    void SetSlot(Font font, int slot, char ch)
    {
        CharacterInfo info;
        if (!font.GetCharacterInfo(ch, out info, AtlasFontSize, style) || info.glyphHeight <= 0) return;
        Vector2 bl = info.uvBottomLeft, br = info.uvBottomRight, tl = info.uvTopLeft;
        AtlasRect[slot] = new Vector4(bl.x, bl.y, br.x - bl.x, br.y - bl.y);
        AtlasUp[slot] = new Vector4(tl.x - bl.x, tl.y - bl.y, info.glyphWidth / (float)info.glyphHeight, 1f);
    }

    public bool TryGet(char ch, out CharGlyph glyph) { return Chars.TryGetValue(ch, out glyph); }

    public void Release()
    {
        if (Atlas != null) Object.Destroy(Atlas);
        Atlas = null;
    }
}
