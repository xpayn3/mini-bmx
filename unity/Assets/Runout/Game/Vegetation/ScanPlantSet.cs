using UnityEngine;

namespace Runout.Game.Vegetation
{
    /// What the Megascans import made, for the world at runtime (Runout > Vegetation > Import Megascans writes it to
    /// Art/Megascans/_Prefabs/Resources/ScanPlantSet.asset: gitignored with the scans, so a clone without them simply has
    /// no scanned plants). Loaded with Resources.Load<ScanPlantSet>(ScanPlantSet.PATH).
    public class ScanPlantSet : ScriptableObject
    {
        public const string PATH = "ScanPlantSet";

        [Tooltip("grass tufts for Unity's terrain details: one mesh + one material on the root each (a variant's LOD1, in metres)")]
        public GameObject[] grassDetails = new GameObject[0];
        [Tooltip("bushes for Unity's terrain details, the same way (a variant's LOD1, in metres)")]
        public GameObject[] bushDetails = new GameObject[0];
        [Tooltip("every LOD-grouped prefab (grass, shrubs, rocks, stumps...)")]
        public GameObject[] prefabs = new GameObject[0];
    }
}
