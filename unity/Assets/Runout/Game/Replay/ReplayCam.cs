using System;
using UnityEngine;

namespace Runout.Game
{
    /// The replay's cameras. Everything is worked out in absolute sim / Godot coordinates (the floating origin can move
    /// Unity's world under a long replay) and put on the Unity camera at the end. The replay knows the future: the TV
    /// cameras are placed where the rider WILL be, the follow cameras aim along where he is going.
    ///   TV       trackside cameras ahead of the rider, zoomed on him, cut to the next when he has gone by
    ///   CHASE    behind and above, sprung          SIDE    alongside, square to the travel
    ///   ORBIT    round the rider, yours to turn     DRONE   high behind, slowly circling
    ///   HELMET   from the rider's head              FORK    on the fork, looking back at the rider
    ///   FREE     fly anywhere (editor style)        DIRECTOR  cuts between the others by itself
    public sealed class ReplayCam
    {
        public enum Mode { Director, TV, Chase, Side, Orbit, Drone, Helmet, Fork, Free }
        public static readonly string[] NAMES = { "DIRECTOR", "TV", "CHASE", "SIDE", "ORBIT", "DRONE", "HELMET", "FORK CAM", "FREE CAM" };
        public Mode mode = Mode.Director;
        public Mode Shown => mode == Mode.Director ? _dirMode : mode;

        // the user's adjustments (orbit yaw / pitch in degrees, zoom = distance x, fov x)
        public float yaw, pitch, zoom = 1f, fovK = 1f;
        // free camera
        public Vector3 freePos; public float freeYaw, freePitch, freeSpeed = 8f;

        public Func<double, double, double> ground;   // top_height(x, z), sim coordinates

        // what is followed this frame (sim coordinates)
        public Vector3 subject, dir = Vector3.right, head, bikeUp = Vector3.up, fork;
        public bool hasHead, hasFork;
        public float speed;

        Vector3 _pos, _look; bool _init;
        float _fov = 50f;
        Mode _dirMode = Mode.TV, _last = (Mode)(-1);
        float _dirT;
        int _dirPick;
        // TV
        Vector3 _tvPos; bool _tvHave; float _tvAge; int _tvSide = 1;
        float _droneA;
        public float Fov => _fov;
        public float FocusDistance { get; private set; } = 5f;

        public void Cut() { _init = false; _tvHave = false; }

        static Vector3 W(Vector3 g) => GodotSpace.W(g);   // a sim direction -> Unity

        float Ground(Vector3 p) => ground != null ? (float)ground(p.x, p.z) : -1e9f;

        Vector3 Above(Vector3 p, float clear)
        {
            float g = Ground(p);
            if (p.y < g + clear) p.y = g + clear;
            return p;
        }

        bool Clear(Vector3 a, Vector3 b)
        {
            for (int i = 1; i < 10; i++)
            {
                Vector3 p = Vector3.Lerp(a, b, i / 10f);
                if (p.y < Ground(p) + 0.25f) return false;
            }
            return true;
        }

        /// one frame. future(dt) = the subject's position dt seconds ahead (sim coordinates); dt = real time
        public void Update(Camera cam, float dt, bool playing, Func<float, Vector3> future, float rate)
        {
            if (cam == null) return;
            dt = Mathf.Clamp(dt, 0f, 0.1f);
            Mode m = mode;
            if (m == Mode.Director)
            {
                _dirT -= dt * Mathf.Max(0.25f, rate);
                if (_dirT <= 0f || _last == (Mode)(-1))
                {
                    Mode[] pool = { Mode.TV, Mode.Chase, Mode.TV, Mode.Side, Mode.Drone, Mode.TV, Mode.Fork, Mode.Chase };
                    _dirMode = pool[_dirPick++ % pool.Length];
                    if (_dirMode == Mode.Fork && !hasFork) _dirMode = Mode.Side;
                    _dirT = _dirMode == Mode.TV ? 9f : UnityEngine.Random.Range(3.5f, 6f);
                    Cut();
                }
                m = _dirMode;
            }
            if (m != _last) { _last = m; _init = false; _tvHave = false; }
            Vector3 dirH = new Vector3(dir.x, 0f, dir.z);
            if (dirH.sqrMagnitude < 1e-4f) dirH = Vector3.right;
            dirH.Normalize();
            Vector3 right = Vector3.Cross(Vector3.up, dirH);   // (sim space is right-handed: up x forward = the rider's left)
            Vector3 want, look = subject + Vector3.up * 0.8f;
            float fov = 50f, follow = 6f;
            bool sprung = true, clamp = true;
            switch (m)
            {
                case Mode.TV:
                {
                    Vector3 toS = subject - _tvPos;
                    bool behind = _tvHave && Vector3.Dot(toS, dirH) > 4f;   // gone by
                    if (!_tvHave || toS.magnitude > 34f || (behind && toS.magnitude > 12f) || (_tvAge > 0.5f && !Clear(_tvPos, subject + Vector3.up)))
                        PlaceTv(future);
                    _tvAge += dt;
                    want = _tvPos; sprung = false;
                    float d = Mathf.Max(1f, (subject - _tvPos).magnitude);
                    fov = Mathf.Clamp(2f * Mathf.Atan(2.8f / d) * Mathf.Rad2Deg, 12f, 55f);
                    follow = 9f;
                    break;
                }
                case Mode.Chase:
                    want = subject - dirH * 4.8f * zoom + Vector3.up * 1.9f * zoom;
                    want = Orbit(subject, want);
                    fov = 52f; follow = 5f;
                    break;
                case Mode.Side:
                    want = subject + right * 7f * zoom + Vector3.up * 1.1f;
                    want = Orbit(subject, want);
                    fov = 42f; follow = 4f;
                    break;
                case Mode.Orbit:
                {
                    float p = Mathf.Clamp(15f + pitch, -10f, 85f) * Mathf.Deg2Rad;
                    float r = 5.5f * zoom;
                    Vector3 back = -dirH;
                    Vector3 o = Quaternion.AngleAxis(-yaw, Vector3.up) * back;
                    want = subject + (o * Mathf.Cos(p) + Vector3.up * Mathf.Sin(p)) * r;
                    fov = 48f; follow = 10f;
                    break;
                }
                case Mode.Drone:
                {
                    _droneA += dt * 7f * Mathf.Max(0.2f, rate);
                    Vector3 o = Quaternion.AngleAxis(_droneA, Vector3.up) * (-dirH);
                    want = subject + o * 9f * zoom + Vector3.up * 6.5f * zoom;
                    want = Orbit(subject, want);
                    fov = 55f; follow = 1.6f;
                    break;
                }
                case Mode.Helmet:
                    want = (hasHead ? head : subject + Vector3.up * 1.5f) + Vector3.up * 0.12f + dirH * 0.12f;
                    look = want + dirH * 10f - Vector3.up * 1.6f;
                    fov = 84f; sprung = false; clamp = false;
                    break;
                case Mode.Fork:
                {
                    Vector3 f = hasFork ? fork : subject + dirH * 0.9f;
                    want = f + bikeUp * 0.42f + right * 0.32f + dirH * 0.25f;
                    look = subject + Vector3.up * 0.55f;
                    fov = 70f; sprung = false; clamp = false;
                    break;
                }
                default:   // free
                {
                    want = freePos;
                    Quaternion q = Quaternion.Euler(freePitch, freeYaw, 0f);
                    look = want + q * Vector3.forward;
                    fov = 60f; sprung = false;
                    break;
                }
            }
            fov *= fovK;
            if (clamp) want = Above(want, 0.35f);
            if (!_init) { _pos = want; _look = look; _fov = fov; _init = true; }
            else
            {
                float k = sprung ? 1f - Mathf.Exp(-follow * dt) : 1f;
                _pos = Vector3.Lerp(_pos, want, k);
                _look = m == Mode.TV ? Vector3.Lerp(_look, look, 1f - Mathf.Exp(-follow * dt)) : (sprung ? Vector3.Lerp(_look, look, 1f - Mathf.Exp(-follow * 2f * dt)) : look);
                _fov = Mathf.Lerp(_fov, fov, 1f - Mathf.Exp(-6f * dt));
                if (m == Mode.Free || m == Mode.Helmet || m == Mode.Fork) _fov = fov;
            }
            if (clamp) _pos = Above(_pos, 0.3f);
            if (m == Mode.Free) freePos = _pos;
            // onto the Unity camera
            Vector3 up = Vector3.up;
            if (m == Mode.Helmet || m == Mode.Fork) up = Vector3.Lerp(Vector3.up, bikeUp, m == Mode.Fork ? 1f : 0.35f).normalized;
            Vector3 fw = W(_look - _pos);
            if (fw.sqrMagnitude < 1e-8f) fw = W(dirH);
            cam.transform.SetPositionAndRotation(GodotSpace.P(_pos), Quaternion.LookRotation(fw.normalized, W(up)));
            cam.fieldOfView = Mathf.Clamp(_fov, 5f, 110f);
            cam.nearClipPlane = m == Mode.Helmet || m == Mode.Fork ? 0.03f : 0.1f;
            FocusDistance = Mathf.Max(0.3f, (subject - _pos).magnitude);
        }

        /// the user's turn added to a follow camera (yaw about the subject, pitch lifts it)
        Vector3 Orbit(Vector3 c, Vector3 p)
        {
            if (Mathf.Abs(yaw) < 0.01f && Mathf.Abs(pitch) < 0.01f) return p;
            Vector3 o = p - c;
            o = Quaternion.AngleAxis(-yaw, Vector3.up) * o;
            float h = new Vector2(o.x, o.z).magnitude;
            float a = Mathf.Atan2(o.y, h) + pitch * Mathf.Deg2Rad;
            a = Mathf.Clamp(a, -0.15f, 1.45f);
            float r = o.magnitude;
            Vector3 hd = new Vector3(o.x, 0f, o.z).normalized;
            return c + hd * Mathf.Cos(a) * r + Vector3.up * Mathf.Sin(a) * r;
        }

        /// a new trackside camera: where the rider will be in a couple of seconds, off to a side, with a clear view
        void PlaceTv(Func<float, Vector3> future)
        {
            float lead = Mathf.Clamp(26f / Mathf.Max(4f, speed), 1.2f, 3.6f);
            Vector3 at = future != null ? future(lead) : subject;
            Vector3 path = future != null ? future(lead + 0.4f) - at : Vector3.zero;
            Vector3 d = new Vector3(path.x, 0f, path.z);
            if (d.sqrMagnitude < 1e-4f) d = new Vector3(dir.x, 0f, dir.z);
            if (d.sqrMagnitude < 1e-4f) d = Vector3.right;
            d.Normalize();
            Vector3 side = Vector3.Cross(Vector3.up, d);
            _tvSide = -_tvSide;
            for (int tryN = 0; tryN < 8; tryN++)
            {
                int s = (tryN % 2 == 0) ? _tvSide : -_tvSide;
                float off = UnityEngine.Random.Range(4.5f, 9f) + tryN * 0.6f;
                float h = UnityEngine.Random.Range(1.1f, 3.2f) + tryN * 0.8f;
                Vector3 p = at + side * s * off + d * UnityEngine.Random.Range(-2f, 3f);
                p.y = Ground(p) + h;
                if (Clear(p, at + Vector3.up) && Clear(p, subject + Vector3.up)) { _tvPos = p; _tvHave = true; _tvAge = 0f; return; }
            }
            // nowhere clear: up high above where he'll be
            _tvPos = at + side * _tvSide * 6f; _tvPos.y = Mathf.Max(Ground(_tvPos), at.y) + 7f;
            _tvHave = true; _tvAge = 0f;
        }
    }
}
