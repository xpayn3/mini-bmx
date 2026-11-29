using System;
using System.Collections.Generic;
using Runout.Sim;
using UnityEngine;

namespace Runout.Game
{
    /// Real dust (port of godot/scripts/fx/smoke_sim.gd, same numbers): a 3D grid of air on the GPU
    /// (Resources/Smoke/SmokeSim.compute) that follows the rider and the ground. Each sim step (fixed 60 Hz, at most 2 a
    /// frame): advect (air + dust carried, the box scrolled with the rider, sources splatted in: tyre spray, landings, the
    /// bike's wake), curl-noise turbulence, vorticity confinement, an incompressible pressure solve (red-black Gauss-Seidel,
    /// warm started), the light volume (sun through the dust, sky openness) and occupancy bricks for empty-space skipping.
    /// Drawn by SmokePass (an HDRP custom pass: half-res raymarch + temporal + depth-aware composite).
    /// The grid's axes are Unity's world axes; its corner is kept in "absolute" Unity metres (+ WorldOrigin.Total), so a
    /// floating-origin shift (whole 128 m = 160 heightmap cells) never moves the dust. Heights from the ride's IGround.
    public sealed class SmokeSim : IDisposable
    {
        public const int NX = 128, NY = 32, NZ = 128;
        public const float H = 0.2f;                       // m per voxel -> 25.6 x 6.4 x 25.6 m
        public const int HM = 32;                          // heightmap cells across the box
        public const float HM_CELL = H * NX / HM;          // 0.8 m; the box moves in whole heightmap cells
        public const int MAX_SRC = 64;
        const int PRESSURE_ITERS = 6;
        public const float STEP_DT = 1f / 60f;
        const int MAX_STEPS = 2;
        const float IDLE_STOP = 14f, FADE_OUT = 1f;
        const int BRICK = 8;
        const int SRC_F = 20;

        // tuning (the Dust tab: Tune dust*, read every step)
        public float ahead = 3f, densityFade = 0.07f, velRelax = 0.35f, rise = 0.55f, vorticity = 0.9f, extinction = 0.45f,
            turbulence = 6.5f, turbScale = 0.7f, disperse = 1.3f, disperseReach = 1.6f, wisps = 1.15f;

        public bool Ok { get; private set; }
        public IGround ground;
        public Light sun;
        public Vector2 wind;                                // m/s (Unity x, z)
        public Color dustCol = new Color(0.78f, 0.66f, 0.52f);   // sRGB
        public float speed;                                 // the rider's speed (smoothed)
        public Func<string, double, double> tune;           // Tune.get or null

        // what the renderer / grit read
        public RenderTexture LightTex => _light;
        public RenderTexture ColTex => _colr;
        public RenderTexture OccTex => _occ;
        public RenderTexture VelTex => _velr;
        public RenderTexture DetailTex => _detail;
        public Texture2D HmapTex => _hmTex;
        public bool Active { get; private set; }            // there is dust to draw
        public float Fade { get; private set; }             // 0 drawn .. 1 gone (before a stop)
        public Vector3 Drift => _drift;
        public Vector3 SunDir { get; private set; } = new Vector3(0.4f, 0.8f, 0.3f).normalized;
        public Vector3 SunCol { get; private set; } = new Vector3(3f, 2.8f, 2.5f);   // radiance-ish, not pre-exposed
        public Vector3 AmbCol { get; private set; } = new Vector3(0.5f, 0.6f, 0.78f);
        public Color DustLin { get; private set; }
        /// the grid's corner in the CURRENT Unity world (x, z)
        public Vector2 OriginU => _originA - new Vector2(WorldOrigin.Total.x, WorldOrigin.Total.z);
        public Vector3 SizeM => new Vector3(NX * H, NY * H, NZ * H);
        public Vector3 BoxMin { get; private set; }
        public Vector3 BoxMax { get; private set; }
        /// sun / sky brightness on top of HDRP's light units (the Dust tab has no slider for it: Inspector on RideDust)
        public float sunGain = 1f, skyGain = 1f;

        readonly ComputeShader _cs;
        readonly int kAdvect, kCurl, kConfine, kDiv, kPres, kProj, kLight, kOcc, kClear, kNoise;
        RenderTexture[] _st = new RenderTexture[2], _cm = new RenderTexture[2];
        RenderTexture _curl, _div, _pres, _light, _colr, _velr, _occ, _detail;
        ComputeBuffer _buf;
        readonly float[] _src = new float[MAX_SRC * SRC_F];
        readonly float[] _bytes = new float[MAX_SRC * SRC_F];
        int _n;
        readonly List<(Vector3 p, Vector3 v, float r, float rate, float radial, float t, Color col, float blend)> _emit = new List<(Vector3, Vector3, float, float, float, float, Color, float)>();
        readonly List<(Vector3 p, Vector3 v, float r, Vector3 spin, bool solid, float blend)> _body = new List<(Vector3, Vector3, float, Vector3, bool, float)>();
        float _idle = 1e9f, _acc, _simT;
        bool _stopped = true, _hasOrigin;
        int _cur;
        Vector2 _originA;
        Vector2 _dir = new Vector2(0, -1);
        Vector3 _lastFocus = new Vector3(float.NaN, 0, 0);
        Vector3 _drift;
        Color _colTarget;
        readonly float[] _hm = new float[(HM + 1) * (HM + 1)];
        float _hmMin, _hmMax;
        Texture2D _hmTex;
        readonly Dictionary<long, float> _hcache = new Dictionary<long, float>();
        public int StepsTotal { get; private set; }

        public SmokeSim()
        {
            _colTarget = dustCol;
            _cs = Resources.Load<ComputeShader>("Smoke/SmokeSim");
            if (_cs == null || !SystemInfo.supportsComputeShaders) { Debug.LogWarning("SmokeSim: no compute shader / no compute support"); return; }
            kAdvect = _cs.FindKernel("Advect"); kCurl = _cs.FindKernel("Curl"); kConfine = _cs.FindKernel("Confine");
            kDiv = _cs.FindKernel("Divergence"); kPres = _cs.FindKernel("Pressure"); kProj = _cs.FindKernel("Project");
            kLight = _cs.FindKernel("Light"); kOcc = _cs.FindKernel("Occupancy"); kClear = _cs.FindKernel("Clear"); kNoise = _cs.FindKernel("Noise");
            for (int i = 0; i < 2; i++) { _st[i] = Vol(RenderTextureFormat.ARGBHalf, "smoke_state" + i); _cm[i] = Vol(RenderTextureFormat.ARGBHalf, "smoke_colmass" + i); }
            _curl = Vol(RenderTextureFormat.ARGBHalf, "smoke_curl");
            _light = Vol(RenderTextureFormat.ARGBHalf, "smoke_light");
            _colr = Vol(RenderTextureFormat.ARGBHalf, "smoke_col");
            _velr = Vol(RenderTextureFormat.ARGBHalf, "smoke_vel");
            _div = Vol(RenderTextureFormat.RFloat, "smoke_div");
            _pres = Vol(RenderTextureFormat.RFloat, "smoke_pres");
            _occ = Vol(RenderTextureFormat.RHalf, "smoke_occ", NX / BRICK, NY / BRICK, NZ / BRICK);
            _detail = Vol(RenderTextureFormat.RHalf, "smoke_detail", 64, 64, 64);
            _detail.wrapMode = TextureWrapMode.Repeat;
            _occ.filterMode = FilterMode.Point;
            _buf = new ComputeBuffer(MAX_SRC, SRC_F * 4);
            _hmTex = new Texture2D(HM + 1, HM + 1, TextureFormat.RFloat, false, true) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, name = "smoke_hmap" };
            // the detail noise, once
            _cs.SetTexture(kNoise, "_NoiseOut", _detail);
            _cs.Dispatch(kNoise, 16, 16, 16);
            ClearAll();
            Ok = true;
        }

        static RenderTexture Vol(RenderTextureFormat f, string name, int x = NX, int y = NY, int z = NZ)
        {
            var rt = new RenderTexture(x, y, 0, f, RenderTextureReadWrite.Linear)
            {
                dimension = UnityEngine.Rendering.TextureDimension.Tex3D, volumeDepth = z, enableRandomWrite = true,
                wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, name = name, useMipMap = false
            };
            rt.Create();
            return rt;
        }

        void ClearVol(RenderTexture t)
        {
            _cs.SetInts("_N", t.width, t.height, t.volumeDepth);
            _cs.SetTexture(kClear, "_ClearT", t);
            _cs.Dispatch(kClear, (t.width + 7) / 8, (t.height + 3) / 4, (t.volumeDepth + 7) / 8);
        }

        void ClearAll()
        {
            foreach (var t in new[] { _st[0], _st[1], _cm[0], _cm[1], _light, _colr, _velr, _curl }) ClearVol(t);
            foreach (var t in new[] { _div, _pres, _occ }) ClearVol(t);   // (float views of the same kernel: writes .r)
        }

        // ------------------------------------------------------------ sources (current Unity world, this frame)
        /// dust added per second inside radius r (m); the air inside pulled toward vel (blend /s) + pushed out radially
        /// (m/s); col: the dust's colour (sRGB; alpha 0 = the current tint); spin: rad/s about its centre (a wheel)
        public void AddSource(Vector3 p, Vector3 vel, float r, float rate, float blend = 6f, float radial = 0f, Color col = default, Vector3 spin = default, bool solid = false)
        {
            if (!Ok || _n >= MAX_SRC) return;
            int o = _n * SRC_F;
            Color c = (col.a > 0f ? col : _colTarget).linear;
            _src[o] = p.x; _src[o + 1] = p.y; _src[o + 2] = p.z; _src[o + 3] = r;
            _src[o + 4] = vel.x; _src[o + 5] = vel.y; _src[o + 6] = vel.z; _src[o + 7] = rate;
            _src[o + 8] = blend; _src[o + 9] = radial; _src[o + 10] = 0f; _src[o + 11] = 0f;
            _src[o + 12] = c.r; _src[o + 13] = c.g; _src[o + 14] = c.b; _src[o + 15] = 0f;
            _src[o + 16] = spin.x; _src[o + 17] = spin.y; _src[o + 18] = spin.z; _src[o + 19] = solid ? 1f : 0f;
            _n++;
            if (rate > 0f) _idle = 0f;
        }

        /// a source that keeps going for secs (a landing / crash cloud)
        public void Burst(Vector3 p, Vector3 vel, float r, float rate, float radial, float secs = 0.2f, Color col = default, float blend = 7f)
        {
            if (!Ok) return;
            _emit.Add((p, vel, r, rate, radial, secs, col, blend));
            if (col.a > 0f) Tint(col);
            _idle = 0f;
        }

        /// the bike / rider as solid parts this frame (the air goes round them, the wheels spin it)
        public void SetBody(Vector3 p, Vector3 v, float r, Vector3 spin, bool solid, float blend) => _body.Add((p, v, r, spin, solid, blend));

        public void Tint(Color c) => _colTarget = c;

        public void Reset()
        {
            _hcache.Clear();
            _hasOrigin = false;
            _emit.Clear();
            _n = 0;
            _lastFocus = new Vector3(float.NaN, 0, 0);
        }

        void ReadTune()
        {
            if (tune == null) return;
            float T(string k, float d) => (float)tune(k, d);
            extinction = T("dustOpacity", extinction); wisps = T("dustWisps", wisps); rise = T("dustRise", rise);
            turbulence = T("dustSwirl", turbulence); turbScale = T("dustSwirlSize", turbScale); vorticity = T("dustCurl", vorticity);
            densityFade = T("dustFade", densityFade); disperse = T("dustSpread", disperse); velRelax = T("dustWindCarry", velRelax);
            ahead = T("dustAhead", ahead);
        }

        // ------------------------------------------------------------ per drawn frame
        /// focus: the rider (Unity world), fwd: their travel direction
        public void Step(float dt, Vector3 focus, Vector3 fwd)
        {
            if (!Ok) return;
            float fdt = Mathf.Clamp(dt, 0.001f, 0.1f);
            Vector3 focA = focus + WorldOrigin.Total;
            if (!float.IsNaN(_lastFocus.x))
            {
                float bv = (focA - _lastFocus).magnitude / fdt;
                if (bv < 40f) speed += (bv - speed) * (1f - Mathf.Exp(-fdt * 3f));
            }
            _lastFocus = focA;
            _idle += fdt;
            if (_idle > IDLE_STOP + FADE_OUT)
            {
                _n = 0; _body.Clear(); _emit.Clear();
                Active = false;
                if (!_stopped) { _stopped = true; _hasOrigin = false; ClearAll(); }
                return;
            }
            _stopped = false;
            Active = true;
            Fade = Mathf.Clamp01((_idle - IDLE_STOP) / FADE_OUT);
            _drift += new Vector3(wind.x * 0.6f, 0.12f, wind.y * 0.6f) * fdt;
            _acc += fdt;
            int steps = 0;
            while (_acc >= STEP_DT && steps < MAX_STEPS) { _acc -= STEP_DT; steps++; }
            if (steps == MAX_STEPS) _acc = Mathf.Min(_acc, STEP_DT);
            if (steps == 0)
            {
                for (int i = _emit.Count - 1; i >= 0; i--) { var e = _emit[i]; e.t -= fdt; if (e.t <= 0f) _emit.RemoveAt(i); else _emit[i] = e; }
                _n = 0; _body.Clear();
                return;
            }
            float sdt = STEP_DT;
            ReadTune();
            for (int i = _emit.Count - 1; i >= 0; i--)
            {
                var e = _emit[i];
                AddSource(e.p, e.v, e.r, e.rate, e.blend, e.radial, e.col);
                e.t -= fdt;
                if (e.t <= 0f) _emit.RemoveAt(i); else _emit[i] = e;
            }
            foreach (var b in _body) AddSource(b.p, b.v, b.r, 0f, b.blend, 0f, default, b.spin, b.solid);
            _body.Clear();
            // the box: ahead of the rider along their heading, moved in whole heightmap cells (absolute coordinates)
            var f2 = new Vector2(fwd.x, fwd.z);
            if (f2.magnitude > 0.1f) _dir = Vector2.Lerp(_dir, f2.normalized, 1f - Mathf.Exp(-sdt * 1.2f)).normalized;
            var ext = new Vector2(NX * H, NZ * H);
            Vector2 center = new Vector2(focA.x, focA.z) - _dir * (ext.x * 0.5f - ahead);
            Vector2 want = new Vector2(Mathf.Floor((center.x - ext.x * 0.5f) / HM_CELL), Mathf.Floor((center.y - ext.y * 0.5f) / HM_CELL)) * HM_CELL;
            Vector2Int shift = Vector2Int.zero;
            bool clear = false;
            if (!_hasOrigin) clear = true;
            else if (want != _originA)
            {
                var s = (want - _originA) / H;
                shift = new Vector2Int(Mathf.RoundToInt(s.x), Mathf.RoundToInt(s.y));
                if (Mathf.Abs(shift.x) >= NX || Mathf.Abs(shift.y) >= NZ) { clear = true; shift = Vector2Int.zero; }
            }
            if (clear || want != _originA)
            {
                _originA = want;
                _hasOrigin = true;
                RebuildHmap();
            }
            Vector2 ou = OriginU;
            Array.Clear(_bytes, 0, _bytes.Length);
            for (int i = 0; i < _n; i++)
            {
                int o = i * SRC_F;
                Array.Copy(_src, o, _bytes, o, SRC_F);
                float x = _src[o], y = _src[o + 1], z = _src[o + 2];
                _bytes[o] = (x - ou.x) / H;
                _bytes[o + 1] = (y - GroundU(x, z)) / H;
                _bytes[o + 2] = (z - ou.y) / H;
            }
            int n = _n;
            _n = 0;
            // shading inputs
            dustCol = Color.Lerp(dustCol, _colTarget, 1f - Mathf.Exp(-sdt * 2f));
            DustLin = dustCol.linear;
            Shading();
            BoxMin = new Vector3(ou.x, _hmMin - 0.3f, ou.y);
            BoxMax = new Vector3(ou.x + ext.x, _hmMax + NY * H + 0.3f, ou.y + ext.y);
            if (n > 0) _buf.SetData(_bytes, 0, 0, n * SRC_F);
            for (int k = 0; k < steps; k++)
                GpuStep(sdt, k == 0 ? shift : Vector2Int.zero, clear && k == 0, n, k == 0 && (clear || shift != Vector2Int.zero));
        }

        /// sun (toward it) and its light, sky light: HDRP light units (lux) -> radiance a white lambert surface square to the
        /// sun would give (/ PI); the composite pre-exposes it like the scene
        void Shading()
        {
            if (sun == null || !sun.isActiveAndEnabled)
            {
                sun = null;
                foreach (var l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
                    if (l.type == LightType.Directional && l.isActiveAndEnabled && (sun == null || l.intensity > sun.intensity)) sun = l;
            }
            if (sun == null) return;
            SunDir = -sun.transform.forward;
            Color c = sun.color.linear * (sun.useColorTemperature ? Mathf.CorrelatedColorTemperatureToRGB(sun.colorTemperature) : Color.white);
            float lux = sun.intensity;
            float up = Mathf.Clamp01(SunDir.y);
            Vector3 sc = new Vector3(c.r, c.g, c.b) * (lux / Mathf.PI) * sunGain;
            SunCol = sc;
            // the sky: HDRP's ambient probe when it has one, else a share of the sun (blue, less at a low sun)
            var sh = RenderSettings.ambientProbe;
            var dirs = new[] { Vector3.up };
            var outc = new Color[1];
            sh.Evaluate(dirs, outc);
            Vector3 amb = new Vector3(outc[0].r, outc[0].g, outc[0].b);
            if (amb.magnitude < sc.magnitude * 0.01f) amb = new Vector3(0.5f, 0.6f, 0.78f) * (lux / Mathf.PI) * (0.06f + 0.12f * up);
            AmbCol = amb * skyGain;
        }

        public float GroundU(float x, float z)
        {
            Vector2 ou = OriginU;
            float gx = Mathf.Clamp((x - ou.x) / HM_CELL, 0f, HM - 0.001f), gz = Mathf.Clamp((z - ou.y) / HM_CELL, 0f, HM - 0.001f);
            int i = (int)gx, k = (int)gz;
            float fx = gx - i, fz = gz - k;
            float a = _hm[k * (HM + 1) + i], b = _hm[k * (HM + 1) + i + 1], c = _hm[(k + 1) * (HM + 1) + i], d = _hm[(k + 1) * (HM + 1) + i + 1];
            return Mathf.Lerp(Mathf.Lerp(a, b, fx), Mathf.Lerp(c, d, fx), fz);
        }

        void RebuildHmap()
        {
            int ci = Mathf.RoundToInt(_originA.x / HM_CELL), ck = Mathf.RoundToInt(_originA.y / HM_CELL);
            Vector3 tot = WorldOrigin.Total;
            _hmMin = 1e9f; _hmMax = -1e9f;
            for (int k = 0; k <= HM; k++)
                for (int i = 0; i <= HM; i++)
                {
                    long key = ((long)(ci + i) << 32) ^ (uint)(ck + k);
                    if (!_hcache.TryGetValue(key, out float hv))
                    {
                        hv = 0f;
                        if (ground != null)
                        {
                            var u = new Vector3((ci + i) * HM_CELL - tot.x, 0f, (ck + k) * HM_CELL - tot.z);
                            Vector3 g = GodotSpace.PInv(u);
                            hv = (float)ground.height(g.x, g.z);
                        }
                        _hcache[key] = hv;
                    }
                    _hm[k * (HM + 1) + i] = hv;
                    _hmMin = Mathf.Min(_hmMin, hv); _hmMax = Mathf.Max(_hmMax, hv);
                }
            if (_hcache.Count > 6000) _hcache.Clear();
            _hmTex.SetPixelData(_hm, 0);
            _hmTex.Apply(false);
        }

        void Bind(int k, string name, Texture t) => _cs.SetTexture(k, name, t);

        void Disp(int k, int gx, int gy, int gz) => _cs.Dispatch(k, gx, gy, gz);

        void GpuStep(float dt, Vector2Int shift, bool clear, int n, bool moved)
        {
            if (clear) foreach (var t in new[] { _st[0], _st[1], _cm[0], _cm[1] }) ClearVol(t);
            _simT += dt;
            StepsTotal++;
            float fast = Mathf.Clamp01((speed - 3f) / 9f);
            int p = _cur, q = 1 - p;
            Vector2 ou = OriginU;
            _cs.SetInts("_N", NX, NY, NZ);
            int gx = NX / 8, gy = NY / 4, gz = NZ / 8;
            // advect
            _cs.SetVector("_A", new Vector4(dt, H, shift.x, shift.y));
            _cs.SetVector("_B", new Vector4(wind.x, wind.y, n, _simT));
            _cs.SetVector("_C", new Vector4(densityFade, velRelax, rise * (1f + fast * 1.6f), 6f));
            _cs.SetVector("_D", new Vector4(_originA.x, _originA.y, turbulence * (1f + fast * 1.2f), turbScale));
            _cs.SetVector("_E", new Vector4(disperse * (1f + fast * 0.6f), disperseReach * (1f + fast * 0.5f), 0, 0));
            _cs.SetBuffer(kAdvect, "_Sources", _buf);
            Bind(kAdvect, "_Src", _st[p]); Bind(kAdvect, "_Dst", _st[q]); Bind(kAdvect, "_CSrc", _cm[p]); Bind(kAdvect, "_CDst", _cm[q]);
            Disp(kAdvect, gx, gy, gz);
            // curl + confine
            _cs.SetVector("_P", new Vector4(dt, H, vorticity, 0));
            Bind(kCurl, "_St", _st[q]); Bind(kCurl, "_CurlT", _curl);
            Disp(kCurl, gx, gy, gz);
            Bind(kConfine, "_St", _st[q]); Bind(kConfine, "_CurlR", _curl);
            Disp(kConfine, gx, gy, gz);
            // pressure (warm started unless the box moved under it)
            bool full = moved || clear;
            _cs.SetVector("_P", new Vector4(dt, H, full ? 1f : 0f, 0));
            Bind(kDiv, "_StR", _st[q]); Bind(kDiv, "_Div", _div); Bind(kDiv, "_Pres", _pres);
            Disp(kDiv, gx, gy, gz);
            Bind(kPres, "_Pres", _pres); Bind(kPres, "_DivR", _div);
            int iters = full ? 14 : PRESSURE_ITERS;
            for (int i = 0; i < iters; i++)
            {
                _cs.SetVector("_P", new Vector4(0, H, 1.6f, 0)); Disp(kPres, NX / 16, gy, gz);
                _cs.SetVector("_P", new Vector4(1, H, 1.6f, 0)); Disp(kPres, NX / 16, gy, gz);
            }
            _cs.SetVector("_P", new Vector4(dt, H, 0, 0));
            Bind(kProj, "_St", _st[q]); Bind(kProj, "_PresR", _pres);
            Disp(kProj, gx, gy, gz);
            // light
            _cs.SetVector("_Sun", new Vector4(SunDir.x, SunDir.y, SunDir.z, extinction));
            _cs.SetVector("_P", new Vector4(0, H, 0, 0));
            Bind(kLight, "_Src", _st[q]); Bind(kLight, "_CSrc", _cm[q]);
            Bind(kLight, "_LightOut", _light); Bind(kLight, "_ColOut", _colr); Bind(kLight, "_VelOut", _velr);
            Disp(kLight, gx, gy, gz);
            // occupancy
            _cs.SetInts("_M", NX / BRICK, NY / BRICK, NZ / BRICK);
            Bind(kOcc, "_Src", _st[q]); Bind(kOcc, "_Occ", _occ);
            Disp(kOcc, Mathf.Max(1, NX / BRICK / 4), Mathf.Max(1, NY / BRICK / 4), Mathf.Max(1, NZ / BRICK / 4));
            _cur = q;
        }

        /// debug: the dust in the grid (GPU readback, slow: tests only). Returns (sum of density, max, bad cells)
        public (double sum, float max, int bad) Probe()
        {
            var req = UnityEngine.Rendering.AsyncGPUReadback.Request(_st[_cur]);
            req.WaitForCompletion();
            if (req.hasError) return (0, 0, -1);
            double sum = 0; float mx = 0; int bad = 0;
            for (int l = 0; l < req.layerCount; l++)
            {
                var data = req.GetData<ushort>(l);
                for (int i = 3; i < data.Length; i += 4 * 3)
                {
                    float d = Mathf.HalfToFloat(data[i]);
                    if (float.IsNaN(d) || float.IsInfinity(d)) { bad++; continue; }
                    sum += d; mx = Mathf.Max(mx, d);
                }
            }
            return (sum, mx, bad);
        }

        public void Dispose()
        {
            foreach (var t in new[] { _st[0], _st[1], _cm[0], _cm[1], _curl, _div, _pres, _light, _colr, _velr, _occ, _detail })
                if (t != null) { t.Release(); UnityEngine.Object.Destroy(t); }
            _buf?.Release();
            if (_hmTex != null) UnityEngine.Object.Destroy(_hmTex);
            Ok = false;
        }
    }
}
