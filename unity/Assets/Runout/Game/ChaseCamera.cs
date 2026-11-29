using Runout.Sim;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Runout.Game
{
    /// The ride camera (Godot camera_rig.gd). TRAIL (default, Godot's default view) = the TrailView director: floats behind
    /// a smoothed rider, looks up the trail and at a flight's landing, lifts over ground that hides them. CHASE = Godot's
    /// chase: behind and above along the heading, only the height smoothed (distance 4.2 m, pitch 17 deg). C switches.
    /// Mouse (like the Godot ride camera): right button + drag orbits round the bike, the wheel zooms, and after letting
    /// go it eases back behind the bike (V toggles keeping the view you set).
    public sealed class ChaseCamera : MonoBehaviour
    {
        public Transform target;
        public float distance = 4.2f, height = 1.6f, lookUp = 0.8f, follow = 4.5f;
        [Tooltip("in the air the camera follows this much more loosely (x its spring rate; 1 = as on the ground): the bike and rider float in the frame")]
        public float airLoose = 0.55f;
        [Tooltip("degrees per pixel of mouse drag")] public float orbitSpeed = 0.25f;
        [Tooltip("s after letting go before the view eases back behind the bike")] public float recentreAfter = 1.5f;
        public float recentreRate = 2.0f;

        public enum Mode { Trail, Chase, Side }
        [Header("Side view (C cycles Trail -> Chase -> Side)")]
        [Tooltip("side view: metres to the side of the bike")] public float sideDist = 7f;
        [Tooltip("side view: metres above the bike")] public float sideHeight = 0.9f;
        [Tooltip("side view: lens (vertical degrees)")] public float sideFov = 40f;
        [Tooltip("side view: how quickly it follows the bike's height (1/s; low = the jump rises in the frame)")] public float sideFollowY = 2.5f;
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

        float _yaw, _pitch, _zoom = 1f, _idle = 99f;
        bool _hold;
        BikeDraw _draw;

        void LateUpdate()
        {
            if (target == null) return;
            long a0 = AllocProbe.Mark();
            if (Keyboard.current != null && Keyboard.current.cKey.wasPressedThisFrame)
            {
                mode = mode == Mode.Trail ? Mode.Chase : mode == Mode.Chase ? Mode.Side : Mode.Trail;
                _sInit = false;
                _tInit = false; _view.reset(); _fInit = false; _lkInit = false;
            }
            SpeedFeel();
            if (mode == Mode.Trail && Trail()) { SpeedLook(true); AllocProbe.Add("chase camera", a0); return; }
            if (mode == Mode.Side) { Side(); AllocProbe.Add("chase camera", a0); return; }
            if (_cam != null)
            {
                _fovBase = Mathf.Lerp(_fovBase, 50f, 1f - Mathf.Exp(-3f * Time.deltaTime));
                _cam.fieldOfView = SpeedFov(_fovBase);
            }
            Follow();
            SpeedLook(false);
            AllocProbe.Add("chase camera", a0);
        }

        // ===================================================================== SIDE VIEW (for judging jumps)
        // square to where the bike TRAVELS (not its heading: whips and spins don't swing the view), always on the same side,
        // its height following the bike slowly so a jump rises and falls in the frame
        Vector3 _sFwd, _sPos; float _sY; bool _sInit;
        void Side()
        {
            if (_sim == null) { var rb = FindFirstObjectByType<RideBootstrap>(); if (rb != null) _sim = rb.Sim; }
            if (_draw == null) _draw = target.GetComponentInChildren<BikeDraw>();
            if (_draw == null || !_draw.HasFollow) { Follow(); return; }
            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            Vector3 p = _draw.FollowPos;
            double tr = _sim == null ? double.NaN : (!double.IsNaN(_sim.course) ? _sim.course : _sim.heading - _sim.slip);   // (the travel)
            Vector3 fw = _sim != null && !_sim.crash_on && !double.IsNaN(tr) ? new Vector3(Mathf.Cos((float)tr), 0f, Mathf.Sin((float)tr)) : _draw.FollowFwd;
            fw.y = 0f;
            if (fw.sqrMagnitude < 1e-4f) fw = Vector3.right;
            fw.Normalize();
            if (!_sInit) { _sFwd = fw; _sY = p.y; _sInit = true; }
            _sFwd = Vector3.Slerp(_sFwd, fw, 1f - Mathf.Exp(-2f * dt)).normalized;
            _sY += (p.y - _sY) * (1f - Mathf.Exp(-sideFollowY * dt));
            Vector3 side = Vector3.Cross(Vector3.up, _sFwd).normalized;
            Vector3 aim = new Vector3(p.x, _sY + 0.8f, p.z);
            transform.position = aim + side * (sideDist * _zoom) + Vector3.up * sideHeight;
            transform.rotation = Quaternion.LookRotation(aim - transform.position, Vector3.up);
            if (_cam != null) _cam.fieldOfView = sideFov;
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
        public float blurSlow = 0.2f;
        [Tooltip("... and at full speed feel: the world smears more the faster you go (0 = HDRP's motion blur off)")]
        public float blurFast = 0.6f;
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

        void SpeedLook(bool directed)
        {
            SpeedBlur();
            if (_sim == null) return;
            float dt = Mathf.Min(Time.deltaTime, 0.1f);
            _bank += ((float)_sim.bike_lean * 0.13f * speedBank * _speedK - _bank) * Mathf.Min(1f, dt * 3f);
            float trauma = Mathf.Clamp01((float)_sim.shake * shake / 0.45f);
            if (directed) trauma = Mathf.Max(0f, trauma - SHAKE_FLOOR);   // (the trail view ignores small knocks)
            _sim.shake = System.Math.Max(0.0, _sim.shake - dt * 1.2);     // (the camera lets it decay, as in Godot)
            Quaternion r = Quaternion.AngleAxis(_bank * Mathf.Rad2Deg, Vector3.forward);
            if (trauma > 0f)
            {
                float amt = trauma * trauma, ts = _t * SHAKE_RATE;
                r *= Quaternion.Euler(amt * SHAKE_PITCH * Mathf.Rad2Deg * N(ts, 37f), amt * SHAKE_YAW * Mathf.Rad2Deg * N(ts, 11f),
                                      amt * SHAKE_ROLL * Mathf.Rad2Deg * N(ts, 73f));
            }
            transform.rotation *= r;
        }
        /// the follow springs' rate in the air (the ride's own eased air blend, so a skip off a bump doesn't loosen it)
        float AirLoose() => _sim != null ? Mathf.Lerp(1f, Mathf.Clamp((float)_sim.T.get("camAirLoose", airLoose), 0.2f, 1f), Mathf.Clamp01((float)_sim.air_k)) : 1f;
        static float N(float t, float row) => Mathf.PerlinNoise(t, row) * 2f - 1f;

        void Follow()
        {
            ReadMouse();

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
            // the orbit: turned round the bike by _yaw, raised by _pitch
            Vector3 back = Quaternion.AngleAxis(_yaw, Vector3.up) * -fwd;
            float d = distance * _zoom * Pull;
            float pitch = Mathf.Atan2(height, distance) * Mathf.Rad2Deg + _pitch - 4f * _speedK;
            Vector3 off = back * (d * Mathf.Cos(pitch * Mathf.Deg2Rad)) + Vector3.up * (d * Mathf.Sin(pitch * Mathf.Deg2Rad));
            Vector3 want = tp + off;
            bool dragging = _idle == 0f;
            float k = dragging ? 1f : 1f - Mathf.Exp(-follow * AirLoose() * Time.unscaledDeltaTime);
            transform.position = Vector3.Lerp(transform.position, want, k);
            Vector3 aim = tp + Vector3.up * lookUp;
            transform.rotation = Quaternion.LookRotation(aim - transform.position, Vector3.up);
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
        void ReadMouse()
        {
            var m = Mouse.current;
            float dt = Time.unscaledDeltaTime;
            if (Keyboard.current != null && Keyboard.current.vKey.wasPressedThisFrame) _hold = !_hold;
            if (UiPointer.over && !_uiDrag) m = null;   // over the tuning panel: its wheel / drag (a drag begun outside goes on)
            _uiDrag = m != null && m.rightButton.isPressed;
            if (m != null && m.rightButton.isPressed)
            {
                Vector2 dlt = m.delta.ReadValue();
                _yaw += dlt.x * orbitSpeed;
                _pitch = Mathf.Clamp(_pitch - dlt.y * orbitSpeed, -15f, 70f);
                _idle = 0f;
            }
            else _idle += dt;
            if (m != null)
            {
                float wheel = m.scroll.ReadValue().y;
                // (a notch reads as 1 or 120 depending on the Input System's scroll setting: only its direction counts)
                if (wheel != 0f) _zoom = Mathf.Clamp(_zoom * (wheel > 0f ? 0.9f : 1.111f), 0.35f, 6f);
            }
            // ease back behind the bike a while after letting go (unless held with V)
            if (!_hold && _idle > recentreAfter)
            {
                float e = 1f - Mathf.Exp(-recentreRate * dt);
                _yaw = Mathf.LerpAngle(_yaw, 0f, e);
                _pitch = Mathf.Lerp(_pitch, 0f, e);
            }
        }
    }
}
