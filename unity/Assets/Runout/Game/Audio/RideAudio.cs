using System;
using System.Collections.Generic;
using Runout.Sim;
using Runout.Audio;
using UnityEngine;

namespace Runout.Game
{
    /// The ride's procedural sound (Godot: game/ride_audio.gd + the procedural parts of game/ride_layers.gd), the same rules
    /// and numbers, on Unity's own copy of Godot's C# synths (Assets/Runout/Audio, Runout.Audio). The continuous sounds are
    /// SynthSources: rendered on Unity's audio thread at the output's sample rate (OnAudioFilterRead).
    ///   bed        wind rising + brightening with speed (gusts, a helmet whistle), the tyres on gravel (pebble knocks laid per
    ///              metre, tone per surface, skids louder / grittier), splashes
    ///   chain      the chain rub (Godot's recording, Art/Resources/Audio/chain_rub.ogg, looped) quietly under everything while
    ///              the legs turn the cranks on the ground; its rate follows the wheel speed, it fades out coasting / stopped / in
    ///              the air (the freewheel has the coasting)
    ///   freewheel  the hub's pawls clicking as fast as the wheel overruns the cranks (pedalling = silent), knocked by hits on
    ///              the rear wheel, wobbling on rough ground
    ///   one-shots  the landing slam (sized by the impact, sideways = the rear lands late, hard ones with the parts' clatter),
    ///              crash thud + crunch, wooden fence planks breaking
    ///   air        the open landscape's air (two seamless loops, louder the more open the land below), the whoosh riding
    ///              between a checkpoint's flags, close pass-bys of rocks / fence posts at the rider's head
    /// Settings that Godot's player tunes (freewheel presets, mixer) are their defaults here for now.
    public sealed class RideAudio : MonoBehaviour
    {
        public BikeSim sim;
        public WorldStreamer world;
        [Header("Mix (linear)")]
        [Range(0f, 2f)] public float master = 1f;
        [Range(0f, 2f)] public float wind = 1f;     // Godot bus "Wind": the bed (wind, tyres), pass-bys
        [Range(0f, 4f), Tooltip("the tyres on the ground (gravel knocks + rolling rumble) on top of the Wind channel: they were lost under the open-landscape air at 1")]
        public float tyres = 2f;
        [Range(0f, 2f)] public float bike = 1f;     // "Bike": freewheel
        [Range(0f, 2f)] public float impacts = 1f;  // "Impacts": landings
        [Range(0f, 2f)] public float worldAir = 1f; // "World": open-landscape air

        int RATE;   // Unity's output rate (48 kHz): every synth runs at it
        // per surface (0 ground / grass, 1 trail, 2 water, 3 dry / sand): [gain, tone Hz, crack, rumble]
        static readonly double[,] GRAVEL_SURF = { { 0.09, 420.0, 0.04, 1.2 }, { 0.15, 600.0, 0.12, 0.9 }, { 0.0, 500.0, 0.05, 0.5 }, { 0.13, 520.0, 0.08, 0.7 } };
        static readonly double[] SURF_AMP = { 0.32, 0.22, 0.0, 0.42 }, ROLL_TONE = { 0.12, 0.2, 0.1, 0.06 };

        // the bed's controls (main thread writes, the audio thread reads)
        double _wind, _roll, _rollTone = 0.3, _skid, _water, _windTone = 0.03, _whistle;
        double _gSpeed, _gAmp, _gTone = 650, _gCrack = 0.3, _gRumble = 1.0;
        Gravel _gravel;
        RideBed _bed;
        // freewheel (Godot FreewheelSound defaults: the "Stock" hub)
        const double FW_POE = 24.0, FW_VOL = 1.0, FW_FADE = 0.0;
        Freewheel _fw;
        readonly object _fwLock = new object();
        double _fwClicks, _fwAmp;
        SynthSource _bedSrc, _fwSrc;

        void Awake()
        {
            RATE = AudioSettings.outputSampleRate;
            _gravel = new Gravel(RATE);
            _bed = new RideBed(RATE);
            _fw = new Freewheel(RATE);
            _fw.SetParams(1.0, 1.0, 1.0, 1.0, 0.035, 0.0, 1.0, 0.06, 0.55);
            _fw.SetSpeedParams(FW_POE, 0.04, 0.0, 0.0, 0.3, 0.3, 0.6, 2.0, 1.0);
            _slam.StartBank(SLAM_VARY, SLAM_PEAK);   // every kind of slam rendered ahead on .NET threads
            _vastSyn.Start(4242);
            if (FindFirstObjectByType<AudioListener>() == null && Camera.main != null) Camera.main.gameObject.AddComponent<AudioListener>();
            _bedSrc = SynthSource.Make(transform, "Ride bed", OnBed);
            _fwSrc = SynthSource.Make(transform, "Freewheel", OnFreewheel);
            for (int i = 0; i < 4; i++) _slamPl.Add(Voice("Slam"));
            for (int i = 0; i < 3; i++) _gatePl.Add(Voice("Gate whoosh"));
            for (int i = 0; i < 4; i++) _nearPl.Add(Voice("Near pass"));
            SetupChain();
        }

        // ======================================================================== chain rub (Godot _setup_chain / _update_chain)
        const double CHAIN_DB = -6.0;   // the recording itself is very quiet (mean -40 dB, peaks -16 dB)
        const double CHAIN_REF = 7.0;   // m/s: the speed it was recorded at (playback rate 1)
        AudioSource _chain;
        double _chainAmp, _crankLast, _crankW; bool _crankInit;

        void SetupChain()
        {
            var clip = Resources.Load<AudioClip>("Audio/chain_rub");
            if (clip == null) { Debug.LogWarning("RideAudio: Audio/chain_rub missing"); return; }
            _chain = Voice("Chain rub");
            _chain.clip = clip;
            _chain.loop = true;
            _chain.volume = 0f;
            _chain.Play();
            _chain.time = UnityEngine.Random.value * Mathf.Max(0f, clip.length - 0.1f);
        }

        /// only while the legs spin the cranks: the raw gas key (the smoothed pedal lingers ~0.5 s) AND the cranks measurably
        /// turning, on the ground; louder with speed, its rate the wheel speed
        void UpdateChain(double dt, double va, bool onGround)
        {
            if (_chain == null) return;
            if (dt > 0.0 && _crankInit)
            {
                double w = Math.Abs(sim.crank - _crankLast) / dt;
                _crankW += (Math.Min(w, 40.0) - _crankW) * Math.Min(1.0, dt * 10.0);
            }
            _crankInit = true;
            _crankLast = sim.crank;
            bool spinning = sim.throttle_in >= 0.1 && sim.pedal > 0.05 && onGround;
            double t = spinning ? Sm(0.6, 2.0, _crankW) * Sm(0.3, 3.0, va) * (0.6 + 0.4 * Math.Clamp(va / 14.0, 0.0, 1.0)) : 0.0;
            _chainAmp += (t - _chainAmp) * Math.Min(1.0, dt * (t > _chainAmp ? 5.0 : 14.0));
            _chain.volume = _chainAmp > 0.003 ? (float)(Math.Pow(10.0, CHAIN_DB / 20.0) * _chainAmp * bike * master) : 0f;
            _chain.pitch = (float)Math.Clamp(va / CHAIN_REF, 0.6, 1.4);
        }
        public float ChainVolume => _chain != null ? _chain.volume : -1f;

        AudioSource Voice(string name)
        {
            var go = new GameObject(name);
            go.transform.SetParent(transform, false);
            var a = go.AddComponent<AudioSource>();
            a.playOnAwake = false; a.spatialBlend = 0f;
            return a;
        }

        // ======================================================================== the streams (audio thread)
        float[] OnBed(int n)
        {
            float[] gb = _gravel.Render(n, _gSpeed, _gAmp, _gTone, _gCrack, _gRumble);
            double sg = 0; for (int i = 0; i < gb.Length; i++) sg += gb[i] * gb[i];
            _rmsGravel = Math.Sqrt(sg / Math.Max(1, gb.Length)) * wind * master;
            float[] bb = _bed.Render(n, _windTone, _rollTone, _wind, _roll, _skid, _water, _whistle, gb);
            double sb = 0; for (int i = 0; i < bb.Length; i++) sb += bb[i] * bb[i];
            _rmsBed = Math.Sqrt(sb / Math.Max(1, bb.Length)) * wind * master;
            if (MixShots(bb, n)) for (int i = 0; i < bb.Length; i++) bb[i] = (float)Math.Tanh(bb[i]);   // stacked hits squash
            return bb;
        }

        double _rmsGravel, _rmsBed;   // (probe: the tyres-on-gravel synth alone / the whole bed, after the mix gain)
        float[] OnFreewheel(int n)
        {
            lock (_fwLock) return _fw.Render(n, _fwClicks, _fwAmp);
        }

        // one-shots mixed into the bed (Godot _mix_shots): [kind 0 thud / 1 crunch / 2 wood, t, amp] + the wood's hits
        sealed class Shot { public int kind; public double t, amp; public double[] hits; }
        readonly List<Shot> _shots = new List<Shot>();
        readonly System.Random _arng = new System.Random(99);
        double Rnd() => _arng.NextDouble();

        bool MixShots(float[] buf, int n)
        {
            lock (_shots)
            {
                if (_shots.Count == 0) return false;
                foreach (var sh in _shots)
                {
                    for (int i = 0; i < n; i++)
                    {
                        double t = sh.t + i / (double)RATE, v = 0.0;
                        switch (sh.kind)
                        {
                            case 0: v = Math.Sin(2 * Math.PI * (70.0 - t * 60.0) * t) * Math.Exp(-t * 14.0) * sh.amp + (Rnd() * 2 - 1) * Math.Exp(-t * 40.0) * sh.amp * 0.4; break;
                            case 1: v = (Rnd() * 2 - 1) * Math.Exp(-t * 9.0) * sh.amp * (0.6 + 0.4 * Math.Sin(t * 900.0)); break;
                            case 2: v = WoodSample(t, sh.hits) * sh.amp; break;
                        }
                        buf[2 * i] += (float)v; buf[2 * i + 1] += (float)v;
                    }
                    sh.t += n / (double)RATE;
                }
                _shots.RemoveAll(sh => sh.t >= (sh.kind == 2 ? 1.6 : 0.8));
                return true;
            }
        }

        /// wooden planks breaking (Godot wood_crash): a splintering crack, then the pieces knocking and settling, each hit a
        /// plank ringing (free-free beam modes 1 : 2.76 : 5.40) with a tick of noise
        double WoodSample(double t, double[] hits)
        {
            double v = (Rnd() * 2 - 1) * Math.Exp(-t * 260.0) * 0.8;
            if (t < 0.09) v += (Rnd() * 2 - 1) * Math.Exp(-t * 60.0) * (0.5 + 0.5 * Math.Sin(t * 1300.0)) * 0.22;
            for (int h = 0; h < hits.Length; h += 3)
            {
                double dt = t - hits[h];
                if (dt < 0.0 || dt > 0.45) continue;
                double f = hits[h + 1];
                double m = Math.Sin(2 * Math.PI * f * dt) * Math.Exp(-dt * 38.0) + 0.5 * Math.Sin(2 * Math.PI * f * 2.76 * dt) * Math.Exp(-dt * 70.0)
                    + 0.25 * Math.Sin(2 * Math.PI * f * 5.4 * dt) * Math.Exp(-dt * 140.0);
                v += (m + (Rnd() * 2 - 1) * Math.Exp(-dt * 600.0) * 0.5) * hits[h + 2] * 0.55;
            }
            return v;
        }

        void AddShot(Shot s) { lock (_shots) _shots.Add(s); }

        /// the instant replay: every one-shot is told to the recorder (kind, a, b) and played again in the replay; replayDt
        /// = the replay's own time step (the ride's time stands still in a replay), -1 = Time.deltaTime
        public static System.Action<int, double, double> Rec;
        public static double replayDt = -1.0;
        public const int EV_THUD = 1, EV_CRUNCH = 2, EV_CRASH = 3, EV_WOOD = 4, EV_LAND = 5;
        public void Play(int kind, double a, double b)
        {
            switch (kind)
            {
                case EV_THUD: Thud(a); break;
                case EV_CRUNCH: Crunch(); break;
                case EV_CRASH: Crash(); break;
                case EV_WOOD: WoodCrash(a); break;
                case EV_LAND: Landing(a, b); break;
            }
        }

        public void Thud(double power) { Rec?.Invoke(EV_THUD, power, 0); AddShot(new Shot { kind = 0, amp = Math.Clamp(power * 0.5, 0.2, 1.0) }); }
        public void Crunch() { Rec?.Invoke(EV_CRUNCH, 0, 0); AddShot(new Shot { kind = 1, amp = 0.8 }); }
        public void Crash() { Rec?.Invoke(EV_CRASH, 0, 0); AddShot(new Shot { kind = 0, amp = 0.7 }); AddShot(new Shot { kind = 1, amp = 0.32 }); }

        public void WoodCrash(double power = 1.0)
        {
            Rec?.Invoke(EV_WOOD, power, 0);
            var r = new System.Random(Environment.TickCount);
            var hits = new List<double>();
            double t = 0.012, g = 1.0;
            for (int k = 0; k < 7 + (int)(power * 6.0); k++)
            {
                hits.Add(t);
                hits.Add((170.0 + r.NextDouble() * 450.0) * (1.0 + 0.5 * r.NextDouble() * r.NextDouble()));
                hits.Add(g * (0.55 + r.NextDouble() * 0.45));
                t += (0.018 + r.NextDouble() * 0.032) * (1.0 + k * 0.28);
                g *= 0.86;
            }
            AddShot(new Shot { kind = 2, amp = Math.Clamp(0.55 + 0.35 * power, 0.5, 1.0), hits = hits.ToArray() });
        }

        // ======================================================================== landings (Godot landing / SlamSynth)
        const float SLAM_VARY = 0.12f, SLAM_PEAK = 0.63f;
        const double SLAM_MIN = 0.8, SLAM_FULL = 7.0, SLAM_DB_SOFT = -30.0, SLAM_DB_HARD = -7.0;
        readonly Slam _slam = new Slam();
        readonly List<AudioSource> _slamPl = new List<AudioSource>();
        int _slamI;

        static AudioClip Pcm16(string name, byte[] b, int ch)
        {
            int n = b.Length / 2;
            var f = new float[n];
            for (int i = 0; i < n; i++) f[i] = (short)(b[2 * i] | (b[2 * i + 1] << 8)) / 32768f;
            var c = AudioClip.Create(name, n / ch, ch, 48000, false);
            c.SetData(f, 0);
            return c;
        }

        AudioClip SlamClip(float size, float side, int kind)
        {
            var b = _slam.Take(size, side, kind);
            if (b != null && b.Length > 0) return Pcm16("slam", b, 1);
            var x = _slam.Render(UnityEngine.Random.Range(0, int.MaxValue), SLAM_VARY, SLAM_PEAK, size, side, kind);
            var c = AudioClip.Create("slam", x.Length, 1, 48000, false);
            c.SetData(x, 0);
            return c;
        }

        void PlayOn(List<AudioSource> pool, ref int i, AudioClip c, double db, float bus)
        {
            i = (i + 1) % pool.Count;
            var a = pool[i];
            if (a.clip != null && a.clip.name != "stream") Destroy(a.clip);
            a.clip = c;
            a.volume = Mathf.Clamp01((float)Math.Pow(10.0, db / 20.0) * bus * master);
            a.Play();
        }

        /// touch-down of a jump: impact = the speed lost into the ground (m/s), yaw = the sideways speed the tyres caught
        public void Landing(double impact, double yaw)
        {
            Rec?.Invoke(EV_LAND, impact, yaw);
            if (impact < SLAM_MIN) return;
            double k = Math.Clamp((impact - SLAM_MIN) / (SLAM_FULL - SLAM_MIN), 0.0, 1.0);
            double db = SLAM_DB_SOFT + (SLAM_DB_HARD - SLAM_DB_SOFT) * Math.Pow(k, 0.75);
            float side = (float)Math.Clamp((yaw - 0.8) / 3.5, 0.0, 1.0);
            PlayOn(_slamPl, ref _slamI, SlamClip((float)k, side, 0), db, impacts);
            // a hard landing shakes the whole bike: the parts' clatter WITH the hit (one impact, not two)
            if (k > 0.45)
            {
                double kc = Math.Clamp((k - 0.45) / 0.55, 0.0, 1.0);
                PlayOn(_slamPl, ref _slamI, SlamClip((float)(0.5 + 0.5 * kc), 0f, 1), db + (-12.0 + 8.0 * kc), impacts);
            }
        }

        // ======================================================================== each frame (Godot update_audio)
        double _hwCrank, _hwCw, _hubW; bool _hwInit;
        double _fwShake, _fwKcool; bool _fwRair = true;

        static double Sm(double a, double b, double x) { double t = Math.Clamp((x - a) / (b - a), 0.0, 1.0); return t * t * (3 - 2 * t); }

        void Update()
        {
            if (sim == null) return;
            double dt = replayDt >= 0.0 ? replayDt : Time.deltaTime;
            double va = Math.Abs(sim.v);
            bool onGround = !sim.air && !sim.crash_on;
            int surf = (int)Math.Clamp(sim.surf, 0, 3);
            double k = Math.Min(1.0, dt * 8);
            double wt = Math.Clamp(va * va / 340.0, 0, 1.3) * (sim.air ? 0.62 : 0.55);
            _wind += (wt - _wind) * Math.Min(1.0, dt * 4);
            _windTone += ((0.018 + Math.Clamp(va / 24.0, 0, 1.15) * 0.09) - _windTone) * k;
            _whistle += ((Math.Clamp((va - 9.0) / 14.0, 0, 1) * 0.15) - _whistle) * k;
            _roll += ((onGround ? Math.Clamp(va / 12.0, 0, 1) * SURF_AMP[surf] * tyres : 0.0) - _roll) * k;
            _rollTone += (ROLL_TONE[surf] - _rollTone) * k;
            _skid += ((sim.skid_fx && onGround && va > 1 ? 0.5 : 0.0) - _skid) * Math.Min(1.0, dt * 12);
            double sk = _skid * 2.0;
            _gSpeed = onGround ? va * (1.0 + 0.6 * sk) : 0.0;
            _gAmp += ((onGround ? GRAVEL_SURF[surf, 0] * (0.7 + 0.3 * Math.Clamp(va / 12.0, 0, 1)) * (1.0 + 0.9 * sk) * tyres : 0.0) - _gAmp) * k;
            _gTone += (GRAVEL_SURF[surf, 1] - _gTone) * k;
            _gCrack += (GRAVEL_SURF[surf, 2] * (1.0 + sk) - _gCrack) * k;
            _gRumble += (GRAVEL_SURF[surf, 3] - _gRumble) * k;
            _water += ((surf == 2 && onGround ? Math.Clamp(va / 6, 0, 1) * 0.6 : 0.0) - _water) * k;
            // freewheel: clicks as fast as the hub shell overruns the driver (rear wheel spin - cranks x the drive ratio)
            double fs = HubOverrun(dt) * sim.RWR;
            bool coasting = fs > 0.12 && !sim.crash_on;
            _fwClicks = coasting ? fs / sim.RWR / (2 * Math.PI) * FW_POE : 0.0;
            _fwAmp = 0.23 * FW_VOL * Sm(0.12, 0.25, fs) * (1.0 - FW_FADE * Math.Clamp((fs - 8.0) / 10.0, 0.0, 1.0));
            FwHits(dt);
            UpdateChain(dt, va, onGround);
            if (_bedSrc != null) _bedSrc.gain = wind * master;
            if (_fwSrc != null) _fwSrc.gain = bike * master;
            VastAirStep((float)dt, va);
            Gates(va);
            NearPass((float)dt, va);
        }

        double HubOverrun(double dt)
        {
            if (dt <= 0.0) return Math.Max(_hubW, 0.0);
            double wheel = sim.wr_w;
            double dc = sim.crank - _hwCrank;
            _hwCrank = sim.crank;
            if (!_hwInit || Math.Abs(dc) > 100.0 * dt + 1.0) { _hwInit = true; dc = _hwCw * dt; }   // first frame / a respawn
            _hwCw += (dc / dt - _hwCw) * Math.Min(1.0, dt * 10.0);
            double raw = wheel - _hwCw * sim.drive_ratio();
            // pawls engaged: the driver keeps up within a few % = no clicks
            raw = Math.Sign(raw) * Math.Max(0.0, Math.Abs(raw) - (0.06 * Math.Abs(wheel) + 0.3));
            _hubW += (raw - _hubW) * Math.Min(1.0, dt * 20.0);
            return Math.Max(_hubW, 0.0);
        }

        /// hits on the rear wheel knock the hub (a short loose rattle), rough ground shakes the clicks' loudness
        void FwHits(double dt)
        {
            if (dt <= 0.0) return;
            bool rair = sim.air || sim.rear_air;
            double hit = sim.wr_knock; sim.wr_knock = 0.0;
            double vib = 0.0;
            if (sim.wr_vibn > 0) { vib = Math.Sqrt(sim.wr_vib2 / sim.wr_vibn); sim.wr_vib2 = 0.0; sim.wr_vibn = 0; }
            if (rair) hit = 0.0;
            else if (_fwRair) hit = Math.Max(hit, 2.5);   // the rear wheel touching down
            _fwRair = rair;
            _fwKcool = Math.Max(0.0, _fwKcool - dt);
            if (hit > 0.4 && _fwKcool <= 0.0 && _fwClicks > 0.0) { lock (_fwLock) _fw.Knock(Math.Clamp((hit - 0.4) / 2.6, 0.0, 1.0)); _fwKcool = 0.05; }
            double to = rair ? 0.0 : Math.Clamp((vib - 0.03) / 0.3, 0.0, 1.0);
            _fwShake += (to - _fwShake) * Math.Min(1.0, dt * (to > _fwShake ? 20.0 : 6.0));
            lock (_fwLock) _fw.SetShake(_fwShake);
        }

        // ======================================================================== open-landscape air (Godot _vast_air)
        readonly VastAir _vastSyn = new VastAir();
        readonly List<AudioSource> _vastPl = new List<AudioSource>();
        double _vast, _vastLvl, _vastT;

        double Openness()
        {
            if (world == null || world.Field == null) return 0.0;
            double sum = 0.0; int cnt = 0;
            for (int i = 0; i < 16; i++)
            {
                double a = 2 * Math.PI * i / 16.0, dx = Math.Cos(a), dz = Math.Sin(a);
                foreach (double d in new[] { 60.0, 150.0, 320.0 })
                {
                    double h = world.Field.deck(sim.x + dx * d, sim.z + dz * d);
                    sum += Math.Clamp((sim.y - h) / (d * 0.25), -1.0, 1.0);
                    cnt++;
                }
            }
            return Math.Clamp(sum / cnt * 1.3 + 0.15, 0.0, 1.0);
        }

        void VastAirStep(float dt, double va)
        {
            if (_vastPl.Count == 0)
            {
                var got = _vastSyn.Take();
                if (got == null || got.Length < 2) return;
                foreach (var d in got)
                {
                    var a = Voice("Open air");
                    a.clip = Pcm16("open air", d, 2);
                    a.loop = true; a.volume = 0f;
                    a.Play();
                    a.time = UnityEngine.Random.Range(0f, Mathf.Max(0.1f, a.clip.length - 0.1f));
                    _vastPl.Add(a);
                }
            }
            _vastT -= dt;
            if (_vastT <= 0.0) { _vastT = 0.5; _vast = Openness(); }
            double want = _vast * (1.0 - 0.5 * Math.Clamp(va / 18.0, 0.0, 1.0));   // the ride's own wind covers it at speed
            _vastLvl += (want - _vastLvl) * Math.Min(1.0, dt * 0.4);
            for (int i = 0; i < _vastPl.Count; i++)
                _vastPl[i].volume = Mathf.Clamp01((float)(Math.Pow(10.0, -9.0 / 20.0) * Math.Max(_vastLvl, 0.001) * (i == 0 ? 0.8 : 0.6)) * worldAir * master);
        }

        // ======================================================================== checkpoint flags whoosh (Godot _gates)
        readonly PassBy _pass = new PassBy();
        readonly List<AudioSource> _gatePl = new List<AudioSource>(), _nearPl = new List<AudioSource>();
        int _gateI, _nearI;
        readonly Dictionary<long, int> _gstate = new Dictionary<long, int>();
        const double GATE_LOOK = 60.0, GATE_AHEAD = 1.2, PEAK = 0.6;

        void Gates(double va)
        {
            if (world == null || world.Marking == null) return;
            if (va < 4.0) { _gstate.Clear(); return; }
            var C = world.Course;
            double fx = Math.Cos(sim.heading), fz = -Math.Sin(sim.heading);
            var keep = new Dictionary<long, int>();
            foreach (int fi in world.Marking.flags)
            {
                int ci = Math.Min(fi + 2, (int)C.n - 1);
                double ax = C.X[ci], az = C.Z[ci];
                double dx = ax - sim.x, dz = az - sim.z;
                if (Math.Abs(dx) > GATE_LOOK || Math.Abs(dz) > GATE_LOOK) continue;
                double tl = Math.Sqrt(C.TX[ci] * C.TX[ci] + C.TZ[ci] * C.TZ[ci]);
                double dirx = C.TX[ci] / tl, dirz = C.TZ[ci] / tl;
                double c = fx * dirx + fz * dirz;
                if (Math.Abs(c) < 0.35) continue;
                double sg = Math.Sign(c);
                double ahead = (dx * dirx + dz * dirz) * sg;
                double rx = -dirz * sg, rz = dirx * sg;
                double lat = -(dx * rx + dz * rz) + Math.Max(0.0, (dx * dirx + dz * dirz) * sg) / Math.Abs(c) * (fx * rx + fz * rz);
                double half = C.W[ci] + 1.3;
                long id = fi;
                _gstate.TryGetValue(id, out int st);
                if (ahead < -6.0) continue;
                keep[id] = st;
                if (Math.Abs(lat) > half + 2.5) continue;
                double v = va * Math.Abs(c), tt = ahead / Math.Max(v, 0.1);
                if (st == 0 && ahead > 0.0 && tt < PEAK + GATE_AHEAD)
                {
                    _pass.Queue(id, (int)(id % 100000), (float)v, (float)half, 0f, (float)lat, 0f, 1f, 0.8f);
                    keep[id] = 1;
                }
                else if (st == 1 && tt <= PEAK)
                {
                    var pcm = _pass.Take(id);
                    if (pcm == null || pcm.Length == 0) { if (ahead < 0.0) keep[id] = 2; continue; }
                    PlayOn(_gatePl, ref _gateI, Pcm16("gate", pcm, 2), -7.0 + 20.0 * Math.Log10(Math.Clamp((v - 3.0) / 15.0, 0.2, 1.1)), wind);
                    keep[id] = 2;
                }
            }
            foreach (var kv in _gstate) if (!keep.ContainsKey(kv.Key) && kv.Value == 1) _pass.Forget(kv.Key);
            _gstate.Clear();
            foreach (var kv in keep) _gstate[kv.Key] = kv.Value;
        }

        // ======================================================================== close pass-bys (Godot _near_pass)
        const double NEAR_MAX = 1.4, NEAR_LOOK = 14.0, NEAR_T = 0.9, NEAR_STEP = 0.03, NEAR_LEAD = 0.18, NEAR_PEAK = 0.35;
        readonly Dictionary<long, int> _nstate = new Dictionary<long, int>();
        double _nCourse = double.NaN, _nTurn, _nGap;
        Transform _head;
        RoadRocksView _rocks;
        readonly List<float[]> _stones = new List<float[]>();

        static long NearId(long key) => key + (1L << 50);   // (gates use the flag index)

        void NearPass(float dt, double va)
        {
            if (world == null || world.Ground == null) return;
            if (va < 4.0 || sim.crash_on || double.IsNaN(sim.course)) { _nstate.Clear(); _nCourse = double.NaN; return; }
            if (_head == null)
            {
                var anim = GameObject.Find("Rider")?.GetComponentInChildren<Animator>();
                if (anim != null && anim.isHuman) _head = anim.GetBoneTransform(HumanBodyBones.Head);
            }
            if (_rocks == null) _rocks = world.GetComponent<RoadRocksView>();
            double crs = sim.course;
            if (double.IsNaN(_nCourse)) _nCourse = crs;
            double dcr = Math.IEEERemainder(crs - _nCourse, 2 * Math.PI);
            _nCourse = crs;
            if (dt > 0f) _nTurn += (Math.Clamp(dcr / dt, -4.0, 4.0) - _nTurn) * Math.Min(1.0, dt * 10.0);
            _nGap = Math.Max(0.0, _nGap - dt);
            double tvx = Math.Cos(crs), tvz = -Math.Sin(crs);
            Vector3 hd = _head != null ? GodotSpace.PInv(_head.position) : new Vector3((float)sim.x, (float)sim.y + 1.45f, (float)sim.z);
            double bx = sim.x, bz = sim.z;
            double ox = hd.x - bx, oz = hd.z - bz;
            double hAl = ox * tvx + oz * tvz, hLt = ox * -tvz + oz * tvx, hy = hd.y;
            // candidates: (key x, key z, x, z, r, base, top, kind 0 rock / 2 post)
            var cand = new List<double[]>();
            var seen = new HashSet<long>();
            void AddC(double x, double z, double r, double b, double t, int kind)
            {
                long kx = (long)Math.Round(x * 40.0), kz = (long)Math.Round(z * 40.0);
                if (!seen.Add(kx * 4000003L + kz) || t - b < 0.25) return;
                cand.Add(new[] { kx, kz, x, z, r, b, t, kind });
            }
            foreach (double ahead in new[] { 2.0, 6.5 })
                foreach (var c in world.Ground.colliders_near(bx + tvx * ahead, bz + tvz * ahead))
                {
                    if (c.has("tape")) continue;
                    double b0 = c.get_f("base", sim.y - 0.3);
                    double top = c.has("fence") ? b0 + 1.2 : c.get_f("top", c.get_f("ceil", b0 + 1.2));
                    AddC(c.f("x"), c.f("z"), c.f("r"), b0, top, c.has("top") ? 0 : 2);
                }
            if (_rocks != null)
            {
                _stones.Clear();
                _rocks.StonesNear(bx + tvx * 5.0, bz + tvz * 5.0, 9f, _stones);
                foreach (var s in _stones) AddC(s[0], s[1], s[2], s[3], s[4], 0);
            }
            var keep = new Dictionary<long, int>();
            foreach (var cd in cand)
            {
                double cx = cd[2], cz = cd[3];
                if (Math.Sqrt((cx - bx) * (cx - bx) + (cz - bz) * (cz - bz)) > NEAR_LOOK) continue;
                // walk the arc: the closest head-to-surface distance and when
                double best = double.MaxValue, bt = 0.0, bside = 0.0, bup = 0.0;
                double px = bx, pz = bz, ang = crs;
                for (double t = 0.0; t <= NEAR_T; t += NEAR_STEP)
                {
                    double dx = Math.Cos(ang), dz = -Math.Sin(ang), rtx = -dz, rtz = dx;
                    double hx = px + dx * hAl + rtx * hLt, hz = pz + dz * hAl + rtz * hLt;
                    double relx = cx - hx, relz = cz - hz;
                    double hor = Math.Max(0.0, Math.Sqrt(relx * relx + relz * relz) - cd[4]);
                    double vy = hy > cd[6] ? hy - cd[6] : hy < cd[5] ? cd[5] - hy : 0.0;
                    double dist = Math.Sqrt(hor * hor + vy * vy);
                    if (dist < best)
                    {
                        best = dist; bt = t;
                        bside = relx * rtx + relz * rtz >= 0.0 ? 1.0 : -1.0;
                        bup = hy > cd[6] ? -vy : vy;
                    }
                    px += dx * va * NEAR_STEP; pz += dz * va * NEAR_STEP;
                    ang += _nTurn * NEAR_STEP;
                }
                int kind = (int)cd[7];
                double size = Math.Max(cd[6] - cd[5], cd[4] * 1.5);
                double reach = Math.Clamp(NEAR_MAX * (0.6 + 0.5 * size), NEAR_MAX * 0.8, 4.0);
                long key = (long)cd[0] * 4000003L + (long)cd[1];
                _nstate.TryGetValue(key, out int st);
                long id = NearId(key);
                if (st == 2) { if (bt > 0.0 || best < reach * 1.5) keep[key] = 2; continue; }
                if (best > reach || bt <= 0.0 || bt >= NEAR_T - NEAR_STEP) { if (st == 1) _pass.Forget(id); continue; }
                if (st == 0)
                {
                    if (bt < NEAR_PEAK + NEAR_LEAD)
                    {
                        _pass.QueueNear(id, (int)(((long)cd[0] * 73856093) ^ ((long)cd[1] * 19349663)), (float)va, (float)best, (float)bside, (float)bup, kind, (float)size, 0.85f);
                        keep[key] = 1;
                    }
                    continue;
                }
                keep[key] = 1;
                if (bt <= NEAR_PEAK)
                {
                    var pcm = _pass.Take(id);
                    if (pcm == null || pcm.Length == 0) continue;
                    keep[key] = 2;
                    if (_nGap > 0.0 && best > 0.5) continue;   // a row of them: not every one (the closest still plays)
                    // closer = much louder; faster = louder; a big face (boulder) is heard further and deeper
                    double skk = 0.4 * size;
                    double loud = Math.Clamp((va - 3.0) / 14.0, 0.25, 1.2) * Math.Pow(Math.Clamp((0.35 + skk) / (best + 0.12 + skk), 0.08, 1.6), 0.9);
                    loud *= (kind == 0 ? 1.0 : 0.9) * Math.Pow(Math.Clamp(size, 0.5, 2.5), 0.6);
                    PlayOn(_nearPl, ref _nearI, Pcm16("near", pcm, 2), -6.0 + 20.0 * Math.Log10(Math.Max(loud, 0.001)), wind);
                    _nGap = 0.05;
                    NearPlayed++;
                }
            }
            foreach (var kv in _nstate) if (!keep.ContainsKey(kv.Key) && kv.Value == 1) _pass.Forget(NearId(kv.Key));
            _nstate.Clear();
            foreach (var kv in keep) _nstate[kv.Key] = kv.Value;
        }

        /// (tests) what has played: close pass-bys; the bed's controls now
        public int NearPlayed { get; private set; }
        public string Probe => $"tyres rms {_rmsGravel:0.0000} bed rms {_rmsBed:0.0000} chain vol {ChainVolume:0.000} wind {_wind:0.00} roll {_roll:0.00} gravel amp {_gAmp:0.000} speed {_gSpeed:0.0} skid {_skid:0.00} fw clicks/s {_fwClicks:0} amp {_fwAmp:0.00} shake {_fwShake:0.00} open {_vast:0.00}/{_vastLvl:0.00} vast loops {_vastPl.Count}";
    }
}
