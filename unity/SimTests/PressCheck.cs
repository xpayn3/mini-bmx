using System;
using Runout.Sim;

namespace Runout.Sim.Tests
{
    /// PRESS_ONLY=1: the corner press (pad X, BikeSim press_k). Flat ground, coasting at 10 m/s, a slalom of left / right turns
    /// (steer 0.7, 1.2 s each, 6 turns). Riders: hands off, press held the whole way, press pumped (pushed as each turn's load
    /// builds, let go before the turn-over), and the pumped rider with BMX_OLD_CORNERPRESS. Speed at the end, the legs' length
    /// (body - bike, m) at the middle of each turn, any air / hop.
    static class PressCheck
    {
        public static int Run()
        {
            int bad = 0;
            foreach (string mode in new[] { "none", "held", "pumped", "pumped_old" })
            {
                BikeSim._OLD_CORNERPRESS = mode == "pumped_old";
                var p = SlideCheck_Make();
                double legMid = 0; int nMid = 0; int airSteps = 0; double v0 = 0, maxLat = 0;
                const double TURN = 1.2; const int N = 6;
                int steps = (int)((1.0 + TURN * N + 0.5) * 120);
                for (int i = 0; i < steps; i++)
                {
                    double t = i / 120.0;
                    var inp = new RideInput(); inp.set("pad", 1.0);
                    if (t < 1.0) p.v = 10.0;
                    double tt = t - 1.0;
                    if (tt >= 0 && tt < TURN * N)
                    {
                        int k = (int)(tt / TURN); double ph = tt - k * TURN;
                        inp.set("steer", (k % 2 == 0 ? 0.7 : -0.7));
                        double press = 0;
                        if (mode == "held") press = 1;
                        if (mode.StartsWith("pumped")) press = (ph > 0.15 && ph < 0.75) ? 1 : 0;
                        inp.set("press", press);
                        if (Math.Abs(ph - 0.6) < 0.5 / 120.0) { legMid += p.body_y - p.y; nMid++; }
                    }
                    if (i == 120) v0 = p.v;
                    p.step(1.0 / 120.0, inp);
                    if (p.air) airSteps++;
                    maxLat = Math.Max(maxLat, Math.Abs(p.lat_a));
                    if (p.crash_on) break;
                }
                Console.WriteLine($"PRESS {mode,-10}: {v0 * 3.6:0.00} -> {p.v * 3.6:0.00} km/h, legs mid-turn {legMid / Math.Max(1, nMid):0.000} m, max lat {maxLat / 9.81:0.00} g, air steps {airSteps}, crash={p.crash_on}");
                if (airSteps > 0 || p.crash_on) bad++;
            }
            BikeSim._OLD_CORNERPRESS = false;
            Console.WriteLine(bad == 0 ? "PRESS PASS" : $"PRESS FAIL {bad}");
            return bad;
        }

        static BikeSim SlideCheck_Make()
        {
            var h = new TraceCompare.Host();
            var p = new BikeSim(h) { T = new Runout.Config.Tune().fill(new RideParams()) }; h.phys = p;
            var mods = new GdDict(); mods.set("cogs", new System.Collections.Generic.List<double> { 11, 12, 14, 16, 18, 21, 24 }); mods["ring_k"] = 1.0;
            mods.set("susp", Runout.Config.SuspSetup.resolve(null, Runout.Config.SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
            var cfg = new GdDict(); cfg.set("geared", true); cfg.set("mods", mods);
            var ex = new GdDict(); ex["wheelbase"] = 1.2557; ex["wheelRadius"] = 0.374; ex["wheelRadiusRear"] = 0.355; ex["bbToRearAxle"] = 0.4423;
            p.setup(ex, cfg);
            p.reset_at(0, 0, 0);
            return p;
        }
    }
}
