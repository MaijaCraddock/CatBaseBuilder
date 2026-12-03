using UnityEngine.SceneManagement;

// Scene loading in one place (the Code Monkey way): an enum of the scenes in the build and a static Load, so no script ever types a scene name.
// The scene names must match the files in Assets/Scenes and be listed in the build settings (MainMenuScene first).
public static class Loader
{
    public enum Scene
    {
        MainMenuScene,
        SampleScene,        // the game
    }

    public static void Load(Scene target)
    {
        SceneManager.LoadScene(target.ToString());
    }
}
