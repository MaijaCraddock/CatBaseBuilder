using UnityEngine;
using UnityEngine.UI;

// Puts a Text in the Descriptors font chosen in the settings (FontSettings), at `baseSize` scaled so capital letters match the reference font, and keeps it
// there when the player picks another font. Put it on every Text of the scene UI and of the prefabs.
[RequireComponent(typeof(Text))]
public class DescriptorFont : MonoBehaviour
{
    [SerializeField] int baseSize = 20;

    Text text;
    int appliedVersion = -1;

    void OnEnable() { Apply(); }
    void Update() { if (appliedVersion != FontSettings.Version) Apply(); }

    void Apply()
    {
        if (FontSettings.Instance == null) return;
        if (text == null) text = GetComponent<Text>();
        FontSettings.Instance.StyleDescriptor(text, baseSize);
        appliedVersion = FontSettings.Version;
    }
}
