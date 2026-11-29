using System.Collections.Generic;
using UnityEngine;

namespace Runout.Game
{
    /// Sand grains / stones thrown out with the dust and the dirt clods off the tyres (Godot: fx/grit.gd + the chunks of
    /// fx/fx.gd), one GPU particle buffer (Resources/Smoke/Grit.compute): each frame Emit(...) from up to MAX_EMIT points,
    /// then Update() spawns the new ones and steps them all in the smoke sim's air. Drawn by SmokePass (GritDraw.shader).
    public sealed class Grit : System.IDisposable
    {
        public const int MAX = 8192;
        const int MAX_EMIT = 16;
        const int STRIDE = 16 * 4;
        const int MAX_NEW = 2048;   // a frame

        public bool Ok { get; private set; }
        public bool Alive => _alive > 0f;
        public float grainScale = 1f;
        public int Spawned { get; private set; }

        readonly ComputeShader _cs;
        readonly int kSpawn, kStep;
        readonly ComputeBuffer _grains, _emit;
        readonly float[] _em = new float[MAX_EMIT * 16];
        readonly List<(Vector3 p, Vector3 v, float spread, float n, Color col, float kind, float size)> _pts = new List<(Vector3, Vector3, float, float, Color, float, float)>();
        readonly float[] _acc = new float[MAX_EMIT];
        int _head;
        uint _seed = 1;
        float _alive;
        Vector3 _lastTotal;

        public Grit()
        {
            _cs = Resources.Load<ComputeShader>("Smoke/Grit");
            if (_cs == null || !SystemInfo.supportsComputeShaders) return;
            kSpawn = _cs.FindKernel("Spawn"); kStep = _cs.FindKernel("Step");
            _grains = new ComputeBuffer(MAX, STRIDE);
            var zero = new float[MAX * 16];
            for (int i = 0; i < MAX; i++) zero[i * 16 + 13] = -1f;   // life < age: dead
            _grains.SetData(zero);
            _emit = new ComputeBuffer(MAX_EMIT, 16 * 4);
            _lastTotal = WorldOrigin.Total;
            Ok = true;
        }

        /// grains per second from p this frame, thrown at v (+ random spread m/s), colour (sRGB)
        public void Emit(Vector3 p, Vector3 v, float spread, float rate, Color col, float dt)
        {
            if (!Ok || rate <= 0f || _pts.Count >= MAX_EMIT) return;
            _pts.Add((p, v, spread, rate * dt, col, 0f, 0f));
        }

        /// one dirt clod (Godot fx.chunk): size m, thrown at v
        public void Clod(Vector3 p, Vector3 v, Color col, float size = 0.022f)
        {
            if (!Ok || _pts.Count >= MAX_EMIT) return;
            _pts.Add((p, v, 0.3f, 1f, col, 1f, size));
        }

        public void Update(float dt, SmokeSim sim)
        {
            if (!Ok) return;
            dt = Mathf.Clamp(dt, 0f, 0.05f);
            // the new ones: whole grains this frame, the fractions carried per slot
            int total = 0;
            int ne = 0;
            for (int i = 0; i < _pts.Count && ne < MAX_EMIT; i++)
            {
                var e = _pts[i];
                float want = e.n + _acc[ne];
                int c = Mathf.Min(Mathf.FloorToInt(want), MAX_NEW - total);
                _acc[ne] = want - Mathf.FloorToInt(want);
                if (c <= 0) continue;
                Color lc = e.col.linear;
                int o = ne * 16;
                _em[o] = e.p.x; _em[o + 1] = e.p.y; _em[o + 2] = e.p.z; _em[o + 3] = total;
                _em[o + 4] = e.v.x; _em[o + 5] = e.v.y; _em[o + 6] = e.v.z; _em[o + 7] = e.spread;
                _em[o + 8] = lc.r; _em[o + 9] = lc.g; _em[o + 10] = lc.b; _em[o + 11] = e.kind;
                _em[o + 12] = c; _em[o + 13] = e.size; _em[o + 14] = 0f; _em[o + 15] = 0f;
                total += c;
                ne++;
            }
            for (int i = ne; i < MAX_EMIT; i++) _acc[i] *= 0.5f;
            _pts.Clear();
            if (total > 0)
            {
                _emit.SetData(_em, 0, 0, ne * 16);
                _cs.SetBuffer(kSpawn, "_Grains", _grains);
                _cs.SetBuffer(kSpawn, "_Emit", _emit);
                _cs.SetInt("_EmitCount", ne);
                _cs.SetInt("_NewCount", total);
                _cs.SetInt("_Head", _head);
                _cs.SetInt("_Max", MAX);
                _cs.SetInt("_Seed", (int)(_seed++ * 2654435761u >> 1));
                _cs.Dispatch(kSpawn, (total + 63) / 64, 1, 1);
                _head = (_head + total) % MAX;
                Spawned += total;
                _alive = 4f;
            }
            Vector3 tot = WorldOrigin.Total;
            Vector3 shift = tot - _lastTotal;
            _lastTotal = tot;
            if (!Alive) return;
            _alive -= dt;
            _cs.SetBuffer(kStep, "_Grains", _grains);
            _cs.SetInt("_Max", MAX);
            _cs.SetFloat("_Dt", dt);
            _cs.SetVector("_Shift", shift);
            bool has = sim != null && sim.Ok && sim.Active;
            Vector2 o2 = has ? sim.OriginU : Vector2.zero;
            _cs.SetVector("_Origin", new Vector4(o2.x, o2.y, SmokeSim.HM, 0));
            _cs.SetVector("_SizeM", has ? sim.SizeM : Vector3.one);
            _cs.SetVector("_HasSim", new Vector4(has ? 1 : 0, 0, 0, 0));
            if (has)
            {
                _cs.SetTexture(kStep, "_Hmap", sim.HmapTex);
                _cs.SetTexture(kStep, "_Vel", sim.VelTex);
            }
            else
            {
                _cs.SetTexture(kStep, "_Hmap", Texture2D.blackTexture);
                _cs.SetTexture(kStep, "_Vel", _black3 ??= Black3());
            }
            _cs.Dispatch(kStep, MAX / 64, 1, 1);
        }

        static Texture3D _black3;
        static Texture3D Black3()
        {
            var t = new Texture3D(1, 1, 1, TextureFormat.RGBAHalf, false);
            t.SetPixels(new[] { Color.clear });
            t.Apply();
            return t;
        }

        /// what GritDraw needs (pixPerM: view metres per pixel per metre of distance)
        public void SetDraw(MaterialPropertyBlock mpb, SmokeSim sim, float pixPerM)
        {
            bool has = sim != null && sim.Ok && sim.Active;
            mpb.SetBuffer("_Grains", _grains);
            Vector2 o = has ? sim.OriginU : Vector2.zero;
            mpb.SetVector("_GOrigin", new Vector4(o.x, o.y, SmokeSim.HM, has ? 1 : 0));
            mpb.SetVector("_GSizeM", has ? sim.SizeM : Vector3.one);
            if (has) { mpb.SetTexture("_GLight", sim.LightTex); mpb.SetTexture("_GHmap", sim.HmapTex); }
            else { mpb.SetTexture("_GLight", _black3 ??= Black3()); mpb.SetTexture("_GHmap", Texture2D.blackTexture); }
            Vector3 sc = sim != null ? sim.SunCol : new Vector3(3, 2.8f, 2.5f), ac = sim != null ? sim.AmbCol : new Vector3(0.5f, 0.6f, 0.8f);
            Vector3 sd = sim != null ? sim.SunDir : Vector3.up;
            mpb.SetVector("_GSun", new Vector4(sc.x, sc.y, sc.z, grainScale));
            mpb.SetVector("_GAmb", ac);
            mpb.SetVector("_GSunDir", sd);
            mpb.SetVector("_GPix", new Vector4(pixPerM, 0, 0, 0));
        }

        public void Dispose()
        {
            _grains?.Release();
            _emit?.Release();
            Ok = false;
        }
    }
}
