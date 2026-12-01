using UnityEngine;

//generate a "World" noise/heightmap for biome generation
//then, a cell gives its position, and the getBiome function returns the biome at that position
public class WorldNoise : MonoBehaviour
{

    public float scale = 20f;
    private float offsetX = 1f;
    private float offsetY = 1f;

    public static WorldNoise Instance { get; private set; }

    void Awake() { Instance = this; }

    void Start()
    {
        SetOffsets();
    }

    public void SetOffsets()
    {
        offsetX = UnityEngine.Random.Range(0f, 8 * WorldSettings.Instance.worldSize);
        offsetY = UnityEngine.Random.Range(0f, 8 * WorldSettings.Instance.worldSize);
    }
}
