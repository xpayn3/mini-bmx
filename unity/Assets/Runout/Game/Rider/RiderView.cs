using System;
using System.Collections.Generic;
using Runout.Rider;
using Runout.Sim;
using UnityEngine;

namespace Runout.Game
{
    /// The rider on the bike: our pose solver (Runout.Rider.RiderPose, the port of godot/scripts/rider/rider.gd) fed the
    /// same inputs Godot's game.gd gives it every frame, retargeted onto a Unity Humanoid (any Mecanim Humanoid model:
    /// Mixamo, Unity's, a scan). The solver works in the rider's space (Godot axes: +X forward, +Y up, +Z the rider's
    /// right, = the bike's lean space); its humanoid bones are moved onto the model's bones as a change from the T-pose
    /// (delta retargeting: D = pose * rest^-1 per bone, applied to the model's own T-pose), so the model keeps its own
    /// bone axes. The model's limb lengths go into the solver, so hands land on the grips and feet on the pedals.
    public sealed class RiderView : MonoBehaviour
    {
        public Animator character;   // a Humanoid
        public RiderPose pose;
        public readonly RiderStops stops = new RiderStops();   // the rider at a stop (foot down, idle life, look round)
        [System.NonSerialized] public RiderEffort effort;      // heart rate for the breathing / fatigue (set by RideGears)
        public readonly PoseInput pi = new PoseInput();

        BikeSim st;
        BikeRig rig;
        RideParams T;
        readonly List<(HumanBodyBones hb, string name, Transform t)> _bones = new List<(HumanBodyBones, string, Transform)>();
        static readonly Quaternion FACE_X = Quaternion.Euler(0f, 90f, 0f);   // a model facing Unity +Z, turned to face the rider's forward (W(+X) = Unity +X)
        float t;
        // game.gd's smoothed pose inputs
        float _yaw_s, _turn_s, _aspin_s, _atilt_s, _blat_s, _awhip_s;

        public string styleText;   // the rider style file's text (Config/Rides/<bike>.pose.txt), set before Init

        public void Init(BikeSim sim, BikeRig r, Animator model)
        {
            st = sim; rig = r; T = sim.T; character = model;
            pose = new RiderPose();
            pose.tune = (k, d) => T != null ? T.get(k, d) : d;
            stops.top_height = (x, z) => st.host.terrain.top_height(x, z);
            pose.seat = rig.seat;
            pose.pedal_top = rig.pedal_top;
            // the rider fitted to the bike like Godot does (Game: rider.fit from the grips + crank), model space ~ lean space
            Vector3 grip = rig.steer_n != null ? GodotSpace.LocalPos(rig.steer_n) + (rig.grip_l + rig.grip_r) * 0.5f : new Vector3(0.4388f, 0.9646f, 0f);
            float crankY = rig.crank_n != null ? GodotSpace.LocalPos(rig.crank_n).y : 0.297f;
            pose.fit = new Vec3((grip.x - 0.4388) * 0.5, ((grip.y - 0.9646) + (crankY - 0.297)) * 0.5, 0.0);
            CaptureRest();
        }

        /// the model's T-pose (its bind pose, which a Humanoid import keeps when no animator controller plays), in the
        /// "rider frame" seen from Unity, and its limb lengths into the solver
        void CaptureRest()
        {
            _bones.Clear();
            if (character == null || !character.isHuman) { Debug.LogWarning("RiderView: the character is not a Humanoid"); return; }
            Transform root = character.transform;
            // the rest = the avatar's T-pose (the skeleton pose the Humanoid import was configured with), NOT the mesh's
            // file pose: a model's file pose is often an A-pose or relaxed, and taking that as the T-pose twisted the
            // shoulders, wrists, hips. A bone's rest rotation in the root's space = its chain of rest local rotations
            _restLocal.Clear();
            if (character.avatar != null)
                foreach (var sb in character.avatar.humanDescription.skeleton) _restLocal[sb.name] = sb.rotation;
            foreach (HumanBodyBones hb in Enum.GetValues(typeof(HumanBodyBones)))
            {
                if (hb == HumanBodyBones.LastBone) continue;
                Transform bt = character.GetBoneTransform(hb);
                if (bt == null) continue;
                _bones.Add((hb, hb.ToString(), bt));
            }
            // each hand's own axes, from its own skeleton (whatever pose the model was made in): toward the middle finger's
            // knuckle, across the knuckles toward the index (thumb side), the back of the hand = their cross product
            for (int i = 0; i < 2; i++)
            {
                string sd = i == 0 ? "Left" : "Right";
                Transform hb = Bone(sd + "Hand"), mk = Bone(sd + "MiddleProximal"), ix = Bone(sd + "IndexProximal"), lt = Bone(sd + "LittleProximal");
                if (hb == null || mk == null) continue;
                Vector3 fw = mk.localPosition.normalized;
                Vector3 up;
                if (ix != null && lt != null && ix.parent == hb && lt.parent == hb)
                {
                    Vector3 across = ix.localPosition - lt.localPosition;   // (toward the thumb side)
                    up = Vector3.Cross(fw, across).normalized * (i == 0 ? 1f : -1f);
                }
                else up = Quaternion.Inverse(RestInRoot(hb)) * Vector3.up;   // (no finger bones: a T-pose's palms are down)
                _handFwdL[i] = fw;
                _handUpL[i] = (up - fw * Vector3.Dot(up, fw)).normalized;
                _handOk[i] = true;
            }
            // parents before children (so setting a world rotation never disturbs one already set)
            _bones.Sort((a, b) => Depth(a.t).CompareTo(Depth(b.t)));
            float Len(HumanBodyBones a, HumanBodyBones b)
            {
                Transform ta = character.GetBoneTransform(a), tb = character.GetBoneTransform(b);
                return ta != null && tb != null ? Vector3.Distance(ta.position, tb.position) / Mathf.Max(1e-4f, root.lossyScale.y) : 0f;
            }
            float th = Len(HumanBodyBones.LeftUpperLeg, HumanBodyBones.LeftLowerLeg), sh = Len(HumanBodyBones.LeftLowerLeg, HumanBodyBones.LeftFoot);
            float ua = Len(HumanBodyBones.LeftUpperArm, HumanBodyBones.LeftLowerArm), fa = Len(HumanBodyBones.LeftLowerArm, HumanBodyBones.LeftHand);
            if (th > 0.2f) pose.L_THIGH = th;
            if (sh > 0.2f) pose.L_SHIN = sh;
            if (ua > 0.15f) pose.L_UARM = ua;
            if (fa > 0.15f) pose.L_FARM = fa + 0.07;   // (Godot's forearm runs to the middle of the grip: the wrist + half the hand)
            // the torso (pelvis -> the chest joint at the base of the neck) and half the shoulder width, from the model
            float tor = Len(HumanBodyBones.Hips, HumanBodyBones.Neck), shw = Len(HumanBodyBones.LeftUpperArm, HumanBodyBones.RightUpperArm) * 0.5f;
            if (tor > 0.3f) pose.TORSO = tor;
            if (shw > 0.1f) pose.SHOULDERS = shw;
            // the rider's style as Godot rides this bike (Config/Rides/<bike>.pose.txt = rider.cfg [pose_dh]), after the lengths:
            // they seed the style's torso / shoulders, and the saved torso / shoulders (the Godot rider's own) are left out
            var sty = new Dictionary<string, double>();
            if (styleText != null)
            {
                var sx = BikeExtras.Parse(styleText);
                foreach (string line in styleText.Split('\n'))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0 || line.TrimStart().StartsWith("#")) continue;
                    string k = line.Substring(0, eq).Trim();
                    if (k == "torso" || k == "shoulders" || !sx.has(k)) continue;
                    sty[k] = sx.f(k);
                }
            }
            pose.set_style(sty);
            Debug.Log($"RiderView: {character.name} humanoid, {_bones.Count} bones, thigh {th:F3} shin {sh:F3} upper arm {ua:F3} forearm {fa:F3} m");
        }

        static int Depth(Transform t) { int d = 0; while (t.parent != null) { t = t.parent; d++; } return d; }

        readonly Dictionary<string, Quaternion> _restLocal = new Dictionary<string, Quaternion>();
        Quaternion RestLocal(Transform n) => _restLocal.TryGetValue(n.name, out var q) ? q : n.localRotation;
        Quaternion RestInRoot(Transform bt)
        {
            Quaternion r = Quaternion.identity;
            for (Transform n = bt; n != null && n != character.transform; n = n.parent) r = RestLocal(n) * r;
            return r;
        }

        // ---- fingers: WHEN they grip / rest on the lever / squeeze = ours (RiderFingers); HOW = Unity muscles ----
        public readonly RiderFingers fingers = new RiderFingers();
        public readonly PoseClips clips = new PoseClips();

        /// a rider-space point / direction to the Unity world: through the clips' bike-under-body turn (Godot set the rider
        /// node to clips.riderXf in lean space), then the bike's lean frame
        Vector3 RP(Vec3 p)
        {
            if (clips.underBody) p = clips.riderXf.b * p + clips.riderXf.o;
            return GodotSpace.P(rig.LeanToWorld(U(p)));
        }
        Vector3 RD(Vec3 d)
        {
            if (clips.underBody) d = clips.riderXf.b * d;
            return GodotSpace.W(rig.ModelRot * U(d));
        }
        /// The model's proportions are not the solver's: after the retarget its own arms and legs are bent (two-bone IK,
        /// the hands' / feet's rotation kept) so the contact points are exactly where Godot puts them: the middle
        /// finger's knuckle on the grip where GloveFingers has it (on a circle of GRIP_R round the bar, KNUCKLE_ANG up the
        /// front), the ankles where the solver's feet are
        void ContactIK(Quaternion frame)
        {
            Vector3 ToWorld(Vec3 riderPos) => RP(riderPos);
            for (int i = 0; i < 2; i++)
            {
                string sd = i == 0 ? "Left" : "Right";
                Xf hand = i == 0 ? pose.handL : pose.handR;
                Transform ua = Bone(sd + "UpperArm"), la = Bone(sd + "LowerArm"), hb = Bone(sd + "Hand"), mk = Bone(sd + "MiddleProximal");
                if (ua != null && la != null && hb != null && mk != null)
                {
                    double inner = i == 0 ? 1.0 : -1.0;
                    var kn = new Vec3(Math.Cos(RiderFingers.KNUCKLE_ANG + 0.04) * RiderFingers.GRIP_R, Math.Sin(RiderFingers.KNUCKLE_ANG + 0.04) * RiderFingers.GRIP_R, inner * 0.0115);
                    Vector3 knuckle = ToWorld(hand.o + hand.b * kn);
                    Vector3 target = knuckle - (mk.position - hb.position);   // (rigid with the hand: its rotation is kept)
                    TwoBoneIK(ua, la, hb, target, ToWorld(pose.J[i == 0 ? 4 : 7]));   // (bends toward our solver's elbow)
                }
                Transform ul = Bone(sd + "UpperLeg"), ll = Bone(sd + "LowerLeg"), fb = Bone(sd + "Foot");
                if (ul != null && ll != null && fb != null)
                {
                    Xf shoe = i == 0 ? pose.shoeL : pose.shoeR;   // the ankle over the shoe (Rider ANKLE_X / ANKLE_UP)
                    Vec3 ankle = shoe.o + shoe.b.x.normalized() * pose.ANKLE_X + shoe.b.y.normalized() * pose.ANKLE_UP;
                    TwoBoneIK(ul, ll, fb, ToWorld(ankle), ToWorld(pose.J[i == 0 ? 10 : 13]));   // (toward our knee)
                }
            }
        }

        readonly Vector3[] _handFwdL = new Vector3[2], _handUpL = new Vector3[2];
        readonly bool[] _handOk = new bool[2];

        /// each hand turned to hold the grip: its fingers along our hand's +X (across the bar, a little down its front:
        /// Godot's orient_grip), the back of the hand along our +Y. From the model's own hand axes (no conversion of
        /// Godot's hand bone, whose axes are not a Unity Humanoid's)
        void SetHands(Quaternion frame)
        {
            for (int i = 0; i < 2; i++)
            {
                if (!_handOk[i]) continue;
                Transform hb = Bone(i == 0 ? "LeftHand" : "RightHand");
                Xf hand = i == 0 ? pose.handL : pose.handR;
                // the fingers go across the REAL grip (its measured axis: swept / angled bars), back of the hand up
                Vector3 axis = frame * GodotSpace.W(rig.GripAxis(i));
                Vector3 fw = RD(hand.b.x);
                fw = (fw - axis * Vector3.Dot(fw, axis)).normalized;
                Vector3 up = RD(hand.b.y);
                up = (up - axis * Vector3.Dot(up, axis) - fw * Vector3.Dot(up, fw)).normalized;
                Quaternion want = Quaternion.LookRotation(fw, up);
                Quaternion rest = Quaternion.LookRotation(_handFwdL[i], _handUpL[i]);
                hb.rotation = want * Quaternion.Inverse(rest);
            }
        }

        /// share of the torso's lean the pelvis takes (hip flexion ~2/3, the lumbar spine ~1/3 when a person bends forward)
        public const double PELVIS_SHARE = 0.65;
        /// the pelvis's share of the torso's lean: PELVIS_SHARE, falling to PELVIS_SHARE_FOLD folded deep (a tuck, a landing fold):
        /// there a rider rounds the lower back instead of closing the hips past their range (checked: SimTests pelvis_check)
        public const double PELVIS_SHARE_FOLD = 0.5;
        static double PelvisShare(Vec3 tor)
        {
            double lean = Math.Atan2(tor.x, tor.y) * 180.0 / Math.PI;
            double k = Math.Max(0.0, Math.Min(1.0, (lean - 50.0) / 25.0));
            return PELVIS_SHARE + (PELVIS_SHARE_FOLD - PELVIS_SHARE) * k * k * (3 - 2 * k);
        }
        /// normalized lerp between two directions
        static Vec3 Nl(Vec3 a, Vec3 b, double k) { Vec3 v = a * (1 - k) + b * k; return v.length_squared() > 1e-12 ? v.normalized() : b; }

        /// turn a bone so its rest forward / up (the model's T-pose: root +Z / +Y) point along fw / up (world)
        void Face(HumanBodyBones hb, Vector3 fw, Vector3 up)
        {
            Transform t = character.GetBoneTransform(hb);
            if (t == null || fw.sqrMagnitude < 1e-10f || up.sqrMagnitude < 1e-10f) return;
            Quaternion rest = RestInRoot(t);
            Vector3 fl = Quaternion.Inverse(rest) * Vector3.forward, ul = Quaternion.Inverse(rest) * Vector3.up;
            t.rotation = Quaternion.LookRotation(fw, up) * Quaternion.Inverse(Quaternion.LookRotation(fl, ul));
        }

        Transform Bone(string n) => Enum.TryParse(n, out HumanBodyBones hb) ? character.GetBoneTransform(hb) : null;

        /// a -> b -> c reaches `target` (as near as the lengths allow), bending in the plane it already bends in; c keeps its
        /// world rotation
        /// a -> b -> c reaches `target` (as near as the lengths allow) with the middle joint toward `hint` (our solver's
        /// elbow / knee: the plane it bends in); c keeps its world rotation. The model's own bone lengths
        static void TwoBoneIK(Transform a, Transform b, Transform c, Vector3 target, Vector3 hint)
        {
            Quaternion cRot = c.rotation;
            Vector3 pa = a.position;
            float la = (b.position - pa).magnitude, lb = (c.position - b.position).magnitude;
            if (la < 1e-4f || lb < 1e-4f) return;
            Vector3 to = target - pa;
            float lt = Mathf.Clamp(to.magnitude, Mathf.Abs(la - lb) + 1e-3f, la + lb - 1e-3f);
            Vector3 dir = to.sqrMagnitude > 1e-10f ? to.normalized : Vector3.down;
            Vector3 side = (hint - pa) - Vector3.Dot(hint - pa, dir) * dir;   // toward the hint, square to the reach
            if (side.sqrMagnitude < 1e-8f) side = (b.position - pa) - Vector3.Dot(b.position - pa, dir) * dir;
            side = side.sqrMagnitude > 1e-10f ? side.normalized : Vector3.Cross(dir, Vector3.up).normalized;
            float along = (la * la - lb * lb + lt * lt) / (2f * lt);
            float h = Mathf.Sqrt(Mathf.Max(0f, la * la - along * along));
            Vector3 elbow = pa + dir * along + side * h;
            a.rotation = Quaternion.FromToRotation(b.position - pa, elbow - pa) * a.rotation;
            b.rotation = Quaternion.FromToRotation(c.position - b.position, pa + dir * lt - b.position) * b.rotation;
            c.rotation = cRot;
        }

        // ---- Unity's Humanoid muscle space: the skeleton is a real human's. After our pose is on the bones, it is read
        // back as muscles (normalized: -1 .. 1 = each joint's human range), held inside that range, and the fingers are
        // set as muscles from our grip state (RiderFingers: when they wrap the bar, rest on the lever, squeeze) ----
        [Header("Fingers (Humanoid muscles: -1 bent .. 1 straight)")]
        [Tooltip("each finger joint wrapped round the grip (proximal, middle, tip)")] public Vector3 gripCurl = new Vector3(-0.55f, -0.8f, -0.6f);
        [Tooltip("open / relaxed hand")] public Vector3 openCurl = new Vector3(0.1f, 0.05f, 0.05f);
        [Tooltip("index + middle resting on the brake lever")] public Vector3 leverRest = new Vector3(0.15f, -0.1f, -0.25f);
        [Tooltip("... squeezing it")] public Vector3 leverPull = new Vector3(-0.25f, -0.55f, -0.5f);
        [Tooltip("thumb round the grip (1, 2, 3)")] public Vector3 thumbGrip = new Vector3(-0.3f, -0.5f, -0.6f);
        public float thumbSpread = -0.3f;
        [Tooltip("hold every joint inside Unity's human range")] public bool humanLimits = true;

        // ---- the crash: OUR ragdoll (Runout.Rider.Ragdoll, port of Godot's) steps with the physics; the mannequin is
        // drawn from it the Unity way (frames for pelvis / chest / head / feet from the bodies, IK for the limbs) ----
        public Ragdoll ragdoll;
        CrashView _crash;
        static readonly (double, double, double, double)[] NO_NEAR = new (double, double, double, double)[0];

        public void HookCrash(RideHost host, CrashView crash)
        {
            _crash = crash;
            host.onCrash = _ => StartRagdoll();
            host.onCrashStep = StepRagdoll;
            host.onGetUp = () => { if (ragdoll != null) ragdoll.stop(); pose.reset_pose(); };
        }

        void StartRagdoll()
        {
            ragdoll = new Ragdoll { top_height = (x, z) => st.host.terrain.top_height(x, z) };
            Quaternion mr = rig.ModelRot;
            var lean = new Xf(new Basis(GodotSpace.V(mr * Vector3.right), GodotSpace.V(mr * Vector3.up), GodotSpace.V(mr * Vector3.forward)), GodotSpace.V(rig.position));
            var joints = new Vec3[15];
            for (int i = 0; i < 15; i++) joints[i] = lean.b * pose.J[i] + lean.o;
            var f = st.fwd();
            Ragdoll.CrashVelocity(new Vec3(f.x, f.y, f.z), st.v, st.crash_bvy, st.crash_bvy > 0.5, out Vec3 vel, out Vec3 spin);
            ragdoll.start(joints, vel, spin, lean * pose.shoeL, lean * pose.shoeR);
        }

        /// one physics step of the crash (Godot GameHost.crash_body_step, after the bike): the ragdoll, then the bike
        /// holding his hands / feet for the first moments and the two pushing each other apart
        void StepRagdoll(double dt, RideInput inp)
        {
            if (ragdoll == null || !ragdoll.active) return;
            ragdoll.step(dt, NO_NEAR);
            CrashBike b = _crash?.bike;
            if (b != null && ReferenceEquals(st.crash_sim, b))
            {
                Vec3[] hp = ragdoll.p, hq = ragdoll.q;
                int nr = hp.Length;
                bool held = b.HoldsOn > 0;
                if (held)
                {
                    var hh = b.HoldBody(hp, hq, dt, ragdoll.last_h);
                    hp = Slice(hh, 0, nr); hq = Slice(hh, nr, nr);
                }
                var np = b.CollideBody(hp, hq, ragdoll.rad);
                ragdoll.external_push(Slice(np, 0, nr), Slice(np, nr, nr));
                ragdoll.contact_ext = (held || b.LastPush > 0.0005) ? 0.0 : ragdoll.contact_ext + dt;
            }
            st.crash_rest = ragdoll.speed < 0.6 ? st.crash_rest + dt : 0.0;
        }

        static Vec3[] Slice(Vec3[] a, int from, int n) { var o = new Vec3[n]; Array.Copy(a, from, o, 0, n); return o; }

        /// the mannequin drawn from the ragdoll (sim world space -> Unity: W)
        void DrawRagdoll(float dt)
        {
            if (character == null || ragdoll == null) return;
            Transform root = character.transform;
            foreach (var b in _bones) b.t.localRotation = RestLocal(b.t);
            Vector3 Pw(Vec3 v) => GodotSpace.P(GodotSpace.U(v));
            Vector3 Dw(Vec3 v) => GodotSpace.W(GodotSpace.U(v));
            Xf pel = ragdoll.body(0), che = ragdoll.body(1), hd = ragdoll.body(2);
            root.position = Pw(ragdoll.p[Ragdoll.PELVIS]);
            Transform hips = character.GetBoneTransform(HumanBodyBones.Hips);
            if (hips != null) hips.position = Pw(ragdoll.p[Ragdoll.PELVIS]);
            // bodies: y along the bone (up the spine), x the rider's right, z = x cross y (= backward): forward is -z
            Face(HumanBodyBones.Hips, Dw(-pel.b.z), Dw(pel.b.y));
            Vector3 sf = Vector3.Slerp(Dw(-pel.b.z).normalized, Dw(-che.b.z).normalized, 0.5f), su = Vector3.Slerp(Dw(pel.b.y).normalized, Dw(che.b.y).normalized, 0.5f);
            Face(HumanBodyBones.Spine, sf, su);
            Face(HumanBodyBones.Chest, Dw(-che.b.z), Dw(che.b.y));
            Face(HumanBodyBones.UpperChest, Dw(-che.b.z), Dw(che.b.y));
            Face(HumanBodyBones.Neck, Dw(-hd.b.z), Dw(hd.b.y));
            Face(HumanBodyBones.Head, Dw(-hd.b.z), Dw(hd.b.y));
            for (int i = 0; i < 2; i++)
            {
                string sd = i == 0 ? "Left" : "Right";
                Xf sh = ragdoll.shoe(i);
                Face(i == 0 ? HumanBodyBones.LeftFoot : HumanBodyBones.RightFoot, Dw(sh.b.x), Dw(sh.b.y));
                Transform ua = Bone(sd + "UpperArm"), la = Bone(sd + "LowerArm"), hb = Bone(sd + "Hand");
                if (ua != null && la != null && hb != null)
                {
                    TwoBoneIK(ua, la, hb, Pw(ragdoll.p[i == 0 ? Ragdoll.HA_L : Ragdoll.HA_R]), Pw(ragdoll.p[i == 0 ? Ragdoll.EL_L : Ragdoll.EL_R]));
                    hb.localRotation = RestLocal(hb);   // (a loose wrist: the hand follows the forearm)
                }
                Transform ul = Bone(sd + "UpperLeg"), ll = Bone(sd + "LowerLeg"), fb = Bone(sd + "Foot");
                if (ul != null && ll != null && fb != null)
                {
                    Vec3 ankle = sh.o + sh.b.x.normalized() * pose.ANKLE_X + sh.b.y.normalized() * pose.ANKLE_UP;
                    TwoBoneIK(ul, ll, fb, Pw(ankle), Pw(ragdoll.p[i == 0 ? 10 : 13]));
                }
            }
            fingers.update(dt, true, 0.0, 0.0, 0.0);   // (relaxed hands)
            HumanMuscles();
        }

        bool _offscreenSet;
        HumanPoseHandler _hph;
        HumanPose _hp;
        int[,,] _mFinger;   // [hand, finger 0 thumb..4 little, joint 0..2] -> muscle index ("Left Index 2 Stretched")
        int[,] _mSpread;    // [hand, finger] -> "Left Index Spread"

        void InitMuscles()
        {
            if (character == null || character.avatar == null || !character.avatar.isHuman) return;
            _hph = new HumanPoseHandler(character.avatar, character.transform);
            _hp = new HumanPose();
            _mFinger = new int[2, 5, 3];
            _mSpread = new int[2, 5];
            string[] names = HumanTrait.MuscleName;
            int Find(string n) => Array.IndexOf(names, n);
            string[] fn = { "Thumb", "Index", "Middle", "Ring", "Little" };
            for (int h = 0; h < 2; h++)
                for (int f = 0; f < 5; f++)
                {
                    string pre = (h == 0 ? "Left " : "Right ") + fn[f];
                    for (int j = 0; j < 3; j++) _mFinger[h, f, j] = Find($"{pre} {j + 1} Stretched");
                    _mSpread[h, f] = Find($"{pre} Spread");
                }
        }

        void HumanMuscles()
        {
            if (_hph == null) InitMuscles();
            if (_hph == null) return;
            // (the round trip through muscle space may place the body by its own rules: the hips are put back after)
            Transform hips = character.GetBoneTransform(HumanBodyBones.Hips);
            Vector3 hipPos = hips.position; Quaternion hipRot = hips.rotation;
            _hph.GetHumanPose(ref _hp);
            if (humanLimits)
                for (int m = 0; m < _hp.muscles.Length; m++) _hp.muscles[m] = Mathf.Clamp(_hp.muscles[m], -1f, 1f);
            for (int h = 0; h < 2; h++)
            {
                float lev = (float)fingers.on_lever(h), sq = (float)fingers.squeeze(h);
                for (int f = 0; f < 5; f++)
                {
                    float c = (float)fingers.finger_curl(h, f);
                    for (int j = 0; j < 3; j++)
                    {
                        int mi = _mFinger[h, f, j];
                        if (mi < 0) continue;
                        float v = f == 0 ? Mathf.Lerp(openCurl[j], thumbGrip[j], c) : Mathf.Lerp(openCurl[j], gripCurl[j], c);
                        if ((f == 1 || f == 2) && lev > 0f) v = Mathf.Lerp(v, Mathf.Lerp(leverRest[j], leverPull[j], sq), lev);
                        _hp.muscles[mi] = v;
                    }
                    int ms = _mSpread[h, f];
                    if (ms >= 0) _hp.muscles[ms] = f == 0 ? Mathf.Lerp(0f, thumbSpread, (float)fingers.finger_curl(h, 0)) : 0f;
                }
            }
            _hph.SetHumanPose(ref _hp);
            hips.SetPositionAndRotation(hipPos, hipRot);
        }

        /// the model's materials made HDRP Lit (a model made for the built-in pipeline draws black / pink in HDRP),
        /// keeping its colour texture
        public static void HdrpMaterials(GameObject model, Texture albedo)
        {
            var lit = Shader.Find("HDRP/Lit");
            if (lit == null) return;
            foreach (var r in model.GetComponentsInChildren<Renderer>())
            {
                var mats = r.sharedMaterials;
                for (int k = 0; k < mats.Length; k++)
                {
                    var old = mats[k];
                    // (always replaced: an import can give an HDRP Lit material with no colour on it = black)
                    Texture tex = albedo;   // (the one given wins: e.g. a lighter kit than the model's own)
                    if (tex == null && old != null && old.HasProperty("_BaseColorMap") && old.GetTexture("_BaseColorMap") != null) tex = old.GetTexture("_BaseColorMap");
                    else if (tex == null && old != null && old.HasProperty("_MainTex") && old.mainTexture != null) tex = old.mainTexture;
                    var m = new Material(lit) { name = (old != null ? old.name : "rider") + "_HDRP" };
                    if (tex != null) m.SetTexture("_BaseColorMap", tex);
                    m.SetColor("_BaseColor", Color.white);
                    m.SetFloat("_Smoothness", 0.35f);
                    mats[k] = m;
                }
                r.sharedMaterials = mats;
            }
        }

        static Vec3 V(Vector3 v) => new Vec3(v.x, v.y, v.z);
        static Vector3 U(Vec3 v) => new Vector3((float)v.x, (float)v.y, (float)v.z);
        /// one drawn frame, after the bike is posed (BikeDraw). The inputs are game.gd's (lines ~4280-4415), in order
        // ---- between physics steps (Godot game.gd draws interpolated): BikeDraw calls SnapPrev before each step, sets alpha
        static readonly string[] IP_FIELDS = { "air_k", "air_pull", "crouch", "prep", "pop_fx", "squash_fx", "squash", "auto_absorb", "land_fold", "land_prep", "land_reach", "compress", "body_y", "hip_shift", "body_in_s", "air_tilt", "air_tw", "flick", "pedal", "speed_tuck", "wheelie_up", "yaw_rate", "bike_lean", "counter", "lat_a", "rock", "flip_acc", "air_w", "spin_out_k", "sprint" };
        readonly double[] _ipPrev = new double[30];
        bool _ipHave;
        [System.NonSerialized] public double alpha = 1.0;
        /// before a physics step: what the sim's values are now (the previous step's result)
        public void SnapPrev()
        {
            if (st == null) return;
            for (int i = 0; i < IP_FIELDS.Length; i++) _ipPrev[i] = (double)_ipGet[i](st);
            _ipHave = true;
        }
        static readonly System.Func<Runout.Sim.BikeSim, double>[] _ipGet = { s => s.air_k, s => s.air_pull, s => s.crouch, s => s.prep, s => s.pop_fx, s => s.squash_fx, s => s.squash, s => s.auto_absorb, s => s.land_fold, s => s.land_prep, s => s.land_reach, s => s.compress, s => s.body_y, s => s.hip_shift, s => s.body_in_s, s => s.air_tilt, s => s.air_tw, s => s.flick, s => s.pedal, s => s.speed_tuck, s => s.wheelie_up, s => s.yaw_rate, s => s.bike_lean, s => s.counter, s => s.lat_a, s => s.rock, s => s.flip_acc, s => s.air_w, s => s.spin_out_k, s => s.sprint };
        public static bool NoInterp;   // (tests: compare with the old per-step pose inputs)
        public static bool OldAirPoseSnap = !string.IsNullOrEmpty(System.Environment.GetEnvironmentVariable("BMX_OLD_AIRPOSESNAP"));   // (lock audit 6: the air pose targets zeroed on the touch-down frame)
        double _ip(int i, double cur) => _ipHave && !st.crash_on && !NoInterp ? _ipPrev[i] + (cur - _ipPrev[i]) * alpha : cur;

        public void Draw(float dt, float p_draw, float y_draw, float frame_y, float lean_c, float steer_c, Func<string, float, float, float> mcap)
        {
            if (pose == null || st == null) return;
            t += dt;
            if (st.crash_on) { if (ragdoll != null && ragdoll.active) DrawRagdoll(dt); return; }
            var lt = rig.limb_targets();
            // at a stop (Godot _dab_foot / _hand_to_hip): the foot to the ground beside the bike, standing over it both
            // feet, looking back the hand to the hip. stops.update() already ran in BikeDraw (before the bike was posed)
            object dabNormal = null;
            if (stops.dab_k > 0.0 && rig.crank_n != null)
            {
                Vector3 bbW = GodotSpace.WorldPos(rig.crank_n);
                Vec3 bb = V(bbW), fwd = V(rig.RootRot * Vector3.right), rgt = V(rig.RootRot * Vector3.forward);
                double side = stops.dab_side;
                double dk = stops.dab_k;
                Vector3 Lean(Vec3 g) { Vector3 l = rig.LeanLocal(U(g)); l.y -= 0.03f; return l; }   // (the shoe is drawn 3 cm above its foot point)
                Vec3 g1 = stops.Ground(bb, fwd, rgt, side, RiderStops.DAB_OUT, out Vec3 n);
                dabNormal = V((Quaternion.Inverse(rig.ModelRot) * U(n)).normalized);
                Vector3 f = Vector3.Lerp(side < 0 ? lt.footL : lt.footR, Lean(g1), (float)dk);
                f.y += Mathf.Sin(Mathf.PI * (float)dk) * 0.07f;   // (lifts off the pedal on the way out / back)
                if (side < 0) lt.footL = f; else lt.footR = f;
                double sk = stops.stop_mode == 1 ? Gd.smoothstep(0.0, 1.0, stops.stop_w) : 0.0;
                if (sk > 0.0)
                {
                    // standing over the bike: the other foot down too, both STAND_FOOT_OUT out
                    Vec3 g2 = stops.Ground(bb, fwd, rgt, -side, RiderStops.STAND_FOOT_OUT, out _);
                    Vector3 f2 = Vector3.Lerp(side < 0 ? lt.footR : lt.footL, Lean(g2), (float)sk);
                    f2.y += Mathf.Sin(Mathf.PI * (float)sk) * 0.08f;
                    if (side < 0) lt.footR = f2; else lt.footL = f2;
                    Vec3 g3 = stops.Ground(bb, fwd, rgt, side, RiderStops.STAND_FOOT_OUT, out _);
                    if (side < 0) lt.footL = Vector3.Lerp(lt.footL, Lean(g3), (float)sk); else lt.footR = Vector3.Lerp(lt.footR, Lean(g3), (float)sk);
                }
            }
            stops.update_hand_hip(dt);
            if (stops.hand_hip > 0.0 && pose.J != null && pose.J.Length > 2)
            {
                double hs = stops.hand_hip_side;
                Vector3 hip = U(pose.J[2] + new Vec3(-0.03, 0.05, hs * 0.2));   // (rider space = lean space at a stop)
                float w = (float)Gd.smoothstep(0.0, 1.0, stops.hand_hip);
                Vector3 h = Vector3.Lerp(hs < 0 ? lt.handL : lt.handR, hip, w);
                h.y += Mathf.Sin(Mathf.PI * w) * 0.05f;   // (an arc off the bar)
                if (hs < 0) lt.handL = h; else lt.handR = h;
            }
            // the sim values the pose reads, blended between the last two physics steps like the bike itself (read straight
            // from the latest step, the body only moved on frames that had one: a fine stutter, worst at landings)
            double I_air_k = _ip(0, st.air_k);
            double I_air_pull = _ip(1, st.air_pull);
            double I_crouch = _ip(2, st.crouch);
            double I_prep = _ip(3, st.prep);
            double I_pop_fx = _ip(4, st.pop_fx);
            double I_squash_fx = _ip(5, st.squash_fx);
            double I_squash = _ip(6, st.squash);
            double I_auto_absorb = _ip(7, st.auto_absorb);
            double I_land_fold = _ip(8, st.land_fold);
            double I_land_prep = _ip(9, st.land_prep);
            double I_land_reach = _ip(10, st.land_reach);
            double I_compress = _ip(11, st.compress);
            double I_body_y = _ip(12, st.body_y);
            double I_hip_shift = _ip(13, st.hip_shift);
            double I_body_in_s = _ip(14, st.body_in_s);
            double I_air_tilt = _ip(15, st.air_tilt);
            double I_air_tw = _ip(16, st.air_tw);
            double I_flick = _ip(17, st.flick);
            double I_pedal = _ip(18, st.pedal);
            double I_speed_tuck = _ip(19, st.speed_tuck);
            double I_wheelie_up = _ip(20, st.wheelie_up);
            double I_yaw_rate = _ip(21, st.yaw_rate);
            double I_bike_lean = _ip(22, st.bike_lean);
            double I_counter = _ip(23, st.counter);
            double I_lat_a = _ip(24, st.lat_a);
            double I_rock = _ip(25, st.rock);
            double I_flip_acc = _ip(26, st.flip_acc);
            double I_air_w = _ip(27, st.air_w);
            double I_spin_out_k = _ip(28, st.spin_out_k);
            double I_sprint = _ip(29, st.sprint);
            float ek = 1f - Mathf.Exp(-dt * 8f);
            float ak = (float)I_air_k;
            _yaw_s += ((float)I_yaw_rate - _yaw_s) * (1f - Mathf.Exp(-dt * 14f));
            _turn_s += ((1f - ak) * (float)I_yaw_rate * Mathf.Clamp(Mathf.Abs((float)st.v) / 3f, 0.3f, 1f) - _turn_s) * (1f - Mathf.Exp(-dt * 5f));
            _aspin_s += (ak * (float)I_yaw_rate - _aspin_s) * ek;
            float stl = new Vector2((float)st.air_stick.x, (float)st.air_stick.y).magnitude;
            _atilt_s += (((st.air || !OldAirPoseSnap) ? (float)I_air_tilt * (float)T.get("stickBodyTilt", 0.6) * Mathf.Clamp(stl * 3f + Mathf.Abs((float)st.edge_s) * 2f, 0f, 1f) * ak : 0f) - _atilt_s) * ek;
            _blat_s += (Mathf.Lerp((float)I_flick, (st.air || !OldAirPoseSnap) ? (float)st.air_stick.x : 0f, ak) - _blat_s) * ek;
            _awhip_s += (((st.air || !OldAirPoseSnap) ? (float)I_air_tw * ak : 0f) - _awhip_s) * (1f - Mathf.Exp(-dt * 16f));
            float pdt = Mathf.Min(dt, 0.05f);

            pi.Clear();
            pi["footL"] = V(lt.footL); pi["footR"] = V(lt.footR);
            pi["handL"] = V(lt.handL); pi["handR"] = V(lt.handR);
            pi["gripX_L"] = V(lt.gripX); pi["gripX_R"] = V(lt.gripX); pi["gripZ"] = V(lt.gripZ);
            pi["dab"] = stops.dab_k; pi["dabSide"] = stops.dab_side; pi["dabNormal"] = dabNormal;
            pi["footOut"] = 0.0; pi["footOutSide"] = 0.0;   // (foot out in flat corners: off in Godot by default)
            pi["dabLean"] = stops.dab_lean_s; pi["dabLeanVar"] = stops.stand_var;
            pi["stopStand"] = stops.stop_stand; pi["stopSit"] = stops.stop_sit;
            pi["v"] = st.v;
            pi["lean"] = (double)(lean_c + (float)I_rock);
            pi["steer"] = (double)steer_c;
            pi["yawRate"] = (double)_yaw_s;
            pi["counter"] = (double)(lean_c - mcap("body_roll", (float)(I_bike_lean - I_counter), pdt));
            pi["rockRoll"] = I_rock;
            pi["frameY"] = (double)frame_y;
            pi["headRoll"] = (double)mcap("head_roll", (float)I_bike_lean * 0.85f, pdt);
            pi["absorb"] = (double)mcap("absorb", Mathf.Clamp((float)I_body_y - y_draw, -(float)(T.f("legComp") + T.get("landLegs", 0.08)), (float)T.f("legExt")), pdt);
            pi["pitch"] = (double)p_draw;
            pi["bodyLevel"] = T.f("bodyLevel");
            pi["attackDrop"] = T.f("attackDrop");
            pi["pedal"] = I_pedal;
            pi["sprint"] = I_sprint * I_pedal;
            pi["spinOut"] = I_spin_out_k;
            pi["stamina"] = st.stamina;
            pi["hr"] = effort != null ? effort.hr : 72.0;   // (RideGears: the heart rate the HUD makes up, Godot hud.gd)
            pi["crank"] = st.crank;
            pi["air"] = I_air_k;
            pi["compress"] = Math.Max(0.0, -I_compress);
            // SPRINGS (BikeSim spring_*): the rider pressing the bike down into its springs is drawn as the squat, the throw that
            // comes back out as the stretch up (+ the pop's stand-tall, softer). Not while he leans back (spring_lean): then he rides
            // it in the weight-back pose and only the bike springs under him (user: "why a jump anim when I hold the stick back")
            pi["extend"] = Math.Max(Math.Max(0.0, I_compress), 0.1 * st.spring_fx * (1.0 - st.spring_lean));
            pi["press"] = st.press_k;
            double auto_pre = I_squash > 0.2 ? 0.0 : I_prep * T.f("autoPump") * (1.0 - I_auto_absorb);
            pi["preload"] = Math.Max(Math.Max(I_crouch, auto_pre), 0.85 * st.spring_push * (1.0 - st.spring_lean)) * (1.0 - ak);
            pi["popFx"] = Math.Max(I_pop_fx * Math.Min(1.0, st.pop_q) * (st.pro_flight ? 1.0 : 0.35), 0.6 * st.spring_fx * (1.0 - st.spring_lean));
            pi["airPull"] = (st.air || !OldAirPoseSnap) ? I_air_pull : 0.0;   // (lock audit 6: it dropped to 0 on the touch-down frame; the pose fades it with the air blend)
            pi["squash"] = Math.Max(Math.Max(I_squash, I_auto_absorb) * I_prep, I_squash_fx);
            pi["lipK"] = Math.Max(I_prep, (st.pop_wait > 0.0 || st.hop_t > 0.0) ? 1.0 : 0.0);
            pi["landFold"] = I_land_fold * (1.0 - ak);
            pi["landReach"] = I_land_prep * I_land_reach;
            // what got past the legs on this landing (the sim's own verdict numbers, until it judged it): the pose's smack
            pi["landHit"] = (!st.air && st.land_jolt >= 0.0 && st.since_land < 0.6) ? Math.Sqrt(st.land_jolt * st.land_jolt + 1.69 * st._rim_hit * st._rim_hit) : 0.0;
            pi["inAir"] = ak > 0.5f ? 1.0 : 0.0;
            pi["brakeF"] = st.brake_f; pi["brakeR"] = st.brake_r;
            pi["hipShift"] = (double)mcap("hip_shift", (float)I_hip_shift, pdt);
            pi["bodyStick"] = (double)mcap("body_stick", (float)I_body_in_s, pdt);
            pi["speedTuck"] = I_speed_tuck;
            pi["relax"] = 0.0; pi["tall"] = 0.0;
            pi["lookYaw"] = stops.look_yaw; pi["lookPitch"] = stops.look_pitch; pi["lookTwist"] = stops.look_twist;
            // the LAND's slope under the two wheels (no rock domes)
            double hx = Gd.cos(st.heading), hz = -Gd.sin(st.heading);
            double fx = st.x + hx * (st.L - st.BB_REAR), fz = st.z + hz * (st.L - st.BB_REAR);
            double rx = st.x - hx * st.BB_REAR, rz = st.z - hz * st.BB_REAR;
            pi["slope"] = Gd.atan2(st.host.terrain.deck_height(fx, fz) - st.host.terrain.deck_height(rx, rz), st.L);
            pi["frontUp"] = I_wheelie_up;
            pi["airTilt"] = (double)_atilt_s;
            pi["bodyLat"] = (double)_blat_s;
            pi["airWhip"] = (double)_awhip_s;
            pi["torsoVmax"] = T.get("torsoMaxSpeed", 2.5);
            pi["latG"] = (double)mcap("lat_g", (float)(I_lat_a / BikeSim.G), pdt);
            if (rig.wheel_r != null) pi["wheelR"] = V(rig.LeanLocal(GodotSpace.WorldPos(rig.wheel_r)));
            pi["wheelRR"] = (double)rig.wheel_rr;
            if (rig.wheel_f != null) pi["wheelF"] = V(rig.LeanLocal(GodotSpace.WorldPos(rig.wheel_f)));
            pi["wheelRF"] = (double)rig.wheel_rf;
            pi["t"] = (double)t;
            pi["airSpin"] = (double)_aspin_s;
            pi["flipTwist"] = 0.0; pi["flipArch"] = 0.0; pi["flipExt"] = 0.0;
            if (!st.air && st.throw_v > 0.5)
            {
                double thr = Gd.clampf(st.throw_v / Math.Max(T.f("flipRate"), 0.1), 0.0, 1.0);
                pi["preload"] = (double)pi["preload"] * (1.0 - thr);
                pi["extend"] = Math.Max((double)pi["extend"], 0.1 * thr);
                pi["lookPitch"] = (double)pi["lookPitch"] + 0.45 * thr;
                if (st.throw_v > 0.0) pi["flipArch"] = thr;
            }
            else if (st.air && Math.Abs(I_flip_acc) > 0.25)
            {
                double fon = Gd.smoothstep(1.0, 2.2, Math.Abs(I_air_w));
                double ph = Gd.clampf(Math.Abs(I_flip_acc) / Gd.TAU, 0.0, 1.0);
                double f_head = fon * (1.0 - Gd.smoothstep(0.15, 0.35, ph));
                double f_look = fon * Gd.smoothstep(0.35, 0.55, ph) * (1.0 - Gd.smoothstep(0.85, 1.0, ph));
                double f_open = Math.Max(fon, Gd.smoothstep(0.6, 0.75, ph)) * Gd.smoothstep(0.7, 0.9, ph);
                pi["lookPitch"] = (double)pi["lookPitch"] + (0.5 * f_head - 0.35 * f_look) * Gd.signf(I_flip_acc);
                pi["lookYaw"] = (double)pi["lookYaw"] + 0.75 * f_look;
                pi["flipTwist"] = 0.4 * f_look;
                if (I_flip_acc > 0.0) pi["flipArch"] = fon * (1.0 - Gd.smoothstep(0.2, 0.4, ph));
                double f_ext = fon * Gd.smoothstep(0.1, 0.3, ph);
                pi["flipExt"] = Math.Max(f_ext, f_open);
                pi["landReach"] = Math.Max((double)pi["landReach"], Math.Max(f_ext, f_open));
            }
            pi["wheelY"] = rig.wheel_f != null && rig.wheel_r != null ? (double)((GodotSpace.WorldPos(rig.wheel_f).y + GodotSpace.WorldPos(rig.wheel_r).y) * 0.5f) : 0.0;
            pi["turn"] = (double)_turn_s;
            pi["pedalTop"] = (double)rig.pedal_top;
            // the Pose Lab clips (Godot's authored style layers: whip, tabletop, scrub, flip tucks, manual, stoppie), on by
            // default as in Godot; they may turn the bike under the body (clips.riderXf, drawn through RP / RD)
            clips.SetCrankPivot(rig.crank_n != null ? V(rig.LeanLocal(GodotSpace.WorldPos(rig.crank_n))) : new Vec3(0, 0.3, 0));
            clips.Apply(dt, st, pi);
            // the pose knobs that are sliders (P panel: Air float: rider, Slow jumps, Hands on bars): live from the tune
            foreach (var kd in RiderPose.TUNED) if (T.v.TryGetValue(kd.key, out var tv)) pose.style[kd.key] = tv;
            pose.update_pose(dt, pi);
            var pkd = pi.TryGetValue("pk", out object pko) ? pko as Dictionary<string, double> : null;
            double pkGrip = 0, pkPull = 0;
            if (pkd != null) { pkd.TryGetValue("grip", out pkGrip); pkd.TryGetValue("lever_pull", out pkPull); }
            fingers.update(dt, false, st.brake_f, st.brake_r, (double)pi["landFold"], pkGrip, pkPull);
            // the pedals turn with the feet (ankling): flat pedals tip under the shoe, about their axle (Godot game.gd)
            rig.pose_pedals((float)st.crank, (float)pose.foot_pitch[0], (float)pose.foot_pitch[1]);
            Retarget();
        }

        /// Road buzz (BikeDraw.Buzz, after the pose): the grips / pedals moved by dHL .. dFR (Unity world). Only the arms and
        /// legs follow them (two-bone IK on the model's bones, hands / feet keep their rotation); the hips, spine and head
        /// stay where the pose put them, so the body soaks the shake. The forearms get a little of their own: the elbow
        /// swung in / out (elbowL / R, m) and the forearm twisted about itself (twistL / R, deg)
        public void FollowBuzz(Vector3 dHL, Vector3 dHR, Vector3 dFL, Vector3 dFR, float elbowL, float elbowR, float twistL, float twistR)
        {
            if (character == null || st == null || st.crash_on || pose == null) return;
            for (int i = 0; i < 2; i++)
            {
                string sd = i == 0 ? "Left" : "Right";
                Transform ua = Bone(sd + "UpperArm"), la = Bone(sd + "LowerArm"), hb = Bone(sd + "Hand");
                if (ua != null && la != null && hb != null && stops.hand_hip <= 0.0)
                {
                    Vector3 reach = (hb.position - ua.position).normalized;
                    Vector3 bend = Vector3.Cross(la.position - ua.position, hb.position - la.position);
                    Vector3 sideJ = bend.sqrMagnitude > 1e-10f ? bend.normalized : Vector3.Cross(reach, Vector3.up).normalized;
                    Vector3 hint = la.position + sideJ * (i == 0 ? elbowL : elbowR);
                    TwoBoneIK(ua, la, hb, hb.position + (i == 0 ? dHL : dHR), hint);
                    float tw = i == 0 ? twistL : twistR;
                    if (Mathf.Abs(tw) > 1e-3f)
                    {
                        Quaternion hr = hb.rotation;
                        Vector3 ax = hb.position - la.position;
                        if (ax.sqrMagnitude > 1e-8f) la.rotation = Quaternion.AngleAxis(tw, ax.normalized) * la.rotation;
                        hb.rotation = hr;
                    }
                }
                Transform ul = Bone(sd + "UpperLeg"), ll = Bone(sd + "LowerLeg"), fb = Bone(sd + "Foot");
                bool footDown = stops.dab_k > 0.0 && (i == 0) == (stops.dab_side < 0);   // (a foot on the ground stays put)
                if (ul != null && ll != null && fb != null && !footDown && stops.stop_stand <= 0.0)
                    TwoBoneIK(ul, ll, fb, fb.position + (i == 0 ? dFL : dFR), ll.position);
            }
        }

        /// the solver's humanoid bones onto the model: world rotation = (rider frame) * D * (the model's T-pose), D the
        /// bone's change from its rest in rider space; the hips are put where the solver has them
        void Retarget()
        {
            if (character == null) return;
            Quaternion frame = GodotSpace.WRot(rig.ModelRot);   // rider space -> Unity world, for rotations (W R W)
            // the model's root sits under the hips' place, turned with the bike (only the bones are moved after this)
            Transform root = character.transform;
            root.rotation = frame * Quaternion.Inverse(FACE_X);
            // the root rides with the bike (its bounds / culling are the root's; the bones are placed in world space below)
            root.position = GodotSpace.P(rig.position);
            if (!_offscreenSet)
            {
                foreach (var smr in character.GetComponentsInChildren<SkinnedMeshRenderer>()) smr.updateWhenOffscreen = true;
                _offscreenSet = true;
            }
            // No conversion of Godot's bones: our solver gives POINTS and FRAMES (where the pelvis, spine, head, hands, feet
            // are and which way they face; Godot axes: x forward, y up, z right) and every Unity bone is turned to match
            // from the model's own rest axes (its T-pose: forward +Z, up +Y in the root's space). Arms / legs are IK on
            // the model's own bones; clavicles, toes, eyes, jaw stay at rest. Everything from rest each frame (no drift)
            foreach (var b in _bones) b.t.localRotation = RestLocal(b.t);
            Vector3 Dir(Vec3 v) => RD(v);
            Vector3 P(Vec3 v) => RP(v);
            Transform hips = character.GetBoneTransform(HumanBodyBones.Hips);
            if (hips != null) hips.position = P(pose.J[2]);
            // hips + spine the way a real body bends (not Godot's pelvis frame / spine curve, made to bend its tube torso):
            // from our solver only the POINTS (pelvis, chest, hip joints, shoulders). The torso's lean is shared out like
            // the lumbopelvic rhythm: the pelvis tips PELVIS_SHARE of it, the spine bones take the rest in steps up to
            // the chest; the hips face along the hip-joint line, the chest along the shoulder line, twisting between
            Vec3 up0 = new Vec3(0, 1, 0);
            Vec3 tor = (pose.J[1] - pose.J[2]).normalized();
            Vec3 rHip = (pose.J[12] - pose.J[9]).normalized(), rSh = (pose.J[6] - pose.J[3]).normalized();
            double share = PelvisShare(tor);
            // (only the torso's forward bend is shared out like that; its sideways roll against the bike (the body kept
            // level while the bike is laid over in the air, or upright over a bike thrown under it) is the whole trunk's,
            // from the hips up: shared out too, the drawn upper body went over with the bike)
            double tRoll = Math.Atan2(tor.z, tor.y);
            Vec3 torP = new Vec3(tor.x, Math.Sqrt(tor.y * tor.y + tor.z * tor.z), 0.0).normalized();
            void Trunk(HumanBodyBones hb, double k, double twist)
            {
                Vec3 u = Basis.axis_angle(new Vec3(1, 0, 0), tRoll) * Nl(up0, torP, k);
                Vec3 r = Nl(rHip, rSh, twist);
                r = (r - u * r.dot(u)).normalized();
                Vec3 fwd = u.cross(r);   // (Godot axes: y up x z right = x forward)
                Face(hb, Dir(fwd), Dir(u));
            }
            Trunk(HumanBodyBones.Hips, PELVIS_SHARE, 0.0);
            Trunk(HumanBodyBones.Spine, PELVIS_SHARE + (1 - PELVIS_SHARE) * 0.4, 0.3);
            Trunk(HumanBodyBones.Chest, PELVIS_SHARE + (1 - PELVIS_SHARE) * 0.8, 0.7);
            Trunk(HumanBodyBones.UpperChest, 1.0, 1.0);
            Face(HumanBodyBones.Neck, Dir(pose.head.b.x), Dir(pose.head.o - pose.J[1]));
            Face(HumanBodyBones.Head, Dir(pose.head.b.x), Dir(pose.head.b.y));
            Face(HumanBodyBones.LeftFoot, Dir(pose.shoeL.b.x), Dir(pose.shoeL.b.y));
            Face(HumanBodyBones.RightFoot, Dir(pose.shoeR.b.x), Dir(pose.shoeR.b.y));
            SetHands(frame);
            ContactIK(frame);
            HumanMuscles();     // (fingers + every joint in its human range)
            ContactIK(frame);   // (the range may have moved a hand a little off its grip)
        }
    }
}
