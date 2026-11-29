using System;
using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;

namespace Runout.Sim.Tests
{
    /// LEANHIT_ONLY=1: the rider's leaned body against a roadside boulder (BikeSim._body_hits). Flat ground, a steady left turn;
    /// a first ride with no rock finds where the head goes at 2 s, then a 1.6 m boulder is put on the lean side at that spot,
    /// pushed further out each try: right where the head goes (a hit: crash at speed), grazing it (a brush: shoved off and
    /// stood up), clear of it (nothing). Old (BMX_OLD_LEANHIT) vs new.
    static class LeanHitCheck
    {
        static (BikeSim p, TraceCompare.Host h) Make()
        {
            var h = new TraceCompare.Host();
            var p = new BikeSim(h) { T = new Tune().fill(new RideParams()) }; h.phys = p;
            var mods = new GdDict(); mods.set("cogs", new List<double> { 11, 12, 14, 16, 18, 21, 24 }); mods["ring_k"] = 1.0;
            mods.set("susp", SuspSetup.resolve(null, SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
            var cfg = new GdDict(); cfg.set("geared", true); cfg.set("mods", mods);
            var ex = new GdDict(); ex["wheelbase"] = 1.2557; ex["wheelRadius"] = 0.374; ex["wheelRadiusRear"] = 0.355; ex["bbToRearAxle"] = 0.4423;
            p.setup(ex, cfg);
            p.reset_at(0, 0, 0);
            h.flashes = new List<string>();
            return (p, h);
        }

        static void Step(BikeSim p, double t, double v0, double steer)
        {
            var inp = new RideInput(); inp.set("pad", 1.0);
            inp.set("steer", t > 0.3 ? steer : 0.0);
            if (t < 1.0) p.v = v0;
            else inp.set("throttle", p.v < v0 ? 0.5 : 0.0);
            p.step(1.0 / 120.0, inp);
        }

        public static int Run()
        {
            const double T_AT = 2.0;
            foreach (double v0 in new[] { 6.0, 9.0, 12.0 })
            {
                // 1. where the head is at T_AT, no rock
                var (p0, _) = Make();
                double hx = 0, hz = 0, lb = 0, lx = 0, lz = 0, hy = 0;
                for (int i = 0; i < 480; i++)
                {
                    double t = i / 120.0;
                    Step(p0, t, v0, 0.7);
                    if (Math.Abs(t - T_AT) < 1e-6)
                    {
                        var f = p0.fwd();
                        lb = p0.bike_lean - p0.counter;
                        lx = f.z; lz = -f.x;
                        double hgt = p0.y + 0.98 * Math.Cos(p0.pitch);
                        double lat = hgt * Math.Sin(lb);
                        hx = p0.x + lx * lat; hz = p0.z + lz * lat; hy = hgt * Math.Cos(lb);
                    }
                }
                double sg = lb >= 0 ? 1 : -1;
                Console.WriteLine($"LEANHIT v {v0:0} m/s: body lean {lb * 57.3:0} deg, head {hy:0.00} m up");
                // 2. a boulder there, moved out along the lean side
                foreach (double outm in new[] { 0.0, 0.35, 0.45, 0.55, 1.2 })
                    foreach (bool old in new[] { true, false })
                    {
                        BikeSim._OLD_LEANHIT = old;
                        var (p, h) = Make();
                        var rock = new GdDict { id = "rock_test" };
                        const double R = 0.4;
                        rock.set("x", hx + lx * sg * outm); rock.set("z", hz + lz * sg * outm); rock.set("r", R);
                        rock.set("top", 1.6); rock.set("base", 0.0); rock.set("sink", 0.2);
                        h.g.extra = new List<GdDict> { rock };
                        double lean_min = 9, v_at = 0, v_after = 0;
                        for (int i = 0; i < 480 && h.crash == ""; i++)
                        {
                            double t = i / 120.0;
                            Step(p, t, v0, 0.7);
                            if (t > T_AT - 0.4 && t < T_AT + 0.4) lean_min = Math.Min(lean_min, Math.Abs(p.bike_lean));
                            if (Math.Abs(t - (T_AT - 0.4)) < 1e-6) v_at = p.v;
                            if (Math.Abs(t - (T_AT + 0.4)) < 1e-6) v_after = p.v;
                        }
                        Console.WriteLine($"LEANHIT   rock {outm:0.00} m out {(old ? "old" : "new")}: crash '{h.crash}' v {v_at:0.0} -> {v_after:0.0}, bike lean min {lean_min * 57.3:0} deg, flashes [{string.Join(",", h.flashes)}]");
                    }
                BikeSim._OLD_LEANHIT = false;
            }
            return 0;
        }
    }
}
