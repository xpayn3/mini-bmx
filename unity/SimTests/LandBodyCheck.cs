using System;
using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;

namespace Runout.Sim.Tests
{
    /// LANDBODY_ONLY=1: how deep the rider's legs go on a landing vs how hard it was. Flat ground, 9 m/s, dropped from
    /// 0.2 .. 4 m (hands off). Prints the touch-down speed into the ground, the legs' deepest (body_y - y, what the drawn
    /// hips follow, the draw clamps it at legComp), when, land_fold and land_heavy.
    static class LandBodyCheck
    {
        public static int Run()
        {
            double comp = new Tune().fill(new RideParams()).f("legComp");
            foreach (double hgt in new[] { 0.2, 0.5, 1.0, 1.5, 2.0, 3.0, 4.0 })
            {
                var h = new TraceCompare.Host();
                h.g.kind = "flat"; h.g.a = 0; h.g.b = 0; h.g.x0 = 2.0;
                var p = new BikeSim(h) { T = new Tune().fill(new RideParams()) }; h.phys = p;
                var mods = new GdDict(); mods.set("cogs", new List<double> { 11, 12, 14, 16, 18, 21, 24 }); mods["ring_k"] = 1.0;
                mods.set("susp", SuspSetup.resolve(null, SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
                var cfg = new GdDict(); cfg.set("geared", true); cfg.set("mods", mods);
                var ex = new GdDict(); ex["wheelbase"] = 1.2557; ex["wheelRadius"] = 0.374; ex["wheelRadiusRear"] = 0.355; ex["bbToRearAxle"] = 0.4423;
                p.setup(ex, cfg);
                p.reset_at(0, 0, 0);
                var inp0 = new RideInput(); inp0.set("pad", 1.0);
                for (int i = 0; i < 60; i++) p.step(1.0 / 120.0, inp0);
                p.v = 9.0; p.vy = 0.0; p.y += hgt; p.body_y = p.y; p.body_v = 0.0;
                var rp = new Runout.Rider.RiderPose();
                rp.set_style(new Dictionary<string, double> { { "torso", 0.52 }, { "hipX", -0.07 }, { "hipY", 0.075 }, { "lean", 0.22 }, { "kneesOut", 0.25 }, { "spineCurve", 0.24 }, { "spineLow", 0.31 }, { "seatFloor", 1.0 } });
                rp.seat = new double[] { 0.78, -0.3, -0.1 };
                double bnc = 0, bncMax = 0, pelX = 0, legExt = p.T.f("legExt"), pelY0 = double.NaN, pelMin = 9, headMin = 9, angMax = -9, ang0 = 0, smkMax = 0, tBack = -1, tPel = 0;
                bool landed = false; double jolt = 0, rim = 0, tTd = 0, legMin = 0, tMin = 0, fold = 0, heavy = 0, vnTd = 0, rec = -1;
                for (int i = 0; i < 600; i++)
                {
                    double t = i / 120.0;
                    double vyb = p.vy;
                    var inp = new RideInput(); inp.set("pad", 1.0);
                    p.step(1.0 / 120.0, inp);
                    if (!landed && !p.air && t > 0.05) { landed = true; tTd = t; vnTd = -vyb; }
                    if ((i & 1) == 1)   // the drawn rider at 60 fps, fed like RiderView
                    {
                        var q = new Runout.Rider.PoseInput();
                        q["footL"] = new Runout.Rider.Vec3(-0.17, 0.3, -0.1); q["footR"] = new Runout.Rider.Vec3(0.17, 0.3, 0.1);
                        q["handL"] = new Runout.Rider.Vec3(0.44, 0.97, -0.39); q["handR"] = new Runout.Rider.Vec3(0.44, 0.97, 0.39);
                        q["gripX_L"] = new Runout.Rider.Vec3(1, 0, 0); q["gripX_R"] = new Runout.Rider.Vec3(1, 0, 0); q["gripZ"] = new Runout.Rider.Vec3(0, 0, 1);
                        q["crank"] = 0.0; q["t"] = t; q["counter"] = 0.0; q["lean"] = 0.0; q["steer"] = 0.0; q["yawRate"] = 0.0; q["v"] = p.v;
                        q["pitch"] = 0.0; q["slope"] = 0.0; q["air"] = p.air ? 1.0 : 0.0; q["inAir"] = p.air ? 1.0 : 0.0; q["frameY"] = 0.6; q["wheelY"] = 0.36;
                        q["absorb"] = Math.Max(-comp, Math.Min(legExt, p.body_y - p.y));
                        q["landFold"] = p.land_fold; q["landReach"] = p.land_prep * p.land_reach;
                        q["landHit"] = (!p.air && p.land_jolt >= 0.0 && p.since_land < 0.6) ? Math.Sqrt(p.land_jolt * p.land_jolt + 1.69 * p._rim_hit * p._rim_hit) : 0.0;
                        q["wheelR"] = new Runout.Rider.Vec3(-0.44, 0.355, 0); q["wheelRR"] = 0.355;
                        q["wheelF"] = new Runout.Rider.Vec3(0.81, 0.374, 0); q["wheelRF"] = 0.374; q["pedal"] = 0.0;
                        var no = Environment.GetEnvironmentVariable("LB_NO") ?? "";
                        if (no.Contains("wheel")) q["wheelR"] = new Runout.Rider.Vec3(-3, 0.355, 0);
                        if (no.Contains("hands")) { q["handL"] = null; q["handR"] = null; }
                        if (no.Contains("seat")) rp.seat = null;
                        rp.update_pose(1.0 / 60.0, q);
                        if (Environment.GetEnvironmentVariable("LB_TRACE") != null && hgt > 3.5 && landed && t - tTd < 1.6) Console.WriteLine($"  t {t - tTd:0.000} hit {q["landHit"]} smk {rp.smack:0.000} bnc {rp.smack_bounce:0.000}");
                        var J = rp.J; var tv = J[1] - J[2]; double ang = Math.Atan2(tv.x, tv.y) * 180 / Math.PI;
                        if (landed)
                        {
                            if (double.IsNaN(pelY0)) { pelY0 = J[2].y; ang0 = ang; }
                            if (J[2].y < pelMin) { pelMin = J[2].y; tPel = t - tTd; pelX = J[2].x; }
                            headMin = Math.Min(headMin, J[0].y); angMax = Math.Max(angMax, ang); smkMax = Math.Max(smkMax, rp.smack); if (t - tTd > tPel) { bnc = Math.Max(bnc, J[2].y - pelY0); bncMax = Math.Max(bncMax, rp.smack_bounce); }
                            if (tBack < 0 && t - tTd > tPel + 0.03 && J[2].y > pelY0 - 0.3 * (pelY0 - pelMin)) tBack = t - tTd;
                        }
                    }
                    if (!landed) continue;
                    double leg = p.body_y - p.y;
                    if (Environment.GetEnvironmentVariable("LB_LEGS") is string lbl && lbl != "" && Math.Abs(hgt - double.Parse(lbl, System.Globalization.CultureInfo.InvariantCulture)) < 0.01 && t - tTd < 0.6 && (i % 3) == 0) Console.WriteLine($"   t {t - tTd:0.000} leg {leg * 100:0.0} cm  body_v {p.body_v:0.00} vy {p.vy:0.00} xF {p.dg_xF / p.dg_travel:0.00} xR {p.dg_xR / p.dg_travel:0.00}");
                    if (leg < legMin) { legMin = leg; tMin = t - tTd; }
                    if (rec < 0 && t - tTd > tMin + 0.05 && leg > legMin * 0.5) rec = t - tTd;
                    fold = Math.Max(fold, p.land_fold); heavy = Math.Max(heavy, p.land_heavy); jolt = Math.Max(jolt, p.land_jolt); rim = Math.Max(rim, p._rim_hit);
                    if (p.crash_pending != "" ) break;
                    if (t - tTd > 2.0) break;
                }
                Console.WriteLine($"LANDBODY drop {hgt:0.0} m  vn {vnTd:0.0} m/s | legs deepest {-legMin * 100:0} cm at {tMin:0.00} s (drawn {Math.Min(-legMin, comp) * 100:0} cm), half back {rec:0.00} s | fold {fold:0.00} heavy {heavy:0.00} legs-ran-out {jolt:0.0} rim {rim:0.0} m/s {p.crash_pending}");
                Console.WriteLine($"   drawn: hips down {(pelY0 - pelMin) * 100:0} cm at {tPel:0.00} s, 70 % back up {tBack:0.00} s, chest folds +{angMax - ang0:0} deg, smack {smkMax:0.00}  bounce {bnc * 100:0.0} cm over start (spring {bncMax:0.00})  (hips at x {pelX:0.00} y {pelMin:0.00}, from y {pelY0:0.00})");
            }
            return 0;
        }
    }
}
