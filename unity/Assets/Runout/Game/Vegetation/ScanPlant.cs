using UnityEngine;

namespace Runout.Game.Vegetation
{
    /// On every vegetation / rock prefab (Runout > Vegetation > Import Megascans: the scans; > Build Procedural Prefabs:
    /// what Godot generates in code, asset "godot:<name>"): where it came from and what it is, so the world's scatter (Godot: TerrainChunkBuilder._scan_plant / ScanPlants.families) can pick by kind.
    public class ScanPlant : MonoBehaviour
    {
        public enum Kind { Grass, Shrub, Cactus, Rock, Stump, GroundPatch, Surface, Tree }

        public string asset;
        public Kind kind;
    }
}
