using System;
using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;

namespace Runout.Sim.Tests
{
    /// BERM_ONLY=1: a long bank tilted 18 deg across the travel at 8 m/s. Turn rate for a light / medium / full steer into it,
    /// and what the bike does after letting go / steering out, old berm assist (BMX_OLD_BERMFREE) vs new.
    static class BermCheck
    {
        sealed class Bank : IGround
        {
            public double tb;
            public double height(double x, double z) => z * tb;
            public double deck_height(double x, double z) => z * tb;
            public double top_height(double x, double z) => z * tb;
            public long surface(double x, double z) => 1;
            public double jump_mask(double x, double z) => 0;
            public List<GdDict> colliders_near(double x, double z) => new List<GdDict>();
            public RayHit cast(V3 o, V3 d, double m) => new RayHit();
            public double land_height(double x, double z) => z * tb;
        }

        static BikeSim Make(double sign)
        {
            var h = new TraceCompare.Host();
            h.g.kind = "camber"; h.g.a = sign * 18.0 / 57.3;
            var p = new BikeSim(h) { T = new Tune().fill(new RideParams()) }; h.phys = p;
            var mods = new GdDict(); mods.set("cogs", new List<double> { 11, 12, 14, 16, 18, 21, 24 }); mods["ring_k"] = 1.0;
            mods.set("susp", SuspSetup.resolve(null, SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
            var cfg = new GdDict(); cfg.set("geared", true); cfg.set("mods", mods);
            var ex = new GdDict(); ex["wheelbase"] = 1.2557; ex["wheelRadius"] = 0.374; ex["wheelRadiusRear"] = 0.355; ex["bbToRearAxle"] = 0.4423;
            p.setup(ex, cfg);
            h.g.halfWidth = _hw;
            p.reset_at(0, 0, 0);
            return p;
        }

        // steer s for 2 s holding 8 m/s, then `after` for 0.6 s; returns yaw rate (deg/s) at the end of each part
        static (double during, double later, double bk) Ride(double s, double after, double sign, bool old, double lockK = -1)
        {
            BikeSim._OLD_BERMFREE = old;
            var p = Make(sign);
            if (lockK >= 0) p.T.v["bankLock"] = lockK;
            double bkMax = 0, yaw0 = 0, during = 0, later = 0;
            for (int i = 0; i < 133; i++)
            {
                double t = i / 120.0;
                var inp = new RideInput(); inp.set("pad", 1.0);
                if (t > 0.5) inp.set("steer", t < 1.1 ? s : after);
                p.v = 8.0;
                p.step(1.0 / 120.0, inp);
                bkMax = Math.Max(bkMax, p.berm_k);
                if (i == 108) yaw0 = p.course;
                if (i == 131) during = (p.course - yaw0) / (23 / 120.0) * 57.3;
                if (i == 132) yaw0 = p.course;
            }
            for (int i = 0; i < 72; i++) { var inp = new RideInput(); inp.set("pad", 1.0); inp.set("steer", after); p.v = 8.0; p.step(1.0 / 120.0, inp); }
            later = (p.course - yaw0) / (72 / 120.0) * 57.3;
            return (during, later, bkMax);
        }

        public static int Run()
        {
            foreach (double sign in new[] { 1.0, -1.0 })
            {
                var probe = Ride(0.5, 0.5, sign, false);
                if (probe.bk < 0.05) continue;   // (the side where steering in is INTO the bank)
                Console.WriteLine($"BERM bank sign {sign}: berm_k max {probe.bk:0.00}");
                foreach (double s in new[] { 0.1, 0.2, 0.35, 0.6, 1.0 })
                {
                    var o = Ride(s, s, sign, true); var n = Ride(s, s, sign, false);
                    Console.WriteLine($"BERM steer {s:0.00}: turn old {o.during:0} deg/s  new {n.during:0} deg/s");
                }
                var o0 = Ride(0.5, 0.0, sign, true); var n0 = Ride(0.5, 0.0, sign, false);
                Console.WriteLine($"BERM let go: turn over the next 0.6 s old {o0.later:0} deg/s  new {n0.later:0} deg/s");
                var nl0 = Ride(0.5, 0.0, sign, false, 0.0);
                Console.WriteLine($"BERM let go, bankLock 0: {nl0.later:0} deg/s");
                var oo = Ride(0.5, -0.3, sign, true); var no = Ride(0.5, -0.3, sign, false);
                Console.WriteLine($"BERM steer out (-0.3): old {oo.later:0} deg/s  new {no.later:0} deg/s");
            }
            SelfSteer();
            Narrow();
            return 0;
        }

        // side slope 10 deg, hands off from straight: bars and how far the travel turned in 2 s, self-steer off / on
        static void SelfSteer()
        {
            foreach (double kmh in new[] { 10.0, 25.0, 40.0 })
            {
                double[] turn = new double[2], bar = new double[2];
                for (int k = 0; k < 2; k++)
                {
                    BikeSim._OLD_SELFSTEER = k == 0;
                    var p = Make(1.0);
                    ((TraceCompare.Host)p.host).g.a = 10.0 / 57.3;
                    double c0 = 0;
                    for (int i = 0; i < 300; i++)
                    {
                        var inp = new RideInput(); inp.set("pad", 1.0);
                        p.v = kmh / 3.6;
                        p.step(1.0 / 120.0, inp);
                        if (i == 59) c0 = p.course;
                    }
                    turn[k] = (p.course - c0) * 57.3; bar[k] = p.self_steer * 57.3;
                }
                Console.WriteLine($"SELFSTEER 10 deg slope {kmh:0} km/h hands off 2 s: turned off {turn[0]:0.0} deg  on {turn[1]:0.0} deg (bars {bar[1]:0.0} deg)");
            }
            BikeSim._OLD_SELFSTEER = false;
        }

        // the 18 deg bank, steer 0.5 then let go: turn in the 0.6 s after, wide trail vs singletrack
        static void Narrow()
        {
            foreach (double hw in new[] { double.NaN, 1.4, 0.9, 0.35 })
            {
                foreach (double sign in new[] { 1.0, -1.0 })
                {
                    var probe = Ride(0.5, 0.5, sign, false);
                    if (probe.bk < 0.05) continue;
                    var r = RideW(0.5, 0.0, sign, hw);
                    var o = RideW(0.5, -0.3, sign, hw);
                    Console.WriteLine($"NARROW half-width {(double.IsNaN(hw) ? "none" : hw.ToString("0.00"))} m: let go {r.later:0} deg/s, steer out {o.later:0} deg/s");
                }
            }
        }

        static (double during, double later, double bk) RideW(double s, double after, double sign, double hw)
        {
            _hw = hw;
            var res = Ride(s, after, sign, false);
            _hw = double.NaN;
            return res;
        }
        static double _hw = double.NaN;
    }
}
