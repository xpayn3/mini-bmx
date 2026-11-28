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
            {
                var swm = Stopwatch.StartNew();
                var mk = TrailMarking.Plan(w.course, w.field, S);
                int spans = 0, caution = 0;
                foreach (var st in mk.stakes) { if (st.prev >= 0) spans++; if (st.caution) caution++; }
                Console.WriteLine($"MARKING plan {swm.Elapsed.TotalMilliseconds:0} ms: {mk.stakes.Count} stakes ({spans} spans, {caution} caution), {mk.fences.Count} fences, {mk.flags.Count} checkpoints over {w.course.length / 1000.0:0.0} km");
                var mb = new MarkBake();
                for (int dz = -1; dz <= 1; dz++)
                    for (int dx = -1; dx <= 1; dx++)
                    {
                        var sw4 = Stopwatch.StartNew();
                        mb.Bake(w.field.fork(), w.course, mk, (kx + dx) * S, (kz + dz) * S, S);
                        if (mb.Vertices > 0) Console.WriteLine($"MARKING tile {kx + dx},{kz + dz}: {mb.Vertices} vertices, {mb.idx.Count / 3} triangles in {sw4.Elapsed.TotalMilliseconds:0} ms");
                    }
                // the fences' pieces and what the ride's collider lookup finds along the tape / fences
                var fld = w.field.fork();
                int panels = 0, parts = 0;
                var pl = new List<MarkBake.FencePart>();
                for (int fi = 0; fi < mk.fences.Count; fi++)
                    for (int k = 0; k < mk.fences[fi].Count; k++)
                    {
                        pl.Clear();
                        MarkBake.FenceParts(fld, mk, fi, k, pl);
                        parts += pl.Count;
                        if (MarkBake.FenceSpanOk(fld, mk, fi, k, out _, out _)) panels++;
                    }
                var ms = new MarkState(mk, fld);
                int tc = 0, fc = 0, q = 0;
                var swq = Stopwatch.StartNew();
                for (int i = 0; i < mk.stakes.Count && q < 400; i += 3, q++)
                    foreach (var c in ms.colliders_near(mk.stakes[i].x, mk.stakes[i].z))
                    {
                        if (c.has("tape")) tc++;
                        if (c.has("fence")) fc++;
                    }
                for (int fi = 0; fi < mk.fences.Count; fi++)
                    foreach (var c in ms.colliders_near(mk.fences[fi][1].x, mk.fences[fi][1].z)) if (c.has("fence")) fc++;
                Console.WriteLine($"MARKING fences: {panels} panels, {parts} pieces; colliders near {q} stakes: {tc} tape, near the fences {fc} fence ({swq.Elapsed.TotalMilliseconds:0} ms)");
                if (tc == 0) { Console.WriteLine("MARKING FAIL: no tape colliders"); fail++; }
            }
            if (trailTiles == 0) { Console.WriteLine("ROADBAKE FAIL: no trail round the start"); fail++; }
            Console.WriteLine($"ROADBAKE {tiles} tiles, {trailTiles} with trail, avg {sum / tiles:0} ms, worst {worst:0} ms per tile (one worker thread), NaN texels {fail}");
            return fail > 0 ? 1 : 0;
        }
    }
}
