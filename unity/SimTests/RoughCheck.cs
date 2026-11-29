using System;
using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;

namespace Runout.Sim.Tests
{
    /// ROUGH_ONLY=1: washboard ground, 12 m/s, half steer from 1 s: how much the bike turns and leans in the next second,
    /// how much of it the front was skipping. Old (steering cut on every skip, lean frozen on light tyres) vs new.
    static class RoughCheck
    {
        public static int Run()
        {
            foreach (double amp in new[] { 0.03, 0.06 })
                foreach (bool old in new[] { true, false })
                {
                    BikeSim._OLD_SKIPSTEER = old;
                    var h = new TraceCompare.Host();
                    h.g.kind = "washboard"; h.g.a = amp; h.g.b = 0.8; h.g.x0 = 5.0;
                    var p = new BikeSim(h) { T = new Tune().fill(new RideParams()) }; h.phys = p;
                    var mods = new GdDict(); mods.set("cogs", new List<double> { 11, 12, 14, 16, 18, 21, 24 }); mods["ring_k"] = 1.0;
                    mods.set("susp", SuspSetup.resolve(null, SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
                    var cfg = new GdDict(); cfg.set("geared", true); cfg.set("mods", mods);
                    var ex = new GdDict(); ex["wheelbase"] = 1.2557; ex["wheelRadius"] = 0.374; ex["wheelRadiusRear"] = 0.355; ex["bbToRearAxle"] = 0.4423;
                    p.setup(ex, cfg);
                    p.reset_at(0, 0, 0);
                    double c0 = 0, skip = 0, leanMax = 0;
                    for (int i = 0; i < 240; i++)
                    {
                        double t = i / 120.0;
                        var inp = new RideInput(); inp.set("pad", 1.0);
                        p.v = 12.0;
                        if (t >= 1.0) inp.set("steer", 0.5);
                        p.step(1.0 / 120.0, inp);
                        if (i == 120) c0 = p.course;
                        if (t >= 1.0) { if (p.front_air && !p.air) skip += 1 / 120.0; leanMax = Math.Max(leanMax, Math.Abs(p.lean)); }
                    }
                    Console.WriteLine($"ROUGH {amp * 100:0} cm {(old ? "old" : "new")}: turned {(p.course - c0) * 57.3:0} deg in 1 s, lean {leanMax * 57.3:0} deg, front skipping {skip:0.00} s, crash={p.crash_on}");
                }
            return 0;
        }
    }
}
