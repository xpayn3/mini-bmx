using System;
using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;

namespace Runout.Sim.Tests
{
    /// LAND_ONLY=1: how well "time left until touch-down" is predicted through a flight: the ground-tracing one (_land_t), the
    /// finer copy (_time_to_ground via its users) and the flat formula, against the real touch-down. Flat ground, a down-slope
    /// landing (a drop), a step-up landing.
    static class LandCheck
    {
        public static int Run()
        {
            foreach (bool old in new[] { true, false })
            foreach (var (name, kind, a, b) in new[] { ("flat", "flat", 0.0, 0.0), ("drop / down-slope", "grade", -0.45, 0.0), ("step-up", "step", 0.0, 0.8) })
            {
                BikeSim._OLD_LANDT = old;
                var h = new TraceCompare.Host();
                h.g.kind = kind; h.g.a = a; h.g.b = b; h.g.x0 = kind == "step" ? 4.5 : 2.0;
                var p = new BikeSim(h) { T = new Tune().fill(new RideParams()) }; h.phys = p;
                var mods = new GdDict(); mods.set("cogs", new List<double> { 11, 12, 14, 16, 18, 21, 24 }); mods["ring_k"] = 1.0;
                mods.set("susp", SuspSetup.resolve(null, SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
                var cfg = new GdDict(); cfg.set("geared", true); cfg.set("mods", mods);
                var ex = new GdDict(); ex["wheelbase"] = 1.2557; ex["wheelRadius"] = 0.374; ex["wheelRadiusRear"] = 0.355; ex["bbToRearAxle"] = 0.4423;
                p.setup(ex, cfg);
                p.reset_at(0, 0, 0);
                var inp0 = new RideInput(); inp0.set("pad", 1.0);
                for (int i = 0; i < 60; i++) p.step(1.0 / 120.0, inp0);
                p.v = 9.0; p.vy = 4.5; p.y += 0.5; p.body_y = p.y; p.body_v = p.vy;
                var predT = new List<double>(); var predFlat = new List<double>(); var predTtg = new List<double>(); var tt = new List<double>();
                double tLand = -1;
                for (int i = 0; i < 400; i++)
                {
                    double t = i / 120.0;
                    var inp = new RideInput(); inp.set("pad", 1.0);
                    p.step(1.0 / 120.0, inp);
                    if (p.air)
                    {
                        double hh = Math.Max(0.0, p.y - p._g_y);
                        predFlat.Add((p.vy + Math.Sqrt(p.vy * p.vy + 2 * 9.81 * hh)) / 9.81);
                        predT.Add(double.IsNaN(p._land_pitch) ? double.NaN : p._land_t);
                        predTtg.Add(p.time_to_ground_probe());
                        tt.Add(t);
                    }
                    else if (tt.Count > 5) { tLand = t; break; }
                }
                string Err(List<double> pr)
                {
                    double sum = 0, mx = 0, bias = 0; int n = 0;
                    for (int k = 0; k < pr.Count; k++)
                    {
                        if (double.IsNaN(pr[k])) continue;
                        double real = tLand - tt[k];
                        if (real > 1.2) continue;   // (the last 1.2 s matter: the landing prep)
                        double e = Math.Abs(pr[k] - real); bias += pr[k] - real; sum += e; mx = Math.Max(mx, e); n++;
                    }
                    return n == 0 ? "n/a" : $"avg {sum / n * 1000:0} ms (bias {bias / n * 1000:+0;-0} ms), worst {mx * 1000:0} ms";
                }
                Console.WriteLine($"LAND {(old ? "old" : "new")} {name,-18} flight {tLand - tt[0]:0.00} s | tracing: {Err(predT)} | copy: {Err(predTtg)} | flat formula: {Err(predFlat)}");
            }
            return 0;
        }
    }
}
