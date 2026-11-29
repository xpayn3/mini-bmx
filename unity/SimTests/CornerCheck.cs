using System;
using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;

namespace Runout.Sim.Tests
{
    /// CORNER_ONLY=1: flat ground, 12 m/s, steer held 1.5 s (coasting). Turn rate, how far past its grip the front was asked
    /// (front_use), speed lost, crash: the turn capped at the grip (old) vs the front pushing wide when overcooked (new).
    static class CornerCheck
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
            foreach (double s in new[] { 0.3, 0.6, 1.0 })
                foreach (bool old in new[] { true, false })
                {
                    BikeSim._OLD_OVERCOOK = old;
                    var p = Make();
                    double fu = 0, c0 = 0, v0 = 0, rate = 0, fuw = 0; int nw = 0;
                    for (int i = 0; i < 300; i++)
                    {
                        double t = i / 120.0;
                        var inp = new RideInput(); inp.set("pad", 1.0);
                        if (t < 1.0) p.v = 12.0;
                        if (t >= 1.0) inp.set("steer", s);
                        p.step(1.0 / 120.0, inp);
                        if (i == 120) { v0 = p.v; }
                        if (i == 216) c0 = p.course;
                        if (i > 216 && i <= 240) { fuw += p.front_use; nw++; }
                        if (i == 240) rate = (p.course - c0) / (24 / 120.0) * 57.3;
                        if (t >= 1.0) fu = Math.Max(fu, p.front_use);
                        if (p.crash_on) break;
                    }
                    Console.WriteLine($"CORNER steer {s:0.0} {(old ? "old" : "new")}: turn {rate:0} deg/s, front asked {fu:0.00}x its grip (steady {fuw / Math.Max(1, nw):0.00}x), speed {v0 * 3.6:0} -> {p.v * 3.6:0} km/h, crash={p.crash_on}");
                }
            return 0;
        }
    }
}
