using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using Runout.Game;
using Runout.Sim;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;

namespace Runout.Tests
{
    /// One jump on the playground seen from the side: a contact sheet of the flight (Logs/air_<id>_<mode>.png) and an AIRLOG
    /// line per frame in the air (bike pitch, the rider's torso against upright in the world, bike vs body), to judge the
    /// air feel (the rider steady, the bike moving under him). Options in Temp/air_test.txt (key=value lines): id
    /// (dtable_43), v (m/s at the lip run-in, default = the design speed), mode (none | pop | back | fwd | whip | circle),
    /// shots (16), dt (0.07 s between shots).
    public class AirTests
    {
        Quaternion _h0; bool _h0Set;
        double _hd0, _yawAcc; bool _hd0Set;
        readonly List<float> airAcc = new List<float>();
        long _stepsPrev;
        /// sideways tilt of a direction from the world's up, seen along the travel (deg, + = to the left)
        static string _Segs(RiderView rv, BikeDraw draw)
        {
            var ids = new[] { HumanBodyBones.Hips, HumanBodyBones.Spine, HumanBodyBones.Chest, HumanBodyBones.UpperChest, HumanBodyBones.Neck, HumanBodyBones.Head };
            string o = "";
            Vector3 prev = Vector3.zero;
            for (int i = 0; i < ids.Length; i++)
            {
                var t = rv.character.GetBoneTransform(ids[i]);
                if (t == null) { o += "x,"; continue; }
                Vector3 q = draw.rig.LeanLocal(GodotSpace.WorldPos(t));
                if (i > 0) { Vector3 d = q - prev; o += $"{Mathf.Atan2(d.z, d.y) * Mathf.Rad2Deg:0}/{d.magnitude:0.00},"; }
                prev = q;
            }
            return o;
        }
        /// the drawn tyre's least clearance to the course ground (m; < 0 = inside it): its circle in the lane's x-y plane
        static float _Gap(PlaygroundWorld w, Transform wheel, float r)
        {
            Vector3 c = wheel.position; float best = 9f;
            for (int i = 0; i < 48; i++)
            {
                float a = i * Mathf.PI * 2f / 48f;
                float px = c.x + r * Mathf.Sin(a), py = c.y - r * Mathf.Cos(a);
                best = Mathf.Min(best, py - (float)w.Course.height_rocks(px, -c.z));
            }
            return best;
        }

        static float _PoseRel(RiderView rv)
        {
            var d = rv.pose.J[1] - rv.pose.J[2];
            return (float)(System.Math.Atan2(d.z, d.y) * 57.3);
        }
        static float _DrawRel(RiderView rv, BikeDraw draw)
        {
            Vector3 n = draw.rig.LeanLocal(GodotSpace.WorldPos(rv.character.GetBoneTransform(HumanBodyBones.Neck)));
            Vector3 h = draw.rig.LeanLocal(GodotSpace.WorldPos(rv.character.GetBoneTransform(HumanBodyBones.Hips)));
            Vector3 d = n - h;
            return Mathf.Atan2(d.z, d.y) * Mathf.Rad2Deg;
        }
        static float _RollOf(Vector3 d, Vector3 fwd)
        {
            Vector3 left = Vector3.Cross(fwd, Vector3.up).normalized;
            Vector3 q = d - fwd * Vector3.Dot(d, fwd);
            return Mathf.Atan2(Vector3.Dot(q, left), q.y) * Mathf.Rad2Deg;
        }
        Vector3 _hb1, _hb2, _pb1, _pb2; int _hbN; float _dtPrev = 0.016f; float _landT_pred = 9f;

        [UnityTest]
        public IEnumerator JumpSideView()
        {
            var opt = new Dictionary<string, string>();
            string optFile = Path.Combine(Application.dataPath, "..", "Temp", "air_test.txt");
            if (File.Exists(optFile))
                foreach (var line in File.ReadAllLines(optFile))
                {
                    int e = line.IndexOf('=');
                    if (e > 0) opt[line.Substring(0, e).Trim()] = line.Substring(e + 1).Trim();
                }
            string Opt(string k, string d) => opt.TryGetValue(k, out var s) ? s : d;
            string id = Opt("id", "dtable_43"), mode = Opt("mode", "none"), camMode = Opt("cam", "side");
            int shots = int.Parse(Opt("shots", "16"));
            float sdt = float.Parse(Opt("dt", "0.07"), System.Globalization.CultureInfo.InvariantCulture);

            RiderView.NoInterp = Opt("interp", "1") == "0";
            SceneManager.LoadScene("Playground");
            yield return null;
            yield return null;
            var world = Object.FindFirstObjectByType<PlaygroundWorld>();
            var host = Object.FindFirstObjectByType<SimHost>();
            var boot = host.GetComponent<RideBootstrap>();
            var sim = boot.Sim;
            var f = world.Course.feature_by_id(id);
            Assert.NotNull(f, "feature " + id);
            double v0 = opt.ContainsKey("v") ? double.Parse(opt["v"], System.Globalization.CultureInfo.InvariantCulture)
                : (f.design != null ? f.design.p.v : 12.0);
            V3 s = world.Course.spawn_for(f, 22.0);
            sim.reset_at(s.x, s.z, s.y);
            for (int i = 0; i < 3; i++) yield return null;
            sim.v = v0;
            if (sim.body_mode) sim.body_reset();   // (the 3D ride keeps its own velocity: start it again at that speed)

            var draw = Object.FindFirstObjectByType<BikeDraw>();
            var rv = Object.FindFirstObjectByType<RiderView>();
            var camGo = new GameObject("AirCam");
            var cam = camGo.AddComponent<Camera>();
            cam.fieldOfView = camMode == "hand" ? 9f : 34f;
            {
                // (sharp frames: no motion blur / depth of field on the test camera)
                var hd = camGo.AddComponent<UnityEngine.Rendering.HighDefinition.HDAdditionalCameraData>();
                hd.customRenderingSettings = true;
                foreach (var fs in new[] { UnityEngine.Rendering.HighDefinition.FrameSettingsField.MotionBlur, UnityEngine.Rendering.HighDefinition.FrameSettingsField.DepthOfField })
                {
                    hd.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)fs] = true;
                    hd.renderingPathCustomFrameSettings.SetEnabled(fs, false);
                }
            }
            var rt = new RenderTexture(640, 360, 24);
            cam.targetTexture = rt;
            int cols = 4, rows = (shots + cols - 1) / cols;
            var sheet = new Texture2D(640 * cols, 360 * rows, TextureFormat.RGB24, false);
            var frame = new Texture2D(640, 360, TextureFormat.RGB24, false);
            var log = new StringBuilder();

            var inp = new RideInput();
            host.overrideInput = inp;
            float t = 0f, airT = 0f, nextShot = 0f;
            int shot = 0;
            bool wasAir = false, landed = false;
            float maxRel = 0f, maxTorso = 0f, sumTorso = 0f, maxBike = -999f, minBike = 999f; int nAir = 0;
            float landT = -1f, handMax = 0f, handMin = 999f, elbowMin = 999f, barHipMin = 999f, landJerkHead = 0f, landJerkHips = 0f, airJerkHead = 0f, yawMax = 0f, leanMax = 0f, twMax = 0f;
            while (t < 12f)
            {
                t += Time.deltaTime;
                bool air = sim.air;
                double lipIn = world.Course.feat_point(f, f.lip).x - sim.x;   // (lanes run along +x)
                // inputs by mode: steady speed to the lip (cruise), then the mode in the air
                inp.v.Clear();
                if (!air && !wasAir && sim.v < v0 - 0.2 && lipIn > 8.0) inp.set("throttle", 1.0);   // (coasts the last 8 m: cranks level)
                if (mode == "pop" && !air && !wasAir) inp.set("hop", lipIn > 0.4 ? 1.0 : 0.0);
                // tricks wound up at the lip (stick into it, as the game asks), held in the air
                bool atLip = !air && !wasAir && lipIn < 4.0;
                if (atLip || air)
                {
                    inp.set("pad", 1.0);
                    float a0 = airT;
                    if (mode == "spin" && a0 < 1.15f) inp.set("body_lean", 1.0);
                    if (mode == "flip" && a0 < 1.1f) inp.set("body_fwd", -1.0);
                    if (mode == "whiplip" && a0 < 0.5f) inp.set("body_lean", 0.75);
                }
                if (air)
                {
                    float a = airT;
                    if (mode == "back") inp.set("body_fwd", a < 0.5f ? -0.8 : 0.0);
                    if (mode == "fwd") inp.set("body_fwd", a < 0.5f ? 0.8 : 0.0);
                    if (mode == "whip") inp.set("body_lean", a < 0.55f ? 0.75 : 0.0);
                    if (mode == "table") inp.set("body_lean", a < 0.6f ? 0.65 : 0.0);
                    if (mode == "turndown") { if (a < 0.6f) { inp.set("body_lean", 0.6); inp.set("body_fwd", 0.6); } }
                    if (mode == "nose") inp.set("body_fwd", a < 0.6f ? 1.0 : 0.0);
                    // the keys, as a player: A / D held in the air (steer), the arrows (body lean) held
                    if (mode == "keysteer") inp.set("steer", a < 0.7f ? 1.0 : 0.0);
                    if (mode == "keylean") { inp.set("body_lean", a < 0.7f ? 0.75 : 0.0); inp.v.Remove("pad"); }
                    if (mode == "keytap") { inp.set("body_lean", a > 0.1f && a < 0.25f ? 0.75 : 0.0); inp.v.Remove("pad"); }
                    if (mode == "circle") { inp.set("body_lean", 0.7 * Mathf.Sin(a * 6f)); inp.set("body_fwd", 0.7 * Mathf.Cos(a * 6f)); }
                    inp.set("pad", 1.0);
                }
                if (air) airT += Time.deltaTime;
                if (wasAir && !air && airT > 0.2f && !landed) { landed = true; landT = t; }
                wasAir = air || (wasAir && !landed);

                // measures: torso (hips -> neck) against upright in the bike's side plane, + = leaning forward
                var hips = rv.character.GetBoneTransform(HumanBodyBones.Hips).position;
                var neck = rv.character.GetBoneTransform(HumanBodyBones.Neck).position;
                Vector3 fwd = draw.FollowFwd; fwd.y = 0f; fwd.Normalize();
                Vector3 dd = neck - hips;
                float torso = Mathf.Atan2(Vector3.Dot(dd, fwd), dd.y) * Mathf.Rad2Deg;
                float bike = (float)(sim.pitch * Mathf.Rad2Deg);
                // the right hand's turn against the bike (should change through a jump: it rolls round the grip)
                var hr = rv.character.GetBoneTransform(HumanBodyBones.LeftHand);
                Quaternion hRel = Quaternion.Inverse(draw.rig.model.rotation) * hr.rotation;
                if (!_h0Set) { _h0 = hRel; _h0Set = true; }
                float hand = Quaternion.Angle(_h0, hRel);
                handMax = Mathf.Max(handMax, hand); handMin = Mathf.Min(handMin, hand);
                // the elbow's angle (180 = straight) and the hands' distance from the hips (bars into the lap)
                Vector3 shL = rv.character.GetBoneTransform(HumanBodyBones.LeftUpperArm).position, elL = rv.character.GetBoneTransform(HumanBodyBones.LeftLowerArm).position;
                Vector3 haL = rv.character.GetBoneTransform(HumanBodyBones.LeftHand).position;
                float elbow = Vector3.Angle(shL - elL, haL - elL);
                float barHip = Vector3.Distance((haL + rv.character.GetBoneTransform(HumanBodyBones.RightHand).position) * 0.5f, hips);
                // the landing: head / hips against the bike, frame to frame (a snap shows as a big second difference)
                {
                    Vector3 hb = draw.rig.model.InverseTransformPoint(rv.character.GetBoneTransform(HumanBodyBones.Head).position);
                    Vector3 pb = draw.rig.model.InverseTransformPoint(hips);
                    if (_hbN >= 2)
                    {
                        // acceleration against the bike (m/s^2), from the frame times: uneven editor frames made a plain
                        // per-frame difference noisy
                        float dt1 = Mathf.Max(Time.deltaTime, 1e-4f), dt0 = Mathf.Max(_dtPrev, 1e-4f), dm = 0.5f * (dt0 + dt1);
                        float d2h = ((hb - _hb1) / dt1 - (_hb1 - _hb2) / dt0).magnitude / dm, d2p = ((pb - _pb1) / dt1 - (_pb1 - _pb2) / dt0).magnitude / dm;
                        bool near = landed ? t - landT < 0.5f : (air && _landT_pred < 0.35f);
                        if (near) { landJerkHead = Mathf.Max(landJerkHead, d2h); landJerkHips = Mathf.Max(landJerkHips, d2p); }
                        else if (air) { airJerkHead = Mathf.Max(airJerkHead, d2h); airAcc.Add(d2h); }
                        if (near) log.AppendLine($"LANDLOG t={(landed ? t - landT : -_landT_pred):0.000} landed={landed} acc_head={d2h:0} acc_hips={d2p:0} m/s2 dt={Time.deltaTime * 1000f:0}ms steps={host.Stepper.Steps - _stepsPrev} a={draw.AlphaNow:0.00} sy={sim.y:0.000} by={sim.body_y:0.000} hy={hb.y:0.000} py={pb.y:0.000} sf={sim.body_s_f:0.000} sr={sim.body_s_r:0.000} | phys y={sim.y:0.000} p={sim.pitch * 57.3:0.0} pd={sim.pitch_draw * 57.3:0.0} yd={sim.y_draw:0.000} cf={sim.c_f} cr={sim.c_r} air={sim.air} | draw y={draw.FollowPos.y:0.000} rigY={draw.rig.position.y:0.000} rigP={draw.rig.model.eulerAngles.z:0.0} hopN={sim.hop_nose * 57.3:0.0} | gapF={_Gap(world, draw.rig.wheel_f, draw.rig.wheel_rf):0.000} gapR={_Gap(world, draw.rig.wheel_r, draw.rig.wheel_rr):0.000} lift={draw.LiftS:0.000} airDy={draw.AirDlt.y:0.000} piv={draw.PivC:0.000}");
                    }
                    _hb2 = _hb1; _hb1 = hb; _pb2 = _pb1; _pb1 = pb; _hbN++; _dtPrev = Time.deltaTime; _stepsPrev = host.Stepper.Steps;
                    _landT_pred = (float)sim._land_t;
                }
                if (air && !landed) { elbowMin = Mathf.Min(elbowMin, elbow); barHipMin = Mathf.Min(barHipMin, barHip); }
                if (air && !landed)
                {
                    nAir++;
                    sumTorso += Mathf.Abs(torso);
                    maxTorso = Mathf.Max(maxTorso, Mathf.Abs(torso));
                    maxBike = Mathf.Max(maxBike, bike); minBike = Mathf.Min(minBike, bike);
                    maxRel = Mathf.Max(maxRel, Mathf.Abs(bike + torso));
                    if (!_hd0Set) { _hd0 = sim.heading; _hd0Set = true; }
                    _yawAcc += BikeSim.ang_diff(_hd0, sim.heading); _hd0 = sim.heading;   // (summed frame by frame: heading wraps at +-180)
                    yawMax = Mathf.Max(yawMax, Mathf.Abs((float)(_yawAcc * Mathf.Rad2Deg)));
                    leanMax = Mathf.Max(leanMax, Mathf.Abs((float)(sim.bike_lean * Mathf.Rad2Deg)));
                    twMax = Mathf.Max(twMax, Mathf.Abs((float)(sim.air_tw * Mathf.Rad2Deg)));
                    log.AppendLine($"AIRLOG t={airT:0.000} bike={bike:0.0} tilt={sim.air_tilt * Mathf.Rad2Deg:0.0} air_w={sim.air_w:0.00} torso={torso:0.0} hand={hand:0.0} elbow={elbow:0} barhip={barHip:0.00} y={sim.y:0.00} lean={sim.bike_lean * Mathf.Rad2Deg:0.0} tw={sim.air_tw * Mathf.Rad2Deg:0.0} lp={sim._land_pitch * Mathf.Rad2Deg:0.0} lt={sim._land_t:0.00} pro={sim.pro_flight} help={sim.air_help:0.00} own={sim._air_own:0.00} bodyRoll={_RollOf(dd, fwd):0.0} bikeRoll={_RollOf(draw.rig.model.rotation * Vector3.up, fwd):0.0} simLean={sim.lean * Mathf.Rad2Deg:0.0} bankL={sim.bank_lean * Mathf.Rad2Deg:0.0} poseRel={_PoseRel(rv):0.0} drawRel={_DrawRel(rv, draw):0.0} segs={_Segs(rv, draw)} spineVsBike={_RollOf(Quaternion.Inverse(draw.rig.model.rotation) * rv.character.GetBoneTransform(HumanBodyBones.UpperChest).up, Vector3.right):0.0} neckVsBike={_RollOf(Quaternion.Inverse(draw.rig.model.rotation) * (neck - hips), Vector3.right):0.0} counter={sim.counter * Mathf.Rad2Deg:0.0} steer={sim.steer * Mathf.Rad2Deg:0.0}");
                }
                // shots from just before the lip through the landing
                bool shoot = shot < shots && (air || (lipIn < 1.0 && !landed) || (landed && t - landT < 0.6f)) && t >= nextShot;
                if (shoot)
                {
                    Vector3 c = draw.FollowPos + Vector3.up * 0.8f;
                    Vector3 side = Vector3.Cross(Vector3.up, fwd).normalized;
                    if (camMode == "hand")
                    {
                        Vector3 hp = rv.character.GetBoneTransform(HumanBodyBones.LeftHand).position;
                        cam.transform.position = hp + side * 4.5f + Vector3.up * 0.3f;
                        cam.transform.LookAt(hp);
                    }
                    else if (camMode == "back")
                    {
                        cam.transform.position = c - fwd * 6.5f + Vector3.up * 0.6f;
                        cam.transform.LookAt(c);
                    }
                    else
                    {
                        cam.transform.position = c + side * 6.5f + Vector3.up * 0.4f;
                        cam.transform.LookAt(c);
                    }
                    cam.Render();
                    RenderTexture.active = rt;
                    frame.ReadPixels(new Rect(0, 0, 640, 360), 0, 0);
                    frame.Apply();
                    RenderTexture.active = null;
                    int cx = shot % cols, cy = rows - 1 - shot / cols;
                    sheet.SetPixels(cx * 640, cy * 360, 640, 360, frame.GetPixels());
                    shot++;
                    nextShot = t + sdt;
                }
                if (landed && t - landT > 1.2f) break;
                yield return null;
            }
            sheet.Apply();
            string dir = Path.Combine(Application.dataPath, "..", "Logs");
            File.WriteAllBytes(Path.Combine(dir, $"air_{id}_{mode}{(camMode == "side" ? "" : "_" + camMode)}.png"), sheet.EncodeToPNG());
            File.WriteAllText(Path.Combine(dir, $"air_{id}_{mode}.txt"), log.ToString());
            airAcc.Sort();
            float med = airAcc.Count > 0 ? airAcc[airAcc.Count / 2] : 0f, p90 = airAcc.Count > 0 ? airAcc[(int)(airAcc.Count * 0.9f)] : 0f;
            Debug.Log($"AIRSMOOTH id={id} mode={mode} interp={(RiderView.NoInterp ? 0 : 1)} head accel vs bike in the air: median {med:0} p90 {p90:0} m/s2 over {airAcc.Count} frames");
            RiderView.NoInterp = false;
            Debug.Log($"AIRLAND id={id} mode={mode} landing: head / hips accel vs the bike max {landJerkHead:0} / {landJerkHips:0} m/s2, in the air head max {airJerkHead:0} m/s2");
            Debug.Log($"AIRTRICK id={id} mode={mode} pitch {minBike:0}..{maxBike:0} lay-over {leanMax:0} whip {twMax:0} heading turned {yawMax:0} deg, landed={landed} crashed={sim.crash_on}");
            Debug.Log($"AIRTEST id={id} mode={mode} v0={v0 * 3.6:0.0} km/h air={airT:0.00} s bike {minBike:0}..{maxBike:0} deg, torso |mean| {(nAir > 0 ? sumTorso / nAir : 0):0} max {maxTorso:0} deg, bike vs body max {maxRel:0} deg, hand turned vs bike {handMin:0}..{handMax:0} deg, elbow min {elbowMin:0} deg, hands-hips min {barHipMin:0.00} m, crashed={sim.crash_on} floatK={BikeSim.AIR_FLOAT_K} airFloat={sim.T.get("airFloat", -1)} airTilt={sim.T.get("airTilt", -1):0.00}");
            Object.Destroy(camGo);
            Assert.IsTrue(landed, "landed");
        }
    }
}
