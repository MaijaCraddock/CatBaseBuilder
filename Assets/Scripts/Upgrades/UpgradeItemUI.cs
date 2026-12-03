using UnityEngine;
using UnityEngine.UI;

// One line of the shop's list (prefab UpgradeListItem): the upgrade's name and, underneath, one rectangle per level (grey = not owned, orange = owned).
public class UpgradeItemUI : MonoBehaviour
{
    [SerializeField] Button button;
    [SerializeField] Text nameText;
    [SerializeField] Image background;
    [SerializeField] RectTransform boxContainer;
    [SerializeField] Image boxPrefab;
    [SerializeField] Color emptyColor = new Color(0.35f, 0.36f, 0.40f, 1f);
    [SerializeField] Color ownedColor = new Color(1f, 0.55f, 0.1f, 1f);
    [SerializeField] Color normalBackground = new Color(0.13f, 0.15f, 0.21f, 1f);
    [SerializeField] Color selectedBackground = new Color(0.22f, 0.28f, 0.45f, 1f);

    Image[] boxes = new Image[0];

    public Button Button { get { return button; } }

    public void Setup(UpgradeSO upgrade)
    {
        nameText.text = upgrade.displayName;
        foreach (Image b in boxes) if (b != null) Destroy(b.gameObject);
        boxes = new Image[upgrade.LevelCount];
        for (int i = 0; i < boxes.Length; i++) boxes[i] = Instantiate(boxPrefab, boxContainer);
    }

    public void Refresh(int owned, bool selected)
    {
        for (int i = 0; i < boxes.Length; i++) boxes[i].color = i < owned ? ownedColor : emptyColor;
        background.color = selected ? selectedBackground : normalBackground;
    }
}
