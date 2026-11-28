using UnityEngine;

namespace Runout.Game
{
    /// The trail surface's look (Shaders/Terrain/RunoutRoad.hlsl, in the RunoutTerrain Shader Graph): hands the shader its
    /// photo scans (Art/Resources/TrailScan, Poly Haven CC0, the same as Godot's), the floating origin (patterns sit in
    /// Godot world coordinates, so they never jump when the origin shifts and match Godot) and its knobs, live in Play mode.
    /// The per-tile data (where the trail is, its frame, the dirt colour) comes from WorldStreamer (RoadBake).
    [ExecuteAlways]
    [DefaultExecutionOrder(10001)]   // after WorldOrigin's shift this frame
    public sealed class RoadSurface : MonoBehaviour
    {
        [Header("Road")]
        [Tooltip("0 = the plain dirt colour only")] [Range(0f, 1f)] public float on = 1f;
        [Tooltip("how far the dirt's edge wanders in / out (m x)")] [Range(0f, 2f)] public float edgeWander = 1f;
        [Tooltip("how wide the edge fades into the land")] [Range(0f, 2f)] public float edgeFade = 1f;
        [Tooltip("the dirt's brightness from the land beside it (0 = Godot's palette colour)")] [Range(0f, 1f)] public float dirtMatch = 0.8f;
        [Tooltip("how much of the palette's orange-brown hue is taken out")] [Range(0f, 1f)] public float dirtDesaturate = 0.5f;
        [Header("Scans")]
        [Tooltip("how much of the scans' light / dark / grey shows on the dirt")] [Range(0f, 1.5f)] public float scanColour = 0.85f;
        [Tooltip("stones breaking out past the dirt's edge into the land")] [Range(0f, 2f)] public float stonyShoulder = 1f;
        [Range(0f, 2f)] public float scanRelief = 1f;
        [Tooltip("stones stand up close to the camera (0 = off)")] [Range(0f, 2f)] public float parallax = 1f;
        [Header("Marks")]
        [Tooltip("depth of the worn lines / prints / grit (x the real cm)")] [Range(0f, 3f)] public float lineRelief = 1f;
        [Tooltip("share of 26 m stretches with a playful mark (donut, eight, slalom, skid arc)")] [Range(0f, 1f)] public float playfulMarks = 0.34f;
        [Tooltip("0 none, 1 normal, 2 every wet road")] [Range(0f, 2f)] public float puddles = 1f;
        [Header("Land")]
        [Tooltip("land layers read hex-tiled (no repeats lining up into a grid from afar; 3 reads instead of 1)")] public bool hexTiling = true;
        [Tooltip("slow colour patches over the land (~25 m / ~5 m / ~110 m)")] [Range(0f, 0.6f)] public float landPatches = 0.26f;
        [Tooltip("the dirt / land edge blends through the land layers' own height maps (0 = noise only, as Godot)")] [Range(0f, 1f)] public float landHeightBlend = 0.8f;
        [Tooltip("the trail's edge profile (bank face, gutter) sharpened per pixel beyond the 0.25 m terrain")] [Range(0f, 2f)] public float profileSharpen = 1f;
        [Header("Unity extras")]
        [Tooltip("damp soil gets a little glossier (porous wet ground)")] [Range(0f, 1f)] public float wetGloss = 0.35f;
        [Tooltip("the relief's hollows darken HDRP's ambient + reflections")] [Range(0f, 1f)] public float reliefAO = 0.6f;
        [Tooltip("specular anti-aliasing: sub-pixel bumps widen the highlight instead of sparkling")] [Range(0f, 2f)] public float specAA = 1f;
        [Tooltip("the trail's scan relief on the normal")] [Range(0f, 2f)] public float trailBump = 0.9f;
        [Tooltip("0 off, 1 the mark masks (red ridden, green grit, blue water, white prints, yellow skids, magenta stray, cyan playful), 2 dirt weight, 3 dirt colour, 4 scan multiplier, 5 marks / drift / stones, 6 the land under it")]
        [Range(0, 7)] public int debugView = 0;

        static readonly string[] SCANS = { "rocky_trail", "forest_ground_04", "dry_ground_rocks", "forrest_ground_01" };
        static readonly string[] NAMES = { "Rock", "Pack", "Dry", "Lit" };
        bool _loaded;
        // (held here: a global shader texture is no reference, so Unity's unused-asset sweep after a scene load freed them)
        Texture2D[] _scans;

        void OnEnable() => _loaded = false;

        void LoadScans()
        {
            _loaded = true;
            int got = 0;
            for (int i = 0; i < SCANS.Length; i++)
            {
                var col = Resources.Load<Texture2D>("TrailScan/" + SCANS[i] + "_col");
                var nr = Resources.Load<Texture2D>("TrailScan/" + SCANS[i] + "_nr");
                if (col == null || nr == null) { Debug.LogWarning("RoadSurface: missing scan " + SCANS[i]); continue; }
                _scans ??= new Texture2D[SCANS.Length * 2];
                _scans[i * 2] = col;
                _scans[i * 2 + 1] = nr;
                got++;
            }
            if (Application.isPlaying) Debug.Log($"RoadSurface: {got} of {SCANS.Length} trail scans loaded");
        }

        void LateUpdate() => Push();

        void OnValidate() => Push();

        public void Push()
        {
            if (!_loaded || _scans == null || _scans[0] == null) LoadScans();
            if (_scans != null)
                for (int i = 0; i < NAMES.Length; i++)
                {
                    Shader.SetGlobalTexture("_Road" + NAMES[i] + "Col", _scans[i * 2]);
                    Shader.SetGlobalTexture("_Road" + NAMES[i] + "Nr", _scans[i * 2 + 1]);
                }
            var o = GodotSpace.Origin;
            Shader.SetGlobalVector("_RoadOrigin", new Vector4(o.x, o.z, 0f, 0f));
            Shader.SetGlobalVector("_RoadParams0", new Vector4(on, edgeWander, edgeFade, dirtMatch));
            Shader.SetGlobalVector("_RoadParams1", new Vector4(scanColour, stonyShoulder, scanRelief, parallax));
            Shader.SetGlobalVector("_RoadParams2", new Vector4(lineRelief, playfulMarks, puddles, debugView));
            Shader.SetGlobalVector("_RoadParams3", new Vector4(wetGloss, reliefAO, specAA, trailBump));
            Shader.SetGlobalVector("_RoadParams4", new Vector4(dirtDesaturate, landPatches, landHeightBlend, profileSharpen));
            Shader.SetGlobalFloat("_RunoutHexOn", hexTiling ? 1f : 0f);
        }
    }
}
