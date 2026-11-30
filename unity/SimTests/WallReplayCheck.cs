using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Runout.Config;
using Runout.Levels;
using Runout.World;

namespace Runout.Sim.Tests
{
    /// WALLREPLAY_ONLY=1 WALL_LOG=<ride csv> [WALL_T0=168.0 WALL_T1=169.0 WALL_SEEDS=4242 WALL_BIOME=0 WALL_LAND=start_peak=0.2]:
    /// an F8 ride log replayed on the real world + its wallrides (as WallView builds them): the bike put where the log has it
    /// at T0, then the log's inputs fed step by step; prints the ride beside the log's own numbers.
    static class WallReplayCheck
    {
        sealed class Host : IRideHost
        {
            public IGround g; public BikeSim phys;
            readonly List<double> _a0 = new List<double> { 0.0, Math.PI };
            public IGround terrain => g;
            public ISusp susp => null;
            public object ragdoll => null;
            public object getup_anim => null;
            public List<double> pedal_a0 => _a0;
            public bool has_method(string name) => true;
            public void flash(string text) { Console.WriteLine("    FLASH " + text); }
            public bool msg_idle() => false;
            public bool smash(GdDict c, V3 vel, V3 pos) => false;
            public void rock_chips(GdDict c) { }
            public void burst(V3 pos, long n, long surf, double power) { }
            public void start_crash(string r) { Console.WriteLine("    CRASH " + r); phys.begin_crash(); }
            public void begin_getup() => phys.get_up();
            public void on_style(long points, string text) { }
            public void on_trick(string trick) { }
            public void on_takeoff() { Console.WriteLine("    TAKEOFF"); }
            public void on_landing(double air_time, double impact) { Console.WriteLine($"    LANDING air {air_time:0.00} impact {impact:0.0}"); }
            public void on_bad_landing(double k) { }
            public void ride_fx(double dt, V3 f, double va, bool in_water) { }
            public void log(string text) { }
            public void crashlog_note(string text) { }
            public void crash_body_step(BikeSim s, double dt, RideInput inp) { }
            public long get_ticks_usec() => 0;
            public long get_ticks_msec() => 0;
            public long get_physics_frames() => 0;
        }

        public static int Run()
        {
            var ci = CultureInfo.InvariantCulture;
            long seed = long.Parse(Environment.GetEnvironmentVariable("WALL_SEEDS") ?? "4242");
            int biome = int.Parse(Environment.GetEnvironmentVariable("WALL_BIOME") ?? "0");
            var land = LandParams.Defaults();
            foreach (var kv in (Environment.GetEnvironmentVariable("WALL_LAND") ?? "start_peak=0.2").Split(',', StringSplitOptions.RemoveEmptyEntries)) { var q = kv.Split('='); land[q[0]] = double.Parse(q[1], ci); }
            var world = WorldSetup.Build(seed, new Dictionary<string, double> { ["biome"] = biome }, land);
            var ground = new WorldGround(world.field);
            if (Environment.GetEnvironmentVariable("WALL_ROCKS") is string wr && wr != "")
            {
                // (the game's rocks: RoadRocks' brink stones / boulders as RockDomes, tiles of 128 m in Unity space (z = -sim z) round
                // WALL_ROCKS=simX,simZ, as WorldStreamer bakes them)
                var q = wr.Split(',');
                double sx = double.Parse(q[0], ci), sz = double.Parse(q[1], ci);
                ground.rocks = new RockDomes();
                int kx = (int)Math.Floor(sx / 128.0), kz = (int)Math.Floor(-sz / 128.0), nr = 0;
                for (int ix = kx - 1; ix <= kx + 1; ix++)
                    for (int iz = kz - 1; iz <= kz + 1; iz++)
                    {
                        var rl = new List<RoadRocks.Rock>();
                        RoadRocks.Bake(world.field, ix * 128.0, iz * 128.0, 128.0, seed, rl, world.tables);
                        ground.rocks.SetTile(ix, iz, rl, world.field);
                        nr += rl.Count;
                    }
                Console.WriteLine($"ROCKS {nr} baked, {ground.rocks.Count} domes");
            }
            var walls = new List<WallRide>();
            foreach (var d in world.tables.walls)
            {
                var w = new WallRide(d.x0, d.z0, d.yaw, d.length, d.height, d.faceDeg, d.radius)
                { id = d.kind, y0 = d.y0, grade = d.grade, rampLen = d.rampLen, endDeg = d.endDeg, endHeight = d.endHeight, bermHeight = d.bermHeight, bermShare = d.bermShare };
                w.SetFoot(d.fx, d.fz);
                walls.Add(w);
            }
            if (Environment.GetEnvironmentVariable("WALL_CAST") == "1") ground.wallHeight = (x, z) => { double b = double.NaN; foreach (var w in walls) { if (!w.Near(x, z, 0.5)) continue; double h = w.Height(x, z); if (!double.IsNaN(h) && (double.IsNaN(b) || h > b)) b = h; } return b; };
            if (Environment.GetEnvironmentVariable("WALL_CAST") == "1") ground.wallCast = (o, dir, max) => { RayHit best = new RayHit { hit = false, distance = double.MaxValue }; foreach (var w in walls) { if (!w.Near(o.x, o.z, max + 1.0)) continue; var h = w.Cast(o.x, o.y, o.z, dir.x, dir.y, dir.z, max); if (h.hit && h.distance < best.distance) best = h; } if (!best.hit) best.distance = 0.0; return best; };

            var host = new Host { g = ground };
            var p = new BikeSim(host) { T = new Tune().fill(new RideParams()) };
            foreach (var kv in (Environment.GetEnvironmentVariable("WALL_TUNE") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries)) { var q = kv.Split('='); p.T.v[q[0]] = double.Parse(q[1], ci); }   // (WALL_TUNE=k=v,...: ride values for the sweep)
            host.phys = p;
            var mods = new GdDict(); mods.set("cogs", new List<double> { 10, 11, 12, 14, 16, 20, 24 }); mods["ring_k"] = 1.0;
            mods.set("susp", SuspSetup.resolve(null, SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
            var cfg = new GdDict(); cfg.set("geared", true); cfg.set("mods", mods);
            var ex = new GdDict(); ex["wheelbase"] = 1.2557; ex["wheelRadius"] = 0.374; ex["wheelRadiusRear"] = 0.355; ex["bbToRearAxle"] = 0.4423;
            p.setup(ex, cfg);

            if (Environment.GetEnvironmentVariable("WALL_NOWALL") == "1") world.field.walls = new WallDesc[0];   // (the same bends, plain berms)
            if (Environment.GetEnvironmentVariable("WALL_SWEEP") == "1") return Sweep(world, ground, p, host, ci);
            string logf = Environment.GetEnvironmentVariable("WALL_LOG");
            double t0 = double.Parse(Environment.GetEnvironmentVariable("WALL_T0") ?? "168.0", ci), t1 = double.Parse(Environment.GetEnvironmentVariable("WALL_T1") ?? "169.0", ci);
            var lines = File.ReadAllLines(logf);
            var head = lines[0].Split(',');
            int C(string n) => Array.IndexOf(head, n);
            bool started = false; int step = 0;
            var inp = new RideInput();
            foreach (var ln in lines[1..])
            {
                var c = ln.Split(',');
                double D(string n) { int i = C(n); return i < 0 ? 0 : double.Parse(c[i], ci); }
                double t = D("t");
                if (t < t0) continue;
                if (t > t1) break;
                if (!started)
                {
                    p.reset_at(D("x"), D("z"), D("heading"));
                    p.y = D("y"); p.v = D("v"); p.vy = D("vy"); p.pitch = D("pitch"); p.lean = D("lean"); p.bike_lean = D("bike_lean");
                    p.course = D("course"); p.body_y = D("body_y"); p.body_v = D("body_v");
                    started = true;
                    foreach (var w in world.tables.walls) { w.Geo.Frame(p.x, p.z, out double fa, out double fu); if (Math.Abs(fu) < 10) Console.WriteLine($"  near {w.kind} a {fa:0.0}/{w.length:0.0} u {fu:0.00} y0 {w.y0:0.00} grade {w.grade:0.000}"); }
                }
                inp.v.Clear();
                foreach (var k in new[] { "throttle", "brake", "brake_front", "brake_rear", "steer", "hop", "sprint", "body_fwd", "body_lean", "left_back", "pad" })
                {
                    double val = D("in_" + k);
                    if (k == "hop" || k == "sprint" || k == "pad") inp.set(k, val > 0.5); else inp.set(k, val);
                }
                var swp = System.Diagnostics.Stopwatch.StartNew();
                p.step(1.0 / 120.0, inp);
                double stepMs = swp.Elapsed.TotalMilliseconds;
                if (Environment.GetEnvironmentVariable("WALL_TIME") == "1") { Console.WriteLine($"  STEPMS t {t:0.000} {stepMs:0.00} ms tilt {p.frame_tilt:0.00} air {p.air}"); step++; continue; }
                if (Environment.GetEnvironmentVariable("WALL_DBG") is string wd && wd != "" && t > double.Parse(wd.Split(',')[0], ci) && t < double.Parse(wd.Split(',')[1], ci)) Console.WriteLine($"  D {t:0.000} vy {p.vy:0.00} y {p.y:0.000} tyF {p.dg_tyF:0.0} tyR {p.dg_tyR:0.0} fF {p.dg_fF:0.0} vwF {p.vw_f:0.00} vwR {p.vw_r:0.00} xF {p.dg_xF / p.dg_travel:0.00} xR {p.dg_xR / p.dg_travel:0.00} sqF {p.dg_sqF:0.000} sqR {p.dg_sqR:0.000} botF {p.dg_botF} botR {p.dg_botR} fa {p.front_air} ra {p.rear_air} air {p.air} fuse {p.front_use:0.00} rim {p._rim_hit:0.00} spfx {p.spring_fx:0.00} pitch {p.pitch:0.00} legs {p.body_y - p.y:0.000}");
                if (step % 3 == 0) Console.WriteLine($"  t {t:0.000} sim: y {p.y:0.00} gnd {ground.height(p.x, p.z):0.00} bank {p.bank:0.00} lean {p.bike_lean:0.00} v {p.v:0.0} vy {p.vy:0.0} tilt {p.frame_tilt:0.00} air {p.air} hd {p.heading:0.00} | log: y {D("y"):0.00} v {D("v"):0.0} vy {D("vy"):0.0} tilt {D("frame_tilt"):0.00} air {D("air")} | steer {D("in_steer"):0.00}");
                step++;
            }
            return 0;
        }

        /// every wall of the world ridden into: from the trail 18 m before it, turned `ang` towards it, at `spd`, a pilot
        /// steering for a line `out` m outside the trail's centreline 6 m ahead (up onto the wall berm); per run the
        /// longest flight, the highest point above the trail's centre, the speed's biggest jump in one step, crashes
        static double _tMs, _tMax, _lMs; static int _tN, _lN;
        static int Sweep(WorldSetup.World world, WorldGround ground, BikeSim p, Host host, CultureInfo ci)
        {
            var T = world.tables; int bad = 0;
            foreach (var d in T.walls)
                foreach (double spd in new[] { 8.0, 12.0, 16.0 })
                    foreach (double ang in new[] { 0.0, 15.0, 30.0 })
                        foreach (double lineOut in new[] { 1.0, 2.2 })
                        {
                            p.reset_at(0, 0, 0);
                            double s0 = d.s0 - 18.0;
                            int i0 = Math.Max(0, (int)(s0 / TerrainField.CSTEP));
                            double tx = T.cTX[i0], tz = T.cTZ[i0], a = ang * Math.PI / 180.0;
                            double dx = Math.Cos(a) * tx + Math.Sin(a) * d.side * -tz, dz = Math.Cos(a) * tz + Math.Sin(a) * d.side * tx;
                            p.reset_at(T.cX[i0], T.cZ[i0], Math.Atan2(-dz, dx));
                            p.v = spd;
                            var inp = new RideInput();
                            double airMax = 0, air = 0, top = -99, jump = 0, vPrev = p.v; bool crash = false;
                            for (int k = 0; k < 120 * 5; k++)
                            {
                                int bi = 0; double bd = double.MaxValue;
                                for (int q = Math.Max(0, i0 - 5); q < Math.Min(T.cX.Length, i0 + 40); q++) { double ex = T.cX[q] - p.x, ez = T.cZ[q] - p.z, d2 = ex * ex + ez * ez; if (d2 < bd) { bd = d2; bi = q; } }
                                int ti = Math.Min(T.cX.Length - 1, bi + 3);
                                double px = T.cX[ti] + d.side * lineOut * -T.cTZ[ti], pz = T.cZ[ti] + d.side * lineOut * T.cTX[ti];
                                double want = Math.Atan2(-(pz - p.z), px - p.x);
                                double err = Math.Atan2(Math.Sin(want - p.heading), Math.Cos(want - p.heading));
                                inp.v.Clear();
                                inp.set("steer", Math.Clamp(err * 2.5, -1.0, 1.0));
                                inp.set("throttle", p.v < spd ? 0.6 : 0.0);
                                var swq = System.Diagnostics.Stopwatch.StartNew();
                                p.step(1.0 / 120.0, inp);
                                double ms = swq.Elapsed.TotalMilliseconds;
                                if (p.frame_tilt > 0) { _tMs += ms; _tN++; _tMax = Math.Max(_tMax, ms); } else { _lMs += ms; _lN++; }
                                if (p.crash_on) { crash = true; break; }
                                if (p.air) { air += 1.0 / 120.0; airMax = Math.Max(airMax, air); } else air = 0;
                                double cy = world.field.height(T.cX[bi], T.cZ[bi]);
                                top = Math.Max(top, p.y - cy);
                                jump = Math.Max(jump, Math.Abs(p.v) - Math.Abs(vPrev));
                                vPrev = p.v;
                                if (bi * TerrainField.CSTEP > d.s1 + 15) break;
                            }
                            bool flag = crash || airMax > 0.35 || jump > 1.0;
                            if (flag) bad++;
                            Console.WriteLine($"  {d.kind} s{d.s0:0} v {spd:0} ang {ang:0} out {lineOut:0.0}: air max {airMax:0.00} s, top {top:0.00} m, speed jump {jump:0.00}, crash {crash}{(flag ? "  <--" : "")}");
                        }
            Console.WriteLine($"WALLSWEEP {bad} flagged");
            Console.WriteLine($"STEPTIME tilted {_tN} steps avg {_tMs / Math.Max(1, _tN):0.000} ms max {_tMax:0.00}  | level {_lN} avg {_lMs / Math.Max(1, _lN):0.000} ms");
            return 0;
        }
    }
}
