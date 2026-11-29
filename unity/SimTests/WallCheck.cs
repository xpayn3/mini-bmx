using System;
using Runout.World;

namespace Runout.Sim.Tests
{
    /// WALLS_ONLY=1 [WALL_SEEDS=4242,5,12]: the plank wallrides WorldSetup.BuildWalls puts on the trail, per seed: where,
    /// which kind, radius / length, the ground under the transition vs the foot line, berm gone on that side.
    static class WallCheck
    {
        public static int Run()
        {
            string seeds = Environment.GetEnvironmentVariable("WALL_SEEDS") ?? "4242,5,12,2,31";
            int total = 0;
            foreach (var ss in seeds.Split(','))
            {
                long seed = long.Parse(ss);
                int biome = int.Parse(Environment.GetEnvironmentVariable("WALL_BIOME") ?? "1");
                var land = Runout.World.LandParams.Defaults();
                foreach (var kv in (Environment.GetEnvironmentVariable("WALL_LAND") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)) { var q = kv.Split('='); land[q[0]] = double.Parse(q[1], System.Globalization.CultureInfo.InvariantCulture); }
                var w = WorldSetup.Build(seed, new System.Collections.Generic.Dictionary<string, double> { ["biome"] = biome }, land);
                var f = w.field;
                Console.WriteLine($"WALLS seed {seed}: {w.tables.walls.Count} over {w.course.length:0} m");
                foreach (var d in w.tables.walls)
                {
                    var g = d.Geo;
                    g.Point(d.length * 0.5, d.radius, out double mx, out double mz);
                    double yf = d.y0 + d.grade * d.length * 0.5;
                    f.query(mx, mz);
                    double berm = f.berm(mx, mz);
                    // the ground across the wall's middle: from the trail through the dirt berm to behind it
                    var sec = new System.Text.StringBuilder();
                    for (double u = 3.0; u >= -3.0; u -= 0.5) { g.Point(d.length * 0.5, u, out double px, out double pz); sec.Append($"{f.height(px, pz) - yf,6:0.00}"); }
                    // along the foot line's start: the berm's end fading in
                    var alo = new System.Text.StringBuilder();
                    for (double a = -3.0; a <= 3.0; a += 1.0) { g.Point(a, 0.6, out double px, out double pz); alo.Append($"{f.height(px, pz) - d.y0,6:0.00}"); }
                    Console.WriteLine($"  {d.kind} s {d.s0:0}..{d.s1:0} at {d.x0:0},{d.z0:0} len {d.length:0.0} grade {d.grade:0.000} side {d.side} | trail-meet {f.height(mx, mz) - yf:+0.00;-0.00} berm {berm:0.00} mask {f.wall_mask(mx, mz)}");
                    Console.WriteLine($"     across the middle u 3..-3: {sec}");
                    Console.WriteLine($"     at its start a -3..3 (u 0.6): {alo}");
                    total++;
                    var at = Environment.GetEnvironmentVariable("WALL_AT");
                    if (at != null)
                    {
                        var q = at.Split(','); double qx = double.Parse(q[0], System.Globalization.CultureInfo.InvariantCulture), qz = double.Parse(q[1], System.Globalization.CultureInfo.InvariantCulture);
                        g.Frame(qx, qz, out double fa, out double fu);
                        if (Math.Abs(fu) < 8 && fa > -5 && fa < d.length + 5) Console.WriteLine($"     AT {at}: a {fa:0.0} of {d.length:0.0}, u {fu:0.00}, wall height there {g.HeightAt(Math.Max(0, Math.Min(d.length, fa))):0.00}, y0 {d.y0:0.00}");
                    }
                }
            }
            Console.WriteLine($"WALLS total {total}");
            return total > 0 ? 0 : 1;
        }
    }
}
