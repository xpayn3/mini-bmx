using System;
using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;

namespace Runout.Sim.Tests
{
    /// SLIDE_ONLY=1: flat ground at 10 m/s, a turn, the rear kicked out with the rear lever for 0.4 s, then the brake let go and
    /// the steer kept into the turn / let go / countersteered. How long the rear stays out (slip > 8 deg), old vs new.
    static class SlideCheck
    {
        static BikeSim Make()
        {
            var h = new TraceCompare.Host();
            var p = new BikeSim(h) { T = new Tune().fill(new RideParams()) }; h.phys = p;
            var mods = new GdDict(); mods.set("cogs", new List<double> { 11, 12, 14, 16, 18, 21, 24 }); mods["ring_k"] = 1.0;
            mods.set("susp", SuspSetup.resolve(null, SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
            var cfg = new GdDict(); cfg.set("geared", true); cfg.set("mods", mods);
            var ex = new GdDict(); ex["wheelbase"] = 1.2557; ex["wheelRadius"] = 0.374; ex["wheelRadiusRear"] = 0.355; ex["bbToRearAxle"] = 0.4423;
            p.setup(ex, cfg);
            p.reset_at(0, 0, 0);
            return p;
        }

        public static int Run()
        {
            foreach (var m in new[] { "into", "into+pedal", "letgo", "counter", "big" })
                foreach (bool old in new[] { true, false })
                {
                    BikeSim._OLD_SLIDEFREE = old; BikeSim._OLD_REFLEX = old;
                    var p = Make();
                    double outT = 0, smax = 0, rmax = 0, own = 0; var line = new System.Text.StringBuilder();
                    for (int i = 0; i < 480; i++)
                    {
                        double t = i / 120.0;
                        var inp = new RideInput(); inp.set("pad", 1.0);
                        double st = 0;
                        if (t > 0.5) st = 0.6;
                        if (t > 1.0 && t < (m == "big" ? 2.0 : 1.4)) inp.set("brake_rear", 1.0);
                        if (m == "big" && t > 0.5) st = 1.0;
                        if (t >= 1.4) st = m == "big" ? 1.0 : (m.StartsWith("into") ? 0.6 : (m == "letgo" ? 0.0 : -0.4));
                        inp.set("steer", st);
                        if ((m == "into+pedal" || (m == "big" && t >= 2.0)) && t >= 1.4) inp.set("throttle", 1.0);
                        if (t < 1.4) p.v = 10.0;
                        p.step(1.0 / 120.0, inp);
                        if (t >= 1.4 && Math.Abs(p.slip) > 0.14) outT += 1 / 120.0;
                        if (t >= 1.4) { smax = Math.Max(smax, Math.Abs(p.slip)); rmax = Math.Max(rmax, p.risk); own = Math.Max(own, p._own_trouble); }
                        if (i % 24 == 0 && t >= 1.0) line.Append($" {t - 1.4:0.0}:{p.slip * 57.3:0}");
                    }
                    Console.WriteLine($"SLIDE {m,-8} {(old ? "old" : "new")} rear out {outT:0.00} s after the brake, max {smax * 57.3:0} deg, risk {rmax:0.00} own {own:0.00}, crash={p.crash_on} | t:slip deg{line}");
                }
            return 0;
        }
    }
}
