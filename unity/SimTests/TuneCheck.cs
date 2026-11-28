using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Runout.Config;

namespace Runout.Sim.Tests
{
    /// TUNE_CHECK=1: the Unity tuning panel recomputes the ride's values from the player's sliders (base.*) and the
    /// bike's multipliers (mult.*) in Config/Rides/dh.ride.txt. Rebuilt that way they must equal what Godot rides (tune.*).
    static class TuneCheck
    {
        public static int Run()
        {
            string path = Path.Combine(AppContext.BaseDirectory, "../../../../Assets/Runout/Config/Rides/dh.ride.txt");
            var b = new Dictionary<string, double>(); var m = new Dictionary<string, double>(); var eff = new Dictionary<string, double>();
            foreach (var line in File.ReadAllLines(path))
            {
                int eq = line.IndexOf('=');
                if (eq <= 0 || !double.TryParse(line.Substring(eq + 1), NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) continue;
                string k = line.Substring(0, eq);
                if (k.StartsWith("base.")) b[k.Substring(5)] = v;
                else if (k.StartsWith("mult.")) m[k.Substring(5)] = v;
                else if (k.StartsWith("tune.")) eff[k.Substring(5)] = v;
            }
            var t = new Tune();
            t.ride = m;
            t.apply_values(b);
            int bad = 0; double worst = 0;
            foreach (var kv in eff)
            {
                double got = t.get(kv.Key, double.NaN);
                double err = Math.Abs(got - kv.Value) / Math.Max(1e-9, Math.Abs(kv.Value));
                if (double.IsNaN(got) || err > 1e-9) { if (bad++ < 15) Console.WriteLine($"TUNECHECK {kv.Key}: unity {got} godot {kv.Value}"); }
                worst = Math.Max(worst, double.IsNaN(err) ? 1 : err);
            }
            Console.WriteLine($"TUNECHECK {eff.Count} values, {b.Count} sliders, {m.Count} multipliers: {bad} differ (worst rel {worst:E2})");
            return bad;
        }
    }
}
