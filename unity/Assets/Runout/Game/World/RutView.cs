using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;
using Runout.World;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Runout.Game
{
    /// Ruts + tyre prints in a ride (Godot world/ruts.gd). After every physics step both grounded tyres dig the stretch
    /// they rolled (RutField: deeper each pass, sand most, a locked rear twice as much, a sliding rear wider) and press
    /// their tread into the ground (prints; a skid = a plain pressed band). The ride's ground subtracts the depth
    /// (WorldGround.ruts), so the physics rides the grooves. The trail shader (RunoutRoad.hlsl, rd_ruts) reads an 88 m
    /// window round the rider: two RGBAHalf textures, 5 cm texels, toroidal (a tile is copied in only when it comes into
    /// the window or was dug / printed), plus the tread as a small mipmapped texture. Added to every scene with a world.
    public sealed class RutView : MonoBehaviour
    {
        // per surface (0 grass, 1 trail / dirt, 2 water / wet, 3 sand): depth a pass adds in the groove's middle (m), most it gets
        static readonly float[,] DIG = { { 0.004f, 0.035f }, { 0.007f, 0.07f }, { 0.012f, 0.09f }, { 0.02f, 0.11f } };
        const float HALF_W = 0.045f, LIP = 0.4f, LOAD_MIN = 0.3f, LOAD_MAX = 3f, SKID = 2f, PATCH_L = 0.10f, SKID_WIDEN = 1.35f;
        const int WT = 11, T = RutField.TILE, BUDGET = 24;
        const float TILE_M = T * RutField.CELL, FADE_A = 26f, FADE_B = 34f, UP_HZ = 10f;

        [Tooltip("the physics' grooves (off = prints only)")] public bool dig = true;
        public bool prints = true;

        public RutField Field { get; private set; }
        BikeSim _sim;
        WorldStreamer _world;
        FixedStepper _stepper;
        Texture2D _winA, _winB, _blankA, _blankB, _tread;
        readonly Texture2D[] _stA = new Texture2D[BUDGET], _stB = new Texture2D[BUDGET];
        readonly ushort[] _a = new ushort[T * T * 4], _b = new ushort[T * T * 4];
        readonly (int x, int z)[] _slot = new (int, int)[WT * WT];
        readonly HashSet<(int, int)> _need = new HashSet<(int, int)>();
        readonly List<(int tx, int tz)> _dirty = new List<(int, int)>();
        readonly List<(int, int)> _order = new List<(int, int)>();
        (int x, int z) _corner = (int.MinValue, 0);
        float _upT;

        static readonly int RutA = Shader.PropertyToID("_RutA"), RutB = Shader.PropertyToID("_RutB"),
            RutTread = Shader.PropertyToID("_RutTread"), RutWin = Shader.PropertyToID("_RutWin"), RutCtr = Shader.PropertyToID("_RutCtr");

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Hook()
        {
            SceneManager.sceneLoaded -= OnLoaded;
            SceneManager.sceneLoaded += OnLoaded;
            OnLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
        }

        static void OnLoaded(Scene s, LoadSceneMode m)
        {
            var w = Object.FindFirstObjectByType<WorldStreamer>();
            if (w != null && w.GetComponent<RutView>() == null) w.gameObject.AddComponent<RutView>();
        }

        void Awake()
        {
            Field = new RutField();
            Shader.SetGlobalVector(RutWin, Vector4.zero);   // (off until the window holds something)
        }

        /// the ride appears after the scene's Start calls: hook in once it exists
        bool Ready()
        {
            if (_sim != null) return true;
            if (_world == null) _world = GetComponent<WorldStreamer>();
            var rb = FindFirstObjectByType<RideBootstrap>();
            var sh = FindFirstObjectByType<SimHost>();
            if (_world == null || _world.Ground == null || rb == null || rb.Sim == null || sh == null || sh.Stepper == null) return false;
            _sim = rb.Sim;
            _stepper = sh.Stepper;
            _world.Ground.ruts = dig ? Field : null;
            _stepper.AfterStep += Step;
            MakeTextures();
            return true;
        }

        void OnDestroy()
        {
            if (_stepper != null) _stepper.AfterStep -= Step;
            Shader.SetGlobalVector(RutWin, Vector4.zero);
            foreach (var t in new[] { _winA, _winB, _blankA, _blankB, _tread }) if (t != null) Destroy(t);
            for (int i = 0; i < BUDGET; i++) { if (_stA[i] != null) Destroy(_stA[i]); if (_stB[i] != null) Destroy(_stB[i]); }
        }

        // ---- the physics step: dig + print

        void Step()
        {
            var st = _sim;
            if (st == null || st.crash_on) return;
            var f = st.fwd();
            for (int w = 0; w < 2; w++)
            {
                double d = w == 0 ? st.L - st.BB_REAR : -st.BB_REAR;
                float x = (float)(st.x + f.x * d), z = (float)(st.z + f.z * d);
                bool down = !st.air && (w == 0 ? !st.front_air : !st.rear_air);
                long surf = _world.Ground.surface(x, z);
                int si = (int)System.Math.Max(0, System.Math.Min(3, surf));
                if (dig && down && (w == 0 ? st.c_f : st.c_r))
                {
                    double n = w == 0 ? st.n_front : st.n_rear;
                    float load = Mathf.Clamp((float)(n / (9.81 * 0.5)), LOAD_MIN, LOAD_MAX);
                    float add = DIG[si, 0] * load * (w == 1 && st.skid ? SKID : 1f);
                    // sliding sideways the tyre's patch sweeps across its path: the groove widens with the slide angle
                    float hw = HALF_W;
                    if (w == 1)
                    {
                        float s = Mathf.Min(Mathf.Abs((float)st.slip), Mathf.PI * 0.5f);
                        hw = Mathf.Max(HALF_W, 0.5f * (PATCH_L * Mathf.Sin(s) + 2f * HALF_W * Mathf.Cos(s)) + 0.01f);
                        if (st.skid) hw *= SKID_WIDEN;
                        add *= HALF_W / hw;
                    }
                    Field.Stamp(w, x, z, Mathf.Min(hw, 0.2f), add, DIG[si, 1], LIP);
                }
                if (prints)
                {
                    // how dark per surface (Godot game.gd ride_fx): trail darkest, sand, then grass / wet; a skid darker, wider
                    bool on = down && Mathf.Abs((float)st.v) > 0.2f;
                    float ta = si == 1 ? 0.85f : (si == 3 ? 0.75f : 0.45f);
                    bool smear = w == 1 && st.skid;
                    float strength = on ? (smear ? Mathf.Min(1f, ta + 0.2f) : ta) : 0f;
                    float width = w == 0 ? 0.085f : (smear ? 0.12f : 0.095f);
                    Field.StampTrack(w, x, z, width * 0.5f, strength, smear, 0f);
                }
            }
        }

        // ---- the shader's window

        void MakeTextures()
        {
            int n = WT * T;
            _winA = new Texture2D(n, n, TextureFormat.RGBAHalf, false, true) { name = "RutWinA", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat };
            _winB = new Texture2D(n, n, TextureFormat.RGBAHalf, false, true) { name = "RutWinB", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Repeat };
            _blankA = Staging("RutBlankA"); _blankB = Staging("RutBlankB");
            ushort noE = HalfBits.To(RutField.NO_E), half = HalfBits.To(0.5f);
            for (int i = 0; i < T * T; i++)
            {
                _a[4 * i] = 0; _a[4 * i + 1] = noE; _a[4 * i + 2] = 0; _a[4 * i + 3] = 0;
                _b[4 * i] = 0; _b[4 * i + 1] = half; _b[4 * i + 2] = half; _b[4 * i + 3] = 0;
            }
            _blankA.SetPixelData(_a, 0); _blankA.Apply(false);
            _blankB.SetPixelData(_b, 0); _blankB.Apply(false);
            for (int i = 0; i < BUDGET; i++) { _stA[i] = Staging("RutStA" + i); _stB[i] = Staging("RutStB" + i); }
            for (int i = 0; i < _slot.Length; i++) _slot[i] = (int.MinValue, 0);
            _tread = TreadTexture();
            Shader.SetGlobalTexture(RutA, _winA);
            Shader.SetGlobalTexture(RutB, _winB);
            Shader.SetGlobalTexture(RutTread, _tread);
        }

        static Texture2D Staging(string name) => new Texture2D(T, T, TextureFormat.RGBAHalf, false, true) { name = name, filterMode = FilterMode.Point };

        static int Pos(int a, int m) => ((a % m) + m) % m;

        void Update()
        {
            if (!Ready()) return;
            _world.Ground.ruts = dig ? Field : null;
            // every frame: the near layer fades with the distance from the rider (sim / Godot coordinates, as the shader)
            Shader.SetGlobalVector(RutCtr, new Vector4((float)_sim.x, (float)_sim.z, FADE_A, FADE_B));
            if ((_upT -= Time.unscaledDeltaTime) > 0f) return;
            _upT = 1f / UP_HZ;
            var c = ((int)Mathf.Floor((float)(_sim.x / TILE_M)), (int)Mathf.Floor((float)(_sim.z / TILE_M)));
            var corner = (x: c.Item1 - WT / 2, z: c.Item2 - WT / 2);
            Field.TakeDirty(_dirty);
            if (corner != _corner)
            {
                _corner = corner;
                for (int j = 0; j < WT; j++)
                    for (int i = 0; i < WT; i++)
                    {
                        var t = (corner.x + i, corner.z + j);
                        int s = Pos(t.Item1, WT) + Pos(t.Item2, WT) * WT;
                        if (_slot[s] != t) { _slot[s] = t; _need.Add(t); }
                    }
                Shader.SetGlobalVector(RutWin, new Vector4(corner.x * TILE_M, corner.z * TILE_M, TILE_M * WT, 1f));
            }
            foreach (var t in _dirty)
                if (t.tx >= corner.x && t.tz >= corner.z && t.tx < corner.x + WT && t.tz < corner.z + WT) _need.Add(t);
            if (_need.Count == 0) return;
            // nearest first, BUDGET an update
            _order.Clear();
            _order.AddRange(_need);
            if (_order.Count > BUDGET)
                _order.Sort((p, q) => Sq(p, c).CompareTo(Sq(q, c)));
            int used = 0;
            foreach (var t in _order)
            {
                if (used >= BUDGET) break;
                _need.Remove(t);
                if (t.Item1 < corner.x || t.Item2 < corner.z || t.Item1 >= corner.x + WT || t.Item2 >= corner.z + WT) continue;   // (left the window)
                int dx = Pos(t.Item1, WT) * T, dz = Pos(t.Item2, WT) * T;
                Texture2D sa = _blankA, sb = _blankB;
                if (Field.TileHalves(t.Item1, t.Item2, _a, _b))
                {
                    sa = _stA[used]; sb = _stB[used];
                    sa.SetPixelData(_a, 0); sa.Apply(false);
                    sb.SetPixelData(_b, 0); sb.Apply(false);
                    used++;
                }
                Graphics.CopyTexture(sa, 0, 0, 0, 0, T, T, _winA, 0, 0, dx, dz);
                Graphics.CopyTexture(sb, 0, 0, 0, 0, T, T, _winB, 0, 0, dx, dz);
            }
        }

        static int Sq((int, int) a, (int, int) c) { int x = a.Item1 - c.Item1, z = a.Item2 - c.Item2; return x * x + z * z; }

        // ---- the tyre's tread (Godot Ruts.tread_texture): a small tiling texture WITH MIPMAPS, so the knobs show as far as
        // a pixel resolves them and blur into their average beyond, never shimmering. x = across the print 0 (middle) .. 1
        // (its edge), y = two knob rows along it (4.8 cm, repeats). R = depth of the knob dimples 0..1. Symmetric along the
        // print (the shader's direction comes from a doubled angle, either way round).
        const int TREAD_W = 64, TREAD_H = 128;
        const float TREAD_ROW = 0.024f;

        static Texture2D TreadTexture()
        {
            var tex = new Texture2D(TREAD_W, TREAD_H, TextureFormat.R8, true, true)
            { name = "RutTread", wrapMode = TextureWrapMode.Repeat, filterMode = FilterMode.Trilinear, anisoLevel = 8 };
            var px = new Color32[TREAD_W * TREAD_H];
            for (int j = 0; j < TREAD_H; j++)
            {
                float v = (j + 0.5f) / TREAD_H * 2f * TREAD_ROW;
                for (int i = 0; i < TREAD_W; i++)
                {
                    float u = (i + 0.5f) / TREAD_W;
                    byte b = (byte)Mathf.RoundToInt(Mathf.Clamp01(TreadAt(u, v)) * 255f);
                    px[j * TREAD_W + i] = new Color32(b, 0, 0, 255);
                }
            }
            tex.SetPixels32(px);
            tex.Apply(true, true);
            return tex;
        }

        static float Knob(float px, float py, float hx, float hy, float soft)
        {
            float dx = Mathf.Abs(px) - hx, dy = Mathf.Abs(py) - hy;
            float sd = new Vector2(Mathf.Max(dx, 0f), Mathf.Max(dy, 0f)).magnitude + Mathf.Min(Mathf.Max(dx, dy), 0f);
            return 1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-soft, soft, sd));
        }

        static float TreadAt(float u, float v)
        {
            float r = Mathf.Round(v / TREAD_ROW);
            float f = v - r * TREAD_ROW;
            float x = u * 0.5f;
            if (Pos((int)r, 2) == 0)
                return Mathf.Max(Knob(x - 0.17f, f, 0.09f, 0.006f, 0.006f), Knob(x + 0.17f, f, 0.09f, 0.006f, 0.006f));
            float h = Knob(x, f, 0.08f, 0.007f, 0.006f);
            return Mathf.Max(h, Knob(Mathf.Abs(x) - 0.38f, f, 0.07f, 0.005f, 0.006f));
        }
    }
}
