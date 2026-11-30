using Runout.Sim;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Runout.Game
{
    /// The ride camera (Godot camera_rig.gd). TRAIL (default, Godot's default view) = the TrailView director: floats behind
    /// a smoothed rider, looks up the trail and at a flight's landing, lifts over ground that hides them. CHASE = Godot's
    /// chase: behind and above along the heading, only the height smoothed (distance 4.2 m, pitch 17 deg). C switches.
    /// More views: CLOSE (low, near), SIDE, DRONE (high, loose), HELMET (from the rider's head). C / pad Y = next view.
    /// Angle: mouse right drag / pad D-pad orbits (left / right) and tilts (up / down), the wheel zooms. Each view KEEPS the
    /// angle you set (saved per view across sessions); L3 (left stick press) / middle mouse / Home eases that view back to
    /// its own default. V toggles the old ease-back-behind-the-bike after a drag.
    public sealed class ChaseCamera : MonoBehaviour
    {
        public Transform target;
        public float distance = 4.2f, height = 1.6f, lookUp = 0.8f, follow = 4.5f;
        [Tooltip("in the air the camera follows this much more loosely (x its spring rate; 1 = as on the ground): the bike and rider float in the frame")]
        public float airLoose = 0.55f;
        [Tooltip("degrees per pixel of mouse drag")] public float orbitSpeed = 0.25f;
        [Tooltip("ease back behind the bike after letting go (off = every view keeps the angle you set; V toggles)")]
        public bool recentre = false;
        [Tooltip("s after letting go before the view eases back behind the bike (with recentre on)")] public float recentreAfter = 1.5f;
        public float recentreRate = 2.0f;
        [Tooltip("pad D-pad: degrees a second it orbits at full hold (tilt 0.6 of it)")] public float padOrbitRate = 110f;

        public enum Mode { Trail, Chase, Close, Side, Drone, Helmet }
        const int MODES = 6;
        public Mode mode = Mode.Trail;
        [Header("Trail (Godot CameraRig PRESETS.trail)")]
        public float trailDist = 10.5f, trailPitch = 20f, trailFov = 54f, trailOrbit = 0.12f;
        [Tooltip("trail view: how far up the trail it looks (Godot Settings cam_ahead)")] public float lookAhead = 1f;
        [Tooltip("trail view: how quickly it turns after the rider (Godot Settings cam_follow)")] public float followK = 1f;

        [Header("Chase")]
        [Tooltip("Godot's chase view: the height followed through two low-passes read as 2a - b (CameraRig._smooth_y), the rest exact (off = aimed at the drawn bike every frame, the old stand-in)")]
        public bool floatFollow = true;

        // ---- Godot camera_rig.gd _smooth_y: no lag on a steady climb / descent / flight, a rock's kick or a landing's
        // compression comes through at about a sixth, so the frame is seen moving instead of the camera moving with it
        const float Y_TAU = 0.28f;
        float _ys1, _ys2; bool _ysInit;
        float SmoothY(float y, float dt)
        {
            if (!_ysInit || Mathf.Abs(y - (2f * _ys1 - _ys2)) > 4f) { _ys1 = _ys2 = y; _ysInit = true; }
            float k = 1f - Mathf.Exp(-dt / Y_TAU);
            _ys1 += (y - _ys1) * k;
            _ys2 += (_ys1 - _ys2) * k;
            return 2f * _ys1 - _ys2;
        }

        // ---- the user's angle, one per view (yaw deg round the bike, pitch deg tilt, zoom x distance), kept + saved
        readonly float[] _aYaw = new float[MODES], _aPitch = new float[MODES], _aZoom = { 1f, 1f, 1f, 1f, 1f, 1f };
        int M => (int)mode;
        float _yaw { get => _aYaw[M]; set => _aYaw[M] = value; }
        float _pitch { get => _aPitch[M]; set => _aPitch[M] = value; }
        float _zoom { get => _aZoom[M]; set => _aZoom[M] = value; }
        float _idle = 99f;
        bool _resetting, _dirty, _loaded, _snap = true;
        BikeDraw _draw;

        /// per view: distance, camera pitch (deg), base yaw round the bike (deg, 0 = behind), fov, aim height, follow rate
        struct View { public float dist, pitch, yaw, fov, look, follow; }
        static readonly View[] VIEWS =
        {
            new View { dist = 4.2f, pitch = 20.85f, yaw = 0f,  fov = 50f, look = 0.8f,  follow = 4.5f },   // trail (fallback: chase)
            new View { dist = 4.2f, pitch = 20.85f, yaw = 0f,  fov = 50f, look = 0.8f,  follow = 4.5f },   // chase (Godot's)
            new View { dist = 2.6f, pitch = 9f,     yaw = 0f,  fov = 62f, look = 0.75f, follow = 7f },     // close + low
            new View { dist = 5.5f, pitch = 7f,     yaw = 90f, fov = 48f, look = 0.75f, follow = 5f },     // side
            new View { dist = 11f,  pitch = 38f,    yaw = 0f,  fov = 55f, look = 0.4f,  follow = 1.8f },   // drone
            new View { dist = 4.2f, pitch = 20.85f, yaw = 0f,  fov = 82f, look = 0.8f,  follow = 4.5f },   // helmet (fallback: chase)
        };

        const string PREF = "runout.cam.";
        void LoadAngles()
        {
            _loaded = true;
            if (Application.isBatchMode) return;   // (tests: always the defaults)
            mode = (Mode)Mathf.Clamp(PlayerPrefs.GetInt(PREF + "mode", (int)mode), 0, MODES - 1);
            for (int i = 0; i < MODES; i++)
            {
                _aYaw[i] = PlayerPrefs.GetFloat(PREF + i + ".yaw", 0f);
                _aPitch[i] = PlayerPrefs.GetFloat(PREF + i + ".pitch", 0f);
                _aZoom[i] = PlayerPrefs.GetFloat(PREF + i + ".zoom", 1f);
            }
        }
        void SaveAngles()
        {
            _dirty = false;
            if (Application.isBatchMode) return;
            PlayerPrefs.SetInt(PREF + "mode", (int)mode);
            for (int i = 0; i < MODES; i++)
            {
                PlayerPrefs.SetFloat(PREF + i + ".yaw", _aYaw[i]);
                PlayerPrefs.SetFloat(PREF + i + ".pitch", _aPitch[i]);
                PlayerPrefs.SetFloat(PREF + i + ".zoom", _aZoom[i]);
            }
            PlayerPrefs.Save();
        }
        void OnDisable() { if (_dirty) SaveAngles(); }

        /// jump straight to the view (no easing from wherever the camera was: after the replay)
        public void Snap() => SetMode(mode);

        void SetMode(Mode m)
        {
            mode = m;
            _tInit = false; _view.reset(); _fInit = false; _lkInit = false; _hInit = false;
            _resetting = false; _snap = true;
            if (_cam != null) _cam.nearClipPlane = 0.1f;
            SaveAngles();
        }

        void LateUpdate()
        {
            if (target == null) return;
            if (!_loaded) LoadAngles();
            long a0 = AllocProbe.Mark();
            var kb = Keyboard.current; var gp = Time.timeScale > 0f ? Gamepad.current : null;   // (paused: the pad drives the menu)
            if (UiPointer.typing) kb = null;   // (typing in the tuning panel)
            if ((kb != null && kb.cKey.wasPressedThisFrame) || (gp != null && gp.buttonNorth.wasPressedThisFrame))
                SetMode((Mode)(((int)mode + 1) % MODES));
            SpeedFeel();
            if (mode == Mode.Trail && Trail()) { SpeedLook(true); AllocProbe.Add("chase camera", a0); return; }
            if (mode == Mode.Helmet && Helmet()) { SpeedLook(false, 0.4f, 0.3f); AllocProbe.Add("chase camera", a0); return; }
            if (mode == Mode.Side && Side()) { AllocProbe.Add("chase camera", a0); return; }
            View v = VIEWS[M];
            if (_cam != null)
            {
                float fov = mode == Mode.Helmet ? 50f : v.fov;   // (helmet without a head = chase)
                _fovBase = Mathf.Lerp(_fovBase, fov, 1f - Mathf.Exp(-3f * Time.deltaTime));
                _cam.fieldOfView = SpeedFov(_fovBase);
                _cam.nearClipPlane = 0.1f;
            }
            Follow(v);
            SpeedLook(false, mode == Mode.Drone ? 0.5f : 1f);
            AllocProbe.Add("chase camera", a0);
        }

        // ===================================================================== SIDE VIEW (for judging jumps)
        // square to where the bike TRAVELS (not its heading: whips and spins don't swing the view), always on the same side,
        // its height following the bike slowly so a jump rises and falls in the frame; the user's yaw swings it round from
        // square-on, the tilt raises / lowers it, the zoom moves it in / out
        [Header("Side view")]
        [Tooltip("side view: metres to the side of the bike")] public float sideDist = 7f;
        [Tooltip("side view: metres above the bike")] public float sideHeight = 0.9f;
        [Tooltip("side view: lens (vertical degrees)")] public float sideFov = 40f;
        [Tooltip("side view: how quickly it follows the bike's height (1/s; low = the jump rises in the frame)")] public float sideFollowY = 2.5f;
        Vector3 _sFwd; float _sY; bool _sInit;
        bool Side()
        {
            if (_sim == null) { var rb = FindFirstObjectByType<RideBootstrap>(); if (rb != null) _sim = rb.Sim; }
            if (_cam == null) _cam = GetComponent<Camera>();
            if (_draw == null) _draw = target.GetComponentInChildren<BikeDraw>();
            if (_draw == null || !_draw.HasFollow) return false;
            ReadMouse();
            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            Vector3 p = _draw.FollowPos;
            double tr = _sim == null ? double.NaN : (!double.IsNaN(_sim.course) ? _sim.course : _sim.heading - _sim.slip);   // (the travel)
            Vector3 fw = _sim != null && !_sim.crash_on && !double.IsNaN(tr) ? new Vector3(Mathf.Cos((float)tr), 0f, Mathf.Sin((float)tr)) : _draw.FollowFwd;
            fw.y = 0f;
            if (fw.sqrMagnitude < 1e-4f) fw = Vector3.right;
            fw.Normalize();
            if (!_sInit || _snap) { _sFwd = fw; _sY = p.y; _sInit = true; _snap = false; }
            _sFwd = Vector3.Slerp(_sFwd, fw, 1f - Mathf.Exp(-2f * dt)).normalized;
            _sY += (p.y - _sY) * (1f - Mathf.Exp(-sideFollowY * dt));
            Vector3 side = Quaternion.AngleAxis(_yaw, Vector3.up) * Vector3.Cross(Vector3.up, _sFwd).normalized;
            Vector3 aim = new Vector3(p.x, _sY + 0.8f, p.z);
            float d = sideDist * _zoom;
            float el = Mathf.Clamp(Mathf.Atan2(sideHeight, sideDist) * Mathf.Rad2Deg + _pitch, -12f, 85f) * Mathf.Deg2Rad;
            Vector3 pos = aim + side * (d * Mathf.Cos(el)) + Vector3.up * (d * Mathf.Sin(el));
            if (_sim != null && _sim.host != null && _sim.host.terrain != null)
            {
                Vector3 g = GodotSpace.PInv(pos);
                float gy = (float)_sim.host.terrain.height(g.x, g.z) + 0.3f;
                if (pos.y < gy) pos.y = gy;
            }
            transform.position = pos;
            transform.rotation = Quaternion.LookRotation(aim - transform.position, Vector3.up);
            if (_cam != null) { _cam.fieldOfView = sideFov; _cam.nearClipPlane = 0.1f; }
            return true;
        }

        // ===================================================================== SPEED FEEL (Godot game.gd + camera_rig.gd)
        [Header("Speed feel (Godot Settings speed_fx)")]
        public bool speedFx = true;
        [Tooltip("km/h where it begins (full ~61 km/h above it; Godot sfx_start)")] public float speedFrom = 18f;
        [Tooltip("x the wider view at speed (cam_speed_fov)")] public float speedFov = 1f;
        [Tooltip("x how far the camera pulls in at speed: a dolly zoom with the wider view (sfx_pull)")] public float speedPull = 1f;
        [Tooltip("x the horizon tipping into the lean at speed")] public float speedBank = 1f;
        [Tooltip("x the impact shake (cam_shake)")] public float shake = 1f;
        const float SHAKE_YAW = 0.026f, SHAKE_PITCH = 0.026f, SHAKE_ROLL = 0.044f, SHAKE_RATE = 14f, SHAKE_FLOOR = 0.5f;
        const float BUZZ_PITCH = 0.004f, BUZZ_YAW = 0.002f, BUZZ_ROLL = 0.003f, BUZZ_RATE = 22f;   // rad at full roughness, camBuzz 1
        float _speedK, _surge, _vPrev = float.NaN, _bank, _fovBase = 50f, _t;

        /// 0..1 how fast it feels: from speedFrom, full ~17 m/s above it, quick to come, slow to go; a surge while
        /// accelerating hard (Godot: fov_boost = speed_k x 22 + surge x 8 degrees)
        void SpeedFeel()
        {
            if (_sim == null) { var rb = FindFirstObjectByType<RideBootstrap>(); if (rb != null) _sim = rb.Sim; }
            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            _t += dt;
            if (dt <= 0f) return;
            bool on = speedFx && _sim != null && !_sim.crash_on;
            float v = _sim != null ? Mathf.Abs((float)_sim.v) : 0f;
            float acc = float.IsNaN(_vPrev) ? 0f : (v - _vPrev) / dt;
            _vPrev = v;
            float v0 = speedFrom / 3.6f;
            float sk = on ? Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(v0, v0 + 17f, v)) : 0f;
            _speedK += (sk - _speedK) * Mathf.Min(1f, dt * (sk > _speedK ? 2.5f : 1.2f));
            float sg = on ? Mathf.Clamp01(acc / 5f) * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(4f, 12f, v)) : 0f;
            _surge += (sg - _surge) * Mathf.Min(1f, dt * 2f);
        }
        float SpeedFov(float fov) => Mathf.Clamp(fov * (1f + (_speedK * 22f + _surge * 8f) * speedFov / 34f), 5f, 110f);
        float Pull => 1f - 0.3f * speedPull * _speedK;

        /// after the camera is aimed: the horizon tips the way the rider leans with speed, and hits turn the view
        /// (Eiserloh, GDC 2016: trauma = the physics' shake / 0.45, shake = trauma^2, yaw / pitch / roll on smooth noise)
        [Tooltip("motion blur shutter riding slow (Godot LightLab motion_blur 0.35 = the shutter open 35 % of a frame)")]
        public float blurSlow = 0.35f;
        [Tooltip("... and at full speed feel: the world smears more the faster you go (0 = HDRP's motion blur off)")]
        public float blurFast = 1.0f;
        UnityEngine.Rendering.HighDefinition.MotionBlur _mb;
        bool _mbLooked;

        /// HDRP's motion blur (the camera's frame settings already have it): its shutter follows the speed feel. Set on
        /// the global volume's runtime copy of the profile, so the RideVolume asset on disk is never changed
        void SpeedBlur()
        {
            if (!_mbLooked)
            {
                _mbLooked = true;
                foreach (var v in FindObjectsByType<UnityEngine.Rendering.Volume>(FindObjectsSortMode.None))
                {
                    if (!v.isGlobal || v.sharedProfile == null) continue;
                    if (v.profile.TryGet(out _mb)) break;   // (.profile = a copy for this play session)
                }
            }
            if (_mb == null) return;
            float want = Mathf.Max(0f, Mathf.Lerp(blurSlow, blurFast, _speedK));
            if (Mathf.Abs(_mb.intensity.value - want) > 0.005f || !_mb.intensity.overrideState)
            {
                _mb.intensity.Override(want);
                _mb.active = want > 0.001f;
            }
        }

        void SpeedLook(bool directed, float shakeK = 1f, float bankK = 1f)
        {
            SpeedBlur();
            if (_sim == null) return;
            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            _bank += ((float)_sim.bike_lean * 0.13f * speedBank * bankK * _speedK - _bank) * Mathf.Min(1f, dt * 3f);
            float trauma = Mathf.Clamp01((float)_sim.shake * shake * shakeK / 0.45f);
            if (directed) trauma = Mathf.Max(0f, trauma - SHAKE_FLOOR);   // (the trail view ignores small knocks)
            _sim.shake = System.Math.Max(0.0, _sim.shake - dt * 1.2);     // (the camera lets it decay, as in Godot)
            Quaternion r = Quaternion.AngleAxis(_bank * Mathf.Rad2Deg, Vector3.forward);
            if (trauma > 0f)
            {
                float amt = trauma * trauma, ts = _t * SHAKE_RATE;
                r *= Quaternion.Euler(amt * SHAKE_PITCH * Mathf.Rad2Deg * N(ts, 37f), amt * SHAKE_YAW * Mathf.Rad2Deg * N(ts, 11f),
                                      amt * SHAKE_ROLL * Mathf.Rad2Deg * N(ts, 73f));
            }
            // road buzz (rotation only, small; P panel Vibration > camBuzz, 0 = off): how rough it is under the bike now
            float cb = _draw != null ? _draw.BuzzK * (float)_sim.T.get("camBuzz", 0.3) : 0f;
            if (cb > 1e-4f)
            {
                float tb = _t * BUZZ_RATE;
                r *= Quaternion.Euler(cb * BUZZ_PITCH * Mathf.Rad2Deg * N(tb, 5f), cb * BUZZ_YAW * Mathf.Rad2Deg * N(tb, 19f),
                                      cb * BUZZ_ROLL * Mathf.Rad2Deg * N(tb, 41f));
            }
            transform.rotation *= r;
        }
        /// the follow springs' rate in the air (the ride's own eased air blend, so a skip off a bump doesn't loosen it)
        float AirLoose() => _sim != null ? Mathf.Lerp(1f, Mathf.Clamp((float)_sim.T.get("camAirLoose", airLoose), 0.2f, 1f), Mathf.Clamp01((float)_sim.air_k)) : 1f;
        static float N(float t, float row) => Mathf.PerlinNoise(t, row) * 2f - 1f;

        void Follow(View v)
        {
            ReadMouse();
            if (mode == Mode.Chase || mode == Mode.Trail || mode == Mode.Helmet)
            {
                // the chase view's numbers stay the inspector's
                v.dist = distance; v.pitch = Mathf.Atan2(height, distance) * Mathf.Rad2Deg; v.look = lookUp; v.follow = follow;
            }

            // follow the DRAWN bike (BikeDraw moves the model, not the Bike object); without one, the target itself
            if (_draw == null) _draw = target.GetComponentInChildren<BikeDraw>();
            bool drawn = _draw != null && _draw.HasFollow;
            Vector3 raw = drawn ? _draw.FollowPos : target.position;
            // the bike's height smoothed (Godot chase: CameraRig._smooth_y): aimed at the drawn one every frame the camera
            // moved with every bump / bob and the frame looked bolted to the screen, only the wheels moving
            Vector3 tp = floatFollow ? new Vector3(raw.x, SmoothY(raw.y, Time.unscaledDeltaTime), raw.z) : raw;
            Vector3 fwd = drawn ? _draw.FollowFwd : target.right;   // (the sim's forward = the Bike object's local +x)
            fwd.y = 0f;
            if (fwd.sqrMagnitude < 1e-4f) fwd = Vector3.right;
            fwd.Normalize();
            // the drone turns after the heading slowly (it doesn't swing round with every flick of the bars)
            if (mode == Mode.Drone)
            {
                if (_snap || _droneFwd.sqrMagnitude < 0.5f) _droneFwd = fwd;
                _droneFwd = Vector3.Slerp(_droneFwd, fwd, 1f - Mathf.Exp(-1.4f * Time.unscaledDeltaTime)).normalized;
                fwd = _droneFwd;
            }
            // the orbit: the view's own side + the user's yaw round the bike, raised by the view's pitch + the user's tilt
            Vector3 back = Quaternion.AngleAxis(v.yaw + _yaw, Vector3.up) * -fwd;
            float d = v.dist * _zoom * Pull;
            float pitch = Mathf.Clamp(v.pitch + _pitch - 4f * _speedK, -12f, 85f);
            Vector3 off = back * (d * Mathf.Cos(pitch * Mathf.Deg2Rad)) + Vector3.up * (d * Mathf.Sin(pitch * Mathf.Deg2Rad));
            Vector3 want = tp + off;
            // never under the ground (a tilt down into a slope)
            if (_sim != null && _sim.host != null && _sim.host.terrain != null)
            {
                Vector3 wg = GodotSpace.PInv(want);
                float gy = (float)_sim.host.terrain.height(wg.x, wg.z) + 0.3f;
                if (want.y < gy) want.y = gy;
            }
            bool dragging = _idle == 0f;
            float k = dragging || _snap ? 1f : 1f - Mathf.Exp(-v.follow * AirLoose() * Time.unscaledDeltaTime);
            _snap = false;
            transform.position = Vector3.Lerp(transform.position, want, k);
            // the side view looks a little ahead of the bike (room in front of it)
            Vector3 aim = tp + Vector3.up * v.look + (mode == Mode.Side ? fwd * 1.2f : Vector3.zero);
            if ((aim - transform.position).sqrMagnitude > 1e-4f) transform.rotation = Quaternion.LookRotation(aim - transform.position, Vector3.up);
        }
        Vector3 _droneFwd;

        // ===================================================================== HELMET (Godot camera_rig.gd "helmet")
        Transform _head;
        Quaternion _hRot; bool _hInit;
        /// from the rider's head, lightly stabilised (its yaw the bike's travel, its pitch mostly levelled); the user's angle
        /// looks round (yaw / tilt), the zoom narrows the lens. false = no head (no rider yet) or crashed: chase takes it
        bool Helmet()
        {
            if (_sim == null) { var rb = FindFirstObjectByType<RideBootstrap>(); if (rb != null) _sim = rb.Sim; }
            if (_cam == null) _cam = GetComponent<Camera>();
            if (_head == null)
            {
                var r = GameObject.Find("Rider");
                var anim = r != null ? r.GetComponentInChildren<Animator>() : null;
                if (anim != null && anim.isHuman) _head = anim.GetBoneTransform(HumanBodyBones.Head);
            }
            if (_head == null || _sim == null || _sim.crash_on) { _hInit = false; return false; }
            ReadMouse();
            if (_draw == null) _draw = target.GetComponentInChildren<BikeDraw>();
            Vector3 fwd = _draw != null && _draw.HasFollow ? _draw.FollowFwd : target.right;
            Vector3 hf = Vector3.ProjectOnPlane(fwd, Vector3.up);
            if (hf.sqrMagnitude < 1e-4f) hf = Vector3.right;
            hf.Normalize();
            float bikePitch = Mathf.Asin(Mathf.Clamp(fwd.normalized.y, -1f, 1f)) * Mathf.Rad2Deg;
            // looking a little down the trail; the user's yaw / tilt look round
            Quaternion want = Quaternion.LookRotation(hf, Vector3.up)
                              * Quaternion.Euler(-bikePitch * 0.6f + 8f - _pitch, _yaw, 0f);
            float dt = Time.unscaledDeltaTime;
            _hRot = _hInit ? Quaternion.Slerp(_hRot, want, 1f - Mathf.Exp(-14f * dt)) : want;
            _hInit = true;
            // in front of the eyes (the head bone is at the top of the neck), a touch up: the visor not in shot
            transform.position = _head.position + Vector3.up * 0.09f + hf * 0.16f;
            transform.rotation = _hRot;
            if (_cam != null)
            {
                _fovBase = Mathf.Lerp(_fovBase, VIEWS[(int)Mode.Helmet].fov / Mathf.Clamp(_zoom, 0.5f, 3f), 1f - Mathf.Exp(-5f * dt));
                _cam.fieldOfView = SpeedFov(_fovBase);
                _cam.nearClipPlane = 0.05f;
            }
            return true;
        }

        // ===================================================================== TRAIL (Godot camera_rig.gd, directed branch)
        // All of it in sim (Godot) space; GodotSpace.P / PInv convert at the ends.
        readonly TrailView _view = new TrailView();
        TrailView.Course _course;
        bool _courseLooked;
        BikeSim _sim;
        Camera _cam;
        bool _tInit;
        double _hdS = double.NaN, _orbit, _occ, _occV;
        double _psx, _psy, _psz, _pvx, _pvy, _pvz;   // the camera's offset from the rider and its speed (a spring)

        // Godot _float_follow: two low-passes per axis (exact for a steadily moving input); across read as 2a - b (no lag
        // at a steady speed), up / down the second low-pass + a slowly learnt climb rate x its lag
        static readonly double[] FLOAT_TAU = { 0.16, 0.28, 0.16 };
        const double FLOAT_V_TAU = 0.6, FLOAT_LEAD = 1.6, LOOK_W = 8.0, OCC_MAX = 16.0;
        readonly double[] _fa = new double[3], _fb = new double[3], _fx = new double[3], _fo = new double[3], _fp = new double[3];
        double _fvy;
        bool _fInit;
        double _lkx, _lky, _lkvx, _lkvy; bool _lkInit;

        void FloatFollowSim(double px, double py, double pz, double dt)
        {
            _fp[0] = px; _fp[1] = py; _fp[2] = pz;
            double dd = 0;
            for (int i = 0; i < 3; i++) dd += (_fp[i] - _fo[i]) * (_fp[i] - _fo[i]);
            if (!_fInit || dd > 64.0)
            {
                for (int i = 0; i < 3; i++) _fa[i] = _fb[i] = _fx[i] = _fo[i] = _fp[i];
                _fvy = 0; _fInit = true;
            }
            if (dt <= 0.0) return;
            double by = _fb[1];
            for (int i = 0; i < 3; i++)
            {
                double tau = FLOAT_TAU[i], e = System.Math.Exp(-dt / tau), v = (_fp[i] - _fx[i]) / dt, a0 = _fa[i];
                _fa[i] = _fp[i] - v * tau + (a0 - _fx[i] + v * tau) * e;
                double va = (_fa[i] - a0) / dt;
                _fb[i] = _fa[i] - va * tau + (_fb[i] - a0 + va * tau) * e;
                _fx[i] = _fp[i];
            }
            _fvy += ((_fb[1] - by) / dt - _fvy) * (1.0 - System.Math.Exp(-dt / FLOAT_V_TAU));
            for (int i = 0; i < 3; i++) _fo[i] = 2.0 * _fa[i] - _fb[i];
            _fo[1] = _fb[1] + _fvy * FLOAT_TAU[1] * FLOAT_LEAD;
        }

        // Godot _soft_look: the view's yaw / pitch follow the aim on a critically damped spring
        void SoftLookSim(double cx, double cy, double cz, ref double ax, ref double ay, ref double az, double dt)
        {
            double dx = ax - cx, dy = ay - cy, dz = az - cz;
            double l = System.Math.Sqrt(dx * dx + dy * dy + dz * dz);
            double wx = System.Math.Atan2(-dz, dx), wy = System.Math.Atan2(dy, System.Math.Sqrt(dx * dx + dz * dz));
            if (!_lkInit) { _lkx = wx; _lky = wy; _lkvx = _lkvy = 0; _lkInit = true; }
            double xx = BikeSim.ang_diff(_lkx, wx), xy = _lky - wy, e = System.Math.Exp(-LOOK_W * dt);
            double bx = _lkvx + xx * LOOK_W, by = _lkvy + xy * LOOK_W;
            _lkx = wx + (xx + bx * dt) * e; _lky = wy + (xy + by * dt) * e;
            _lkvx = (_lkvx - bx * LOOK_W * dt) * e; _lkvy = (_lkvy - by * LOOK_W * dt) * e;
            ax = cx + System.Math.Cos(_lkx) * System.Math.Cos(_lky) * l;
            ay = cy + System.Math.Sin(_lky) * l;
            az = cz - System.Math.Sin(_lkx) * System.Math.Cos(_lky) * l;
        }

        // Godot _blocked: does the land hide the line from the anchor to the camera at pitch pDeg
        static bool Blocked(IGround g, double pDeg, double bx, double bz, double dy, double fx, double fy, double fz, double dist)
        {
            double pr = pDeg * System.Math.PI / 180.0;
            double hx = -bx * dist * System.Math.Cos(pr), hz = -bz * dist * System.Math.Cos(pr), hy = dist * System.Math.Sin(pr);
            double y0 = dy + 0.6;
            for (int i = 1; i < 21; i++)
            {
                double u = i / 21.0;
                // the LAND only (deck_height): a rock by the trail is no hill in the way
                if (g.deck_height(fx + hx * u, fz + hz * u) + 0.4 > y0 + (fy + hy - y0) * u) return true;
            }
            return false;
        }

        /// false = nothing to direct (no ride yet, or crashed: the chase view takes it)
        bool Trail()
        {
            if (_sim == null) { var rb = FindFirstObjectByType<RideBootstrap>(); if (rb != null) _sim = rb.Sim; }
            if (_cam == null) _cam = GetComponent<Camera>();
            if (_draw == null) _draw = target.GetComponentInChildren<BikeDraw>();
            if (_sim == null || _draw == null || !_draw.HasFollow || _sim.host == null || _sim.host.terrain == null) return false;
            var st = _sim;
            IGround g = st.host.terrain;
            if (st.crash_on) { _tInit = false; _view.reset(); _fInit = false; _lkInit = false; return false; }
            if (!_courseLooked)
            {
                _courseLooked = true;
                var ws = FindFirstObjectByType<WorldStreamer>();
                if (ws != null && ws.Tables != null && ws.Tables.cX != null)
                    _course = new TrailView.Course { X = ws.Tables.cX, Z = ws.Tables.cZ, TX = ws.Tables.cTX, TZ = ws.Tables.cTZ };
            }
            double dt = System.Math.Min(Time.deltaTime, 0.1);
            if (dt <= 0.0) return true;
            ReadMouse();
            // in the air the view goes the way the rider flies (course), leaning into a steered offset; the view's heading
            // turns at most camHeadingRate rad/s (the carve at touch-down swung it in one frame)
            double hd = st.air && !double.IsNaN(st.course) ? st.course : st.heading;
            if (st.air && !double.IsNaN(st.course))
            {
                double sl = BikeSim.ang_diff(st.heading, st.course);
                double w_s = (1.0 - Sm(0.45, 0.8, System.Math.Abs(sl))) * (1.0 - System.Math.Min(1.0, System.Math.Abs(st.stick_yaw)));
                hd = st.course + sl * w_s;
            }
            double hdRate = st.T != null ? st.T.get("camHeadingRate", 3.0) : 3.0;
            if (hdRate > 0.0)
            {
                if (!_tInit || double.IsNaN(_hdS) || System.Math.Abs(BikeSim.ang_diff(hd, _hdS)) > 1.6) _hdS = hd;
                double hdd = BikeSim.ang_diff(hd, _hdS) * (1.0 - System.Math.Exp(-10.0 * dt));
                _hdS += System.Math.Max(-hdRate * dt, System.Math.Min(hdRate * dt, hdd));
                hd = _hdS;
            }
            var f = new V3(System.Math.Cos(hd), 0, -System.Math.Sin(hd));
            Vector3 dg = GodotSpace.PInv(_draw.FollowPos);   // the drawn bike, sim space
            FloatFollowSim(dg.x, dg.y, dg.z, dt);
            double fpx = _fo[0], fpy = _fo[1], fpz = _fo[2], ys = fpy;
            // the user's drag (mouse): an orbit + pitch on top, easing back as in the chase view
            _orbit += ((double)trailOrbit - _yaw * Mathf.Deg2Rad - _orbit) * System.Math.Min(1.0, dt * 8.0);
            double camPitch = trailPitch + _pitch - 4.0 * _speedK;
            _view.from_yaw = _tInit ? _view.yaw : double.NaN;
            double dist = trailDist * _zoom * Pull;
            _view.update(dt, g, _course, st, f, new V3(fpx, fpy, fpz), ys, dist, camPitch, _orbit, lookAhead, followK);
            double anx = fpx, any = fpy + 1.0, anz = fpz;
            double yaw = _view.yaw + _orbit + _view.side;
            double pit = Clamp(Clamp(camPitch, 2.0, 84.0) + _view.extra, 2.0, 75.0);
            dist *= _view.zoom;
            double bx = System.Math.Cos(yaw), bz = -System.Math.Sin(yaw);
            double need = 0.0;
            while (need < OCC_MAX && pit + need < 84 && Blocked(g, pit + need, bx, bz, ys, anx, any, anz, dist)) need += 4;
            // (a spring: a plain ease's speed jumped each time the blocked test flipped)
            double wo = need > _occ ? 2.4 : 1.1, ox = _occ - need, oe = System.Math.Exp(-wo * dt), ob = _occV + wo * ox;
            _occ = need + (ox + ob * dt) * oe;
            _occV = (_occV - wo * ob * dt) * oe;
            pit = System.Math.Min(84.0, pit + _occ);
            double pr = pit * System.Math.PI / 180.0;
            double owx = -bx * dist * System.Math.Cos(pr), owy = dist * System.Math.Sin(pr), owz = -bz * dist * System.Math.Cos(pr);
            // the camera floats on a spring on its OFFSET from the rider (a world-space spring trailed metres behind at speed)
            if (!_tInit) { _psx = owx; _psy = owy; _psz = owz; _pvx = _pvy = _pvz = 0; }
            double w = 5.5 * Clamp(followK, 0.4, 2.5) * AirLoose(), damp = System.Math.Exp(-2 * w * dt);
            _pvx = (_pvx + (owx - _psx) * w * w * dt) * damp; _psx += _pvx * dt;
            _pvy = (_pvy + (owy - _psy) * w * w * dt) * damp; _psy += _pvy * dt;
            _pvz = (_pvz + (owz - _psz) * w * w * dt) * damp; _psz += _pvz * dt;
            double cx = anx + _psx, cy = any + _psy, cz = anz + _psz;
            double gh = g.height(cx, cz) + 0.35;
            if (cy < gh)
            {
                cy = gh;
                _psy = System.Math.Max(_psy, gh - any); _pvy = System.Math.Max(_pvy, 0.0);
            }
            _tInit = true;
            _fovBase = Mathf.Lerp(_fovBase, trailFov, 1f - Mathf.Exp(-3f * (float)dt));
            float fov = SpeedFov(_fovBase);
            if (_cam != null) _cam.fieldOfView = fov;
            float aspect = _cam != null ? _cam.aspect : 16f / 9f;
            double drag = System.Math.Abs(BikeSim.ang_diff(_orbit, trailOrbit));
            V3 aim = _view.aim(dt, new V3(cx, cy, cz), _view.yaw + _orbit + _view.side, fov, aspect,
                new V3(fpx, fpy + 0.9, fpz), 1.0 - System.Math.Min(1.0, drag / 0.8));
            double ax = aim.x, ay = aim.y, az = aim.z;
            SoftLookSim(cx, cy, cz, ref ax, ref ay, ref az, dt);
            Vector3 cu = GodotSpace.P(new Vector3((float)cx, (float)cy, (float)cz));
            Vector3 au = GodotSpace.P(new Vector3((float)ax, (float)ay, (float)az));
            transform.position = cu;
            if ((au - cu).sqrMagnitude > 1e-4f) transform.rotation = Quaternion.LookRotation(au - cu, Vector3.up);
            return true;
        }

        static double Clamp(double x, double a, double b) => x < a ? a : (x > b ? b : x);
        static double Sm(double e0, double e1, double x) { double t = Clamp((x - e0) / (e1 - e0), 0.0, 1.0); return t * t * (3.0 - 2.0 * t); }

        bool _uiDrag;
        /// the user's angle for the view in use: mouse right drag / pad D-pad orbit + tilt, wheel zoom. Kept (saved per
        /// view when let go); L3 (left stick press) / middle mouse / Home ease it back to the view's default; V = the old
        /// ease back behind the bike after a drag
        void ReadMouse()
        {
            var m = Mouse.current;
            var kb = Keyboard.current;
            if (UiPointer.typing) kb = null;   // (typing in the tuning panel)
            var gp = Time.timeScale > 0f ? Gamepad.current : null;
            float dt = Time.unscaledDeltaTime;
            if (kb != null && kb.vKey.wasPressedThisFrame) recentre = !recentre;
            if (UiPointer.over && !_uiDrag) m = null;   // over the tuning panel: its wheel / drag (a drag begun outside goes on)
            _uiDrag = m != null && m.rightButton.isPressed;
            bool moved = false;
            float pMin = mode == Mode.Helmet ? -60f : -25f, pMax = mode == Mode.Helmet ? 60f : 65f;
            if (m != null && m.rightButton.isPressed)
            {
                Vector2 dlt = m.delta.ReadValue();
                _yaw += dlt.x * orbitSpeed;
                _pitch = Mathf.Clamp(_pitch - dlt.y * orbitSpeed, pMin, pMax);
                moved = true;
            }
            if (gp != null)
            {
                Vector2 dp = gp.dpad.ReadValue();
                if (dp.sqrMagnitude > 0.01f)
                {
                    _yaw += dp.x * padOrbitRate * dt;
                    _pitch = Mathf.Clamp(_pitch + dp.y * padOrbitRate * 0.6f * dt, pMin, pMax);
                    moved = true;
                }
            }
            if (moved) { _idle = 0f; _resetting = false; _dirty = true; }
            else
            {
                if (_idle == 0f && _dirty) SaveAngles();   // (let go: keep it)
                _idle += dt;
            }
            if (m != null)
            {
                float wheel = m.scroll.ReadValue().y;
                // (a notch reads as 1 or 120 depending on the Input System's scroll setting: only its direction counts)
                if (wheel != 0f)
                {
                    _zoom = Mathf.Clamp(_zoom * (wheel > 0f ? 0.9f : 1.111f), 0.35f, 6f);
                    _resetting = false;
                    SaveAngles();
                }
            }
            // back to this view's own angle: L3, middle mouse, Home
            if ((gp != null && gp.leftStickButton.wasPressedThisFrame) || (m != null && m.middleButton.wasPressedThisFrame)
                || (kb != null && kb.homeKey.wasPressedThisFrame))
                _resetting = true;
            if (_resetting)
            {
                float e = 1f - Mathf.Exp(-7f * dt);
                _yaw = Mathf.LerpAngle(_yaw, 0f, e); _pitch = Mathf.Lerp(_pitch, 0f, e); _zoom = Mathf.Lerp(_zoom, 1f, e);
                if (Mathf.Abs(Mathf.DeltaAngle(_yaw, 0f)) < 0.05f && Mathf.Abs(_pitch) < 0.05f && Mathf.Abs(_zoom - 1f) < 0.002f)
                {
                    _yaw = 0f; _pitch = 0f; _zoom = 1f; _resetting = false;
                    SaveAngles();
                }
            }
            else if (recentre && _idle > recentreAfter)
            {
                float e = 1f - Mathf.Exp(-recentreRate * dt);
                _yaw = Mathf.LerpAngle(_yaw, 0f, e);
                _pitch = Mathf.Lerp(_pitch, 0f, e);
            }
            _yaw = Mathf.DeltaAngle(0f, _yaw);   // (kept -180..180: it's saved)
        }
    }
}
