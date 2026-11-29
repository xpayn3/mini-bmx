using System;
using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;

namespace Runout.Sim.Tests
{
    /// MANUAL_ONLY=1: manuals on flat ground at 6 m/s, direct (manMomentum 0) vs momentum. Stick patterns: full pull held,
    /// a quick pull then a light hold, a feathering "player" that tries to sit on the balance point, a slow lean back.
    static class ManualCheck
    {
        static BikeSim Make(double mom)
        {
            var h = new TraceCompare.Host();
            var p = new BikeSim(h) { T = new Tune().fill(new RideParams()) }; h.phys = p;
            var mods = new GdDict(); mods.set("cogs", new List<double> { 11, 12, 14, 16, 18, 21, 24 }); mods["ring_k"] = 1.0;
            mods.set("susp", SuspSetup.resolve(null, SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
            var cfg = new GdDict(); cfg.set("geared", true); cfg.set("mods", mods);
            var ex = new GdDict(); ex["wheelbase"] = 1.2557; ex["wheelRadius"] = 0.374; ex["wheelRadiusRear"] = 0.355; ex["bbToRearAxle"] = 0.4423;
            p.setup(ex, cfg);
            p.T.v["manMomentum"] = mom;
            p.reset_at(0, 0, 0);
            return p;
        }

        public static int Run()
        {
            string[] modes = { "full", "pull+light", "feather", "slowback", "tap" };
            foreach (var m in modes)
                foreach (double mom in new[] { 0.0, 1.0 })
                {
                    var p = Make(mom);
                    double b = p.T.get("manBalance", 0.55);
                    var line = new System.Text.StringBuilder();
                    double inZone = 0, amax = 0; string crash = "";
                    for (int i = 0; i < 600; i++)
                    {
                        double t = i / 120.0;
                        var inp = new RideInput(); inp.set("pad", 1.0);
                        double st = 0;   // right stick back 0..1
                        double tm = t - 1.0;
                        if (tm > 0)
                        {
                            if (m == "full") st = 1.0;
                            if (m == "pull+light") st = tm < 0.35 ? 1.0 : 0.55;
                            if (m == "feather") st = tm < 0.3 ? 1.0 : Math.Clamp(0.55 + 1.2 * (b - p.man_a) - 0.35 * p.man_w, 0.0, 1.0);
                            if (m == "slowback") st = Math.Min(1.0, tm / 1.5);
                            if (m == "tap") st = tm < 0.2 ? 1.0 : 0.0;
                        }
                        if (st > 0) inp.set("body_fwd", -st);
                        p.v = 6.0;
                        p.step(1.0 / 120.0, inp);
                        if (p.crash_on && crash == "") crash = $" CRASH@{t:0.0}s";
                        if (tm > 0.5 && p.man_zone) inZone += 1 / 120.0;
                        amax = Math.Max(amax, p.man_a);
                        if (i % 36 == 0 && t >= 1.0) line.Append($" {tm:0.0}:{p.man_a * 57.3:0}");
                    }
                    Console.WriteLine($"MANUAL {m,-11} {(mom > 0 ? "momentum" : "direct  ")} max {amax * 57.3:0} deg, in sweet spot {inZone:0.0} s{crash} | t:deg{line}");
                }
            return 0;
        }
    }
}
