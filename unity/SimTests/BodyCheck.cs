using System.Linq;
using System;
using System.Collections.Generic;
using Runout.Config;
using Runout.Levels;

namespace Runout.Sim.Tests
{
    /// The 3D rigid-body ride (BikeSim.Body.cs) against real physics, headless: it must stay up riding straight, lose speed
    /// only to rolling and air, gain it down a slope at g sin(slope), lean into a steady turn at atan(v^2 / g R), stop in
    /// the distance the grip allows, land a drop and ride on, ride a wallride, and never go NaN under random input.
    /// BODY lines; BODY_DETAIL=1 prints every 0.25 s. BODY_ONLY=1 runs only these.
    static class BodyCheck
    {
        sealed class Ground : IGround
        {
            public Func<double, double, double> land = (x, z) => 0.0;
            public readonly List<WallRide> walls = new List<WallRide>();
            public long surf = 1;
            public double height(double x, double z) => land(x, z);
            public double deck_height(double x, double z) => land(x, z);
            public double top_height(double x, double z) => land(x, z);
            public double land_height(double x, double z) => land(x, z);
            public long surface(double x, double z) => surf;
            public double jump_mask(double x, double z) => 0.0;
            public List<GdDict> colliders_near(double x, double z) => new List<GdDict>();
            public RayHit cast(V3 o, V3 d, double max)
            {
                RayHit best = new RayHit { hit = false, distance = double.MaxValue };
                foreach (var w in walls)
                {
                    if (!w.Near(o.x, o.z, max + 1.0)) continue;
                    var h = w.Cast(o.x, o.y, o.z, d.x, d.y, d.z, max);
                    if (h.hit && h.distance < best.distance) best = h;
                }
                return best;
            }
        }

        sealed class Host : IRideHost
        {
            public Ground g = new Ground();
            public BikeSim phys;
            readonly List<double> _a0 = new List<double> { 0.0, Math.PI };
            public IGround terrain => g;
            public ISusp susp => null;
            public object ragdoll => null;
            public object getup_anim => null;
            public List<double> pedal_a0 => _a0;
            public bool has_method(string name) => true;
            public void flash(string text) { }
            public bool msg_idle() => false;
            public bool smash(GdDict c, V3 vel, V3 pos) => false;
            public void rock_chips(GdDict c) { }
            public void burst(V3 pos, long n, long surf, double power) { }
            public void start_crash(string r) { phys.begin_crash(); }
            public void begin_getup() => phys.get_up();
            public void on_style(long points, string text) { }
            public void on_trick(string trick) { }
            public void on_takeoff() { }
            public void on_landing(double air_time, double impact) { }
            public void on_bad_landing(double k) { }
            public void ride_fx(double dt, V3 f, double va, bool in_water) { }
            public void log(string text) { if (Environment.GetEnvironmentVariable("BODY_LOG") == "1") Console.WriteLine("  LOG " + text); }
            public void crashlog_note(string text) { }
            public void crash_body_step(BikeSim s, double dt, RideInput inp) { }
            public long get_ticks_usec() => 0;
            public long get_ticks_msec() => 0;
            public long get_physics_frames() => 0;
        }

        static readonly bool Detail = Environment.GetEnvironmentVariable("BODY_DETAIL") == "1";
        static readonly int DetailEvery = int.TryParse(Environment.GetEnvironmentVariable("BODY_EVERY"), out var de) ? de : 30;

        static (BikeSim p, Host h) Make(Func<double, double, double> land = null)
        {
            var h = new Host();
            if (land != null) h.g.land = land;
            var p = new BikeSim(h) { T = new Tune().fill(new RideParams()) };
            h.phys = p;
            var mods = new GdDict(); mods.set("cogs", new List<double> { 11, 12, 14, 16, 18, 21, 24 }); mods["ring_k"] = 1.0;
            mods.set("susp", SuspSetup.resolve(null, SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
            var cfg = new GdDict(); cfg.set("geared", true); cfg.set("mods", mods);
            var ex = new GdDict(); ex["wheelbase"] = 1.2557; ex["wheelRadius"] = 0.374; ex["wheelRadiusRear"] = 0.355; ex["bbToRearAxle"] = 0.4423;
            p.setup(ex, cfg);
            p.body_mode = true;
            return (p, h);
        }

        static void Place(BikeSim p, double x, double z, double heading, double v, double yAbove = 0.0)
        {
            p.reset_at(x, z, heading);
            p.y = p.host.terrain.land_height(x, z) + yAbove;
            p.pitch = 0.0; p.bike_lean = 0.0;
            p.v = v;
            p.body_reset();
        }

        sealed class Track
        {
            public bool nan; public double leanMax, x0, z0, dist, vEnd, yawRate, leanAvg, decel; public int n;
            public string err;
        }

        static Track Run(BikeSim p, string name, double secs, Func<double, RideInput> input, Action<double, BikeSim, Track> each = null)
        {
            var tr = new Track { x0 = p.x, z0 = p.z };
            double dt = 1.0 / 120.0;
            try
            {
                for (int i = 0; i < (int)(secs * 120); i++)
                {
                    double t = i * dt;
                    p.step(dt, input(t));
                    if (double.IsNaN(p.x) || double.IsNaN(p.y) || double.IsNaN(p.z) || double.IsNaN(p.v) || double.IsNaN(p.bike_lean) || double.IsInfinity(p.x)) { tr.nan = true; break; }
                    tr.leanMax = Math.Max(tr.leanMax, Math.Abs(p.lean));
                    each?.Invoke(t, p, tr);
                    if (Detail && i % DetailEvery == 0)
                        Console.WriteLine($"  {name} t={t:0.00} pos=({p.x:0.00},{p.y:0.00},{p.z:0.00}) v={p.v:0.00} vy={p.vy:0.00} hd={p.heading * 57.3:0.0} pitch={p.pitch * 57.3:0.0} lean={p.bike_lean * 57.3:0.0} steer={p.steer * 57.3:0.0}/{p.body_steer * 57.3:0.0}/{p.body_steer_target * 57.3:0.0} air={p.air} Nf={p.body_n_f:0} Nr={p.body_n_r:0} sf={p.body_susp_f:0.00} sr={p.body_susp_r:0.00} err={p.body_lean_err * 57.3:0.0} grip={p.body_grip_f:0.00}/{p.body_grip_r:0.00} by={p.body_y:0.00} bv={p.body_v:0.00}");
                }
            }
            catch (Exception e) { tr.nan = true; tr.err = e.GetType().Name + ": " + e.Message + " @ " + e.StackTrace?.Split('\n')[0]; }
            tr.dist = Math.Sqrt((p.x - tr.x0) * (p.x - tr.x0) + (p.z - tr.z0) * (p.z - tr.z0));
            tr.vEnd = p.v;
            return tr;
        }

        static RideInput In(double throttle = 0, double steer = 0, double brake = 0, double bf = 0, double br = 0)
        {
            var i = new RideInput();
            i.set("throttle", throttle); i.set("steer", steer); i.set("brake", brake);
            if (bf > 0) i.set("brake_front", bf);
            if (br > 0) i.set("brake_rear", br);
            return i;
        }

        /// FEEL=1: the old height-field ride vs the 3D one on the same inputs: a step of the steer at a held speed (time to
        /// 63 % of the yaw rate and the lean, the turn's radius and lean), then a swap to the other side (time for the yaw to
        /// come round to 63 % the other way). FEEL lines, old | new.
        static void Feel()
        {
            foreach (double v0 in new[] { 3.0, 6.0, 10.0, 15.0 })
                foreach (double st in new[] { 0.5, 1.0 })
                {
                    string line = $"FEEL v {v0,4:0} steer {st:0.0} ";
                    foreach (bool body in new[] { false, true })
                    {
                        var (p, h) = Make();
                        p.body_mode = body;
                        Place(p, 0, 0, 0, v0);
                        double dt = 1.0 / 120.0, hdPrev = p.heading, yr = 0;
                        var yaw = new List<double>(); var lean = new List<double>(); var spd = new List<double>();
                        bool fell = false;
                        for (int i = 0; i < 120 * 7; i++)
                        {
                            double t = i * dt;
                            double vNow = body ? p.body_speed : p.v;
                            double s = t < 0.5 ? 0 : (t < 4.0 ? st : -st);
                            var inp = In(throttle: vNow < v0 ? Math.Min(1, (v0 - vNow) * 2) : 0, steer: s, brake: vNow > v0 + 0.3 ? 0.3 : 0);
                            p.step(dt, inp);
                            double d = p.heading - hdPrev; while (d > Math.PI) d -= 2 * Math.PI; while (d < -Math.PI) d += 2 * Math.PI;
                            hdPrev = p.heading;
                            yr += (d / dt - yr) * 0.25;
                            yaw.Add(yr); lean.Add(p.bike_lean); spd.Add(vNow);
                            if (Detail && body && v0 == double.Parse(Environment.GetEnvironmentVariable("FEEL_V") ?? "-1") && st == 1.0 && i % DetailEvery == 0)
                                Console.WriteLine($"  F t={t:0.00} v={vNow:0.0} lean={p.bike_lean * 57.3:0.0} under={p.counter * 57.3:0.0} steer={p.body_steer * 57.3:0.0}/{p.body_steer_target * 57.3:0.0} err={p.body_lean_err * 57.3:0.0} yaw={yr:0.00} grip={p.body_grip_f:0.00}/{p.body_grip_r:0.00}");
                            if (p.crash_on) { fell = true; break; }
                        }
                        if (fell || yaw.Count < 120 * 7) { line += $"| {(body ? "NEW" : "OLD")} FELL at {yaw.Count * dt:0.0} s "; continue; }
                        int i0 = 60, iS = 480;
                        double yF = yaw[iS - 12], lF = lean[iS - 12];
                        double T(List<double> a, int from, double target)
                        {
                            for (int k = from; k < a.Count; k++) if (Math.Abs(a[k]) >= 0.63 * Math.Abs(target) && Math.Sign(a[k]) == Math.Sign(target)) return (k - from) * dt;
                            return 9;
                        }
                        double tY = T(yaw, i0, yF), tL = T(lean, i0, lF), tSw = T(yaw, iS, -yF);
                        double vv = spd[iS - 12];
                        double R = Math.Abs(yF) > 1e-3 ? vv / Math.Abs(yF) : 999;
                        line += $"| {(body ? "NEW" : "OLD")} yaw63 {tY:0.00}s lean63 {tL:0.00}s R {R,5:0.0}m lean {lF * 57.3,5:0} swap {tSw:0.00}s v {vv:0.0} ";
                    }
                    Console.WriteLine(line);
                }
        }

        /// LAND=1: the 3D ride over the Playground's real jumps (tables, gaps, drops, hops) hands off at a few speeds: per
        /// landing the worst one-step jolts (pitch rate, vertical speed), how often a tyre's contact flickers, the end.
        static void Land()
        {
            var c = new Runout.Levels.PlaygroundCourse();
            string only = Environment.GetEnvironmentVariable("LAND_FEAT");
            foreach (var ln in c.lanes)
                foreach (var f in ln.feats)
                {
                    if (!(f.jump || f.lip >= 0) || f.kind != null) continue;
                    if (only != null && !f.id.Contains(only)) continue;
                    string line = $"LANDQ {f.id,-14}";
                    foreach (double v0 in new[] { 6.0, 8.0, 10.0, 12.0 })
                    {
                        var (p, h) = Make((x, z) => c.height_rocks(x, z));
                        double x0 = Runout.Levels.PlaygroundCourse.X0 + f.u0 - 20.0;
                        Place(p, x0, ln.z, 0.0, v0);
                        double dt = 1.0 / 120.0, pr0 = 0, vy0 = 0; bool init = false, wasAir = false;
                        double worstPr = 0, worstVy = 0; int flick = 0; bool cf0 = true, cr0 = true; double tLand = -1, airT = 0;
                        string end = "ok";
                        for (int i = 0; i < 120 * 8; i++)
                        {
                            double t = i * dt;
                            double u = p.x - Runout.Levels.PlaygroundCourse.X0;
                            double vNow = p.body_speed;
                            bool before = u < (f.lip >= 0 ? f.lip : f.u0) - 1.0;
                            var inp = In(throttle: before && vNow < v0 ? Math.Min(1, (v0 - vNow) * 2) : 0);
                            p.step(dt, inp);
                            if (p.crash_on || p.crash_pending != "") { end = "CRASH"; break; }
                            if (double.IsNaN(p.x)) { end = "NAN"; break; }
                            if (p.air) { wasAir = true; airT += dt; }
                            if (wasAir && !p.air && tLand < 0 && airT > 0.15) tLand = t;
                            if (init && tLand >= 0 && t - tLand < 1.0)
                            {
                                worstPr = Math.Max(worstPr, Math.Abs(p.pitch_v - pr0));
                                worstVy = Math.Max(worstVy, Math.Abs(p.vy - vy0));
                                if (p.c_f != cf0) flick++;
                                if (p.c_r != cr0) flick++;
                            }
                            pr0 = p.pitch_v; vy0 = p.vy; cf0 = p.c_f; cr0 = p.c_r; init = true;
                            if (p.x - Runout.Levels.PlaygroundCourse.X0 > f.u1 + 8.0) break;
                        }
                        line += $" | {v0:0}m/s air {airT:0.00} dPr {worstPr:0.00} dVy {worstVy:0.00} flick {flick} {end}";
                    }
                    Console.WriteLine(line);
                }
        }

        /// KEYLEAN=1: the height-field ride over dtable_43 at 43 km/h, the body-lean key held 0.7 s in the air: lean per 0.02 s
        static void KeyLean()
        {
            var c = new Runout.Levels.PlaygroundCourse();
            Runout.Levels.Feature f = null; Runout.Levels.Lane lane = null;
            foreach (var ln in c.lanes) foreach (var ff in ln.feats) if (ff.id == "dtable_43") { f = ff; lane = ln; }
            var (p, h) = Make((x, z) => c.height_rocks(x, z));
            p.body_mode = false;
            p.reset_at(Runout.Levels.PlaygroundCourse.X0 + f.u0 - 22.0, lane.z, 0.0);
            p.y = c.height_rocks(p.x, p.z);
            p.v = 43 / 3.6;
            double dt = 1.0 / 120.0, airT = 0;
            for (int i = 0; i < 120 * 5; i++)
            {
                var inp = In(throttle: !p.air && airT == 0 && p.v < 43 / 3.6 ? 1 : 0);
                double kh = double.Parse(Environment.GetEnvironmentVariable("KL_HOLD") ?? "0.7", System.Globalization.CultureInfo.InvariantCulture); bool ks = Environment.GetEnvironmentVariable("KL_STEER") == "1";
                if (p.air) { airT += dt; if (airT > 0.1 && airT < 0.1 + kh) { if (ks) inp.set("steer", 1.0); else inp.set("body_lean", 0.75); } }
                p.step(dt, inp);
                if (i % 2 == 0 && (p.air || airT > 0 || i > 120 * 5 - 300)) Console.WriteLine($"KL t={airT:0.00} air={p.air} lean={p.lean * 57.3:0.0} bike={p.bike_lean * 57.3:0.0} lt={p._land_t:0.00} tw={p.air_tw * 57.3:0} slip={p.slip * 57.3:0} lv={p.lean_v:0.00} yh={p.y - c.height_rocks(p.x, p.z):0.00} vy={p.vy:0.00} v={p.v:0.0} course={p.course:0.00} hd={p.heading:0.00}");
                if (airT > 0 && !p.air && airT > 0.3) { Console.WriteLine($"KL landed lean={p.lean * 57.3:0.0} crash={p.crash_on}"); break; }
            }
        }

        /// WALLOLD=1: the height-field ride (wall mode, BikeSim.WallMode.cs) onto a Playground wallride (9 m long, 3 m, 80 deg,
        /// 1.6 m curved foot) at angles x speeds, hands off / steering away near the top. WALLRUN lines; WALL_DETAIL=1 per 0.1 s
        static void WallOld()
        {
            bool det = Environment.GetEnvironmentVariable("WALL_DETAIL") == "1";
            foreach (int steerMode in new[] { 0, 1 })
                foreach (double ang in (Environment.GetEnvironmentVariable("WALL_ANGS") ?? "10,20,30").Split(",").Select(q => double.Parse(q, System.Globalization.CultureInfo.InvariantCulture)))
                    foreach (double sp0 in new[] { 5.0, 7.0, 9.0 })
                    {
                        var (p, h) = Make();
                        p.body_mode = false;
                        bool berm = Environment.GetEnvironmentVariable("WALL_KIND") == "berm";
                        var w = berm ? new WallRide(0, 0, 0, 16.0, 2.6, 78.0, 2.0) { planRadius = 9.0, rampLen = 5.0, endDeg = 18.0, endHeight = 0.3 }
                                     : new WallRide(0, 0, 0, 9.0, 3.4, 84.0, 2.4) { rampLen = 1.0, endDeg = 70.0, endHeight = 3.0 };
                        h.g.walls.Add(w);
                        h.g.land = (x, z) => { double wh = w.Height(x, z); return double.IsNaN(wh) ? 0.0 : Math.Max(0.0, wh); };
                        double a = ang * Math.PI / 180.0;
                        double ta = berm ? 1.5 : w.length * 0.35;
                        w.At(ta, w.radius, 0, out double tx, out _, out double tz);
                        w.DirAt(ta, out double ax, out double az); w.OutAt(ta, out double ox, out double oz);
                        double dx = Math.Cos(a) * ax - Math.Sin(a) * ox, dz = Math.Cos(a) * az - Math.Sin(a) * oz;
                        p.reset_at(tx - dx * 8, tz - dz * 8, Math.Atan2(-dz, dx));
                        p.y = 0; p.v = sp0;
                        double onT = 0, top = 0, along0 = double.NaN, along1 = 0; string exitHow = "-"; bool crashed = false; string crashWhy = "";
                        double dt = 1.0 / 120.0; bool was = false;
                        for (int i = 0; i < 120 * 5; i++)
                        {
                            double st = 0;
                            bool onw = (!p.air && p.y > 0.15 && !double.IsNaN(w.Height(p.x, p.z)));
                            if (steerMode == 1 && onw && onT > (Environment.GetEnvironmentVariable("WALL_STEER_T") is string _wt && _wt != "" ? double.Parse(_wt, System.Globalization.CultureInfo.InvariantCulture) : 0.25)) st = Environment.GetEnvironmentVariable("WALL_STEER") is string _ws && _ws != "" ? double.Parse(_ws, System.Globalization.CultureInfo.InvariantCulture) : 1.0;   // (steer away from the wall: left, the riding side is -z... it turns back down)
                            var inp = In(throttle: !was && p.v < sp0 ? 1 : 0, steer: st);
                            p.step(dt, inp);
                            onw = (!p.air && p.y > 0.15 && !double.IsNaN(w.Height(p.x, p.z)));
                            if (onw) { onT += dt; top = Math.Max(top, p.y); w.Frame(p.x, p.z, out double aa, out _); if (double.IsNaN(along0)) along0 = aa; along1 = aa; was = true; }
                            if (was && !onw && exitHow == "-") exitHow = p.air ? "air" : "ground";
                            if (p.crash_on || p.crash_pending != "") { crashed = true; crashWhy = p.crash_pending; }
                            if (det && i % 12 == 0 && (onw || (was && i % 24 == 0)))
                                Console.WriteLine($"  W t={i * dt:0.00} air={p.air} pos=({p.x:0.00},{p.y:0.00},{p.z:0.00}) v={p.v:0.0} vy={p.vy:0.0} hd={p.heading * 57.3:0} pitch={p.pitch * 57.3:0} lean={p.bike_lean * 57.3:0} tilt={p.frame_tilt * 57.3:0} bank={p.bank * 57.3:0}");
                            if (crashed) break;
                        }
                        w.Frame(p.x, p.z, out double endA, out _);
                        Console.WriteLine($"WALLRUN {(steerMode == 1 ? "steer" : "hands"),-5} {ang,2:0} deg {sp0:0} m/s: on {onT:0.00} s top {top:0.00} m along {along1 - along0:0.0} m exit {exitHow} crash {crashed} {crashWhy} end v {p.v:0.0} endA {endA:0.0}");
                    }
        }

        static void FlatScan()
        {
            var c = new Runout.Levels.PlaygroundCourse();
            foreach (var ln in c.lanes) Console.WriteLine($"LANE {ln.id} z={ln.z} band={ln.band}");
            // candidate 30 x 24 m patches: all heights 0
            for (double z0 = -320; z0 <= 200; z0 += 8)
                for (double x0 = -40; x0 <= 120; x0 += 10)
                {
                    bool flat = true;
                    for (double dx = 0; dx <= 30 && flat; dx += 1) for (double dz = 0; dz <= 24 && flat; dz += 1) if (Math.Abs(c.height_rocks(x0 + dx, z0 + dz)) > 0.01) flat = false;
                    if (flat) Console.WriteLine($"FLAT x={x0} z={z0}");
                }
        }

        public static int Run()
        {
            if (Environment.GetEnvironmentVariable("FLATSCAN") == "1") { FlatScan(); return 0; }
            if (Environment.GetEnvironmentVariable("WALLOLD") == "1") { WallOld(); return 0; }
            if (Environment.GetEnvironmentVariable("KEYLEAN") == "1") { KeyLean(); return 0; }
            if (Environment.GetEnvironmentVariable("LAND") == "1") { Land(); return 0; }
            if (Environment.GetEnvironmentVariable("FEEL") == "1") { Feel(); return 0; }
            int fail = 0;
            void Check(string name, bool ok, string info) { Console.WriteLine((ok ? "PASS " : "FAIL ") + name + " " + info); if (!ok) fail++; }
            double g = 9.81;

            // 1. straight coast on the flat from 7 m/s: upright, losing speed only to rolling + air (~0.1-0.3 m/s^2)
            {
                var (p, h) = Make();
                Place(p, 0, 0, 0, 7.0);
                var t = Run(p, "coast", 6.0, _ => In());
                double dec = (7.0 - t.vEnd) / 6.0;
                Check("body_coast_upright", !t.nan && t.leanMax < 0.12 && Math.Abs(p.z) < 1.0, $"lean max {t.leanMax * 57.3:0.0} deg, drift z {p.z:0.00} m, v {t.vEnd:0.00} {t.err}");
                Check("body_coast_decel", !t.nan && dec > 0.03 && dec < 0.45, $"decel {dec:0.000} m/s^2 (rolling + air ~0.12-0.3)");
            }
            // 1b. standing still: a foot down holds it up; then pedalling away from a stop rides off upright
            {
                var (p, h) = Make();
                Place(p, 0, 0, 0, 0.0);
                p.bike_lean = 0.25; p.body_reset();   // (tipped 14 deg: the foot has to catch it)
                bool crashed = false;
                var t = Run(p, "stand", 4.0, tt => In(throttle: tt > 2.0 ? 1.0 : 0.0), (tt, s, tr) => { if (s.crash_on || s.crash_pending != "") crashed = true; });
                Check("body_stand_and_go", !t.nan && !crashed && t.leanMax < 0.3 && p.body_speed > 1.5, $"lean max {t.leanMax * 57.3:0.0} deg, v {p.body_speed:0.0} crash {crashed} {t.err}");
            }
            // 2. coasting down a 10 deg slope: a = g sin(10) - losses ~ 1.5 m/s^2 at low speed
            {
                double sl = 10.0 * Math.PI / 180.0;
                var (p, h) = Make((x, z) => -Math.Tan(sl) * x);
                Place(p, 0, 0, 0, 2.0);
                double v1 = 0;
                var t = Run(p, "slope", 3.0, _ => In(), (tt, s, tr) => { if (Math.Abs(tt - 1.0) < 0.005) v1 = s.body_speed; });
                double a = (p.body_speed - v1) / 2.0;
                Check("body_slope_accel", !t.nan && a > g * Math.Sin(sl) * 0.75 && a < g * Math.Sin(sl) * 1.02, $"a {a:0.00} m/s^2 vs g sin {g * Math.Sin(sl):0.00}, lean {t.leanMax * 57.3:0.0} {t.err}");
            }
            // 3. a steady turn at 8 m/s: lean = atan(v^2 / g R) (R from the yaw rate)
            foreach (double st in new[] { 0.3, 0.6, -0.6 })
            {
                var (p, h) = Make();
                Place(p, 0, 0, 0, 8.0);
                double hd0 = 0, lean0 = 0; int nl = 0; double tA = 0;
                var t = Run(p, $"turn{st}", 6.0, tt => In(throttle: p.v < 8.0 ? 0.6 : 0.0, steer: tt > 0.5 ? st : 0.0), (tt, s, tr) =>
                {
                    if (Math.Abs(tt - 3.0) < 0.005) { hd0 = s.heading; tA = tt; }
                    if (tt > 3.0) { lean0 += s.lean; nl++; }
                });
                double w = BikeSim.ang_diff(p.heading, hd0) / (6.0 - 1.0 / 120.0 - tA);
                double vv = p.body_speed;
                double R = Math.Abs(vv / (w + 1e-9));
                double want = Math.Atan(vv * vv / (g * R));
                double got = Math.Abs(lean0 / Math.Max(1, nl));
                bool ok = !t.nan && Math.Abs(w) > 0.05 && Math.Abs(got - want) < 0.06 + 0.2 * want && Math.Sign(lean0) == Math.Sign(st) && Math.Sign(w) == Math.Sign(st);
                Check($"body_turn_{st}", ok, $"v {vv:0.0} yaw {w:0.00} rad/s R {R:0.0} m lean {got * 57.3:0.0} deg vs atan(v2/gR) {want * 57.3:0.0} deg (sign lean {Math.Sign(lean0)} yaw {Math.Sign(w)}) {t.err}");
            }
            // 3b. a sweep: speeds x steering, held 3 s after easing in, then quick left-right swaps: never down, the lean
            // always the one the turn needs (atan(v^2 / g R)) once settled
            {
                int bad = 0; string worst = ""; double worstErr = 0;
                foreach (double sp0 in new[] { 3.0, 5.0, 8.0, 12.0, 16.0 })
                    foreach (double st in new[] { 0.0, 0.3, -0.7, 1.0 })
                    {
                        var (p, h) = Make();
                        Place(p, 0, 0, 0, sp0);
                        double hd0 = 0, l0 = 0; int nl = 0; double tA = 0; bool down = false;
                        var t = Run(p, $"sweep_{sp0}_{st}", 5.0, tt => In(throttle: p.body_speed < sp0 ? 0.8 : 0.0, steer: tt > 0.5 ? st : 0.0), (tt, s, tr) =>
                        {
                            if (Math.Abs(s.lean) > 1.2) down = true;
                            if (Math.Abs(tt - 3.0) < 0.005) { hd0 = s.heading; tA = tt; }
                            if (tt > 3.0) { l0 += s.lean; nl++; }
                        });
                        double w = BikeSim.ang_diff(p.heading, hd0) / (5.0 - 1.0 / 120.0 - tA);
                        double vv = p.body_speed;
                        double want = Math.Atan(vv * Math.Abs(w) / g);   // (v^2 / R = v w)
                        double got = Math.Abs(l0 / Math.Max(1, nl));
                        double err = Math.Abs(got - want);
                        bool ok = !t.nan && !down && err < 0.05 + 0.15 * want;
                        Console.WriteLine($"BODY sweep {sp0:0} m/s steer {st:0.0}: v {vv:0.0} yaw {w:0.00} lean {got * 57.3:0.0} vs {want * 57.3:0.0} deg{(down ? " DOWN" : "")}{(t.nan ? " NAN" : "")}");
                        if (!ok) { bad++; if (err > worstErr || down) { worstErr = err; worst = $"{sp0} m/s steer {st}: lean {got * 57.3:0.0} vs {want * 57.3:0.0} down {down}"; } }
                    }
                Check("body_turn_sweep", bad == 0, $"{bad} bad, e.g. {worst}");
                // swaps: full left / right every 1.2 s at 7 m/s
                {
                    var (p, h) = Make();
                    Place(p, 0, 0, 0, 7.0);
                    bool down = false;
                    var t = Run(p, "swaps", 8.0, tt => In(throttle: p.body_speed < 7 ? 0.8 : 0, steer: tt > 0.5 ? (((int)((tt - 0.5) / 1.2)) % 2 == 0 ? 0.8 : -0.8) : 0.0), (tt, s, tr) => { if (Math.Abs(s.lean) > 1.2) down = true; });
                    Check("body_swaps", !t.nan && !down, $"lean max {t.leanMax * 57.3:0} deg, v {p.body_speed:0.0} {t.err}");
                }
            }
            // 3c. like a player on keys: from a standstill, pedal; full left / right / straight (instant, all or nothing) at
            // random moments, sometimes off the pedals, sometimes braking; 40 s, several seeds: never falls from steering alone
            {
                int falls = 0; string worst = "";
                foreach (int seed in Enumerable.Range(1, int.TryParse(Environment.GetEnvironmentVariable("KEYS_SEEDS"), out var ns) ? ns : 6))
                {
                    var (p, h) = Make();
                    Place(p, 0, 0, 0, 0.0);
                    var rnd = new Random(seed);
                    double st = 0, th = 1, br = 0; double next = 1.5; bool fell = false; double tFell = -1;
                    var t = Run(p, $"keys{seed}", 40.0, tt =>
                    {
                        if (tt > next)
                        {
                            next = tt + 0.3 + rnd.NextDouble() * 1.5;
                            double r = rnd.NextDouble();
                            st = r < 0.35 ? 1 : (r < 0.7 ? -1 : 0);
                            th = rnd.NextDouble() < 0.75 ? 1 : 0;
                            br = rnd.NextDouble() < 0.12 && Environment.GetEnvironmentVariable("KEYS_NOBRAKE") != "1" ? 1 : 0;
                        }
                        return In(throttle: th, steer: st, brake: br);
                    }, (tt, s, tr) => { if (!fell && (s.crash_on || s.crash_pending != "")) { fell = true; tFell = tt; } });
                    Console.WriteLine($"BODY keys seed {seed}: fell {fell} at {tFell:0.0} s, lean max {t.leanMax * 57.3:0} deg, v {p.body_speed:0.0} {t.err}");
                    if (fell || t.nan) { falls++; worst = $"seed {seed} at {tFell:0.0} s"; }
                }
                Check("body_keys", falls == 0, $"{falls} fell, e.g. {worst}");
            }
            // 4. both brakes from 10 m/s: stops within the grip (~0.6-1 g on packed dirt), no flip
            {
                var (p, h) = Make();
                Place(p, 0, 0, 0, 10.0);
                double tStop = -1;
                var t = Run(p, "brake", 4.0, tt => In(brake: tt > 0.3 ? 1.0 : 0.0), (tt, s, tr) => { if (tStop < 0 && tt > 0.3 && s.body_speed < 0.2) tStop = tt; });
                double dec = tStop > 0 ? 10.0 / (tStop - 0.3) : 0.0;
                double mu = p.body_mu(1);
                Check("body_brake", !t.nan && tStop > 0 && dec > 0.5 * mu * g && dec < mu * g * 1.05 && Math.Abs(p.pitch) < 0.35, $"stopped at {tStop:0.00} s, mean decel {dec / g:0.00} g, pitch {p.pitch * 57.3:0.0} deg, lean {t.leanMax * 57.3:0.0} {t.err}");
            }
            // 5. pedalling from 2 m/s on the flat: speeds up, upright
            {
                var (p, h) = Make();
                Place(p, 0, 0, 0, 2.0);
                var t = Run(p, "pedal", 5.0, _ => In(throttle: 1.0));
                Check("body_pedal", !t.nan && p.body_speed > 6.0 && t.leanMax < 0.2, $"v {p.body_speed:0.0} m/s after 5 s, lean max {t.leanMax * 57.3:0.0} {t.err}");
            }
            // 6. a 1.2 m drop to flat at 6 m/s: lands, rides on upright
            {
                var (p, h) = Make();
                Place(p, 0, 0, 0, 6.0, 1.2);
                bool wasAir = false, landed = false;
                var t = Run(p, "drop", 4.0, _ => In(), (tt, s, tr) => { if (s.air) wasAir = true; else if (wasAir) landed = true; });
                Check("body_drop", !t.nan && wasAir && landed && Math.Abs(p.lean) < 0.2 && p.body_speed > 3.0, $"air {wasAir} landed {landed} lean {p.lean * 57.3:0.0} v {p.body_speed:0.0} y {p.y:0.00} {t.err}");
            }
            // 7. a wallride as built with a generous curved foot (1.6 m, the kind rolled onto from the ground; the steep-footed
            // ones are hopped onto): a 3 m plywood face leaning back at 80 deg, 9 m long. Ridden at a
            // shallow angle (15-25 deg) at 6-9 m/s: the bike goes up onto the face (its tyres on a surface steeper than
            // 40 deg), along it, and comes back down / off the end. A real rider steers it: here hands-off (the rider's
            // balance only) and steering back down near the end
            {
                int okRuns = 0; string info = "";
                foreach (double ang in new[] { 15.0, 25.0 })
                    foreach (double sp0 in new[] { 6.5, 9.0 })
                    {
                        var (p, h) = Make();
                        var w = new WallRide(0, 0, 0, 9.0, 3.0, 80.0, 1.6);   // (the rideable one: a 1.6 m curved foot)
                        h.g.walls.Add(w);
                        double a = ang * Math.PI / 180.0;
                        Place(p, 1.0 - Math.Cos(a) * 6, -w.radius - Math.Sin(a) * 6, -a, sp0);
                        double top = 0, onT = 0; bool crashed = false;
                        var t = Run(p, $"wall_{ang}_{sp0}", 4.0, _ => In(), (tt, s, tr) =>
                        {
                            if (s.body_on_wall) { onT += 1.0 / 120.0; top = Math.Max(top, s.y); }
                            if (s.crash_on || s.crash_pending != "") crashed = true;
                        });
                        bool ok = !t.nan && onT > 0.15 && top > 0.6;
                        if (ok) okRuns++;
                        info += $" [{ang:0} deg {sp0:0.0} m/s: on the face {onT:0.00} s, top {top:0.00} m, crash {crashed}]";
                        Console.WriteLine($"BODY wall {ang:0} deg {sp0:0.0} m/s: on {onT:0.00} s top {top:0.00} m crash {crashed} lean max {t.leanMax * 57.3:0} end ({p.x:0.0},{p.z:0.0}) {t.err}");
                    }
                Check("body_wall", okRuns >= 3, info);
            }
            // 8. a minute of random input on rolling ground: never NaN
            {
                var (p, h) = Make((x, z) => 0.4 * Math.Sin(x * 0.3) * Math.Cos(z * 0.25));
                Place(p, 0, 0, 0, 5.0);
                var rnd = new Random(7);
                RideInput cur = In();
                var t = Run(p, "fuzz", 60.0, tt =>
                {
                    if (rnd.NextDouble() < 0.02) cur = In(throttle: rnd.NextDouble(), steer: rnd.NextDouble() * 2 - 1, brake: rnd.NextDouble() < 0.2 ? rnd.NextDouble() : 0);
                    return cur;
                });
                Check("body_fuzz", !t.nan, $"60 s, lean max {t.leanMax * 57.3:0} deg, end v {p.body_speed:0.0} {t.err}");
            }
            return fail;
        }
    }
}
