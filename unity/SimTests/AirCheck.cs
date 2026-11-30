using System;
using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;

namespace Runout.Sim.Tests
{
    /// AIR_ONLY=1: a flight over flat ground (thrown up 9 m/s at 12 m/s) with the right stick held for a while and let
    /// go, old target-angle air control vs the momentum one (airRate). Prints the bike's pitch / lean through the flight.
    static class AirCheck
    {
        static BikeSim Make(bool old)
        {
            var h = new TraceCompare.Host();
            var p = new BikeSim(h) { T = new Tune().fill(new RideParams()) }; h.phys = p;
            var mods = new GdDict(); mods.set("cogs", new List<double> { 11, 12, 14, 16, 18, 21, 24 }); mods["ring_k"] = 1.0;
            mods.set("susp", SuspSetup.resolve(null, SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
            var cfg = new GdDict(); cfg.set("geared", true); cfg.set("mods", mods);
            var ex = new GdDict(); ex["wheelbase"] = 1.2557; ex["wheelRadius"] = 0.374; ex["wheelRadiusRear"] = 0.355; ex["bbToRearAxle"] = 0.4423;
            p.setup(ex, cfg);
            p._OLD_AIRRATE = old;
            p.reset_at(0, 0, 0);
            return p;
        }

        public static int Run()
        {
            string[] modes = { "back0.5", "backhold", "fwd0.4", "lean0.4", "tap0.15", "yaw0.2", "yaw0.2nocarve", "yaw0.4", "yawhold", "leanhold", "leanhold_hard", "whiplip" };
            foreach (var m in modes)
                foreach (bool old in new[] { true, false })
                {
                    var p = Make(old);
                    var inp = new RideInput(); inp.set("pad", 1.0);
                    for (int i = 0; i < 120; i++) p.step(1.0 / 120.0, inp);   // settle, then roll on
                    p.v = 12.0; p.vy = 9.0; p.y += 0.6; p.body_y = p.y; p.body_v = p.vy;
                    var line = new System.Text.StringBuilder();
                    double twSnap = 0, twPrev = 0, jerk = 0, lvPrev = 0, tAir = 0, pmax = 0, pmin = 0, leanTd = 0, vAir = 0, slipTd = 0, landYaw = 0; int after = -1;
                    for (int i = 0; i < 300; i++)
                    {
                        double t = i / 120.0;
                        inp = new RideInput(); inp.set("pad", 1.0);
                        if (m == "back0.5" && t < 0.5) inp.set("body_fwd", -1.0);
                        if (m == "backhold") inp.set("body_fwd", -1.0);
                        if (m == "fwd0.4" && t < 0.4) inp.set("body_fwd", 1.0);
                        if (m == "lean0.4" && t < 0.4) inp.set("body_lean", 1.0);
                        if (m == "tap0.15" && t < 0.15) inp.set("body_fwd", -1.0);
                        if (m == "yaw0.4" && t < 0.4) inp.set("body_lean", 1.0);
                        if (m.StartsWith("yaw0.2") && t < 0.2) inp.set("body_lean", 1.0);
                        if (m == "yaw0.2nocarve") p.T.v["landCarveAny"] = 0.0;
                        if (m == "yawhold") inp.set("body_lean", 1.0);
                        if (m == "whiplip") { if (t < 0.35) { inp.set("body_lean", 1.0); p.whip_load = 1.0; } }
                        if (m.StartsWith("leanhold")) { inp.set("body_lean", 0.5); p.T.v["airYawRate"] = 0.0; }
                        BikeSim._OLD_HARDSTOP = m == "leanhold_hard";
                        p.step(1.0 / 120.0, inp);
                        if (p.air && i > 0) jerk = Math.Max(jerk, Math.Abs(p.lean_v - lvPrev) * 120.0); lvPrev = p.lean_v;
                        if (p.air && i > 0) twSnap = Math.Max(twSnap, Math.Abs(p.air_tw - twPrev) * 57.3); twPrev = p.air_tw;
                        if (p.air) { vAir = p.v; slipTd = p.slip; leanTd = p.lean; tAir = t; pmax = Math.Max(pmax, p.pitch); pmin = Math.Min(pmin, p.pitch); }
                        if (i % 18 == 0) line.Append($" {t:0.00}:{p.pitch * 57.3:0}/{p.lean * 57.3:0}/{p.slip * 57.3:0}{(p.air ? "" : "g")}");
                        if (!p.air && t > 0.3 && after < 0) { after = 0; landYaw = p.land_yaw; }
                        if (after >= 0 && ++after > 24) break;
                    }
                    Console.WriteLine($"AIR {m,-9} {(old ? "old" : "new")} air={tAir:0.00}s pitch {pmin * 57.3:0}..{pmax * 57.3:0} lean@td={leanTd * 57.3:0} yaw@td={slipTd * 57.3:0} v {vAir:0.0}->{p.v:0.0} sideways={landYaw:0.0} crash={p.crash_on} rollStop={jerk:0} rad/s2 twistStep={twSnap:0.0}deg | t:pitch/lean/yaw{line}");
                }
            return 0;
        }
    }
}
