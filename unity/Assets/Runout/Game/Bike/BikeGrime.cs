using System.Collections;
using System.Collections.Generic;
using Runout.Sim;
using UnityEngine;

namespace Runout.Game
{
    /// Dust, mud and water on the bike's frame paint (port of godot/scripts/bike/grime.gd's rules, drawn the HDRP way):
    /// the frame / swingarm ("paint" parts) get Shaders/Bike/RunoutBikeGrime.shadergraph, whose grime lives inside the
    /// paint's own surface (no second pass), and their vertex colours carry where dirt can gather (BikeGrimeBake: spray off
    /// the tyres by ray cast, crevices, low / underside, edges). Added to every BikeView in play mode.
    ///   Dust: riding dry ground lays a film of its colour (~30 s to full at speed), sand faster.
    ///   Mud: only once the bike is dusty (> 0.4) or wet, slower (~4 min); water washes it (mud ~10 s, dust ~4 s at speed).
    ///   Drying: `mudOld` follows `mud` DRY_T behind while dry: that much is a pale cracked crust in the colour it was laid,
    ///   what came on since is fresh. Hard landings / rattle knock crust off (`flake`), fresh mud fills it back.
    /// Every number is a field (Inspector); `simulate` off = the fields as set (tests, look dev).
    [DisallowMultipleComponent]
    public sealed class BikeGrime : MonoBehaviour
    {
        [Header("Now")]
        [Range(0, 1)] public float dust;
        [Range(0, 1)] public float mud;
        [Range(0, 1), Tooltip("the mud level that has dried into a crust")] public float mudOld;
        [Range(0, 1)] public float wet;
        [Range(0, 1), Tooltip("dried crust knocked off")] public float flake;
        [Tooltip("linear: the ground the dust / fresh mud is made of (followed from the world while riding)")]
        public Color ground = new Color(0.2f, 0.11f, 0.06f);
        [Tooltip("linear: the colour the dried layer was laid in")]
        public Color groundOld = new Color(0.2f, 0.11f, 0.06f);
        [Range(0, 1)] public float sandy;

        [Header("Rules")]
        public bool simulate = true;
        public float dustTime = 30f, mudTime = 240f, dryTime = 90f, washMud = 10f, washDust = 4f, dryWet = 60f;
        [Tooltip("s: the dust / fresh mud colour follows the ground it rides")] public float groundFollow = 6f;

        [Header("Look")]
        [Tooltip("0 look, 1 masks (r spray, g crevice, b low), 2 edges")] public int view;
        public float wetTile = 0.16f, dryTile = 0.24f;

        const float SPLIT_EDGE = 0.025f;   // m

        public bool Ready { get; private set; }
        public string BakeLog { get; private set; } = "";

        Material _mat;
        readonly List<Mesh> _made = new List<Mesh>();
        float _sample;
        RideBootstrap _ride;
        WorldStreamer _world;

        static readonly int ID_G = Shader.PropertyToID("_RunoutGrime"), ID_C = Shader.PropertyToID("_RunoutGrimeCol"),
            ID_CO = Shader.PropertyToID("_RunoutGrimeColOld"), ID_P = Shader.PropertyToID("_RunoutPaint"),
            ID_PF = Shader.PropertyToID("_RunoutPaintFlake"), ID_V = Shader.PropertyToID("_RunoutGrimeView"),
            ID_FT = Shader.PropertyToID("_RunoutPaintFlakes"), ID_MW = Shader.PropertyToID("_RunoutMudWet"),
            ID_MD = Shader.PropertyToID("_RunoutMudDry");

        IEnumerator Start()
        {
            // after the bike has been placed and its meshes cut (BikeChain): two frames
            yield return null; yield return null;
            Setup();
        }

        void Setup()
        {
            var sh = Resources.Load<Shader>("RunoutBikeGrime");
            if (sh == null) { Debug.LogWarning("BikeGrime: RunoutBikeGrime shader graph missing"); return; }
            var parts = new List<MeshFilter>();
            Material paint = null;
            foreach (var mr in GetComponentsInChildren<MeshRenderer>(true))
            {
                var mats = mr.sharedMaterials;
                bool has = false;
                foreach (var m in mats) if (BikeGrimeBake.IsPaint(m)) { has = true; if (paint == null && m.name.StartsWith("BikePaint")) paint = m; }
                var mf = mr.GetComponent<MeshFilter>();
                if (has && mf != null && mf.sharedMesh != null && mf.sharedMesh.isReadable) parts.Add(mf);
            }
            if (parts.Count == 0) { Debug.LogWarning("BikeGrime: no paint parts on " + name); return; }
            _mat = new Material(sh) { name = "Bike grime (frame)", enableInstancing = true };
            SetPaintGlobals(paint);
            // the paint parts' long edges cut to <= SPLIT_EDGE first: the masks are per vertex
            foreach (var mf in parts)
            {
                var m = MeshSubdivide.Split(mf.sharedMesh, SPLIT_EDGE);
                m.name = mf.sharedMesh.name + "_grime";
                mf.sharedMesh = m;
                _made.Add(m);
            }
            var bv = GetComponent<BikeView>();
            var cols = BikeGrimeBake.Bake(bv != null && bv.model != null ? bv.model : transform, parts, out string log);
            BakeLog = log;
            foreach (var mf in parts)
            {
                if (cols.TryGetValue(mf, out var c)) mf.sharedMesh.colors32 = c;
                var mr = mf.GetComponent<MeshRenderer>();
                var mats = mr.sharedMaterials;
                for (int i = 0; i < mats.Length; i++) if (BikeGrimeBake.IsPaint(mats[i])) mats[i] = _mat;
                mr.sharedMaterials = mats;
            }
            _ride = FindFirstObjectByType<RideBootstrap>();
            _world = FindFirstObjectByType<WorldStreamer>();
            Ready = true;
            Debug.Log($"BIKEGRIME {name}: {parts.Count} paint parts, {log}");
        }

        void SetPaintGlobals(Material paint)
        {
            Color pc = new Color(0.6f, 0.035f, 0.035f); float coat = 1f;
            Vector4 pf = new Vector4(0f, 0.65f, 0.5f, 0.85f); float tiles = 45f; Texture flakes = null;
            if (paint != null)
            {
                if (paint.HasProperty("_BaseColor")) pc = paint.GetColor("_BaseColor");
                if (paint.HasProperty("_CoatMask")) coat = paint.GetFloat("_CoatMask");
                if (paint.HasProperty("_MetallicRemapMin"))
                    pf = new Vector4(paint.GetFloat("_MetallicRemapMin"), paint.GetFloat("_MetallicRemapMax"),
                                     paint.GetFloat("_SmoothnessRemapMin"), paint.GetFloat("_SmoothnessRemapMax"));
                if (paint.HasProperty("_MaskMap")) flakes = paint.GetTexture("_MaskMap");
                if (paint.HasProperty("_BaseColorMap")) tiles = Mathf.Max(1f, paint.GetTextureScale("_BaseColorMap").x);
            }
            Color pl = pc.linear;   // (Material.GetColor gives the sRGB colour the Inspector shows)
            Shader.SetGlobalVector(ID_P, new Vector4(pl.r, pl.g, pl.b, coat));
            Shader.SetGlobalVector(ID_PF, pf);
            Shader.SetGlobalTexture(ID_FT, flakes != null ? flakes : Texture2D.grayTexture);
            Shader.SetGlobalTexture(ID_MW, Resources.Load<Texture2D>("Mud/mud_wet") ?? (Texture)Texture2D.grayTexture);
            Shader.SetGlobalTexture(ID_MD, Resources.Load<Texture2D>("Mud/mud_dry") ?? (Texture)Texture2D.grayTexture);
            _tiles = tiles;
        }
        float _tiles = 45f;

        void Update()
        {
            if (!Ready) return;
            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            if (_ride != null && _ride.Sim != null)
            {
                if (simulate) Ride(_ride.Sim, dt);
                FollowGround(_ride.Sim, dt);
            }
            Shader.SetGlobalVector(ID_G, new Vector4(dust, mud, Mathf.Min(mudOld, mud), wet));
            Shader.SetGlobalVector(ID_C, new Vector4(ground.r, ground.g, ground.b, sandy));
            Shader.SetGlobalVector(ID_CO, new Vector4(groundOld.r, groundOld.g, groundOld.b, flake));
            Shader.SetGlobalVector(ID_V, new Vector4(view, _tiles, wetTile, dryTile));
        }

        void Ride(BikeSim s, float dt)
        {
            float v = Mathf.Abs((float)s.v);
            float sp = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(1.5f, 10f, v));
            bool onGround = !s.air;
            long surf = s.surf;
            bool water = onGround && surf == 2;
            if (water)
            {
                wet = Mathf.MoveTowards(wet, 1f, dt * (0.3f + sp));
                mud = Mathf.MoveTowards(mud, 0f, dt / washMud * sp);
                dust = Mathf.MoveTowards(dust, 0f, dt / washDust * sp);
            }
            else
            {
                wet = Mathf.MoveTowards(wet, 0f, dt / dryWet);
                if (onGround && sp > 0f)
                {
                    float sand = surf == 3 ? 1.5f : 1f;
                    if (wet < 0.3f) dust = Mathf.MoveTowards(dust, 1f, dt / dustTime * sp * sand);
                    float gate = Mathf.Max(Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.4f, 0.95f, dust)), wet);
                    float newMud = dt / mudTime * sp * gate * (1f + wet);
                    mud = Mathf.MoveTowards(mud, 1f, newMud);
                    if (newMud > 0f) flake = Mathf.MoveTowards(flake, 0f, newMud * 3f);   // fresh mud fills the gaps
                }
                // the crust: follows the mud dryTime behind while dry
                if (wet < 0.2f) mudOld = Mathf.MoveTowards(mudOld, mud, dt / dryTime * Mathf.Max(0.05f, mud));
            }
            mudOld = Mathf.Min(mudOld, mud);
            // crust knocked off by the bike being shaken (landings / rough ground: the sim's suspension speed)
            float shake = Mathf.Abs((float)s.dg_vF) + Mathf.Abs((float)s.dg_vR);
            if (mudOld > 0.05f && shake > 1.2f) flake = Mathf.MoveTowards(flake, 0.6f, dt * (shake - 1.2f) * 0.08f);
        }
        Color _target = new Color(0.2f, 0.11f, 0.06f); bool _hasTarget; float _sandy;

        /// the dust / fresh mud colour follows the dirt ridden (TerrainField.cl_d: linear) over groundFollow s; the
        /// dried layer's colour follows that dryTime behind (the colour the crust was laid in). The first reading is taken
        /// at once (no fade from the default at the start of a ride).
        void FollowGround(BikeSim s, float dt)
        {
            _sample -= dt;
            if (_world != null && _world.Field != null && _sample <= 0f && !s.air && s.surf != 2)
            {
                _sample = 0.5f;
                // the trail's dirt colour (TerrainField.cl_d, linear: what RoadBake bakes and the road shader draws);
                // off the trail too: what a tyre throws up is the soil under the grass
                _world.Field.color_pre(s.x, s.z);
                var c = _world.Field.cl_d;
                _target = new Color(c.R, c.G, c.B);
                _sandy = s.surf == 3 ? 1f : 0f;
                if (!_hasTarget) { ground = groundOld = _target; sandy = _sandy; _hasTarget = true; }
            }
            float k = 1f - Mathf.Exp(-dt / Mathf.Max(0.1f, groundFollow));
            ground = Color.Lerp(ground, _target, k);
            sandy = Mathf.Lerp(sandy, _sandy, k);
            float ko = 1f - Mathf.Exp(-dt / Mathf.Max(1f, dryTime));
            groundOld = Color.Lerp(groundOld, ground, ko);
        }

        void OnDestroy()
        {
            foreach (var m in _made) if (m != null) Destroy(m);
            if (_mat != null) Destroy(_mat);
        }
    }
}
