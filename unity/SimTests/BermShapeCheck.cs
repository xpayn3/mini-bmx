using System;
using System.Text;
using Runout.World;

namespace Runout.Sim.Tests
{
    /// BERMSEC_ONLY=1 [BERM_SEED=4242 BERM_N=6]: the strongest berms of a world's trail as numbers: the bank along the
    /// bend, the cross-section at the apex (height every 0.25 m from the inside to past the rim) and its face angle.
    static class BermShapeCheck
    {
        public static int Run()
        {
            long seed = long.Parse(Environment.GetEnvironmentVariable("BERM_SEED") ?? "4242");
            int count = int.Parse(Environment.GetEnvironmentVariable("BERM_N") ?? "6");
            var w = WorldSetup.Build(seed, new System.Collections.Generic.Dictionary<string, double> { ["biome"] = 1 });
            var T = w.tables; var f = w.field; int n = T.cX.Length;
            var pick = new System.Collections.Generic.List<int>();
            var peaks = new System.Collections.Generic.List<int>();
            for (int i = 20; i < n - 20; i++)
            {
                double b = Math.Abs(T.cBT[i]); if (b < 0.2) continue;
                bool pk = true; for (int k = -10; k <= 10 && pk; k++) if (k != 0 && Math.Abs(T.cBT[i + k]) > b) pk = false;
                if (pk) peaks.Add(i);
            }
            peaks.Sort((a, b) => Math.Abs(T.cBT[b]).CompareTo(Math.Abs(T.cBT[a])));
            foreach (int i in peaks) { bool far = true; foreach (int j in pick) if (Math.Abs(i - j) < 20) far = false; if (far) pick.Add(i); if (pick.Count >= count) break; }
            foreach (int i in pick)
            {
                double tx = T.cTX[i], tz = T.cTZ[i], ax = -tz, az = tx;
                if (f.height(T.cX[i] - ax * 3, T.cZ[i] - az * 3) > f.height(T.cX[i] + ax * 3, T.cZ[i] + az * 3)) { ax = -ax; az = -az; }
                var sb = new StringBuilder();
                for (int k = -24; k <= 24; k += 3) sb.Append($"{Math.Abs(T.cBT[Math.Clamp(i + k, 0, n - 1)]) * 57.3:0} ");
                Console.WriteLine($"BERM s={i * 2} kind {T.cKD[i]} hw {T.cW[i]:0.00} R {1 / Math.Max(1e-4, Math.Abs(T.cKAP[i])):0} VA {w.course.VA[i] * 3.6:0} km/h bank(deg, every 6 m -48..+48): {sb}");
                foreach (int k in new[] { -12, -6, 0 })
                {
                    int j = Math.Clamp(i + k, 0, n - 1);
                    double cx = T.cX[j], cz = T.cZ[j], c0 = f.height(cx, cz);
                    double bx = -T.cTZ[j], bz = T.cTX[j]; if (bx * ax + bz * az < 0) { bx = -bx; bz = -bz; }
                    var s = new StringBuilder(); var a = new StringBuilder(); double prev = double.NaN;
                    for (double o = -2.5; o <= 7.0; o += 0.5)
                    {
                        double h = f.height(cx + bx * o, cz + bz * o) - c0;
                        s.Append($"{h,5:0.00}");
                        if (!double.IsNaN(prev)) a.Append($"{Math.Atan2(h - prev, 0.5) * 57.3,4:0}");
                        prev = h;
                    }
                    Console.WriteLine($"   {k * 2,4} m  h(-2.5..7 /0.5): {s}");
                    Console.WriteLine($"           deg:                {a}");
                    if (k == 0)
                    {
                        var g = new StringBuilder();
                        for (double o = -2.5; o <= 7.0; o += 0.5) g.Append($"{f.height(cx + bx * o, cz + bz * o) - f.berm(cx + bx * o, cz + bz * o) - c0,5:0.00}");
                        Console.WriteLine($"     land under it: {g}");
                    }
                }
            }
            return 0;
        }
    }
}
