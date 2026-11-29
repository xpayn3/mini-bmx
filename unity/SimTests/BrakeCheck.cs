using System;
using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;

namespace Runout.Sim.Tests
{
    /// BRAKE_ONLY=1: straight stops from 40 km/h with the S brake: keys (on / off), the pad trigger half / full. Stopping
    /// distance, how long the rear / front were locked, crash. The full squeeze is a grab past the grip (brakeGrab).
    static class BrakeCheck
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
            foreach (var (name, pad, k) in new[] { ("keys", false, 1.0), ("pad 0.25", true, 0.25), ("pad half", true, 0.5), ("pad 0.75", true, 0.75), ("pad full", true, 1.0) })
                foreach (bool old in new[] { true, false })
                {
                    BikeSim._OLD_BRAKEGRAB = old;
                    var p = Make();
                    double x0 = 0, lockR = 0, lockF = 0, t0 = 0; bool going = false;
                    for (int i = 0; i < 900; i++)
                    {
                        double t = i / 120.0;
                        var inp = new RideInput(); if (pad) inp.set("pad", 1.0);
                        if (t < 1.0) p.v = 40 / 3.6; else { if (!going) { going = true; x0 = p.x; t0 = t; } inp.set("brake", k); }
                        p.step(1.0 / 120.0, inp);
                        if (going) { if (p.rear_lock > 0.5) lockR += 1 / 120.0; if (p.front_lock > 0.5) lockF += 1 / 120.0; }
                        if (going && p.v < 0.3) break;
                        if (p.crash_on) break;
                    }
                    Console.WriteLine($"BRAKE {name,-9} {(old ? "old" : "new")}: stopped in {p.x - x0:0.0} m, rear locked {lockR:0.00} s, front locked {lockF:0.00} s, crash={p.crash_on}");
                }
            return 0;
        }
    }
}
