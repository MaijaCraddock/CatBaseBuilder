using UnityEngine;

public class WorldSettings : MonoBehaviour
{
    public int siteCount = 2000;
    public int tectonicCount = 15;
    [Tooltip("Share of the playable space (everything inside the always-ocean perimeter cells) that is land.")]
    [Range(0.1f, 0.95f)] public float landFraction = 0.7f;
    public float worldSize = 40f;
    public int seed = 1;


    public static WorldSettings Instance { get; private set; }

    private void Awake() {
        Instance = this;

        //set values to json or create new values if missing json

        //call required inits
        Random.InitState(seed);
    }

    //set to new random seed (in production, set to time instead of incrementing)
    public void SetSeed()
    {
        seed++;
        Random.InitState(seed);
    }

    //set to specific seed
    public void SetSeed(int newSeed)
    {
        seed = newSeed;
        Random.InitState(seed);
    }
}
