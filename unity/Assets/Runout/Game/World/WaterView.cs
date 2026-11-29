using Runout.Config;
using Runout.Sim;
using Runout.World;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;

namespace Runout.Game
{
    /// The world's lakes and the wake the bike leaves in them (Godot world/terrain_water.gd + water_wake.gd, the Unity way).
    /// The water itself is HDRP's Water System (a calm lake surface at TerrainField.WATER: refraction, absorption,
    /// caustics, sky reflections, foam, all lit by the scene), switched on only while some ground within reach lies under
    /// the water level. The wake is Godot's wave-equation sim as a Custom Render Texture (Runout/WaterWake: a 48 m torus
    /// of 12.5 cm cells round the rider, stepped 60 times a second, idle once the water has settled) handed to the water
    /// as a Water Decal (Runout/WaterWakeDecal: its height = the surface's deformation, its foam = surface foam), so the
    /// ripples bend HDRP's own normals, refraction and reflections. Tyres push it every physics step while they're in the
    /// water, a landing in it throws a ring. Added to every scene with a world, like RutView.
    public sealed class WaterView : MonoBehaviour
    {
        const int N = 512;
        const float CELL = 0.0625f;                // m: 6 cm cells, a sharp V behind each tyre (was 12.5 cm); 128 m
                                                   // floating-origin steps are still whole cells; c dt / dx = 0.48 (< 0.7)
        const float SPAN = N * CELL;               // 32 m: the wake round the rider (the sponge eats it at the edge)
        const WaterSurface.WaterDecalRegionResolution DECAL_RES = WaterSurface.WaterDecalRegionResolution.Resolution1024;
                                                   // the decal region = the sim window, 3 cm a texel (was 64 m at 512: 12.5 cm,
                                                   // which blurred the wake whatever the sim did)
        const float STEP_DT = 1f / 60f;
        const int MAX_STEPS = 2;
        const int MAX_SRC = 32;
        const float WAVE_C = 1.8f;                 // m/s: a rider at 8 m/s leaves a V ~13 deg half-angle, like a boat's
        const float DAMP = 0.9f;                   // /s
        const float IDLE_STOP = 9f;                // s with nothing pushed: the water has settled, stop stepping
        const float REACH = 140f;                  // m: ground under the water level this close = the lake is drawn
        const float REACH_OFF = 230f;              // m: ... and it goes again only once none is this close (hysteresis:
                                                   // riding a shore the 20 m grid caught / missed low spots every scan, the
                                                   // surface flipped on / off every 1-2 s and each switch cost HDRP a big hitch)
        const float OFF_HOLD = 8f;                 // s: and only after this long of dry scans in a row
        const float SHEET = 2048f;                 // m: the water sheet's side, centred on the rider. Not HDRP's infinite ocean:
                                                   // from water level that ran on past the streamed land (~2.5 km) as a sea
        const float SHEET_SNAP = 128f;             // m: it moves in whole world tiles (the floating origin's step)

        [Tooltip("the wake (off = still water)")] public bool wake = true;
        [Tooltip("x the push of the tyres")] public float push = 1f;
        [Tooltip("x the wake's foam")] public float foam = 1f;
        [Tooltip("x the wake's height as drawn (Godot drew its slope x3: real cm-high ripples hardly show through clear water)")] public float height = 2.5f;

        public WaterSurface Surface { get; private set; }
        /// the wake sim's texture (height m, vertical speed, foam): tests read it back
        public RenderTexture WakeTexture => _crt;
        public bool Wet { get; private set; }
        /// pushes and steps this second (tests / diagnostics)
        public int Pushes { get; private set; }
        public int StepsRun { get; private set; }

        BikeSim _sim;
        WorldStreamer _world;
        FixedStepper _stepper;
        CustomRenderTexture _crt;
        Material _wakeMat, _decalMat;
        WaterDecal _decal;
        readonly Vector4[] _src = new Vector4[MAX_SRC];
        int _n;
        float _acc, _idle = 1e9f, _check;
        Vector2Int _cc;
        bool _prevAir, _ccSet;
        double _prevVy;
        int _scanRow = -1; bool _scanWet;
        float _dryFor;

        static readonly int WakeA = Shader.PropertyToID("_WakeA"), WakeB = Shader.PropertyToID("_WakeB"), WakeC = Shader.PropertyToID("_WakeC"),
            WakeSrc = Shader.PropertyToID("_WakeSrc"), WakeTex = Shader.PropertyToID("_WakeTex"), WakeMap = Shader.PropertyToID("_WakeMap"),
            WakeFade = Shader.PropertyToID("_WakeFade");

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
            if (w != null && w.GetComponent<WaterView>() == null) w.gameObject.AddComponent<WaterView>();
        }

        bool Ready()
        {
            if (_sim != null) return true;
            if (_world == null) _world = GetComponent<WorldStreamer>();
            var rb = FindFirstObjectByType<RideBootstrap>();
            var sh = FindFirstObjectByType<SimHost>();
            if (_world == null || _world.Field == null || rb == null || rb.Sim == null || sh == null || sh.Stepper == null) return false;
            _sim = rb.Sim;
            _stepper = sh.Stepper;
            _stepper.AfterStep += Step;
            Build();
            return true;
        }

        void Build()
        {
            var go = new GameObject("Lake Water");
            go.transform.SetParent(transform, false);
            go.transform.position = new Vector3(0f, (float)TerrainField.WATER, 0f);
            go.SetActive(false);   // (configured first: OnEnable registers it with HDRP)
            var s = go.AddComponent<WaterSurface>();
            s.surfaceType = WaterSurfaceType.OceanSeaLake;
            s.geometryType = WaterGeometryType.Quad;
            go.transform.localScale = new Vector3(SHEET, 1f, SHEET);
            // a still lake (user: no waves): no swell at all, only a faint breath of ripples, the wake is the motion
            s.repetitionSize = 250f;
            s.largeWindSpeed = 0.5f;
            s.largeChaos = 0.9f;
            s.largeBand0Multiplier = 0f;
            s.largeBand1Multiplier = 0f;
            s.ripples = true;
            s.ripplesWindSpeed = 1.2f;   // catspaws: the sky's reflection just wobbles, the surface reads flat
            s.ripplesChaos = 0.95f;
            s.ripplesFadeStart = 30f;
            s.ripplesFadeDistance = 150f;
            s.timeMultiplier = 1f;
            // look: a real lake: a near-mirror (still water reflects the sky + shore sharply), dark tea-green body,
            // you see the bed only in the shallows, no wave-tip glow (that's the sea)
            s.startSmoothness = 0.985f;
            s.endSmoothness = 0.96f;
            s.smoothnessFadeStart = 150f;
            s.smoothnessFadeDistance = 600f;
            s.refractionColor = new Color(0.18f, 0.30f, 0.22f);
            s.maxRefractionDistance = 0.6f;
            s.absorptionDistance = 2.2f;
            s.scatteringColor = new Color(0.025f, 0.065f, 0.045f);
            s.ambientScattering = 0.06f;
            s.heightScattering = 0f;
            s.displacementScattering = 0f;
            s.directLightTipScattering = 0.05f;
            s.directLightBodyScattering = 0.15f;
            // caustics from the ripples only (the swell bands are off), faint, cheapest map
            s.caustics = true;
            s.causticsBand = 2;
            s.causticsResolution = WaterSurface.WaterCausticsResolution.Caustics256;
            s.causticsIntensity = 0.25f;
            s.virtualPlaneDistance = 1.5f;
            // vertices only where the wake can be seen: tessellated near, flat (cheap) further out
            s.tessellation = true;
            s.maxTessellationFactor = 3f;
            s.tessellationFactorFadeStart = 12f;
            s.tessellationFactorFadeRange = 50f;
            // the wake goes in through the decal region round it; no wind foam on a lake (only the wake's own)
            s.deformation = true;
            s.deformationRes = DECAL_RES;
            s.foam = true;
            s.foamResolution = DECAL_RES;
            s.simulationFoamAmount = 0f;
            s.foamSmoothness = 0.5f;
            s.foamColor = new Color(0.88f, 0.90f, 0.88f);
            s.decalRegionSize = new Vector2(SPAN, SPAN);
            Surface = s;

            _wakeMat = new Material(Resources.Load<Shader>("Water/WaterWake")) { hideFlags = HideFlags.DontSave };
            _decalMat = new Material(Resources.Load<Shader>("Water/WaterWakeDecal")) { hideFlags = HideFlags.DontSave };
            _decalMat.EnableKeyword("_AFFECTS_DEFORMATION");
            _decalMat.EnableKeyword("_AFFECTS_FOAM");
            _crt = new CustomRenderTexture(N, N, RenderTextureFormat.ARGBHalf, RenderTextureReadWrite.Linear)
            {
                name = "WaterWake",
                material = _wakeMat,
                doubleBuffered = true,
                updateMode = CustomRenderTextureUpdateMode.OnDemand,
                initializationMode = CustomRenderTextureUpdateMode.OnDemand,
                initializationSource = CustomRenderTextureInitializationSource.TextureAndColor,
                initializationColor = Color.clear,
                wrapMode = TextureWrapMode.Repeat,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.DontSave,
            };
            _crt.Create();
            _crt.Initialize();
            _decalMat.SetTexture(WakeTex, _crt);

            var dgo = new GameObject("Lake Wake");
            dgo.transform.SetParent(transform, false);
            _decal = dgo.AddComponent<WaterDecal>();
            _decal.scaleMode = DecalScaleMode.ScaleInvariant;
            _decal.regionSize = new Vector2(SPAN, SPAN);
            _decal.resolution = new Vector2Int(N, N);
            _decal.updateMode = CustomRenderTextureUpdateMode.Realtime;
            _decal.amplitude = height;
            _decal.material = _decalMat;
            s.decalRegionAnchor = dgo.transform;
            dgo.SetActive(false);
        }

        void OnDestroy()
        {
            if (_stepper != null) _stepper.AfterStep -= Step;
            if (_crt != null) { _crt.Release(); Destroy(_crt); }
            if (_wakeMat != null) Destroy(_wakeMat);
            if (_decalMat != null) Destroy(_decalMat);
        }

        /// push the water down at a Unity world point this frame: amount = the speed it is pushed to (m/s; ~0.05 a tyre in a
        /// frame, ~1 a hard landing), radius = the push's size in m (>= ~1.7 cells or the grid can't draw it)
        public void Splash(Vector3 unityPos, float amount, float radius = 0.5f)
        {
            if (!Wet || !wake || amount <= 0f) return;
            var abs = unityPos + WorldOrigin.Total;
            var v = new Vector4(abs.x, abs.z, Mathf.Max(radius, CELL * 1.7f), amount);
            if (_n >= MAX_SRC)
            {
                // a long frame: fold the newest into the nearest queued push (keeps the volume, never drops a landing)
                int k = 0; float bd = 1e9f;
                for (int i = 0; i < _n; i++) { float d = (_src[i].x - v.x) * (_src[i].x - v.x) + (_src[i].y - v.y) * (_src[i].y - v.y); if (d < bd) { bd = d; k = i; } }
                _src[k].w += v.w;
                return;
            }
            _src[_n++] = v;
            _idle = 0f;
            Pushes++;
        }

        /// a sim (Godot space) point -> Splash
        public void SplashSim(double x, double y, double z, float amount, float radius)
            => Splash(GodotSpace.P(new Vector3((float)x, (float)y, (float)z)), amount, radius);

        // ---- the physics step: both tyres push the surface while they're in the water; a landing in it throws a ring

        void Step()
        {
            var st = _sim;
            if (st == null || !Wet) return;
            var g = _world.Ground;
            var f = st.fwd();
            double va = System.Math.Abs(st.v);
            bool landed = _prevAir && !st.air;
            for (int w = 0; w < 2; w++)
            {
                double d = w == 0 ? st.L - st.BB_REAR : -st.BB_REAR;
                double x = st.x + f.x * d, z = st.z + f.z * d;
                if (g.surface(x, z) != 2) continue;
                bool down = !st.air && (w == 0 ? !st.front_air : !st.rear_air);
                if (landed)
                {
                    // Godot game.gd: wk = 0.1 + impact / 24, the vertical speed coming in standing for the impact
                    float wk = Mathf.Clamp(0.1f + (float)System.Math.Max(0.0, -_prevVy) / 24f, 0.1f, 0.4f);
                    SplashSim(x, TerrainField.WATER, z, wk * push, 0.5f);
                }
                else if (down && va > 0.7)
                {
                    // a tyre-sized push (was 0.28-0.3 m, set by the old 12.5 cm cells), twice as hard: about the same water moved
                    float wpush = Mathf.Clamp((float)va / 10f, 0f, 1.4f) * 28f * (float)FixedStepper.Dt * (w == 0 ? 0.8f : 1f);
                    SplashSim(x, TerrainField.WATER, z, wpush * push, w == 0 ? 0.18f : 0.2f);
                }
            }
            _prevAir = st.air;
            _prevVy = st.vy;
        }

        void Update()
        {
            if (!Ready()) return;
            ScanForWater();
            if (!Wet) return;
            {
                var b = GodotSpace.P(new Vector3((float)_sim.x, 0f, (float)_sim.z)) + WorldOrigin.Total;
                var c = new Vector3(Mathf.Round(b.x / SHEET_SNAP) * SHEET_SNAP, 0f, Mathf.Round(b.z / SHEET_SNAP) * SHEET_SNAP) - WorldOrigin.Total;
                Surface.transform.position = new Vector3(c.x, (float)TerrainField.WATER, c.z);
            }
            if (_decal.gameObject.activeSelf != wake) _decal.gameObject.SetActive(wake);
            _decal.amplitude = height;
            if (!wake) return;

            // centre the window on the bike (whole cells, absolute: the floating origin moves Unity, not these)
            var bikeU = GodotSpace.P(new Vector3((float)_sim.x, 0f, (float)_sim.z));
            var abs = bikeU + WorldOrigin.Total;
            var nc = new Vector2Int(Mathf.FloorToInt(abs.x / CELL), Mathf.FloorToInt(abs.z / CELL));
            if (!_ccSet) { _cc = nc; _ccSet = true; }

            _idle += Time.deltaTime;
            if (_idle > IDLE_STOP) { _n = 0; _acc = 0f; StepsRun = 0; return; }
            _acc += Mathf.Min(Time.deltaTime, 0.1f);
            int steps = 0;
            while (_acc >= STEP_DT && steps < MAX_STEPS) { _acc -= STEP_DT; steps++; }
            if (steps == MAX_STEPS) _acc = Mathf.Min(_acc, STEP_DT);
            StepsRun = steps;
            if (steps == 0) return;   // pushes wait for the next step

            for (int i = _n; i < MAX_SRC; i++) _src[i] = Vector4.zero;
            _wakeMat.SetVector(WakeA, new Vector4(STEP_DT, WAVE_C * WAVE_C / (CELL * CELL), DAMP, _n));
            _wakeMat.SetVector(WakeB, new Vector4(CELL, N, 1f / steps, 0f));
            _wakeMat.SetVector(WakeC, new Vector4(_cc.x, _cc.y, nc.x, nc.y));
            _wakeMat.SetVectorArray(WakeSrc, _src);
            _crt.Update(steps);
            _n = 0;
            _cc = nc;

            // the decal over the window, its texels mapped back onto the torus (absolute metres)
            var centreAbs = new Vector3((nc.x + 0.5f) * CELL, 0f, (nc.y + 0.5f) * CELL);
            _decal.transform.position = new Vector3(centreAbs.x - WorldOrigin.Total.x, (float)TerrainField.WATER, centreAbs.z - WorldOrigin.Total.z);
            _decal.transform.rotation = Quaternion.identity;
            _decalMat.SetVector(WakeMap, new Vector4(centreAbs.x - SPAN * 0.5f, centreAbs.z - SPAN * 0.5f, SPAN, SPAN));
            _decalMat.SetVector(WakeFade, new Vector4(centreAbs.x, centreAbs.z, SPAN * 0.5f, foam));
        }

        /// is any ground within REACH under the water level? A coarse 15 x 15 grid (20 m) over the bike, one row a frame,
        /// the field's own heights (the drawn terrain is the same). Turns the lake on / off.
        void ScanForWater()
        {
            const int G = 15;
            if (_scanRow < 0)
            {
                _check -= Time.deltaTime;
                if (_check > 0f) return;
                _scanRow = 0; _scanWet = false;
            }
            var fld = _world.Field;
            // drawn: look out to REACH_OFF (stays on); dry: REACH (comes on). A bigger grid, same 20-ish m spacing.
            double r = Wet ? REACH_OFF : REACH;
            int gn = Wet ? 23 : G;
            double step = 2.0 * r / (gn - 1), z = _sim.z - r + _scanRow * step;
            for (int i = 0; i < gn && !_scanWet; i++)
                if (fld.height(_sim.x - r + i * step, z) < TerrainField.WATER + 0.05) _scanWet = true;
            if (_scanWet || ++_scanRow >= gn)
            {
                // under the bike itself (a lake smaller than the grid) counts too
                if (!_scanWet && fld.height(_sim.x, _sim.z) < TerrainField.WATER + 0.05) _scanWet = true;
                if (_scanWet) { _dryFor = 0f; SetWet(true); }
                else
                {
                    _dryFor += 0.5f + gn * Time.deltaTime;   // the wait + the rows this scan took
                    if (_dryFor >= OFF_HOLD) SetWet(false);
                }
                _scanRow = -1; _check = 0.5f;
            }
        }

        void SetWet(bool wet)
        {
            if (wet == Wet) return;
            Wet = wet;
            Surface.gameObject.SetActive(wet);
            _decal.gameObject.SetActive(wet && wake);
            if (!wet) { _n = 0; _idle = 1e9f; _crt.Initialize(); }
            Debug.Log($"WATER {(wet ? "on" : "off")} at {_sim.x:0},{_sim.z:0}");
        }
    }
}
