using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.Game
{
    /// Water and dust on the camera lens (port of Godot fx/lens_fx.gd), shown on the Trail camera only (as in Godot).
    /// Water = real drops (LensDrops: pinning, gravity, the air over the glass from the CAMERA's own motion, merging, beads,
    /// rivulets). The Unity way: the drops go to the GPU as one structured buffer and LensPass (an HDRP custom pass after
    /// post-processing) draws them as ONE procedural instanced draw into a half-res lens normal map (Godot used two
    /// SubViewports + MultiMeshes), then refracts the finished frame through it. Dust = one level 0..1 over the scanned dirt
    /// map (Resources/Lens/lens_dirt.png), toward the corners; riding dry dirt / sand builds it, water washes it off.
    /// Clean glass = the pass does nothing.
    public sealed class LensFx : MonoBehaviour
    {
        [Tooltip("water + dust on the lens at all")] public bool on = true;
        [Tooltip("only on the Trail camera (Godot); off = every view")] public bool trailOnly = true;
        [Tooltip("rain falling on the glass, 0..1 (weather; none yet)")] [Range(0f, 1f)] public float rain;
        [Tooltip("air over the glass 0..1; < 0 = from the camera's motion")] public float windOverride = -1f;
        [Tooltip("dust on the glass 0..0.75")] [Range(0f, 0.75f)] public float dust;
        public Color dustCol = new Color(0.62f, 0.55f, 0.45f);   // sRGB
        [Tooltip("s a rivulet takes to dry to ~a third (the air dries it faster)")] public float rivuletLife = 1f;
        [Tooltip("drops a unit of splash (k only sets how many, sizes are the full mix)")] public float sprayDrops = 70f;
        [Tooltip("test: splash every n s (0 = off)")] public float splashEvery;

        const float INERTIA = 0.6f;     // m/s of airflow per m/s^2 of the camera's acceleration (the water lagging)
        const float DUST_WASH = 0.05f;  // /s per unit of water on the glass
        public const float MAP_SCALE = 0.5f;

        public Camera cam;               // the camera that wears the lens (the ride camera)
        public ChaseCamera chase;
        public readonly LensDrops drops = new LensDrops();
        public float wind { get; private set; }
        public float aspect { get; private set; } = 16f / 9f;
        /// the drops / rivulets on the GPU (STRIDE floats = 3 float4 an instance) and how many to draw this frame
        public ComputeBuffer DropBuf { get; private set; }
        public ComputeBuffer TrailBuf { get; private set; }
        public int DropN { get; private set; }
        public int TrailN { get; private set; }
        /// the rivulet map's dry factor this frame (multiplied into it) and whether the water maps are drawn at all
        public float Keep { get; private set; } = 1f;
        public bool MapLive { get; private set; }
        /// the map wants clearing (the first frames, a wipe)
        public bool ClearMap { get; set; } = true;
        public int FrameStepped { get; private set; } = -1;

        Vector2 _flow = new Vector2(0f, 1f);
        Vector3 _camP, _camV, _camA;
        bool _camOk;
        float _wetT = 99f, _spray, _seT;
        CustomPassVolume _vol;
        BikeGrime _grime;

        void OnEnable()
        {
            DropBuf = new ComputeBuffer(LensDrops.MAX * 3, 16);
            TrailBuf = new ComputeBuffer(LensDrops.MAX * 3, 16);
            var go = new GameObject("Lens (custom pass)");
            go.transform.SetParent(transform, false);
            _vol = go.AddComponent<CustomPassVolume>();
            _vol.isGlobal = true;
            _vol.injectionPoint = CustomPassInjectionPoint.AfterPostProcess;   // the finished frame: drops aren't blurred / tonemapped twice
            var p = (LensPass)_vol.AddPassOfType(typeof(LensPass));
            p.name = "Lens water + dust";
            p.fx = this;
        }

        void OnDisable()
        {
            DropBuf?.Release(); DropBuf = null;
            TrailBuf?.Release(); TrailBuf = null;
            if (_vol != null) Destroy(_vol.gameObject);
        }

        /// the pass draws for this camera this frame
        public bool Shows(Camera c)
        {
            if (!on || c == null || c != cam) return false;
            if (trailOnly && chase != null && chase.mode != ChaseCamera.Mode.Trail) return false;
            return MapLive || dust > 0.003f;
        }

        /// water thrown at the glass (0.05 a few drops .. 1 soaked). k sets HOW MANY drops (the fractions add up), not how big
        public void Splash(float k)
        {
            if (k <= 0f) return;
            _wetT = 0f;
            _spray += k * sprayDrops;
            int n = (int)_spray;
            if (n < 1) return;
            _spray -= n;
            drops.Splash(n, aspect, 0.0025f, 0.014f + 0.004f * Mathf.Min(k * 2f, 1f));
        }

        /// dust on the glass: k per second of riding through it, or a bump (a crash); col sRGB
        public void AddDust(float k, Color col)
        {
            dust = Mathf.Clamp(dust + k, 0f, 0.75f);
            dustCol = Color.Lerp(dustCol, col, Mathf.Clamp(k * 4f, 0.02f, 0.5f));
        }

        /// the ride's physics step (Godot game.gd ride_fx): through a lake the spray soaks the lens; riding fast through dry
        /// dust (dirt / sand) slowly dusts it (full in ~1.5 min flat out, a skid's cloud more; a wet bike none)
        public void Ride(Runout.Sim.BikeSim st, float dt, float va, bool inWater, RideDust rd)
        {
            if (_grime == null && Time.frameCount % 60 == 0) _grime = FindFirstObjectByType<BikeGrime>();
            float bikeWet = _grime != null ? _grime.wet : 0f;
            if (st == null || st.air || st.crash_on) return;
            if (inWater && va > 2f) Splash(dt * Mathf.Min(va, 12f) * 0.06f);
            long s = st.surf;
            if (!inWater && (s == 1 || s == 3) && va > 5f)
            {
                float k = dt * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(5f, 16f, va)) * (0.006f + (st.skid_fx ? 0.012f : 0f)) * (1f - Mathf.Clamp01(bikeWet * 2f));
                if (k > 0f) AddDust(k, rd != null ? rd.GroundDust(st.x, st.z, s) : dustCol);
            }
        }

        /// a fast crash on dirt / sand throws a couple of splats of it at the lens
        public void Crash(Runout.Sim.BikeSim st, RideDust rd)
        {
            if (st == null || st.air || System.Math.Abs(st.v) <= 7.0 || (st.surf != 1 && st.surf != 3)) return;
            AddDust(Mathf.Clamp(((float)System.Math.Abs(st.v) - 7f) / 25f, 0.05f, 0.35f), rd != null ? rd.GroundDust(st.x, st.z, st.surf) : dustCol);
        }

        public void Wipe()
        {
            dust = 0f;
            drops.Clear();
            DropN = TrailN = 0;
            ClearMap = true;
            MapLive = false;
            _wetT = 99f;
        }

        void LateUpdate()
        {
            float dt = Time.deltaTime;
            if (chase == null && Time.frameCount % 30 == 0) chase = FindFirstObjectByType<ChaseCamera>();
            if (cam == null || (chase != null && cam.gameObject != chase.gameObject)) cam = chase != null ? chase.GetComponent<Camera>() : Camera.main;
            if (cam == null) return;
            aspect = cam.pixelWidth / Mathf.Max(1f, cam.pixelHeight);
            // the air over the glass from the camera's own motion: forward = down the glass (fanning out), sideways = across it,
            // rising / falling = down / up; its acceleration makes the water lag (swinging round a bend throws it outward)
            var flow = new Vector2(0f, 1f);
            float spd = 0f;
            if (dt > 0f)
            {
                var p = cam.transform.position;
                var v = _camOk ? (p - _camP) / dt : Vector3.zero;
                _camP = p;
                _camOk = true;
                if (v.magnitude > 80f || WorldOrigin.LastShiftFrame == Time.frameCount) v = _camV;   // a cut / teleport / origin shift
                var pv = _camV;
                _camV = Vector3.Lerp(_camV, v, Mathf.Min(1f, dt * 6f));
                _camA = Vector3.Lerp(_camA, (_camV - pv) / dt, Mathf.Min(1f, dt * 4f));
                var inv = Quaternion.Inverse(cam.transform.rotation);
                Vector3 vl = inv * _camV, al = inv * _camA;   // x right, y up, z forward
                var air = new Vector2(-vl.x, Mathf.Max(vl.z, 0f) + vl.y) + new Vector2(-al.x, al.y) * INERTIA;
                spd = air.magnitude;
                if (spd > 0.01f) flow = air / spd;
            }
            _flow = _flow != Vector2.zero ? Vector2.Lerp(_flow, flow, Mathf.Min(1f, dt * 5f)).normalized : flow;
            float wt = windOverride < 0f ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(3f, 17f, spd)) : windOverride;
            wind += (wt - wind) * Mathf.Min(1f, dt * 2.5f);
            if (dt > 0f && dust > 0f) dust = Mathf.Max(0f, dust - dt * DUST_WASH * Mathf.Min(drops.Count / 150f + rain, 1.5f));
            if (splashEvery > 0f && dt > 0f) { _seT += dt; if (_seT >= splashEvery) { _seT = 0f; Splash(0.5f); } }
            if (dt > 0f) drops.Step(Mathf.Min(dt, 0.05f), rain, wind, aspect, 0.5f * aspect, 0.52f, 1f, _flow.x, _flow.y);
            _wetT = drops.Count > 0 || rain > 0f ? 0f : _wetT + dt;
            MapLive = _wetT < rivuletLife * 1.5f;   // keep drying the rivulets after the last drop is gone
            Keep = dt > 0f ? Mathf.Exp(-dt / (rivuletLife / (1f + 2f * wind))) : 1f;
            if (!MapLive) { DropN = TrailN = 0; return; }
            if (dt > 0f) { drops.FillTrails(); TrailN = drops.TrailCount; } else TrailN = 0;   // paused: nothing new painted
            drops.FillDrops();
            DropN = drops.Count;
            if (DropN > 0) DropBuf.SetData(drops.Drops, 0, 0, DropN * LensDrops.STRIDE);
            if (TrailN > 0) TrailBuf.SetData(drops.Trails, 0, 0, TrailN * LensDrops.STRIDE);
            FrameStepped = Time.frameCount;
        }
    }
}
