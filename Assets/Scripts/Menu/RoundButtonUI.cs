using UnityEngine;
using UnityEngine.UI;

// A round picture button (the RoundButton prefab: a dark ring, a pale disc that masks the picture to a circle, the picture). The scripts that own a
// button hand it a sprite here; the picture is cropped to fill the circle (cover fit) around a focus point of the sprite.
public class RoundButtonUI : MonoBehaviour
{
    [SerializeField] Button button;
    [SerializeField] Image icon;

    public Button Button { get { return button; } }

    // focus: the point of the picture (0..1, y from the top) that should sit in the middle; zoom > 1 crops closer
    public void SetIcon(Sprite sprite, Vector2 focus, float zoom)
    {
        icon.sprite = sprite;
        icon.enabled = sprite != null;
        if (sprite == null) return;
        float inner = ((RectTransform)transform).rect.width - 8f;                   // the disc is inset 4 px on every side
        float scale = Mathf.Max(inner / sprite.rect.width, inner / sprite.rect.height) * zoom;
        Vector2 size = new Vector2(sprite.rect.width * scale, sprite.rect.height * scale);
        var rect = (RectTransform)icon.transform;
        rect.sizeDelta = size;
        rect.anchoredPosition = new Vector2(-(focus.x - 0.5f) * size.x, (focus.y - 0.5f) * size.y);
    }
}
