using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Runout.Sim;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;

namespace Runout.Game
{
    /// The instant replay (Godot's I, done the Unity way). Always recording what is drawn (ReplayTrack: the bike + rider
    /// hierarchies at 60 Hz, the last 5 minutes), the sound's state + one-shots, and the physics' whole state 4 times a
    /// second (SimState) so a replay can hand the ride back at any moment.
    ///
    /// I / pause menu > REPLAY opens it on the last 10 s. The ride stands still (SimHost.hold, Time.timeScale 0: dust,
    /// grass, water freeze as a photo would), the recording is drawn on the real bike and rider, and the replay's own
    /// cameras (ReplayCam) look at it. Leaving puts back exactly what was there (the live pose is the last sample, the
    /// physics' state is restored), so nothing a replay does can change the ride. Anything that throws inside the replay
    /// closes it cleanly instead of breaking the ride.
    ///
    /// Keys (pad):  Space (A) play / pause · ← → (D-pad) tap: a frame paused / 5 s playing, held: rewind / fast forward
    /// 3x..32x · ↑ ↓ (LB RB) slow motion 0.05..2x · Home / End · C (Y) next camera, 1-9 pick one · mouse right drag /
    /// right stick turn the view, wheel / triggers zoom, Z X field of view · Free cam: WASD + Q E, Shift fast, mouse look ·
    /// G (R3) highlights · F depth of field · L letterbox · H (X) hide the UI · Enter (L3) ride from here · K (View) save ·
    /// F12 photo · I / Esc (B) back to the ride.
    [DefaultExecutionOrder(-90)]   // after SimHost (-100), before the drawing that reads the bike
    public sealed class ReplayMode : MonoBehaviour
    {
        public static bool Active { get; private set; }
        /// the replay is open, or closed only just now (the key that closed it must not also pause / reset the ride)
        public static bool Busy => Active || Time.frameCount - _closedFrame <= 1;
        static int _closedFrame = -10;
        /// a saved replay to watch when the ride scene comes up (the main menu's REPLAYS)
        public static string PendingFile;
        public static string Folder => Path.Combine(Application.persistentDataPath, "replays");
        public string menuScene = "Menu";

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void ResetStatics() { Active = false; PendingFile = null; RideAudio.Rec = null; RideAudio.replayDt = -1.0; }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Hook()
        {
            SceneManager.sceneLoaded -= OnLoaded;
            SceneManager.sceneLoaded += OnLoaded;
            OnLoaded(SceneManager.GetActiveScene(), LoadSceneMode.Single);
        }
        static void OnLoaded(Scene s, LoadSceneMode m)
        {
            var ride = UnityEngine.Object.FindFirstObjectByType<RideBootstrap>();
            if (ride == null || ride.GetComponent<ReplayMode>() != null) return;
            ride.gameObject.AddComponent<ReplayMode>();
        }

        // ---- the ride
        RideBootstrap _ride;
        SimHost _host;
        BikeSim _sim;
        RideAudio _audio;
        ChaseCamera _chase;
        Transform[] _roots;
        Transform _hips, _headBone, _forkNode;

        // ---- recording
        public ReplayTrack track = new ReplayTrack();
        float _clock, _nextCap, _nextSnap;
        readonly float[] _aud = new float[ReplayTrack.AUD];
        bool _recording;

        // ---- playback
        float _t, _rate = 1f;
        bool _playing, _view, _scrub;
        int _speedIdx = 5;
        static readonly float[] SPEEDS = { 0.05f, 0.1f, 0.25f, 0.5f, 0.75f, 1f, 1.5f, 2f };
        float _holdT, _holdDir;
        float _prevTimeScale = 1f;
        bool _chaseWas;
        SimState _atOpen;
        int _evNext;
        readonly ReplayCam _cam = new ReplayCam();
        ReplayHud _hud;
        Camera _camera;
        float _fovPrev;
        readonly List<(float a, float b, int kind)> _marks = new List<(float, float, int)>();
        readonly List<(float a, float b)> _hl = new List<(float, float)>();
        bool _hlOn; int _hlIdx;
        bool _dof = true;
        Volume _vol; DepthOfField _dofC;
        ReplayLate _late;
        bool _loading;

        // ======================================================================== setup
        void Start()
        {
            _ride = GetComponent<RideBootstrap>();
            _host = GetComponent<SimHost>();
            _audio = GetComponent<RideAudio>();
            _late = gameObject.AddComponent<ReplayLate>();
            _late.owner = this;
            RideAudio.Rec = (k, a, b) => { if (_recording && !Active) track.AddEvent(_clock, k, a, b); };
            if (!string.IsNullOrEmpty(PendingFile)) { _view = true; StartCoroutine(WatchFile(PendingFile)); PendingFile = null; }
        }

        bool Ready()
        {
            if (_sim == null && _ride != null) _sim = _ride.Sim;
            if (_sim == null || _host == null || _host.Stepper == null) return false;
            var rvNow = _host.drawer != null ? _host.drawer.rider : null;
            if (_roots != null && _roots.Length < 2 && rvNow != null && rvNow.character != null) _roots = null;   // (the rider came later)
            if (_roots == null)
            {
                Transform bike = _host.bikeView != null ? _host.bikeView.transform : null;
                if (bike == null) return false;
                var rv = _host.drawer != null ? _host.drawer.rider : null;
                Transform rider = rv != null && rv.character != null ? rv.character.transform : null;
                _roots = rider != null ? new[] { bike, rider } : new[] { bike };
                if (rv != null && rv.character != null && rv.character.isHuman)
                {
                    _hips = rv.character.GetBoneTransform(HumanBodyBones.Hips);
                    _headBone = rv.character.GetBoneTransform(HumanBodyBones.Head);
                }
                _forkNode = _host.drawer != null && _host.drawer.rig != null ? _host.drawer.rig.wheel_f : null;
                if (_audio == null) _audio = GetComponent<RideAudio>();
            }
            return true;
        }

        void OnDestroy()
        {
            if (Active) ForceClose();
            if (RideAudio.Rec != null) RideAudio.Rec = null;
            if (_vol != null) Destroy(_vol.gameObject);
        }

        // ======================================================================== every frame
        void Update()
        {
            if (!Ready()) return;
            try
            {
                if (!Active)
                {
                    if (_view || _loading) { _host.hold = true; return; }
                    Record();
                    if (OpenPressed() && !PauseOpen()) Open();
                    return;
                }
                Controls(Time.unscaledDeltaTime);
                Advance(Time.unscaledDeltaTime);
                track.Apply(_t);
                Sound(Time.unscaledDeltaTime);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (Active) { ForceClose(); _hud?.Message("REPLAY CLOSED (ERROR)"); }
            }
        }

        /// after everything drew (ReplayLate, order 9000): the sample, and the replay's camera
        internal void Late()
        {
            if (!Ready()) return;
            try
            {
                if (!Active) { if (!_view && !_loading) Capture(false); return; }
                CameraStep(Time.unscaledDeltaTime);
                Hud(Time.unscaledDeltaTime);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (Active) { ForceClose(); _hud?.Message("REPLAY CLOSED (ERROR)"); }
            }
        }

        // ======================================================================== recording
        void Record()
        {
            _recording = true;
            float dt = Time.deltaTime;
            if (dt <= 0f) return;   // (paused)
            _clock += dt;
            if (_clock >= _nextSnap && !_sim.crash_on && _sim.crash_pending == "" && _sim.is_sane())
            {
                track.snaps.Add(SimState.Take(_sim, _clock));
                _nextSnap = _clock + 0.25f;
            }
        }

        void Capture(bool force)
        {
            if (Time.deltaTime <= 0f && !force) return;
            if (!force && _clock < _nextCap) return;
            _nextCap = _clock + 1f / ReplayTrack.RATE * 0.98f;
            AudioRow(_aud);
            float t = Mathf.Max(_clock, track.Count > 0 ? track.T1 + 1e-4f : 0f);
            track.Capture(t, _roots, _aud);
        }

        // the sound's state: what RideAudio reads off the sim
        void AudioRow(float[] a)
        {
            var s = _sim;
            a[0] = (float)s.x; a[1] = (float)s.y; a[2] = (float)s.z; a[3] = (float)s.heading; a[4] = (float)s.course;
            a[5] = (float)s.v; a[6] = s.air ? 1 : 0; a[7] = s.crash_on ? 1 : 0; a[8] = s.surf; a[9] = s.skid_fx ? 1 : 0;
            a[10] = (float)s.wr_w; a[11] = (float)s.crank; a[12] = (float)s.throttle_in; a[13] = (float)s.pedal;
            a[14] = s.rear_air ? 1 : 0; a[15] = s.gear; a[16] = _host.drawer != null && _host.drawer.rig != null ? _host.drawer.rig.crank_angle : 0f;
            a[17] = s.front_air ? 1 : 0;
        }

        void AudioPut(float[] a)
        {
            var s = _sim;
            s.x = a[0]; s.y = a[1]; s.z = a[2]; s.heading = a[3]; s.course = a[4]; s.v = a[5];
            // (crash_on stays the live one: the crash's drawing / dust read it and expect its crashed bike; a crash in the
            // replay is quiet rolling instead)
            bool crashed = a[7] > 0.5f;
            if (crashed) { s.v = 0.0; a[12] = 0f; a[13] = 0f; }
            s.air = a[6] > 0.5f && !crashed; s.surf = (long)Mathf.Round(a[8]); s.skid_fx = a[9] > 0.5f;
            s.wr_w = a[10]; s.crank = a[11]; s.throttle_in = a[12]; s.pedal = a[13]; s.rear_air = a[14] > 0.5f;
            s.gear = (long)Mathf.Round(a[15]); s.front_air = a[17] > 0.5f;
            s.wr_knock = 0.0; s.wr_vib2 = 0.0; s.wr_vibn = 0;
            if (_host.drawer != null && _host.drawer.rig != null) _host.drawer.rig.crank_angle = a[16];
        }

        // ======================================================================== open / close
        static bool OpenPressed()
        {
            var kb = Keyboard.current;
            if (UiPointer.typing) kb = null;   // (typing in the tuning panel)
            return kb != null && kb.iKey.wasPressedThisFrame;
        }
        bool PauseOpen() => Time.timeScale <= 0f;

        public void Open() => Open(false);

        void Open(bool viewing)
        {
            if (Active || !Ready()) return;
            if (!viewing) Capture(true);   // (the live pose as the last sample: closing puts it back exactly)
            if (track.Count < 2 || track.Length < 0.3f) { Hud().Message("NOTHING TO REPLAY YET"); return; }
            _camera = Camera.main;
            if (_camera == null) { Hud().Message("NO CAMERA"); return; }
            Active = true;
            _atOpen = viewing ? null : SimState.Take(_sim, _clock);
            _prevTimeScale = Time.timeScale > 0f ? Time.timeScale : 1f;
            Time.timeScale = 0f;
            _host.hold = true;
            _chase = _camera.GetComponent<ChaseCamera>();
            _chaseWas = _chase != null && _chase.enabled;
            if (_chase != null) _chase.enabled = false;
            _fovPrev = _camera.fieldOfView;
            UiPointer.over = true;
            UnityEngine.Cursor.visible = true; UnityEngine.Cursor.lockState = CursorLockMode.None;
            _cam.ground = (x, z) => _sim.host != null && _sim.host.terrain != null ? _sim.host.terrain.top_height(x, z) : -1e9;
            _cam.Cut();
            _cam.yaw = _cam.pitch = 0f; _cam.zoom = 1f; _cam.fovK = 1f;
            var fp = GodotSpace.PInv(_camera.transform.position);
            _cam.freePos = fp;
            Vector3 d = GodotSpace.W(_camera.transform.forward);
            _cam.freeYaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
            _cam.freePitch = -Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f)) * Mathf.Rad2Deg;
            _t = Mathf.Max(track.T0, track.T1 - 10f);
            _speedIdx = 5; _rate = 1f; _playing = true; _hlOn = false;
            if (viewing) _t = track.T0;
            _evNext = FirstEventAfter(_t);
            track.Invalidate();
            BuildMarks();
            Dof(true);
            Hud().Show(true);
            AudioListener.pause = false;
        }

        /// back to the ride: the live pose, the physics' state, the camera, time
        public void Close()
        {
            if (!Active) return;
            try { track.Apply(track.T1); } catch (Exception e) { Debug.LogException(e); }
            Restore(true);
            if (_view) { SceneManager.LoadScene(menuScene); }
        }

        void ForceClose()
        {
            try { if (track.Count > 0) track.Apply(track.T1); } catch (Exception) { }
            Restore(true);
            if (_view) SceneManager.LoadScene(menuScene);
        }

        void Restore(bool sim)
        {
            Active = false;
            _closedFrame = Time.frameCount;
            try { if (sim && _atOpen != null) _atOpen.Restore(_sim); } catch (Exception e) { Debug.LogException(e); }
            _atOpen = null;
            RideAudio.replayDt = -1.0;
            AudioListener.pause = false;
            Time.timeScale = _prevTimeScale > 0f ? _prevTimeScale : 1f;
            if (_host != null) _host.hold = false;
            try
            {
                if (_chase != null) { _chase.enabled = _chaseWas || _chase.enabled; _chase.Snap(); }
                if (_camera != null) { _camera.fieldOfView = _fovPrev; _camera.nearClipPlane = 0.1f; }
            }
            catch (Exception e) { Debug.LogException(e); }
            UiPointer.over = false;
            Dof(false);
            _hud?.Show(false);
            track.Invalidate();
            // (the drawing interpolates from where it left off: it never stepped meanwhile)
        }

        // ======================================================================== ride from here
        public void RideFromHere()
        {
            if (_view) { Hud().Message("A SAVED REPLAY: NOTHING TO RIDE ON"); return; }
            SimState snap = null;
            for (int i = track.snaps.Count - 1; i >= 0; i--)
                if (track.snaps[i].time <= _t + 1e-3f) { snap = track.snaps[i]; break; }
            if (snap == null || snap.time < track.T0) { Hud().Message("CAN'T RIDE ON FROM HERE"); return; }
            // the drawn state of that moment (parts on / off as they were), the live physics back (the replay wrote the
            // sound's state into it), the crash ended, then the physics' state of that moment
            track.Apply(snap.time);
            Restore(true);
            var host = _sim.host as RideHost;
            if (_sim.crash_on && host != null) host.begin_getup();   // (the crashed bike + ragdoll end first)
            snap.Restore(_sim);
            if (!_sim.is_sane()) _sim.reset_body();
            _host.Stepper.Resync();
            if (_host.drawer != null) _host.drawer.Resync();
            track.CutAfter(snap.time);
            track.Invalidate();
            _clock = snap.time; _nextCap = _clock; _nextSnap = _clock + 0.25f;
            if (_chase != null) _chase.Snap();
            Hud().Message("RIDE ON!", 1.4f);
        }

        // ======================================================================== transport
        float Rate => _hlOn ? HighlightRate() : _rate;

        void Advance(float dt)
        {
            if (_scrub) return;
            float rate = 0f;
            if (_holdDir != 0f && _holdT > 0.22f)
            {
                float k = Mathf.Min(32f, 3f * Mathf.Pow(2f, (_holdT - 0.22f) / 0.7f));
                rate = _holdDir * k;
            }
            else if (_playing) rate = Rate;
            float t = _t + dt * rate;
            if (_hlOn) t = HighlightStep(t);
            if (t >= track.T1) { t = track.T1; if (_holdDir == 0f) _playing = false; }
            if (t <= track.T0) { t = track.T0; }
            SetTime(t, rate);
        }

        void SetTime(float t, float rate)
        {
            float old = _t;
            _t = Mathf.Clamp(t, track.T0, track.T1);
            // the sound's one-shots as the playhead crosses them, playing forwards at about real speed
            bool audible = rate > 0.6f && rate < 1.6f;
            if (_t < old || !audible) { _evNext = FirstEventAfter(_t); return; }
            while (_evNext < track.events.Count && track.events[_evNext].t <= _t)
            {
                var e = track.events[_evNext++];
                if (e.t >= old && _audio != null) _audio.Play(e.kind, e.a, e.b);
            }
        }

        int FirstEventAfter(float t)
        {
            int i = 0;
            while (i < track.events.Count && track.events[i].t <= t) i++;
            return i;
        }

        public void Seek(float t) { SetTime(t, 0f); _evNext = FirstEventAfter(_t); _cam.Cut(); }

        // ---- for tests / other code
        public float PlayTime => _t;
        public bool Playing { get => _playing; set => _playing = value; }
        public bool Highlights => _hlOn;
        public ReplayCam.Mode CamMode { get => _cam.mode; set { _cam.mode = value; OnCamChange(); } }
        public string LastSaved { get; private set; }

        void StepSpeed(int d)
        {
            _speedIdx = Mathf.Clamp(_speedIdx + d, 0, SPEEDS.Length - 1);
            _rate = SPEEDS[_speedIdx];
        }

        // ======================================================================== sound
        void Sound(float dt)
        {
            bool fwd = _playing && !_scrub && _holdDir == 0f && Rate > 0.6f && Rate < 1.6f;
            if (!fwd) { AudioListener.pause = true; RideAudio.replayDt = 0.0; return; }
            AudioListener.pause = false;
            track.AudAt(_t, _aud);
            AudioPut(_aud);
            RideAudio.replayDt = dt * Rate;
        }

        // ======================================================================== markers, highlights
        void BuildMarks()
        {
            _marks.Clear(); _hl.Clear();
            int n = track.Count;
            if (n < 2) { _hud?.Marks(_marks); return; }
            float T0 = track.T0, L = Mathf.Max(0.001f, track.Length);
            float airA = -1f; bool crashWas = false;
            float top = 0f, air = 0f; int crashes = 0;
            var spans = new List<(float a, float b, int kind)>();
            for (int i = 0; i < n; i++)
            {
                float t = track.S(i).t;
                bool inAir = track.Aud(i, 6) > 0.5f, crash = track.Aud(i, 7) > 0.5f;
                top = Mathf.Max(top, Mathf.Abs(track.Aud(i, 5)));
                if (inAir && !crash && airA < 0f) airA = t;
                if ((!inAir || crash || i == n - 1) && airA >= 0f)
                {
                    if (t - airA >= 0.4f) { spans.Add((airA, t, 0)); air += t - airA; }
                    airA = -1f;
                }
                if (crash && !crashWas) { spans.Add((t, t, 1)); crashes++; }
                crashWas = crash;
            }
            foreach (var e in track.events) if (e.kind == RideAudio.EV_LAND && e.a > 3.0) spans.Add((e.t, e.t, 2));
            foreach (var s in spans) _marks.Add(((s.a - T0) / L, (s.b - T0) / L, s.kind));
            // highlights: the airs and the crashes with a little before / after, merged
            var win = new List<(float a, float b)>();
            foreach (var s in spans)
            {
                if (s.kind == 0 && s.b - s.a >= 0.5f) win.Add((s.a - 1.0f, s.b + 0.9f));
                else if (s.kind == 1) win.Add((s.a - 1.6f, s.a + 3.2f));
            }
            win.Sort((p, q) => p.a.CompareTo(q.a));
            foreach (var w in win)
            {
                var c = (a: Mathf.Max(track.T0, w.a), b: Mathf.Min(track.T1, w.b));
                if (c.b <= c.a) continue;
                if (_hl.Count > 0 && c.a <= _hl[_hl.Count - 1].b + 0.3f) _hl[_hl.Count - 1] = (_hl[_hl.Count - 1].a, Mathf.Max(_hl[_hl.Count - 1].b, c.b));
                else _hl.Add(c);
            }
            foreach (var h in _hl) _marks.Add(((h.a - T0) / L, (h.b - T0) / L, 3));
            track.info.topSpeed = top; track.info.airTime = air; track.info.crashes = crashes;
            Hud().Marks(_marks);
        }

        public void ToggleHighlights()
        {
            if (_hlOn) { _hlOn = false; Hud().Message("HIGHLIGHTS OFF", 1.2f); return; }
            if (_hl.Count == 0) { Hud().Message("NO HIGHLIGHTS: JUMP OR CRASH FIRST"); return; }
            _hlOn = true;
            _hlIdx = 0;
            for (int i = 0; i < _hl.Count; i++) if (_hl[i].b > _t + 0.5f) { _hlIdx = i; break; }
            Seek(_hl[_hlIdx].a);
            _playing = true;
            _cam.mode = ReplayCam.Mode.Director;
            _cam.Cut();
            Hud().Message("HIGHLIGHTS", 1.2f);
        }

        float HighlightStep(float t)
        {
            if (_hl.Count == 0) { _hlOn = false; return t; }
            if (t < _hl[_hlIdx].b) return t;
            _hlIdx++;
            if (_hlIdx >= _hl.Count) { _hlIdx = 0; Hud().Message("HIGHLIGHTS: FROM THE TOP", 1.2f); }
            _cam.Cut();
            _evNext = FirstEventAfter(_hl[_hlIdx].a);
            return _hl[_hlIdx].a;
        }

        /// in a highlight: slow through the airs, slower into a crash
        float HighlightRate()
        {
            int i = track.Find(_t);
            if (i < 0) return 1f;
            if (track.Aud(i, 7) > 0.5f) return 0.6f;
            // a crash just ahead
            int j = track.Find(_t + 0.8f);
            if (j >= 0 && track.Aud(j, 7) > 0.5f) return 0.3f;
            return track.Aud(i, 6) > 0.5f ? 0.45f : 1f;
        }

        // ======================================================================== the camera
        Vector3 FutureRoot(float dt) => track.PathAt(Mathf.Clamp(_t + dt, track.T0, track.T1));

        void CameraStep(float dt)
        {
            if (_camera == null) _camera = Camera.main;
            if (_camera == null) return;
            // what is followed: the rider's hips (also in a crash, the ragdoll), else the bike
            Transform subj = _hips != null ? _hips : _roots[0];
            _cam.subject = GodotSpace.PInv(subj.position);
            Vector3 a = track.PathAt(Mathf.Max(track.T0, _t - 0.3f)), b = track.PathAt(Mathf.Min(track.T1, _t + 0.3f));
            Vector3 dv = b - a;
            float span = Mathf.Max(0.05f, Mathf.Min(track.T1, _t + 0.3f) - Mathf.Max(track.T0, _t - 0.3f));
            _cam.speed = new Vector2(dv.x, dv.z).magnitude / span;
            if (new Vector2(dv.x, dv.z).sqrMagnitude > 0.04f) _cam.dir = Vector3.Slerp(_cam.dir, dv.normalized, 1f - Mathf.Exp(-4f * dt));
            else
            {
                // standing still: the way the bike points (the recorded heading: forward = (cos h, 0, -sin h))
                int si = track.Find(_t);
                float h = si >= 0 ? track.Aud(si, 3) : 0f;
                _cam.dir = Vector3.Slerp(_cam.dir, new Vector3(Mathf.Cos(h), 0f, -Mathf.Sin(h)), 1f - Mathf.Exp(-2f * dt));
            }
            _cam.hasHead = _headBone != null;
            if (_headBone != null) _cam.head = GodotSpace.PInv(_headBone.position);
            _cam.hasFork = _forkNode != null && _forkNode.gameObject.activeInHierarchy;
            if (_forkNode != null) _cam.fork = GodotSpace.PInv(_forkNode.position);
            Transform model = _host.drawer != null && _host.drawer.rig != null ? _host.drawer.rig.model : null;
            _cam.bikeUp = model != null ? GodotSpace.W(model.up) : Vector3.up;
            float rate = _playing ? Rate : 0f;
            _cam.Update(_camera, dt, _playing, FutureRoot, rate);
            if (_dof && _dofC != null)
            {
                float f = _cam.FocusDistance;
                bool pov = _cam.Shown == ReplayCam.Mode.Helmet || _cam.Shown == ReplayCam.Mode.Fork;
                _dofC.nearFocusStart.value = 0f;
                _dofC.nearFocusEnd.value = pov ? 0.05f : f * 0.45f;
                _dofC.farFocusStart.value = pov ? 25f : f * 1.6f;
                _dofC.farFocusEnd.value = pov ? 120f : f * 4.5f + 8f;
            }
        }

        void Dof(bool on)
        {
            if (on && _vol == null)
            {
                var go = new GameObject("Replay DOF");
                go.hideFlags = HideFlags.DontSave;
                _vol = go.AddComponent<Volume>();
                _vol.isGlobal = true;
                _vol.priority = 500f;
                var prof = ScriptableObject.CreateInstance<VolumeProfile>();
                prof.hideFlags = HideFlags.DontSave;
                _dofC = prof.Add<DepthOfField>(true);
                _dofC.focusMode.Override(DepthOfFieldMode.Manual);
                _vol.sharedProfile = prof;
            }
            if (_vol != null) _vol.enabled = on && _dof;
        }

        // ======================================================================== controls
        void Controls(float dt)
        {
            var kb = Keyboard.current;
            if (UiPointer.typing) kb = null;   // (typing in the tuning panel)
            var gp = Gamepad.current;
            var ms = Mouse.current;
            bool K(Key k) => kb != null && kb[k].wasPressedThisFrame;
            bool KH(Key k) => kb != null && kb[k].isPressed;

            // back to the ride
            if (K(Key.I) || K(Key.Escape) || (gp != null && gp.buttonEast.wasPressedThisFrame)) { Close(); return; }
            if (K(Key.Space) || (gp != null && gp.buttonSouth.wasPressedThisFrame))
            {
                if (!_playing && _t >= track.T1 - 0.01f) Seek(track.T0);
                _playing = !_playing;
            }
            // rewind / forward: tap = a frame (paused) or 5 s (playing), held = scrub faster and faster
            float dir = 0f;
            if (KH(Key.LeftArrow) || (gp != null && gp.dpad.left.isPressed)) dir -= 1f;
            if (KH(Key.RightArrow) || (gp != null && gp.dpad.right.isPressed)) dir += 1f;
            if (dir != _holdDir)
            {
                if (_holdDir != 0f && _holdT <= 0.22f)
                    Seek(_t + (_playing ? 5f : 1f / ReplayTrack.RATE) * _holdDir);
                _holdDir = dir; _holdT = 0f;
                if (dir != 0f) _hlOn = false;
            }
            else if (dir != 0f) _holdT += dt;
            if (K(Key.UpArrow) || (gp != null && gp.rightShoulder.wasPressedThisFrame)) { StepSpeed(+1); _hlOn = false; }
            if (K(Key.DownArrow) || (gp != null && gp.leftShoulder.wasPressedThisFrame)) { StepSpeed(-1); _hlOn = false; }
            if (K(Key.Home)) Seek(track.T0);
            if (K(Key.End)) Seek(track.T1);
            // cameras
            int nModes = ReplayCam.NAMES.Length;
            if (K(Key.C) || (gp != null && gp.buttonNorth.wasPressedThisFrame))
            {
                int d = KH(Key.LeftShift) ? -1 : 1;
                _cam.mode = (ReplayCam.Mode)(((int)_cam.mode + d + nModes) % nModes);
                OnCamChange();
            }
            Key[] digits = { Key.Digit1, Key.Digit2, Key.Digit3, Key.Digit4, Key.Digit5, Key.Digit6, Key.Digit7, Key.Digit8, Key.Digit9 };
            for (int i = 0; i < digits.Length && i < nModes; i++) if (K(digits[i])) { _cam.mode = (ReplayCam.Mode)i; OnCamChange(); }
            if (K(Key.G) || (gp != null && gp.rightStickButton.wasPressedThisFrame)) ToggleHighlights();
            if (K(Key.F)) { _dof = !_dof; Dof(true); Hud().Message(_dof ? "DEPTH OF FIELD ON" : "DEPTH OF FIELD OFF", 1.2f); }
            if (K(Key.L)) Hud().letterbox = !Hud().letterbox;
            if (K(Key.H) || (gp != null && gp.buttonWest.wasPressedThisFrame)) Hud().uiLevel = (Hud().uiLevel + 1) % 3;
            if (K(Key.Enter) || K(Key.NumpadEnter) || (gp != null && gp.leftStickButton.wasPressedThisFrame)) { RideFromHere(); return; }
            if (K(Key.K) || (gp != null && gp.selectButton.wasPressedThisFrame)) Save();
            if (K(Key.F12)) StartCoroutine(Photo());
            if (K(Key.R)) { _cam.yaw = _cam.pitch = 0f; _cam.zoom = 1f; _cam.fovK = 1f; }
            // the view: mouse right drag / right stick turn, wheel / triggers zoom, Z X field of view
            bool free = _cam.Shown == ReplayCam.Mode.Free;
            Vector2 look = Vector2.zero;
            if (ms != null && ms.rightButton.isPressed && !_scrub) look += ms.delta.ReadValue() * 0.18f;
            if (gp != null) look += gp.rightStick.ReadValue() * 140f * dt;
            float wheel = ms != null ? ms.scroll.ReadValue().y : 0f;
            float trig = gp != null ? gp.rightTrigger.ReadValue() - gp.leftTrigger.ReadValue() : 0f;
            if (free) FreeCam(dt, look, wheel, trig, kb, gp);
            else
            {
                _cam.yaw += look.x; _cam.pitch = Mathf.Clamp(_cam.pitch - look.y, -40f, 70f);
                if (Mathf.Abs(wheel) > 0.01f) _cam.zoom = Mathf.Clamp(_cam.zoom * Mathf.Pow(0.9f, Mathf.Sign(wheel)), 0.35f, 4f);
                if (Mathf.Abs(trig) > 0.05f) _cam.zoom = Mathf.Clamp(_cam.zoom * Mathf.Pow(2f, -trig * dt), 0.35f, 4f);
            }
            if (KH(Key.Z)) _cam.fovK = Mathf.Clamp(_cam.fovK * Mathf.Pow(2f, -dt), 0.25f, 2f);
            if (KH(Key.X)) _cam.fovK = Mathf.Clamp(_cam.fovK * Mathf.Pow(2f, dt), 0.25f, 2f);
        }

        void OnCamChange()
        {
            _cam.Cut();
            if (_cam.mode == ReplayCam.Mode.Free && _camera != null)
            {
                _cam.freePos = GodotSpace.PInv(_camera.transform.position);
                Vector3 d = GodotSpace.W(_camera.transform.forward);
                _cam.freeYaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
                _cam.freePitch = -Mathf.Asin(Mathf.Clamp(d.y, -1f, 1f)) * Mathf.Rad2Deg;
            }
            Hud().Message(ReplayCam.NAMES[(int)_cam.mode], 0.9f);
        }

        /// the free camera, editor style (sim space: yaw about up, + = towards -z, i.e. turning left)
        void FreeCam(float dt, Vector2 look, float wheel, float trig, Keyboard kb, Gamepad gp)
        {
            _cam.freeYaw -= look.x;
            _cam.freePitch = Mathf.Clamp(_cam.freePitch - look.y, -89f, 89f);
            if (Mathf.Abs(wheel) > 0.01f) _cam.freeSpeed = Mathf.Clamp(_cam.freeSpeed * Mathf.Pow(1.2f, Mathf.Sign(wheel)), 0.5f, 120f);
            Quaternion q = Quaternion.Euler(_cam.freePitch, _cam.freeYaw, 0f);
            Vector3 fw = q * Vector3.forward;
            Vector3 right = -Vector3.Cross(Vector3.up, new Vector3(fw.x, 0f, fw.z).normalized);
            Vector3 mv = Vector3.zero;
            if (kb != null)
            {
                if (kb.wKey.isPressed) mv += fw;
                if (kb.sKey.isPressed) mv -= fw;
                if (kb.dKey.isPressed) mv += right;
                if (kb.aKey.isPressed) mv -= right;
                if (kb.eKey.isPressed) mv += Vector3.up;
                if (kb.qKey.isPressed) mv -= Vector3.up;
            }
            if (gp != null)
            {
                Vector2 ls = gp.leftStick.ReadValue();
                mv += fw * ls.y + right * ls.x + Vector3.up * trig;
            }
            float sp = _cam.freeSpeed * (kb != null && kb.leftShiftKey.isPressed ? 4f : 1f) * (kb != null && kb.leftAltKey.isPressed ? 0.25f : 1f);
            Vector3 p = _cam.freePos + mv * sp * dt;
            // (a leash: the world only streams round the rider + camera)
            Vector3 c = _cam.subject;
            Vector3 off = p - c;
            if (off.magnitude > 600f) p = c + off.normalized * 600f;
            _cam.freePos = p;
        }

        // ======================================================================== save, photo
        public void Save()
        {
            if (_view) { Hud().Message("ALREADY SAVED"); return; }
            try
            {
                FillInfo(track.info);
                string dir = Folder;
                if (Application.isBatchMode) dir = Path.Combine(dir, "tests");
                string f = Path.Combine(dir, "ride_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture) + ".replay");
                track.Save(f);
                LastSaved = f;
                Hud().Message("REPLAY SAVED (" + (new FileInfo(f).Length / (1024f * 1024f)).ToString("0.0", CultureInfo.InvariantCulture) + " MB)");
                Debug.Log("REPLAY saved " + f);
            }
            catch (Exception e) { Debug.LogException(e); Hud().Message("NOT SAVED: " + e.Message); }
        }

        void FillInfo(ReplayInfo i)
        {
            i.scene = SceneManager.GetActiveScene().name;
            i.date = DateTime.Now.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);
            var w = FindFirstObjectByType<WorldStreamer>();
            if (w != null) { i.seed = w.seed; i.biome = w.biome; i.jumps = w.jumps; i.twist = w.twist; i.rolling = w.rolling; i.grade = w.grade; }
            else { i.seed = RideSetup.seed; i.biome = RideSetup.biome; }
        }

        IEnumerator Photo()
        {
            int lvl = Hud().uiLevel;
            Hud().uiLevel = 2;
            yield return null;
            string dir = Path.Combine(Application.persistentDataPath, "screenshots");
            string f = Path.Combine(dir, "replay_" + DateTime.Now.ToString("yyyy-MM-dd_HH-mm-ss", CultureInfo.InvariantCulture) + ".png");
            try { Directory.CreateDirectory(dir); ScreenCapture.CaptureScreenshot(f, 2); }
            catch (Exception e) { Debug.LogException(e); }
            yield return null;
            yield return null;
            Hud().uiLevel = lvl;
            Hud().Message("PHOTO SAVED", 1.4f);
        }

        // ======================================================================== a saved replay
        IEnumerator WatchFile(string path)
        {
            _loading = true;
            // the ride builds in its Start; let it, and the first tiles stream
            for (int i = 0; i < 300 && !Ready(); i++) yield return null;
            if (!Ready()) { _loading = false; SceneManager.LoadScene(menuScene); yield break; }
            _host.hold = true;
            ReplayTrack loaded = null;
            string err = null;
            try
            {
                loaded = ReplayTrack.Load(path, _roots, out int missing);
                if (missing > 0) Debug.LogWarning("REPLAY " + missing + " recorded parts not found in this scene (drawn without them)");
            }
            catch (Exception e) { err = e.Message; Debug.LogException(e); }
            if (loaded == null)
            {
                Hud().Message("CAN'T PLAY THIS REPLAY: " + err, 3f);
                yield return new WaitForSecondsRealtime(3f);
                _loading = false;
                SceneManager.LoadScene(menuScene);
                yield break;
            }
            track = loaded;
            // the camera over the start so the world streams there, a moment to build
            var cam = Camera.main;
            if (cam != null)
            {
                var ch = cam.GetComponent<ChaseCamera>();
                if (ch != null) ch.enabled = false;
                Vector3 p0 = track.PathAt(track.T0);
                cam.transform.position = GodotSpace.P(p0 + new Vector3(0f, 3f, 0f));
            }
            track.Apply(track.T0);
            for (int i = 0; i < 45; i++) yield return null;
            _loading = false;
            Open(true);
            if (!Active) SceneManager.LoadScene(menuScene);
        }

        // ======================================================================== screen
        ReplayHud Hud()
        {
            if (_hud == null)
            {
                var go = new GameObject("Replay HUD");
                go.transform.SetParent(transform, false);
                _hud = go.AddComponent<ReplayHud>();
                _hud.Build();
                _hud.seek = k => { _hlOn = false; Seek(track.T0 + k * track.Length); };
                _hud.scrubbing = on => _scrub = on;
            }
            return _hud;
        }

        void Hud(float dt)
        {
            var h = Hud();
            float L = Mathf.Max(0.001f, track.Length);
            bool pad = Gamepad.current != null && Gamepad.current.wasUpdatedThisFrame;
            string state = (_hlOn ? "HIGHLIGHTS  " : "") + (_view ? "SAVED REPLAY  " : "") + (_dof ? "" : "DOF OFF  ");
            string hint = _hintPad || pad
                ? "A  PLAY / PAUSE    D-PAD ◀ ▶  REWIND / FORWARD    LB RB  SPEED    Y  CAMERA    R-STICK  TURN    TRIGGERS  ZOOM    R3  HIGHLIGHTS    X  HIDE UI    L3  RIDE FROM HERE    VIEW  SAVE    B  BACK"
                : "SPACE  PLAY / PAUSE    ← →  FRAME / REWIND / FORWARD    ↑ ↓  SPEED    C / 1-9  CAMERA    RIGHT DRAG  TURN    WHEEL  ZOOM    Z X  FOV    G  HIGHLIGHTS    F  FOCUS    L  LETTERBOX    H  HIDE UI    ENTER  RIDE FROM HERE    K  SAVE    F12  PHOTO    I / ESC  BACK";
            if (pad) _hintPad = true;
            if (Keyboard.current != null && Keyboard.current.anyKey.wasPressedThisFrame) _hintPad = false;
            float rate = _holdDir != 0f && _holdT > 0.22f ? _holdDir * Mathf.Min(32f, 3f * Mathf.Pow(2f, (_holdT - 0.22f) / 0.7f)) : Rate;
            h.Tick((_t - track.T0) / L, _t - track.T0, L, ReplayCam.NAMES[(int)_cam.mode] + (_cam.mode == ReplayCam.Mode.Director ? " · " + ReplayCam.NAMES[(int)_cam.Shown] : ""),
                rate, _playing || (_holdDir != 0f && _holdT > 0.22f), state, hint, dt);
        }
        bool _hintPad;
    }

    /// the replay's late part: after every drawing script and camera (and before the floating origin moves)
    [DefaultExecutionOrder(9000)]
    public sealed class ReplayLate : MonoBehaviour
    {
        internal ReplayMode owner;
        void LateUpdate() { if (owner != null) owner.Late(); }
    }
}
