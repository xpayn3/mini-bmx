using System;
using UnityEngine;

namespace Runout.Game.Vegetation
{
    /// What the Megascans import made, for the world at runtime (Runout > Vegetation > Import Megascans writes it to
    /// Art/Megascans/_Prefabs/Resources/ScanPlantSet.asset: gitignored with the scans, so a clone without them simply has
    /// no scanned plants). Loaded with Resources.Load<ScanPlantSet>(ScanPlantSet.PATH).
    public class ScanPlantSet : ScriptableObject
    {
        public const string PATH = "ScanPlantSet";

        /// one variant of a scanned plant, ready to draw instanced (Game/World/GrassView): each LOD baked into ONE mesh in
        /// metres with its pivot on the base's centre, finest first; the last may be the scan's billboard (camera-facing card)
        [Serializable]
        public class Plant
        {
            public string name;
            public Mesh[] lods = new Mesh[0];
            public Material[] materials = new Material[0];   // per LOD (the billboard has its own)
            public bool billboard;                            // the last LOD is a billboard card
            public float height;                              // m, the finest LOD as scanned
        }

        public Plant[] grass = new Plant[0];
        public Plant[] bushes = new Plant[0];
        [Tooltip("every LOD-grouped prefab (grass, shrubs, rocks, stumps...)")]
        public GameObject[] prefabs = new GameObject[0];
    }
}
