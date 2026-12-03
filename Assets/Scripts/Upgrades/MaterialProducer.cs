using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

// The ship's own workshop (the Produce button on the ship screen): each click picks the next material (then "off"), and while one is picked the ship
// makes 1 of it every `secondsPerItem` seconds straight into the stock. It lives on the always-active canvas object, so it keeps producing while the
// ship screen is closed (the simulation runs on scaled time like the robots).
public class MaterialProducer : MonoBehaviour
{
    [SerializeField] RobotManager robotManager;
    [SerializeField] Button button;
    [SerializeField] Text label;
    [SerializeField] float secondsPerItem = 3f;

    int choice = -1;                    // index into the resource names, -1 = off
    float timer;

    public string Chosen
    {
        get
        {
            List<string> names = robotManager != null ? robotManager.RobotResourceNames() : null;
            return names != null && choice >= 0 && choice < names.Count ? names[choice] : null;
        }
    }

    void Start()
    {
        if (robotManager == null) robotManager = FindAnyObjectByType<RobotManager>();
        button.onClick.AddListener(Cycle);
        RefreshLabel();
    }

    void Cycle()
    {
        int count = robotManager.RobotResourceNames().Count;
        choice = choice + 1 >= count ? -1 : choice + 1;
        timer = 0f;
        RefreshLabel();
    }

    void Update()
    {
        if (robotManager == null || Chosen == null) return;
        timer += Time.deltaTime;
        while (timer >= secondsPerItem) { timer -= secondsPerItem; robotManager.AddToStock(Chosen, 1); }
    }

    void RefreshLabel()
    {
        string c = Chosen;
        label.text = c == null ? "Produce\n(click to choose a material)" : "Producing " + c + "\n1 per " + secondsPerItem.ToString("0.#") + " s (click for next)";
    }
}
