using System;
using System.Collections.Generic;
using Runout.Config;
using Runout.Levels;
using static Runout.Sim.Gd;

namespace Runout.Sim.Tests
{
    /// JUMP_ONLY=1: one playground jump ridden headless, like AirTests.JumpSideView (cruise to the lip, the mode at the lip,
    /// hands off in the air), on the real course ground. Prints the bike's pitch through the flight (0 % = take-off,
    /// 100 % = touch-down) to set against a video's. JUMP_ID (dj_video), JUMP_MODE (pop | none), JUMP_V (m/s, default the
    /// design speed), JUMP_TUNE=k=v,k=v. Default tune (not the DH's bike multipliers): close to the game, not equal.
    static class JumpCheck
    {
        sealed class CourseGround : IGround
        {
            public PlaygroundCourse c;
            public double height(double x, double z) => c.height_rocks(x, z);
            public double deck_height(double x, double z) => c.height(x, z);
            public double top_height(double x, double z) => c.height_rocks(x, z);
            public double land_height(double x, double z) => c.height_rocks(x, z);
            public long surface(double x, double z) { int s = c.surface_at(x, z); return s >= 0 ? s : (c.is_dirt(x, z) ? 1 : 0); }
            public double jump_mask(double x, double z) => c.jump_mask(x, z);
            public List<GdDict> colliders_near(double x, double z) => new List<GdDict>();
            public RayHit cast(V3 o, V3 d, double m) => new RayHit();
        }

        sealed class Host : IRideHost
        {
            public CourseGround g = new CourseGround();
            public BikeSim phys;
            public string crash = "";
            public List<string> logs = new List<string>();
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
            public void start_crash(string r) { if (crash == "") crash = r; phys.begin_crash(); }
            public void begin_getup() => phys.get_up();
            public void on_style(long points, string text) { }
            public void on_trick(string trick) { }
            public void on_takeoff() { }
            public void on_landing(double air_time, double impact) { }
            public void on_bad_landing(double k) { }
            public void ride_fx(double dt, V3 f, double va, bool in_water) { }
            public void log(string text) { logs.Add(text); }
            public void crashlog_note(string text) { }
            public void crash_body_step(BikeSim s, double dt, RideInput inp) { }
            public long get_ticks_usec() => 0;
            public long get_ticks_msec() => 0;
            public long get_physics_frames() => 0;
        }

        static string _to = "";
        static string E(string k, string d) => Environment.GetEnvironmentVariable(k) is string s && s != "" ? s : d;

        public static int Run()
        {
            Env.lookup = k => Environment.GetEnvironmentVariable(k);
            string id = E("JUMP_ID", "dj_video"), mode = E("JUMP_MODE", "pop");
            var course = new PlaygroundCourse();
            var f = course.feature_by_id(id);
            if (f == null) { Console.WriteLine("JUMP no feature " + id); return 1; }
            var h = new Host(); h.g.c = course;
            var rp = new RideParams();
            var tune = new Tune();
            var p = new BikeSim(h) { T = tune.fill(rp) }; h.phys = p;
            foreach (var kv in E("JUMP_TUNE", "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            {
                var a = kv.Split('=');
                tune.set_value(a[0].Trim(), double.Parse(a[1], System.Globalization.CultureInfo.InvariantCulture));
            }
            p.T = tune.fill(new RideParams());
            var mods = new GdDict(); mods.set("cogs", new List<double> { 10, 11, 12, 14, 16, 20, 24 }); mods["ring_k"] = 1.0;
            mods.set("susp", SuspSetup.resolve(null, SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
            var cfg = new GdDict(); cfg.set("geared", true); cfg.set("mods", mods);
            var ex = new GdDict(); ex["wheelbase"] = 1.2557; ex["wheelRadius"] = 0.374; ex["wheelRadiusRear"] = 0.355; ex["bbToRearAxle"] = 0.4423;
            p.setup(ex, cfg);
            double v0 = double.Parse(E("JUMP_V", (f.design != null ? f.design.p.v : 12.0).ToString(System.Globalization.CultureInfo.InvariantCulture)), System.Globalization.CultureInfo.InvariantCulture);
            V3 s = course.spawn_for(f, 22.0);
            p.reset_at(s.x, s.z, s.y);
            p.v = v0;
            double lipX = course.feat_point(f, f.lip).x;
            double dt = 1.0 / 120.0, t = 0.0, airT = 0.0, landAt = -1.0, landSlope = 0.0;
            bool wasAir = false, flew = false;
            var rows = new List<(double t, double pitch, double tilt, double w, double y, double x)>();
            while (t < 12.0)
            {
                var inp = new RideInput();
                foreach (var k in new[] { "throttle", "brake", "steer", "body_fwd", "body_lean" }) inp.set(k, 0.0);
                inp.set("hop", false); inp.set("sprint", false); inp.set("pad", true);
                double lipIn = lipX - p.x;
                if (!p.air && !wasAir && p.v < v0 - 0.2 && lipIn > 8.0) inp.set("throttle", 1.0);
                if (mode == "pop" && !p.air && !wasAir) inp.set("hop", lipIn > 0.4);
                // (spring: stick back on the run-in / face, pushed up as the lip comes: early / on / late by JUMP_PUSH m before the lip)
                double pushAt = double.Parse(E("JUMP_PUSH", "0.6"), System.Globalization.CultureInfo.InvariantCulture);
                if (mode == "spring") inp.set("body_fwd", lipIn > pushAt && lipIn < 12.0 && !p.air && !flew ? -0.7 * Math.Min(1.0, (12.0 - lipIn) / 3.0) : (lipIn <= pushAt && lipIn > pushAt - 1.5 ? 0.9 : 0.0));
                if (!p.air && !wasAir && lipIn < 3.0 && lipIn > 2.9) Console.WriteLine($"  at the face foot-ish: v {p.v:0.00}");
                p.step(dt, inp);
                t += dt;
                if (p.air) { if (!wasAir) { airT = 0.0; rows.Clear(); _to = $"take-off at {p.x - lipX:0.00} m from the lip: v {p.v:0.00} vy {p.vy:0.00} m/s ({rad_to_deg(Math.Atan2(p.vy, p.v)):0} deg) pitch {rad_to_deg(p.pitch):0} spin {p.air_w:0.00}"; } flew = true; airT += dt; rows.Add((airT, p.pitch, p.air_tilt, p.air_w, p.y, p.x)); }
                if (flew && !p.air && airT > 0.15) { landAt = airT; landSlope = p._g_pitch; break; }
                wasAir = p.air;
                if (p.crash_on) break;
            }
            if (rows.Count == 0) { Console.WriteLine("JUMP never left the ground"); return 1; }
            double T = rows[rows.Count - 1].t;
            Console.WriteLine("  " + _to);
            Console.WriteLine($"JUMP {id} {mode} v0={v0:0.0} air={T:0.00}s landed_x={rows[rows.Count - 1].x - lipX:0.00} m past the lip, slope there {rad_to_deg(landSlope):0} deg, crash='{h.crash}' pro={p.pro_flight}");
            foreach (double q in new[] { 0.0, 0.1, 0.2, 0.3, 0.4, 0.5, 0.6, 0.7, 0.8, 0.9, 1.0 })
            {
                var r = rows[Math.Min(rows.Count - 1, (int)Math.Round(q * (rows.Count - 1)))];
                Console.WriteLine($"  {q * 100,3:0}%  bike {rad_to_deg(r.pitch),6:0.0}  tilt {rad_to_deg(r.tilt),6:0.0}  spin {r.w,5:0.00}  y {r.y:0.00}");
            }
            foreach (var l in h.logs) if (l.StartsWith("PULLP") || l.StartsWith("SPRING")) Console.WriteLine("  " + l);
            return 0;
        }
    }
}
