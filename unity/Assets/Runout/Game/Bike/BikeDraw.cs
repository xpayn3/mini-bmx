using Runout.Rider;
using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;
using UnityEngine;

namespace Runout.Game
{
    /// The drawn bike each frame, as godot/scripts/game/game.gd _process draws it (ported line for line, drawing only):
    /// the physics interpolated between its last two steps, small slip drawn along the travel, the motion cap on lean and
    /// bars, the drawn bars (_bar_draw: head-angle correction, countersteer, the knock kick, tabletop / carve / manual
    /// bars), BikeRig.pose, the pivot fix (the axle carrying the bike where the physics has it), the wheels fitted to the
    /// ground through the suspension, and the tyre lift out of the ground, eased.
    /// Not ported yet (they need the rider / crash parts): the dab / foot-out / idle life, the rider's air share, the
    /// crashed bike's body.
    public sealed class BikeDraw : MonoBehaviour
    {
        public BikeSim st;
        public IGround ground;
        public BikeRig rig;
        [System.NonSerialized] public Vector3 FollowPos, FollowFwd = Vector3.right;
        [System.NonSerialized] public bool HasFollow;

        // the physics state the drawing interpolates (Godot: _prev + _lerp_k)
        double _px, _py, _pz, _pyd, _ppd, _ph, _pby, _pp, _psf, _psr, _pbl, _prk;
        float t;

        public void Init(BikeSim sim, IGround g, BikeRig r, FixedStepper stepper)
        {
            st = sim; ground = g; rig = r;
            Snap();
            stepper.BeforeStep += Snap;
            stepper.AfterStep += () => { _bar_tick(st); _buzz_tick(st); };
        }

        void Snap()
        {
            _px = st.x; _py = st.y; _pz = st.z; _pyd = st.y_draw; _ppd = st.pitch_draw; _ph = st.heading; _pby = st.body_y; _pp = st.pitch; _psf = st.body_s_f; _psr = st.body_s_r;
            _pbl = st.bike_lean; _prk = st.rock;   // (the bike's lean blended between steps too: the rider's body reads it blended, the bike stepped at 120 Hz)
            if (rider != null) rider.SnapPrev();   // (the rider's pose inputs are blended the same way)
        }

        /// after the sim's state was put back (replay: ride from here): the interpolation and the eased offsets start fresh
        public void Resync()
        {
            if (st == null) return;
            Snap();
            _lift_s = 0f; _piv_c = 0f; _mc.Clear();
        }

        double L(double prev, double cur, double a) => prev + (cur - prev) * a;
        [System.NonSerialized] public double AlphaNow;

        const float LIFT_UP = 2.4f, LIFT_DOWN = 0.6f, LIFT_AIR = 1.5f;
        float _slip_k, _piv_w = 0.5f, _piv_c, _lift_s;
        float _lean_c, _steer_c;

        public void Draw(double alpha, float dt)
        {
            if (st == null || rig == null) return;
            dt = Mathf.Min(dt, 0.1f);
            // crashed: the bike is our crashed-bike body (CrashView), the rider the ragdoll (RiderView)
            if (st.crash_on && crash != null && crash.Draw(alpha))
            {
                HasFollow = true;
                Xf cb = CrashBike.Mul(crash.bike.BodyAt(alpha), crash.bike.RK);
                FollowPos = GodotSpace.P(GodotSpace.U(cb.o));
                if (rider != null) { rider.stops.reset(); st.foot_down = false; }
                if (rider != null) rider.Draw(dt, 0f, 0f, 0f, 0f, 0f, _mcap);
                return;
            }
            t += dt;
            double a = alpha;
            AlphaNow = a;
            if (new Vector2((float)(st.x - _px), (float)(st.z - _pz)).magnitude > 2f) a = 1.0;
            float y_draw = (float)(st.crash_on ? L(_py, st.y, a) : L(_pyd, st.y_draw, a));
            // wrapped interpolation: mid-flip the pitch jumps +PI -> -PI between two steps
            double pPrev = st.crash_on ? _pp : _ppd, pCur = st.crash_on ? st.pitch : st.pitch_draw;
            float p_draw = (float)Gd.wrapf(pPrev + BikeSim.ang_diff(pCur, pPrev) * a, -Gd.PI, Gd.PI);
            float hd = (float)(_ph + BikeSim.ang_diff(st.heading, _ph) * a);
            // a small slip nobody asked for is drawn 80 % along the travel (real slides / whips in full)
            float sk_t = 0f;
            if (!st.air && !st.crash_on)
                sk_t = (1f - Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.10f, 0.20f, Mathf.Abs((float)st.slip))))
                       * (1f - Mathf.Clamp01((float)st.whip * 3f)) * (1f - Mathf.Clamp01((float)st.rear_lock / 0.15f));
            _slip_k = Mathf.MoveTowards(_slip_k, sk_t, 4f * Mathf.Min(dt, 0.05f));
            hd -= Mathf.Clamp((float)st.slip, -0.25f, 0.25f) * 0.8f * _slip_k;
            Vector3 drawn_pos = new Vector3((float)L(_px, st.x, a), (float)L(_py, st.y, a), (float)L(_pz, st.z, a));
            // what the cameras follow (Unity world): the drawn bike's place and its travel direction
            FollowPos = GodotSpace.P(new Vector3(drawn_pos.x, y_draw, drawn_pos.z));
            FollowFwd = new Vector3(Mathf.Cos(hd), 0f, Mathf.Sin(hd));
            HasFollow = true;
            // at a stop (RiderStops, Godot _update_dab / _idle_life / the look round): the foot comes down, the bike leans onto
            // it (+ idle weight shifts, the player's tipping), the bars wander
            float dab_lean = 0f, dab_k = 0f, idle_steer = 0f;
            if (rider != null && rig.crank_n != null)
            {
                var sp = rider.stops;
                double pdy = 0.0;
                if (rig.pedal_pivots[0] != null && rig.pedal_pivots[1] != null)
                    pdy = GodotSpace.WorldPos(rig.pedal_pivots[0]).y - GodotSpace.WorldPos(rig.pedal_pivots[1]).y;
                else
                    pdy = BikeRig.GPoint(rig.crank_n, rig.pedal_l).y - BikeRig.GPoint(rig.crank_n, rig.pedal_r).y;
                sp.update(dt, st, GodotSpace.V(GodotSpace.WorldPos(rig.crank_n)),
                    GodotSpace.V(rig.RootRot * Vector3.right), GodotSpace.V(rig.RootRot * Vector3.forward), pdy);
                dab_lean = (float)sp.lean(st.flick);
                dab_k = (float)sp.dab_k;
                idle_steer = (float)sp.idle_steer;
            }
            float wobble = Mathf.Sin(t * 2.3f) * 0.025f * Mathf.Max(0f, 1f - Mathf.Abs((float)st.v) / 2f) * (1f - dab_k);
            if (st.crash_on) _mc.Clear();
            float mdt = Mathf.Min(Time.deltaTime, 0.05f);
            bool blend = !RiderView.NoInterp && !st.crash_on && a < 1.0;
            float lean_i = (float)(blend ? L(_pbl, st.bike_lean, a) : st.bike_lean);
            float rock_i = (float)(blend ? L(_prk, st.rock, a) : st.rock);
            _lean_c = _mcap("bike_lean", lean_i, mdt);
            _steer_c = _mcap("steer", _bar_draw(st, mdt, dab_lean) + (float)st.bar_catch + idle_steer, mdt);
            rig.pose(drawn_pos.x, y_draw, drawn_pos.z, hd, p_draw, (float)st.hop_nose,
                _lean_c + rock_i + wobble + dab_lean, _steer_c - wobble * 1.5f + (rider != null ? (float)rider.clips.barSteer : 0f), (float)st.wheel_f, (float)st.wheel_r, (float)st.crank);
            // the drawn bike moved so the axle carrying it is where the physics has it (back wheel / nose / both / in the air)
            if (!st.crash_on && !st.body_mode && st.frame_tilt < 0.05 && rig.wheel_f != null && rig.wheel_r != null)
            {
                Vector3 lr = rig.PitchLocal(GodotSpace.WorldPos(rig.wheel_r));
                Vector3 lf = rig.PitchLocal(GodotSpace.WorldPos(rig.wheel_f));
                float sp = Mathf.Sin(p_draw), cp = Mathf.Cos(p_draw);
                float c_r = (-(float)st.BB_REAR * sp + lr.y) - (lr.x * sp + lr.y * cp);
                float c_f = ((float)(st.L - st.BB_REAR) * sp + lf.y) - (lf.x * sp + lf.y * cp);
                float w_t = 0.5f;
                if (st.air) w_t = Mathf.Clamp(0.5f + p_draw * 2f, 0f, 1f);
                else if (st.front_air && !st.rear_air) w_t = 1f;
                else if (st.rear_air && !st.front_air) w_t = 0f;
                _piv_w = Mathf.MoveTowards(_piv_w, w_t, 6f * mdt);
                float c_t = Mathf.Lerp(c_f, c_r, _piv_w);
                if (Mathf.Abs(p_draw) > 1.3f) c_t = 0f;   // (a flip: no ground to match)
                _piv_c = Mathf.Abs(c_t - _piv_c) < 0.6f ? Mathf.MoveTowards(_piv_c, c_t, 2.5f * mdt) : c_t;
                rig.position.y += _piv_c;
                rig.Place();
            }
            else _piv_c = 0f;
            // (on a wall: its surface is the ground, the physics holds both tyres on it; neither of these two fits runs)
            // the physics' tyres follow the smooth ground; the drawn ground is a mesh with rocks: fit the wheels through the
            // suspension, then lift / tilt the drawn bike until no tyre is inside it (eased)
            if (!st.crash_on && !st.body_mode && st.frame_tilt < 0.05 && rig.wheel_f != null && rig.wheel_r != null)
            {
                System.Func<double, double, double> top = ground.top_height;
                rig.fit_wheels(top);
                float pre_y = rig.position.y;
                rig.unclip_tyres(top);
                float need = rig.position.y - pre_y;
                if (st.crash_on || Mathf.Abs(need - _lift_s) > 0.5f) _lift_s = need;
                else if (st.air && need < _lift_s) _lift_s = Mathf.Max(need, _lift_s - LIFT_AIR * mdt);
                else if (need > _lift_s) _lift_s = Mathf.Min(need, _lift_s + LIFT_UP * mdt);
                else _lift_s = Mathf.Max(need, _lift_s - LIFT_DOWN * mdt);
                rig.position.y = pre_y + _lift_s;
                // in the air the rider's hip moves against the bike move the BIKE (it is ~1/6 of the weight: the pair's
                // centre of mass flies the arc): AIR_SHARE of the rider's body_off the other way (last frame's: the rider is
                // posed after the bike); back on the ground it eases out, never pushing the bike down (Godot game.gd)
                Vector3 dlt = Vector3.zero;
                if (rider != null && rider.pose != null)
                {
                    var bo = rider.pose.body_off;
                    if (bo.x * bo.x + bo.y * bo.y > 1e-8)
                    {
                        dlt = -AIR_SHARE * (1f - (float)st.land_prep) * (rig.RootRot * new Vector3((float)bo.x, (float)bo.y, 0f));
                        if (!st.air) dlt.y = Mathf.Max(0f, dlt.y);
                    }
                }
                // on the ground it only eases out: worked out from the body there, the rider soaking a landing (hips down)
                // pushed the drawn bike UP, both tyres 10-30 cm over the ground the physics had them on (AirTests gapF / gapR)
                if (!st.air && !OldAirOffset) dlt = Vector3.zero;
                if (st.air) _air_dlt = dlt;
                else _air_dlt = dlt + (_air_dlt - dlt) * Mathf.Exp(-mdt / AIR_SHARE_EASE);
                rig.position += _air_dlt;
                rig.Place();
                _frame_y = pre_y;
            }
            else
            {
                _frame_y = rig.position.y;
                // the 3D ride (BikeSim.Body.cs) knows each wheel's travel exactly: the drawn suspension takes it as it is
                if (st.body_mode && !st.crash_on && rig.susp != null)
                {
                    // (blended between the last two physics steps like everything else drawn: raw, the frame stepped at
                    // the physics rate and the rider on it stuttered after every landing)
                    rig.susp.xF = Mathf.Clamp((float)L(_psf, st.body_s_f, a), rig.susp.F_min, rig.susp.F_max);
                    rig.susp.xR = Mathf.Clamp((float)L(_psr, st.body_s_r, a), rig.susp.R_min, rig.susp.R_max);
                    rig.susp.apply();
                }
            }
            // the rider, posed on the drawn bike (Godot: Game._process -> rider.update_pose)
            if (rider != null) { rider.alpha = a; rider.Draw(dt, p_draw, y_draw, _frame_y, _lean_c, _steer_c, _mcap); }
            Buzz(dt);
        }

        // ---- road buzz (drawing only, like racing games' "road noise": the physics gives the slow motion, this the
        // fast small shake the 120 Hz physics and the suspension leave out). Rough ground = how much each wheel's vertical
        // speed changes from one physics step to the next (rms, eased); fades in the air, slow, crashed. Added AFTER the
        // rider is posed: the frame, bars and the rider's contact points shake, his torso / head stay as they were (the
        // arms and legs soak it). Sliders: group Vibration (vibe, vibeFrame, vibeBars, vibeArms; camBuzz in the camera) ----
        const float BUZZ_TAU = 0.12f, BUZZ_FROM = 0.02f, BUZZ_FULL = 0.3f;   // s; m/s per physics step (rms)
        const float BUZZ_Z = 0.003f, BUZZ_ROLL = 0.0035f, BUZZ_BAR = 0.009f; // m at each axle, rad, rad (at full roughness, slider 1)
        const float BUZZ_ELBOW = 0.014f, BUZZ_TWIST = 2.2f;                  // m sideways at the elbow hint, deg of forearm twist
        float _vwf_b, _vwr_b, _rf2, _rr2, _bt;
        /// how rough it is now under the bike, 0..1 (the camera's buzz reads it)
        [System.NonSerialized] public float BuzzK;
        public static bool NoBuzz;   // (tests: off)

        void _buzz_tick(BikeSim s)
        {
            float df = (float)s.vw_f - _vwf_b, dr = (float)s.vw_r - _vwr_b;
            _vwf_b = (float)s.vw_f; _vwr_b = (float)s.vw_r;
            if (s.crash_on || s.air || s.front_air) df = 0f;
            if (s.crash_on || s.air || s.rear_air) dr = 0f;
            float k = 1f - Mathf.Exp(-(1f / 120f) / BUZZ_TAU);
            _rf2 += (df * df - _rf2) * k;
            _rr2 += (dr * dr - _rr2) * k;
        }

        /// smooth noise -1..1 made of three incommensurate sines (~17-31 Hz), one phase set per channel
        static float BN(float t, int ch)
        {
            float a = ch * 1.7f, b = ch * 2.9f + 1.1f, c = ch * 4.3f + 2.3f;
            return (Mathf.Sin(t * 108.7f + a) + 0.7f * Mathf.Sin(t * 150.2f + b) + 0.5f * Mathf.Sin(t * 195.4f + c)) / 2.2f;
        }

        void Buzz(float dt)
        {
            BuzzK = 0f;
            if (NoBuzz || st.crash_on || st.body_mode || st.frame_tilt >= 0.05 || rig.wheel_f == null || rig.wheel_r == null) return;
            float master = (float)st.T.get("vibe", 1.0);
            if (master <= 0f) return;
            float va = Mathf.Abs((float)st.v);
            float gate = Sm(1.5f, 6f, va) * (1f - Mathf.Clamp01((float)st.air_k));
            float kF = Sm(BUZZ_FROM, BUZZ_FULL, Mathf.Sqrt(_rf2)) * gate, kR = Sm(BUZZ_FROM, BUZZ_FULL, Mathf.Sqrt(_rr2)) * gate;
            BuzzK = master * 0.5f * (kF + kR);
            if (kF + kR < 1e-4f) return;
            _bt += Mathf.Min(dt, 0.05f) * (0.75f + 0.25f * Sm(3f, 15f, va));   // (a little higher with speed)
            float fk = master * (float)st.T.get("vibeFrame", 1.0), bk = master * (float)st.T.get("vibeBars", 1.0);
            float ak = master * (float)st.T.get("vibeArms", 1.0);
            float zF = BN(_bt, 0) * BUZZ_Z * kF * fk, zR = BN(_bt, 1) * BUZZ_Z * kR * fk;
            float roll = BN(_bt, 2) * BUZZ_ROLL * 0.5f * (kF + kR) * fk;
            float bar = BN(_bt, 3) * BUZZ_BAR * kF * bk;
            // where the contact points were (Unity world), to move the rider's hands / feet with them after
            var lt0 = rig.limb_targets();
            Vector3 hL0 = GodotSpace.P(rig.LeanToWorld(lt0.handL)), hR0 = GodotSpace.P(rig.LeanToWorld(lt0.handR));
            Vector3 fL0 = GodotSpace.P(rig.LeanToWorld(lt0.footL)), fR0 = GodotSpace.P(rig.LeanToWorld(lt0.footR));
            float wf0 = GodotSpace.WorldPos(rig.wheel_f).y, wr0 = GodotSpace.WorldPos(rig.wheel_r).y;
            // the frame: up / down at each axle (= a little pitch) + roll; the bars a little steering buzz
            float wb = Mathf.Max(0.5f, (float)st.L);
            rig.position.y += 0.5f * (zF + zR);
            rig.pitch_z += (zF - zR) / wb;
            rig.lean_x += roll;
            rig.set_steer(_steer_c + bar + (rider != null ? (float)rider.clips.barSteer : 0f));
            rig.Place();
            // the wheels stay on the ground: the suspension takes the frame's move (fork / swingarm work)
            if (rig.susp != null && rig.susp.wheels_follow)
            {
                Quaternion mb = rig.ModelRot;
                float upF = Mathf.Max(0.4f, (mb * rig.susp.axis).normalized.y), upR = Mathf.Max(0.4f, (mb * Vector3.up).normalized.y);
                rig.susp.apply();
                float dF = GodotSpace.WorldPos(rig.wheel_f).y - wf0, dR = GodotSpace.WorldPos(rig.wheel_r).y - wr0;
                if (rig.susp.has_f) rig.susp.xF = Mathf.Clamp(rig.susp.xF - dF / upF, rig.susp.F_min, rig.susp.F_max);
                if (rig.susp.has_r) rig.susp.xR = Mathf.Clamp(rig.susp.xR - dR / upR, rig.susp.R_min, rig.susp.R_max);
                rig.susp.apply();
            }
            if (rider == null) return;
            var lt1 = rig.limb_targets();
            Vector3 hL = GodotSpace.P(rig.LeanToWorld(lt1.handL)) - hL0, hR = GodotSpace.P(rig.LeanToWorld(lt1.handR)) - hR0;
            Vector3 fL = GodotSpace.P(rig.LeanToWorld(lt1.footL)) - fL0, fR = GodotSpace.P(rig.LeanToWorld(lt1.footR)) - fR0;
            // the forearms: a little shake of their own on the grips (the elbow swinging in / out, the forearm twisting)
            float armK = ak * Mathf.Max(kF, 0.6f * kR);
            rider.FollowBuzz(hL, hR, fL, fR,
                BN(_bt * 0.9f, 4) * BUZZ_ELBOW * armK, BN(_bt * 0.9f, 5) * BUZZ_ELBOW * armK,
                BN(_bt * 1.1f, 6) * BUZZ_TWIST * armK, BN(_bt * 1.1f, 7) * BUZZ_TWIST * armK);
        }

        [System.NonSerialized] public RiderView rider;
        [System.NonSerialized] public CrashView crash;
        float _frame_y;
        const float AIR_SHARE = 0.8f, AIR_SHARE_EASE = 0.08f;
        /// (tests: true = the air offset still follows the body on the ground, as before 2026-11-30)
        public static bool OldAirOffset;
        /// (tests: the drawn bike's eased tyre lift, air offset and wheel-pivot fix this frame)
        public float LiftS => _lift_s;
        public Vector3 AirDlt => _air_dlt;
        public float PivC => _piv_c;
        Vector3 _air_dlt;

        // ---- motion cap (Godot: _mcap / MCAP) ----
        static readonly Dictionary<string, Vector2> MCAP = new Dictionary<string, Vector2>
        {
            ["bike_lean"] = new Vector2(10f, 160f), ["steer"] = new Vector2(9f, 200f), ["counter"] = new Vector2(7f, 110f),
            ["body_roll"] = new Vector2(6f, 100f), ["head_roll"] = new Vector2(8f, 120f), ["lat_g"] = new Vector2(6f, 80f),
            ["hip_shift"] = new Vector2(1.6f, 30f), ["absorb"] = new Vector2(5f, 220f), ["body_stick"] = new Vector2(6f, 80f),
        };
        readonly Dictionary<string, Vector2> _mc = new Dictionary<string, Vector2>();

        float _mcap(string key, float target, float dt)
        {
            float mc = Mathf.Max(0.2f, (float)st.T.get("motionCap", 1.0));
            Vector2 lim = MCAP[key] * mc;
            bool had = _mc.TryGetValue(key, out var s);
            if (float.IsNaN(target) || float.IsInfinity(target)) return had ? s.x : 0f;
            if (!had || float.IsNaN(s.x) || float.IsNaN(s.y)) { _mc[key] = new Vector2(target, 0f); return target; }
            const float w = 60f;
            int n = Mathf.Max(1, Mathf.CeilToInt(dt * 240f));
            float h = dt / n;
            for (int i = 0; i < n; i++)
            {
                float acc = Mathf.Clamp((target - s.x) * w * w - 2f * w * s.y, -lim.y, lim.y);
                s.y = Mathf.Clamp(s.y + acc * h, -lim.x, lim.x);
                s.x = s.x + s.y * h;
            }
            if (Mathf.Abs(target - s.x) > lim.x * 0.1f) s.x = target - Mathf.Sign(target - s.x) * lim.x * 0.1f;
            _mc[key] = s;
            return s.x;
        }

        // ---- the drawn bars (Godot: _bar_draw / _bar_tick) ----
        const float HEAD_TILT = 0.47f, BAR_CS_K = 0.03f, BAR_CS_MAX = 0.07f, BAR_KICK_HZ = 7f, BAR_KICK_Z = 0.25f, BAR_KICK_K = 0.07f;
        const float BAR_FLOP = 0.6f, BAR_HIT_FROM = 1f, BAR_HIT_K = 0.6f, BAR_TABLE = 0.4f;
        float _vwf_prev, _bar_kick, _bar_kick_v, _bar_hit, _bar_carve;
        double _carve_seen;

        void _bar_tick(BikeSim s)
        {
            float dvw = (float)s.vw_f - _vwf_prev;
            _vwf_prev = (float)s.vw_f;
            if (s.air || s.crash_on || Mathf.Abs(dvw) <= BAR_HIT_FROM) return;
            float side = Mathf.Abs((float)s.knock) > 0.02f ? Mathf.Sign((float)s.knock) : (Mathf.Sin((float)(s.x * 7.3 + s.z * 3.1)) > 0f ? 1f : -1f);
            _bar_hit += side * (Mathf.Abs(dvw) - BAR_HIT_FROM) * BAR_HIT_K * Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(2f, 6f, Mathf.Abs((float)s.v)));
        }

        float _bar_draw(BikeSim s, float dt, float dab_lean)
        {
            if (s.crash_on) { _bar_kick = 0f; _bar_kick_v = 0f; _bar_hit = 0f; return (float)s.steer; }
            float ln = Mathf.Clamp((float)s.bike_lean, -1.3f, 1.3f);
            float sd = Mathf.Atan(Mathf.Tan(Mathf.Clamp((float)s.steer, -1.2f, 1.2f)) * Mathf.Cos(ln) / Mathf.Cos(HEAD_TILT));
            float va = Mathf.Abs((float)s.v);
            if (!s.air) sd -= Mathf.Clamp((float)s.lean_v * BAR_CS_K, -BAR_CS_MAX, BAR_CS_MAX) * Sm(3f, 7f, va);
            float w = 2f * Mathf.PI * BAR_KICK_HZ;
            int steps = Mathf.Max(1, Mathf.CeilToInt(dt * 240f));
            float h = dt / steps;
            float push = s.air ? 0f : (float)s.knock * BAR_KICK_K;
            _bar_kick_v += _bar_hit; _bar_hit = 0f;
            for (int i = 0; i < steps; i++)
            {
                _bar_kick_v += (-w * w * (_bar_kick - push) - 2f * BAR_KICK_Z * w * _bar_kick_v) * h;
                _bar_kick += _bar_kick_v * h;
            }
            _bar_kick = Mathf.Clamp(_bar_kick, -0.08f, 0.08f);
            sd += _bar_kick;
            sd += BAR_FLOP * dab_lean;
            if (s.air) sd -= Mathf.Clamp((float)s.bike_lean * BAR_TABLE, -0.5f, 0.5f) * (float)s.air_k;   // a tabletop's bars
            float bc = (float)s.T.get("barCarve", 0.5);
            if (bc > 0f)
            {
                if (s.carve_now != _carve_seen) { _carve_seen = s.carve_now; _bar_carve = (float)s.carve_now; }
                _bar_carve -= _bar_carve * Mathf.Min(1f, dt * 4.5f);
                float inair = s.air ? (float)(s._air_steer_s + s._air_aim_s) * 0.4f : 0f;
                sd += (inair + _bar_carve * 0.8f) * bc;
            }
            else _bar_carve = 0f;
            if (s.man_lk > 0.0)
                sd = Mathf.Lerp(sd, Mathf.Clamp((float)s.steer_in, -1f, 1f) * (float)BikeSim.MAN_BAR + _bar_kick, (float)s.man_lk);
            return sd;
        }

        /// Godot's smoothstep(from, to, x)
        static float Sm(float a, float b, float x) { float u = Mathf.Clamp01((x - a) / (b - a)); return u * u * (3f - 2f * u); }
    }
}
