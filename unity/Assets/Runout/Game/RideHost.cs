using System.Collections.Generic;
using System.Diagnostics;
using Runout.Sim;
using Debug = UnityEngine.Debug;

namespace Runout.Game
{
    /// The game side of the ride (Godot: Game, as the physics' host; adapter model: godot/scripts/bike/RideBridge.cs).
    /// The world it rides on, the messages it shows, crashes and getting up. Grows as HUD / fx / ragdoll are ported.
    public sealed class RideHost : IRideHost
    {
        public BikeSim sim;
        readonly IGround _ground;
        readonly List<double> _pedal_a0 = new List<double> { 0.0, System.Math.PI };
        static readonly Stopwatch _clock = Stopwatch.StartNew();
        long _frames;

        public RideHost(IGround ground) { _ground = ground; }

        public IGround terrain => _ground;
        public ISusp drawnSusp;               // the drawn suspension (BikeRig's Suspension), null = none drawn
        public ISusp susp => drawnSusp;
        public object ragdoll => null;        // (ragdoll port)
        public object getup_anim => null;
        public List<double> pedal_a0 => _pedal_a0;
        public bool has_method(string name) => true;

        /// the ride's pop-ups (BERM +2 km/h, WHIP!...): into the F8 ride log's notes. Not the Unity console by default: each
        /// Debug.Log builds a stack trace and the editor's Console redraws (a few ms each; ~200 berm pops in one session
        /// showed as frame drops on berms). Set true to see them in the console again (no stack trace).
        public static bool consoleFlashes = false;
        public void flash(string text)
        {
            RideLog.Note("RIDE " + text);
            if (consoleFlashes) Debug.LogFormat(UnityEngine.LogType.Log, UnityEngine.LogOption.NoStacktrace, null, "RIDE {0}", text);
        }
        public bool msg_idle() => true;
        /// the bike hit a breakable (tape, fence: the world's MarkingPlay.Smash): true = it broke (the physics slows a little)
        public System.Func<GdDict, V3, V3, bool> onSmash;
        public bool smash(GdDict c, V3 vel, V3 pos)
        {
            bool broke = onSmash != null && onSmash(c, vel, pos);
            // wooden planks breaking (a torn tape is silent; Godot Game.smash)
            if (broke && c.has("fence")) dust?.Smash(pos);
            if (broke && audio != null && c.has("fence")) audio.WoodCrash(System.Math.Clamp(System.Math.Sqrt(vel.x * vel.x + vel.z * vel.z) / 12.0, 0.3, 1.5));
            return broke;
        }
        /// the ride's procedural sound (Game/Audio/RideAudio), null = silent
        public RideAudio audio;
        /// the ride's dust, grit and clods (Game/Fx/RideDust), null = none
        public RideDust dust;
        public void rock_chips(GdDict c) { }
        public void burst(V3 pos, long n, long surf, double power) => dust?.Burst(pos, n, surf, power);
        /// the crash (Godot Game.start_crash): the physics' crash state, then our crashed-bike body and the ragdoll
        public CrashView crash;
        public System.Action<string> onCrash;            // (the rider: the ragdoll starts from his pose)
        public System.Action<double, RideInput> onCrashStep;
        public System.Action onGetUp;
        public void start_crash(string reason)
        {
            RideLog.Note("CRASH " + reason);
            Debug.Log("CRASH " + reason);
            audio?.Crash();
            lens?.Crash(sim, dust);
            sim.begin_crash();
            crash?.Begin(reason.Contains("BAIL"));
            onCrash?.Invoke(reason);
        }
        /// getting up (Mecanim get-up clips come later): back on the bike where it lies
        public void begin_getup()
        {
            crash?.End();
            onGetUp?.Invoke();
            sim.get_up();
        }
        public void on_style(long points, string text) { }
        public void on_trick(string trick) { }
        public void on_takeoff() { }
        public void on_landing(double air_time, double impact)
        {
            if (audio != null && air_time > 0.15) audio.Landing(impact, sim.land_yaw);
            dust?.Landing(air_time, impact);
        }
        public void on_bad_landing(double k) { }
        public void ride_fx(double dt, V3 f, double va, bool in_water)
        {
            dust?.RideFx(dt, f, va, in_water);
            lens?.Ride(sim, (float)dt, (float)va, in_water, dust);
        }
        /// water + dust on the camera lens (Game/Fx/LensFx), null = none
        public LensFx lens;
        public void log(string text) { Debug.Log(text); RideLog.Note(text); }
        public void crashlog_note(string text) => Debug.Log(text);
        public void crash_body_step(BikeSim s, double dt, RideInput inp)
        {
            crash?.Step(dt, inp);
            onCrashStep?.Invoke(dt, inp);
        }
        public long get_ticks_usec() => _clock.ElapsedTicks * 1_000_000 / Stopwatch.Frequency;
        public long get_ticks_msec() => _clock.ElapsedMilliseconds;
        public long get_physics_frames() => _frames;
        public void tick() => _frames++;
    }
}
