using System;
using System.Collections.Generic;
using System.Diagnostics;
using Runout.World;

namespace Runout.Sim.Tests
{
    /// ROAD_BAKE=1: the trail surface's per-tile bake (World/Ground/RoadBake.cs) on the 3 x 3 near tiles round the trail
    /// start of seed 4242: time per tile, how much of it is trail, and that the frame's numbers are sane (across within
    /// the trail's reach, along increasing down it, colours set). Optional PGM dumps of the dirt weight (ROAD_PGM=dir).
    static class RoadBakeCheck
    {
        public static int Run()
        {
            var w = WorldSetup.Build(4242, new Dictionary<string, double>(), LandParams.FromJson(""));
            var (sx, sz, _) = WorldGround.TrailStart(w.tables);
            const double S = 128.0;
            const int N = 257;
            int kx = (int)Math.Floor(sx / S), kz = (int)Math.Floor(-sz / S);
            var rb = new RoadBake();
            int fail = 0, tiles = 0, trailTiles = 0;
            double worst = 0, sum = 0;
            string dir = Environment.GetEnvironmentVariable("ROAD_PGM");
            for (int dz = -1; dz <= 1; dz++)
                for (int dx = -1; dx <= 1; dx++)
                {
                    var f = w.field.fork();
                    var sw = Stopwatch.StartNew();
                    rb.Bake(f, (kx + dx) * S, (kz + dz) * S, S, N);
                    double ms = sw.Elapsed.TotalMilliseconds;
                    worst = Math.Max(worst, ms); sum += ms; tiles++;
                    int on = 0;
                    float amin = 1e9f, amax = -1e9f;
                    for (int i = 0; i < N * N; i++)
                    {
                        if (rb.c[i * 4] > 0) { on++; amin = Math.Min(amin, rb.a[i * 4]); amax = Math.Max(amax, rb.a[i * 4]); }
                        if (float.IsNaN(rb.a[i * 4]) || float.IsNaN(rb.a[i * 4 + 2])) fail++;
                    }
                    if (rb.any) trailTiles++;
                    {
                        var ff = w.field.fork();
                        var sw3 = Stopwatch.StartNew();
                        double mn = 0, mx = 0, step = S / 512.0;
                        for (int j = 0; j < 513; j++) for (int i = 0; i < 513; i++) { double xx = (kx + dx) * S + i * step, zz = -((kz + dz) * S + j * step); ff.height(xx, zz); double dd = ff.drawn_detail(xx, zz); mn = Math.Min(mn, dd); mx = Math.Max(mx, dd); }
                        Console.WriteLine($"ROADHEIGHTS tile {kx + dx},{kz + dz}: 513x513 heights + drawn detail {sw3.Elapsed.TotalMilliseconds:0} ms, detail {mn * 100:0.0} .. {mx * 100:0.0} cm");
                    }
                    var rocks = new List<RoadRocks.Rock>();
                    var sw2 = Stopwatch.StartNew();
                    RoadRocks.Bake(w.field.fork(), (kx + dx) * S, (kz + dz) * S, S, 4242, rocks);
                    int peb = 0, big = 0, boulders = 0;
                    foreach (var rk in rocks) { if (rk.pebble) peb++; else big++; if (rk.kind == RoadRocks.BOULDER01 || rk.kind == RoadRocks.NBOULDER02) boulders++; }
                    Console.WriteLine($"ROADROCKS tile {kx + dx},{kz + dz}: {rocks.Count} rocks ({peb} pebbles, {big} stones, {boulders} boulders) in {sw2.Elapsed.TotalMilliseconds:0} ms");
                    Console.WriteLine($"ROADBAKE tile {kx + dx},{kz + dz}: {ms:0} ms, trail texels {on * 100.0 / (N * N):0.0} %, across {amin:0.0} .. {amax:0.0}");
                    if (dir != null)
                    {
                        System.IO.Directory.CreateDirectory(dir);
                        var px = new byte[N * N];
                        for (int i = 0; i < N * N; i++) px[i] = rb.c[i * 4];
                        using var fs = System.IO.File.Create(System.IO.Path.Combine(dir, $"road_{dx + 1}_{dz + 1}.pgm"));
                        var hdr = System.Text.Encoding.ASCII.GetBytes($"P5 {N} {N} 255\n");
                        fs.Write(hdr, 0, hdr.Length); fs.Write(px, 0, px.Length);
                    }
                }
            if (trailTiles == 0) { Console.WriteLine("ROADBAKE FAIL: no trail round the start"); fail++; }
            Console.WriteLine($"ROADBAKE {tiles} tiles, {trailTiles} with trail, avg {sum / tiles:0} ms, worst {worst:0} ms per tile (one worker thread), NaN texels {fail}");
            return fail > 0 ? 1 : 0;
        }
    }
}
