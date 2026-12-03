using UnityEngine;
using UnityEngine.UI;

// The start screen's UI (the Code Monkey way): the layout is real objects in MainMenuScene (a Canvas with the Embark art, the title, and a box for each button),
// so the boxes can be dragged and restyled in the editor; this script only wires the buttons it is given.
// Play loads the game scene, Settings opens the settings screen (SettingsMenu, which lives in this scene too).
public class MainMenuUI : MonoBehaviour
{
    [SerializeField] Button playButton;
    [SerializeField] Button settingsButton;
    [SerializeField] SettingsMenu settingsMenu;

    void Awake()
    {
        if (playButton != null) playButton.onClick.AddListener(() => Loader.Load(Loader.Scene.SampleScene));
        if (settingsButton != null) settingsButton.onClick.AddListener(() => { if (settingsMenu != null) settingsMenu.Toggle(); });
        Time.timeScale = 1f;
    }
}
