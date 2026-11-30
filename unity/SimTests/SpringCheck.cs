using System;
using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;

namespace Runout.Sim.Tests
{
    /// SPRING_ONLY=1: the springs (BikeSim spring_*). (1) One roller bump (a high, b long) coasted at v: hands off vs the right
    /// stick eased back (0.5 s, so no manual arms) vs the same with BMX_OLD_SPRING: highest over the ground, air time, nose up at
    /// take-off. (2) A hop from flat at 6 m/s: hop held 0.5 s then let go: peak height, deepest rear compression. (3) Off a 1 m
    /// ledge at 7 m/s, weight back: how often the rear springs back after touch-down (bounces), crash. SPRING_TUNE=k=v,... sets values.
    static class SpringCheck
    {
        public static int Run()
        {
            int bad = 0;
            var tune = Environment.GetEnvironmentVariable("SPRING_TUNE") ?? "";
            foreach (var (a, b, v) in new[] { (0.25, 2.5, 7.0), (0.35, 3.0, 9.0), (0.5, 4.0, 11.0), (0.15, 2.0, 12.0) })
                foreach (string mode in new[] { "hands", "hands_auto0", "hold", "release", "crest", "late", "crest_old" })
                {
                    BikeSim._OLD_SPRING = mode.EndsWith("_old"); BikeSim._OLD_SPRINGAUTO = mode == "hands_auto0";
                    var (h, p) = Make("bump", a, b, 15.0, tune);
                    double top = 0, at = 0, pitchTo = 0; bool wasAir = false, flown = false; int nThrow = 0; double lastSpring = 0; string at_x = "", thrAt = ""; bool popAt = false; double leanAt = 0, crAt = 0, flipAt = 0;
                    for (int i = 0; i < 480; i++)
                    {
                        double t = i / 120.0;
                        var inp = new RideInput(); inp.set("pad", 1.0);
                        if (t < 1.0) p.v = v;
                        double relAt = 15.0 + b * (mode == "late" ? 1.1 : 0.55);   // (let go on the crest, or past it)
                        bool held = mode.StartsWith("hold") || p.x < relAt;
                        double sv = held && !(flown && !mode.StartsWith("hold")) ? -0.7 * Math.Min(1.0, Math.Max(0.0, (t - 0.1) / 0.5)) : 0.0;
                        if (!held && !mode.StartsWith("hold") && mode != "release" && p.x < relAt + v * 0.12) sv = 0.9;   // (pushed up out of the hold)
                        if (!held && mode == "release" && p.x < relAt + v * 0.07) sv = 0.35;   // (just let go: the stick springs past the middle)
                        if (!mode.StartsWith("hands")) inp.set("body_fwd", sv);
                        p.step(1.0 / 120.0, inp);
                        if (p.air) { at += 1 / 120.0; top = Math.Max(top, p.y - h.g.height(p.x, p.z)); }
                        if (p.air && !wasAir && !flown) { pitchTo = p.pitch; flown = true; popAt = p.pop_q > 0.05 && p.pop_fx > 0.5; leanAt = p.spring_lean; crAt = p.crouch; flipAt = p._flip_in; }
                        wasAir = p.air;
                        if (Environment.GetEnvironmentVariable("SPDBG") == "2" && mode == "hands" && p.air && i % 6 == 0) Console.WriteLine($"   t{t:0.00} air {p.air_time:0.00} land_t {p._land_t:0.00} air_k {p.air_k:0.00} pull {p.air_pull:0.00} tilt {p.air_tilt * 57.3:0} pitch {p.pitch * 57.3:0} legs {p.body_y - p.y:0.00} gp {p._g_pitch * 57.3:0}");
                        if (Environment.GetEnvironmentVariable("SPDBG") == "1" && mode == "hold" && i % 12 == 0 && a < 0.3) Console.WriteLine($"   t{t:0.00} x{p.x - 15:0.0} body {p.body_in:0.00} hold {p._stick_hold:0.00} lean {p.spring_lean:0.00} air {p.air} thr {p.throw_v:0.00}");
                        if (mode == "hold" && p.throw_v > 0.05 && thrAt == "") thrAt = $" [throw at x{p.x - 15.0:0.0} lip_h {p.lip_h:0.00} lean {p.spring_lean:0.00} hold {p._stick_hold:0.00} body {p.body_in:0.00} lip {p.lip_state}]";
                        if (p._sp_cool_pub > 0.345) { nThrow++; lastSpring = p.spring_last; at_x += $" x{p.x - 15.0:0.0}"; }
                        if (p.crash_on) break;
                    }
                    Console.WriteLine($"SPRING bump {a:0.00}m/{b:0.0}m @{v * 3.6:0} km/h {mode,-8}: top {top:0.00} m, air {at:0.00} s, nose at take-off {pitchTo * 57.3:0} deg, throws {nThrow} ({lastSpring:0.00} m/s at{at_x}), jump pop {popAt} lean {leanAt:0.0} crouch {crAt:0.0} flip {flipAt:0.00}{thrAt}, crash={h.crash}");
                    if (p.crash_on && !mode.StartsWith("hands") && !mode.EndsWith("_old")) { bad++; Console.WriteLine("  ^ crash"); }
                }
            foreach (bool old in new[] { false, true })
            {
                BikeSim._OLD_SPRING = old;
                var (h, p) = Make("flat", 0, 0, 0, tune);
                double top = 0, deep = 0; bool wasAir = false; double peakPrev = 0;
                for (int i = 0; i < 360; i++)
                {
                    double t = i / 120.0;
                    var inp = new RideInput(); inp.set("pad", 1.0);
                    if (t < 1.0) p.v = 6.0;
                    inp.set("hop", t > 1.0 && t < 1.5);
                    p.step(1.0 / 120.0, inp);
                    if (t > 1.0 && t < 1.6) deep = Math.Max(deep, p.dg_xR / p.dg_travel - p.dg_sag_r / p.dg_travel);
                    if (p.air) top = Math.Max(top, p.y - h.g.height(p.x, p.z));
                    wasAir = p.air; peakPrev = top;
                }
                Console.WriteLine($"SPRING hop flat {(old ? "old" : "new")}: top {top:0.00} m, rear squat {deep * 100:0} % of travel past rest, crash={h.crash}");
            }
            foreach (bool push in new[] { true, false })
            {
                bool old = false;
                BikeSim._OLD_SPRING = old;
                var (h, p) = Make("flat", 0, 0, 0, tune);
                double top = 0;
                for (int i = 0; i < 360; i++)
                {
                    double t = i / 120.0;
                    var inp = new RideInput(); inp.set("pad", 1.0);
                    if (t < 1.0) p.v = 6.0;
                    inp.set("body_fwd", t > 0.8 && t < 1.8 ? -0.7 : (t >= 1.8 && t < 1.9 ? (push ? 0.9 : 0.35) : 0.0));
                    p.step(1.0 / 120.0, inp);
                    if (p.air) top = Math.Max(top, p.y - h.g.height(p.x, p.z));
                }
                Console.WriteLine($"SPRING lean back 1 s on flat then {(push ? "push up" : "just let go")}: top {top:0.00} m, crash={h.crash}");
            }
            foreach (bool old in new[] { false, true })
            {
                BikeSim._OLD_SPRING = old;
                var (h, p) = Make("drop", 1.0, 0, 3.0, tune);
                int bounces = 0; double prevVr = 0, maxUp = 0; bool landed = false; double tl = 0;
                for (int i = 0; i < 480; i++)
                {
                    double t = i / 120.0;
                    var inp = new RideInput(); inp.set("pad", 1.0);
                    if (t < 0.2) p.v = 7.0;
                    inp.set("body_fwd", p.air ? 0.0 : -0.6 * Math.Min(1.0, t / 0.5));
                    p.step(1.0 / 120.0, inp);
                    if (!p.air && p.since_land < 0.02 && t > 0.4) { landed = true; tl = t; }
                    if (landed && t - tl < 1.0)
                    {
                        if (prevVr >= 0 && p.dg_vR < -0.2) bounces++;
                        maxUp = Math.Max(maxUp, p.vy);
                    }
                    prevVr = p.dg_vR;
                    if (p.crash_on) break;
                }
                Console.WriteLine($"SPRING ledge 1 m {(old ? "old" : "new")}: rear rebounds in 1 s {bounces}, most up speed after {maxUp:0.00} m/s, crash={h.crash}");
                if (!old && p.crash_on) bad++;
            }
            // (4) the F8 ride of 2026-11-30 03:36: a wheelie from a stop down a 15 deg slope, pedalling, stick full back ~0.7 s, then let go
            foreach (double hold in new[] { 0.5, 0.7, 1.0, 2.5, 3.5 })
                foreach (double grade in new[] { 0.0, -0.26 })
                    foreach (bool old in new[] { false, true })
                    {
                        BikeSim._OLD_MANCATCH = old;
                        var (h, p) = Make("grade", grade, 0, -50.0, tune);
                        double pmax = -9, mmax = 0, rel = 0, wAir = 0;
                        for (int i = 0; i < 720; i++)
                        {
                            double t = i / 120.0;
                            var inp = new RideInput(); inp.set("pad", 1.0);
                            if (t < 0.5) p.v = 0.0;
                            inp.set("throttle", t > 0.5 && t < 5.5 ? 0.85 : 0.0);
                            double tb = 1.2;
                            inp.set("body_fwd", t > tb && t < tb + hold ? -0.99 : (t >= tb + hold && t < tb + hold + 0.07 ? 0.35 : 0.0));
                            if (t > tb && p.air) wAir += 1 / 120.0;
                            p.step(1.0 / 120.0, inp);
                            rel = p.pitch - p._g_pitch;
                            if (!p.air) pmax = Math.Max(pmax, rel);
                            mmax = Math.Max(mmax, p.man_a);
                            if (p.crash_on) break;
                        }
                        Console.WriteLine($"SPRING wheelie grade {grade * 57.3:0} deg hold {hold:0.0} s {(old ? "old" : "new")}: nose up vs ground max {pmax * 57.3:0} deg, man_a max {mmax:0.00}, air {wAir:0.00} s, crash={h.crash}");
                    }
            // (5) a quick pull back just before a roller (0.1 s to full): loads the springs, no manual / wheelie before the bump
            foreach (bool old in new[] { false, true })
            {
                BikeSim._OLD_SPRING = old;
                var (h, p) = Make("bump", 0.3, 3.0, 15.0, tune);
                double manBefore = 0;
                for (int i = 0; i < 360; i++)
                {
                    double t = i / 120.0;
                    var inp = new RideInput(); inp.set("pad", 1.0);
                    if (t < 1.0) p.v = 8.0;
                    double toBump = 15.0 - p.x;
                    inp.set("body_fwd", toBump < 4.0 && toBump > -1.5 ? -Math.Min(1.0, (4.0 - toBump) / 0.8) * 0.9 : 0.0);
                    p.step(1.0 / 120.0, inp);
                    if (toBump > 0.0) manBefore = Math.Max(manBefore, p.man_a);
                    if (p.crash_on) break;
                }
                Console.WriteLine($"SPRING quick pull before a roller {(old ? "old" : "new")}: manual before it {manBefore * 57.3:0} deg, crash={h.crash}");
                if (!old && manBefore > 0.05) bad++;
            }
            BikeSim._OLD_SPRING = false; BikeSim._OLD_MANCATCH = false;
            Console.WriteLine(bad == 0 ? "SPRING PASS" : $"SPRING FAIL {bad}");
            return bad;
        }

        static (TraceCompare.Host, BikeSim) Make(string kind, double a, double b, double x0, string tune)
        {
            var h = new TraceCompare.Host();
            h.g.kind = kind; h.g.a = a; h.g.b = b; h.g.x0 = x0;
            var rp = new RideParams();
            var tn = new Tune().fill(rp);
            foreach (var kv in tune.Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var s = kv.Split('='); rp.v[s[0]] = double.Parse(s[1], System.Globalization.CultureInfo.InvariantCulture);
            }
            var p = new BikeSim(h) { T = tn }; h.phys = p;
            var mods = new GdDict(); mods.set("cogs", new List<double> { 11, 12, 14, 16, 18, 21, 24 }); mods["ring_k"] = 1.0;
            mods.set("susp", SuspSetup.resolve(null, SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
            var cfg = new GdDict(); cfg.set("geared", true); cfg.set("mods", mods);
            var ex = new GdDict(); ex["wheelbase"] = 1.2557; ex["wheelRadius"] = 0.374; ex["wheelRadiusRear"] = 0.355; ex["bbToRearAxle"] = 0.4423;
            p.setup(ex, cfg);
            p.reset_at(0, 0, 0);
            return (h, p);
        }
    }
}
