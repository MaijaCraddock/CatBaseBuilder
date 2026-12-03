using System.Collections.Generic;
using UnityEngine;

// Which font each kind of text uses. There are two kinds, and the settings screen (SettingsMenu) changes either one at any time:
//  - Descriptors: all the words and numbers: the inspector panel, the names of points of interest, the delivery popups, the fog labels, the
//    buttons, the stock line and messages. Default IBM PS/55 re.
//  - Tile occupants: the letters that stand on tiles: resources, robots, and the letters in the points of interest markers. Default IBM VGA 9x16.
// The options are pixel fonts (see Assets/Fonts/CREDITS.txt). They are all drawn so that they take up the same space as the first one (VGA):
//  - occupants: every letter is fitted into the same box on its tile, so a font only changes the shapes (TileGlyphs / the tile shader),
//  - descriptors: the text size is scaled so the capital letters are as tall as VGA's, then snapped to the font's own pixel grid when that is close,
//    so text is the same height whichever font is chosen and stays crisp.
// The choice is saved with PlayerPrefs. Lives on the TileMap object (VoronoiCellObjects adds it, the options are filled in the scene).
public class FontSettings : MonoBehaviour
{
    public enum Kind { Descriptors, TileOccupants }

    [System.Serializable]
    public class Option
    {
        public string name = "Font";
        public Font font;
        [Tooltip("The font's own pixel grid: sizes that are multiples of it stay crisp (VGA 16, BIOS 8, ANK30 30).")]
        [Min(1)] public int nativeEm = 16;
        [Tooltip("True only for the engine's built-in fallback font, which is smooth and is drawn bold.")]
        public bool smoothFont = false;
    }

    public List<Option> options = new List<Option>();
    [Tooltip("Index in options of the font of the descriptors (default 0: IBM PS/55 re.).")]
    public int descriptors = 0;
    [Tooltip("Index in options of the font of the tile occupants (default 1: IBM VGA 9x16).")]
    public int occupants = 1;
    [Tooltip("Index in options whose capital letters set the reference height (VGA).")]
    public int referenceIndex = 1;

    public static FontSettings Instance { get; private set; }
    public static int Version { get; private set; }               // goes up with every change, text that caches a style compares it
    public static event System.Action Changed;

    const string DescriptorKey = "fonts.descriptors", OccupantKey = "fonts.occupants";
    readonly Dictionary<Font, float> capRatios = new Dictionary<Font, float>();

    void Awake()
    {
        Instance = this;
        EnsureOptions();
        descriptors = Mathf.Clamp(PlayerPrefs.GetInt(DescriptorKey, descriptors), 0, options.Count - 1);
        occupants = Mathf.Clamp(PlayerPrefs.GetInt(OccupantKey, occupants), 0, options.Count - 1);
        referenceIndex = Mathf.Clamp(referenceIndex, 0, options.Count - 1);
        Version++;
    }

    void OnDestroy() { if (Instance == this) Instance = null; }

    // with no options assigned (a scene without them) there is still the engine's built-in font
    void EnsureOptions()
    {
        if (options.Count > 0 && options.TrueForAll(o => o.font != null)) return;
        options.RemoveAll(o => o.font == null);
        if (options.Count == 0)
            options.Add(new Option { name = "Built-in", font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf"), nativeEm = 1, smoothFont = true });
    }

    public Option Get(Kind kind) { return options[Mathf.Clamp(kind == Kind.Descriptors ? descriptors : occupants, 0, options.Count - 1)]; }
    public int IndexOf(Kind kind) { return Mathf.Clamp(kind == Kind.Descriptors ? descriptors : occupants, 0, options.Count - 1); }

    public void Set(Kind kind, int index)
    {
        index = ((index % options.Count) + options.Count) % options.Count;
        if (kind == Kind.Descriptors) { descriptors = index; PlayerPrefs.SetInt(DescriptorKey, index); }
        else { occupants = index; PlayerPrefs.SetInt(OccupantKey, index); }
        PlayerPrefs.Save();
        Version++;
        if (Changed != null) Changed();
    }

    // ---- sizes ----

    public static FontStyle StyleOf(Option option) { return option.smoothFont ? FontStyle.Bold : FontStyle.Normal; }

    // height of a capital letter as a share of the font size, measured on the font itself
    public float CapRatio(Font font)
    {
        float ratio;
        if (capRatios.TryGetValue(font, out ratio)) return ratio;
        const int probe = 64;
        font.RequestCharactersInTexture("H", probe, FontStyle.Normal);
        CharacterInfo info;
        ratio = font.GetCharacterInfo('H', out info, probe, FontStyle.Normal) && info.maxY > 0 ? info.maxY / (float)probe : 0.7f;
        capRatios[font] = ratio;
        return ratio;
    }

    // the size to draw `option` at so its capital letters are as tall as the reference font's at `basePixels`, snapped to the font's pixel grid when close
    public int SizeFor(Option option, int basePixels)
    {
        float reference = CapRatio(options[Mathf.Clamp(referenceIndex, 0, options.Count - 1)].font);
        float own = CapRatio(option.font);
        float size = basePixels * reference / Mathf.Max(own, 0.1f);
        int step = Mathf.Max(1, option.nativeEm);
        float snapped = Mathf.Max(1, Mathf.Round(size / step)) * step;
        if (Mathf.Abs(snapped - size) <= 0.2f * size) size = snapped;
        return Mathf.Max(8, Mathf.RoundToInt(size));
    }

    // the size of the texture the occupant letters are rendered at: about 48 pixels, on the font's pixel grid
    public int AtlasSize(Option option)
    {
        int step = Mathf.Max(1, option.nativeEm);
        return Mathf.Max(step, Mathf.RoundToInt(48f / step) * step);
    }

    // gives an IMGUI style the descriptor font at the same visual size whichever font is picked
    public void StyleDescriptor(GUIStyle style, int basePixels)
    {
        Option option = Get(Kind.Descriptors);
        style.font = option.font;
        style.fontStyle = StyleOf(option);
        style.fontSize = SizeFor(option, basePixels);
    }

    // the same for the tile occupants' font (the letters in the points of interest markers)
    public void StyleOccupant(GUIStyle style, int basePixels)
    {
        Option option = Get(Kind.TileOccupants);
        style.font = option.font;
        style.fontStyle = StyleOf(option);
        style.fontSize = SizeFor(option, basePixels);
    }

    // the same for a uGUI Text
    public void StyleDescriptor(UnityEngine.UI.Text text, int basePixels)
    {
        Option option = Get(Kind.Descriptors);
        text.font = option.font;
        text.fontStyle = StyleOf(option);
        text.fontSize = SizeFor(option, basePixels);
    }
}
