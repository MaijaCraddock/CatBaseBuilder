using System.Collections.Generic;
using UnityEngine;

public class Tectonics : MonoBehaviour
{

    private List<List<GameObject>> tectonicPlates = new List<List<GameObject>> ();
    public void GenerateTectonics(Transform VoronoiCellHolder)
    {
        List<int> tectonicList = new List<int> {};
        
        int VoronoiCellId = UnityEngine.Random.Range(0, VoronoiCellHolder.childCount - 1);
        tectonicList.Add(VoronoiCellId);

        for(int tectonic = 0; tectonic < WorldSettings.Instance.tectonicCount; tectonic++)
        {
            while(tectonicList.Contains(VoronoiCellId)){VoronoiCellId = UnityEngine.Random.Range(0, VoronoiCellHolder.childCount - 1); Debug.Log(VoronoiCellId);}
            
            tectonicList.Add(VoronoiCellId);
        }

        for(int tectonic = 0; tectonic < tectonicList.Count; tectonic++)
        {
            tectonicPlates.Add(new List<GameObject>());
            tectonicPlates[tectonic].Add(VoronoiCellHolder.GetChild(tectonicList[tectonic]).gameObject);
            tectonicPlates[tectonic][0].GetComponent<VoronoiCell>().SetColor();
        }

        PropagateTectonics();
    }

    public void ClearTectonics()
    {
        tectonicPlates.Clear();
    }

    //Each plate expands from its sentinel through BFS
    private PropagateTectonics()
    {
        List<Queue<GameObject>> tectonicQueues = new List<Queue<GameObject>>();
        for(int tectonic = 0; tectonic < tectonicPlates.Count(); tectonic++)
        {
            tectonicQueues.Add(new Queue<GameObject>());
        }

        while(tectonicQueues.Count > 0)
        {
            for(int tectonic = 0; tectonic < tectonicPlates.Count(); tectonic++)
            {
                tectonicQueues.Add(new Queue<GameObject>());
            }
        }
    }
}