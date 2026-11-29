using Runout.Config;
using Runout.Sim;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.Game
{
    /// The ride's dust, grit and dirt clods (Godot: fx/ride_dust.gd + the dust parts of game.gd's ride_fx / on_landing /
    /// burst / _body_parts / _crash_dust, same rules and numbers): every physics step the tyres' state goes in (Feed, from
    /// IRideHost.ride_fx); every drawn frame the tyre contact patches spray small sources into the smoke sim along the path
    /// they swept (back off the tread, in gusts), the bike + rider are solids the air flows round (the wheels spin it), the
    /// grit is flung by GritSpray's tyre model, clods are thrown in carves / skids / from slow pedal stamps; landings blast a
    /// ring of dust out from under both tyres, crashes puff where the ragdoll slams down and where the bike slides.
    /// Added by RideBootstrap; draws through a global CustomPassVolume (SmokePass).
    public sealed class RideDust : MonoBehaviour
    {
        public SmokeSim Sim { get; private set; }
        public Grit Grit { get; private set; }
        [Tooltip("overall brightness of the dust on top of the sun / sky")] public float brightness = 1f;
        [Tooltip("x HDRP's sun (lux / PI) for the dust")] public float sunGain = 1f;
        [Tooltip("x the sky light for the dust")] public float skyGain = 1f;
        [Tooltip("fx density (Godot Settings fx_density)")] public float fxDensity = 1f;

        BikeSim _st;
        IGround _ground;
        WorldStreamer _world;
        BikeDraw _draw;
        Tune _tune;
        SmokePass _pass;
        CustomPassVolume _vol;
        GritSpray _spray = new GritSpray();

        // physics-step feed (Godot coordinates), read by the frame
        bool _feedOn, _frontOn;
        float _feedAge = 9f, _frontAge = 9f;
        Vector3 _feedP, _feedV, _frontP, _frontV;
        Vector3 _feedPrev = Vector3.positiveInfinity, _frontPrev = Vector3.positiveInfinity;
        float _feedRate, _frontRate;
        Color _feedCol = new Color(0.8f, 0.68f, 0.52f);
        float _pulseT;
        // the grit state (Godot space): the bike's velocity, heading, wheelspin / lock, sideways slide, load, looseness, bumps
        Vector3 _gVb, _gDir;
        float _gLong, _gLat, _gLoad = 1f, _gLoose = 1f, _gBump;
        float _chunkAcc;
        readonly System.Random _rng = new System.Random(11);
        float R() => (float)_rng.NextDouble();

        static readonly Color GRASS_SOIL_DUST = new Color(0.52f, 0.4f, 0.28f);
        static readonly Color DIRT_CHUNK = new Color32(0x7a, 0x55, 0x34, 255), ROCK_CHUNK = new Color32(0x8d, 0x8a, 0x84, 255), GRASS_CHUNK = new Color32(0x4f, 0x8a, 0x2e, 255);
        const float PATCH_R = 0.2f, PATCH_BACK = 0.18f, PATCH_LAG = 1f / 120f;
        const float CRASH_DUST_BODY = 0.08f, CRASH_DUST_BIKE = 0.15f, CRASH_DEBRIS = 0.2f;

        public void Init(BikeSim st, IGround ground, WorldStreamer world, BikeDraw draw, Tune tune)
        {
            _st = st; _ground = ground; _world = world; _draw = draw; _tune = tune;
            Sim = new SmokeSim { ground = ground };
            if (tune != null) Sim.tune = tune.get;
            if (!Sim.Ok) { Sim.Dispose(); Sim = null; }
            Grit = new Grit();
            if (!Grit.Ok) { Grit.Dispose(); Grit = null; }
            var go = new GameObject("Dust (custom pass)");
            go.transform.SetParent(transform, false);
            _vol = go.AddComponent<CustomPassVolume>();
            _vol.isGlobal = true;
            _vol.injectionPoint = CustomPassInjectionPoint.BeforePostProcess;
            _pass = (SmokePass)_vol.AddPassOfType(typeof(SmokePass));
            _pass.name = "Dust + grit";
            _pass.dust = this;
            Debug.Log($"RIDEDUST sim={(Sim != null)} grit={(Grit != null)}");
        }

        double T(string k, double d) => _tune != null ? _tune.get(k, d) : d;

        /// the dust colour of the ground at (x, z) (Godot game.gd ground_dust; sRGB)
        public Color GroundDust(double x, double z, long s)
        {
            if (s == 2) return new Color32(0xee, 0xf6, 0xfa, 255);
            if (s == 0) return GRASS_SOIL_DUST;
            if (_world == null || _world.Field == null) return new Color(0.62f, 0.5f, 0.38f);
            _world.Field.color_pre(x, z);
            var c = _world.Field.cl_d;
            return new Color((float)c.R * 0.82f, (float)c.G * 0.82f, (float)c.B * 0.82f).gamma;
        }

        // ------------------------------------------------------------ physics step (IRideHost.ride_fx)
        /// Godot game.gd ride_fx, the dust / clod part. f = heading (Godot), va = |speed|
        public void RideFx(double dtd, V3 fv, double vad, bool inWater)
        {
            if (_st == null) return;
            var st = _st;
            float dt = (float)dtd, va = (float)vad;
            var f = new Vector3((float)fv.x, 0f, (float)fv.z);
            float bb = (float)st.BB_REAR, L = (float)st.L;
            var rear = new Vector3((float)st.x - f.x * bb, (float)st.y + 0.03f, (float)st.z - f.z * bb);
            var front = new Vector3((float)st.x + f.x * (L - bb), (float)st.y + 0.03f, (float)st.z + f.z * (L - bb));
            long s = st.surf;
            Color dcol = GroundDust(rear.x, rear.z, s);
            bool sand = s == 3, dirt = s == 1;
            bool skid = st.skid_fx;
            bool on = !st.air && va > 0.6f && !inWater && !st.crash_on;
            if (on)
            {
                var side = new Vector3(-f.z, 0, f.x);
                float latA = Mathf.Abs((float)(st.v * st.yaw_rate));
                float turnDir = Mathf.Sign((float)st.yaw_rate);
                float carveK = Mathf.Clamp01((latA - 1.5f) / 6f);
                float fastK = Mathf.Clamp01((va - 8f) / 6f);
                float dustK = Mathf.Clamp01((va - 5f) / 9f);
                float pedal = (float)st.pedal;
                float rate;
                if (dirt) rate = fastK * 14 + dustK * 280f + Mathf.Clamp01(va / 7f) * 12f + (skid ? 50f : 0f) + carveK * 60 + pedal * (va < 3 ? 6f : 0f);
                else if (sand) rate = fastK * 10 + dustK * 240f + Mathf.Clamp01(va / 7f) * 10f + (skid ? 40f : 0f) + carveK * 45 + pedal * (va < 3 ? 4f : 0f);
                else rate = (skid ? 14f : 0f) + carveK * 12;
                float fxd = fxDensity;
                float gLong0 = 0f;
                if (skid) gLong0 = -va;
                else if (st.a_pedal > 6.0) gLong0 = Mathf.Clamp(((float)st.a_pedal - 6f) * 0.8f, 0f, 7f);
                float slideK = Mathf.Clamp01(Mathf.Abs(va * Mathf.Sin(Mathf.Clamp((float)st.slip_w, -1.2f, 1.2f))) / 4f);
                float spinK = Mathf.Clamp01(gLong0 / 7f);
                float loadK = Mathf.Clamp(0.55f + 0.45f * (float)st.n_rear / 9.81f, 0.4f, 1.2f);
                rate *= loadK * (1f + slideK * 0.5f + spinK * 0.4f);
                var rearD = Patch(rear); var frontD = Patch(front);
                float dOut = turnDir * (carveK * 3.5f + slideK * 2.5f);
                float dBack = va * 0.3f * (1 - carveK * 0.55f) + spinK * 2.2f;
                var dEv = new Vector3(-f.x * dBack + side.x * dOut, 0.7f + carveK * 0.4f + dustK * 1.4f, -f.z * dBack + side.z * dOut);
                float dA = dirt ? (skid ? 0.62f : 0.45f) : (sand ? (skid ? 0.55f : 0.4f) : 0.26f);
                _gVb = f * (float)st.v; _gDir = f;
                _gLong = gLong0;
                _gLat = va * Mathf.Sin(Mathf.Clamp((float)st.slip_w, -1.2f, 1.2f));
                _gLoad = Mathf.Clamp((float)st.n_rear / 9.81f, 0f, 2f);
                _gLoose = (sand ? 1.5f : (dirt ? 1f : 0.35f)) * (0.75f + 0.5f * Mathf.Clamp01((float)st.loose));
                _gBump = Mathf.Clamp01((Mathf.Abs((float)st.vw_r) - 2.5f) / 3.5f);
                Feed(rearD, dEv, rate * fxd, dcol, dA);
                var fEv = new Vector3(-f.x * dBack * 0.4f + side.x * dOut * 0.6f, 0.5f + carveK * 0.3f, -f.z * dBack * 0.4f + side.z * dOut * 0.6f);
                FeedFront(frontD, fEv, st.front_air ? 0f : rate * fxd * 0.35f, dA);
                // a hard skid on loose ground: a real cloud now and then
                _cloudT -= dt;
                if ((dirt || sand) && skid && va > 5 && _cloudT <= 0)
                {
                    _cloudT = 0.45f;
                    Cloud(rear, dEv * 0.5f, dcol, 2.2f + va * 0.08f, 0.9f);
                }
                // dirt clods (fx.chunk): carves, skids, slow pedal stamps
                float cr = 0f;
                if (dirt) cr = (skid ? 30f : 0f) + carveK * 28 + pedal * (va < 8 ? 9f : 2f);
                else if (sand) cr = (skid ? 18f : 0f) + carveK * 16 + pedal * (va < 8 ? 4f : 1f);
                else if (skid) cr = 6f;
                _chunkAcc += dt * cr * fxd;
                while (_chunkAcc > 1f)
                {
                    _chunkAcc -= 1f;
                    float outv = carveK > 0.05f ? turnDir * carveK * (2.5f + R() * 3.5f) : (R() - 0.5f) * 1.2f;
                    float back = (1.5f + va * 0.35f) * (1 - carveK * 0.6f);
                    var ev = new Vector3(-f.x * back + side.x * outv, 1 + R() * 2.2f, -f.z * back + side.z * outv);
                    Color cc = dirt ? (R() < 0.7f ? DIRT_CHUNK : ROCK_CHUNK) : (sand ? dcol * 0.8f : GRASS_CHUNK);
                    _clods.Add((rear, ev, cc, 0.022f));
                }
            }
            else
            {
                Feed(rear, Vector3.zero, 0f, dcol, 0f);
                FeedFront(front, Vector3.zero, 0f, 0f);
            }
        }
        float _cloudT;
        readonly System.Collections.Generic.List<(Vector3 p, Vector3 v, Color c, float size)> _clods = new System.Collections.Generic.List<(Vector3, Vector3, Color, float)>();
        readonly System.Collections.Generic.List<(Vector3 p, Vector3 v, float spread, float rate, Color col, float t)> _gritBursts = new System.Collections.Generic.List<(Vector3, Vector3, float, float, Color, float)>();

        /// the contact patch on the drawn ground (Godot _dust_patch, without the drawn tyre's sideways offset)
        Vector3 Patch(Vector3 p)
        {
            float top = _ground != null ? (float)_ground.top_height(p.x, p.z) : p.y;
            return new Vector3(p.x, Mathf.Max(top, p.y - 0.03f) + 0.03f, p.z);
        }

        void Feed(Vector3 rear, Vector3 throwV, float rate, Color col, float alpha)
        {
            _feedAge = 0f;
            _feedOn = Sim != null && rate > 0.5f && alpha > 0f;
            if (!_feedOn) return;
            _feedP = rear + new Vector3(0, 0.08f, 0);
            _feedV = throwV;
            _feedRate = rate * alpha * alpha * 2.2f * (float)T("dustAmount", 1.0);
            Sim.Tint(col);
            _feedCol = col;
        }

        void FeedFront(Vector3 front, Vector3 throwV, float rate, float alpha)
        {
            _frontAge = 0f;
            _frontOn = Sim != null && rate > 0.5f && alpha > 0f;
            if (!_frontOn) return;
            _frontP = front + new Vector3(0, 0.08f, 0);
            _frontV = throwV;
            _frontRate = rate * alpha * alpha * 2.2f * (float)T("dustFront", 0.35) / 0.35f;
        }

        // ------------------------------------------------------------ events (Godot coordinates in, like the physics)
        /// a landing (Godot game.gd on_landing + ride_dust.gd landing_dust): dust squeezed out from under each tyre
        public void Landing(double airTime, double impact)
        {
            if (_st == null || Sim == null || airTime <= 0.3) return;
            var st = _st;
            long ls = _ground != null ? _ground.surface(st.x, st.z) : 1;
            if (ls == 2) return;
            var f = new Vector3((float)st.fwd().x, 0, (float)st.fwd().z);
            float bb = (float)st.BB_REAR, L = (float)st.L;
            float amount = (ls == 1 ? 1f : ls == 3 ? 0.85f : 0.3f) * Mathf.Clamp((float)airTime / 0.8f, 0.4f, 1.3f) * (float)T("dustLanding", 1.0);
            if (amount <= 0f) return;
            Color col = GroundDust(st.x, st.z, ls);
            var vel = U(f * (float)st.v);
            float k = Mathf.Clamp(((float)impact - 1.5f) / 7f, 0.1f, 1f);
            foreach (var tp in new[] { new Vector3((float)st.x - f.x * bb, (float)st.y, (float)st.z - f.z * bb), new Vector3((float)st.x + f.x * (L - bb), (float)st.y, (float)st.z + f.z * (L - bb)) })
            {
                Vector3 at = P(tp + new Vector3(0, 0.08f, 0));
                Sim.Burst(at, vel * 0.25f + new Vector3(0, 0.3f + k * 0.6f, 0), 0.26f + k * 0.12f, (40f + 120f * k) * amount, 0.8f + k * 2.4f, 0.07f + k * 0.05f, col, 18f);
                GritBurst(at, vel * 0.3f + new Vector3(0, 0.8f + k * 1.2f, 0), 1f + k * 2.5f, 700f * k * amount, 0.06f, col);
            }
            Sim.Tint(col);
        }

        /// IRideHost.burst (rock knocks, landings into rocks): a dust puff + clods (Godot game.gd burst)
        public void Burst(V3 pos, long n, long s, double power)
        {
            if (s == 2) return;
            Color dc = GroundDust(pos.x, pos.z, s);
            Vector3 p = P(new Vector3((float)pos.x, (float)pos.y, (float)pos.z));
            float pw = (float)power;
            if (Sim != null)
            {
                float amount = (s == 1 ? 1f : s == 3 ? 0.8f : 0.45f) * Mathf.Clamp(n / 20f, 0.4f, 2f) * (float)T("dustLanding", 1.0);
                Sim.Burst(p + new Vector3(0, 0.25f, 0), new Vector3(0, 0.6f, 0), 0.5f + pw * 0.25f, 30f * amount, 1.2f + pw * 1.4f, 0.15f, dc);
            }
            if (Grit == null) return;
            for (int i = 0; i < n; i += 2)
            {
                float a = R() * Mathf.PI * 2f, r = (0.6f + R()) * pw;
                Color cc = s == 1 ? DIRT_CHUNK : (s == 3 ? dc * 0.8f : (R() < 0.5f ? GRASS_CHUNK : ROCK_CHUNK));
                Grit.Clod(p + new Vector3(0, 0.05f, 0), new Vector3(Mathf.Cos(a) * r * 0.9f, 1.2f + R() * 1.8f * pw, Mathf.Sin(a) * r * 0.9f), cc, 0.028f);
            }
        }

        /// a fence / sign smash: a pale puff (Godot game.gd smash)
        public void Smash(V3 pos)
        {
            if (Sim == null) return;
            Sim.Burst(P(new Vector3((float)pos.x, (float)pos.y + 0.1f, (float)pos.z)) + new Vector3(0, 0.25f, 0), new Vector3(0, 0.6f, 0), 0.65f, 15f, 2.04f, 0.15f, new Color32(0xcd, 0xb8, 0x94, 255));
        }

        void Cloud(Vector3 posG, Vector3 velG, Color col, float size, float density)
        {
            Sim?.Burst(P(posG) + new Vector3(0, 0.3f, 0), U(velG) + new Vector3(0, 0.5f, 0), size * 0.32f, density * 22f, 1.6f + size * 0.3f, 0.22f, col);
        }

        void GritBurst(Vector3 p, Vector3 v, float spread, float rate, float secs, Color col)
        {
            if (Grit == null || rate <= 0f) return;
            _gritBursts.Add((p, v, spread, rate, col, secs));
        }

        static Vector3 P(Vector3 g) => GodotSpace.P(g);
        static Vector3 U(Vector3 gdir) => GodotSpace.W(gdir);

        // ------------------------------------------------------------ per drawn frame
        void LateUpdate()
        {
            if (_st == null) return;
            float dt = Time.deltaTime;
            if (Sim != null)
            {
                Sim.sunGain = sunGain; Sim.skyGain = skyGain;
                var mv = _world != null ? _world.GetComponent<MarkingView>() : null;
                Sim.wind = mv != null ? mv.WindDir * mv.WindNow * 0.6f : new Vector2(1f, 0.3f);
                _feedAge += dt; _frontAge += dt;
                if (_feedAge > 0.1f) _feedOn = false;
                if (_frontAge > 0.1f) _frontOn = false;
                _pulseT += dt;
                float gust = (float)T("dustGust", 2.6);
                float pulse = Mathf.Clamp(0.9f + (Mathf.PerlinNoise(_pulseT * 0.6f, 3.1f) - 0.5f) * 1.4f * gust, 0.35f, 2.6f);
                _feedPrev = SprayPatch(_feedOn, _feedP, _feedPrev, _feedV, _feedRate * pulse, _feedCol, true, dt);
                float fpulse = Mathf.Clamp(0.9f + (Mathf.PerlinNoise(_pulseT * 0.6f + 500f, 7.7f) - 0.5f) * 1.4f * gust, 0.35f, 2.6f);
                _frontPrev = SprayPatch(_frontOn, _frontP, _frontPrev, _frontV, _frontRate * fpulse, _feedCol, false, dt);
                if (_st.crash_on) CrashDust(dt); else { _rdAir = null; BodyParts(); }
                Vector3 focus = _draw != null && _draw.HasFollow ? _draw.FollowPos : P(new Vector3((float)_st.x, (float)_st.y, (float)_st.z));
                Vector3 fwd = _draw != null && _draw.HasFollow ? _draw.FollowFwd : U(new Vector3((float)_st.fwd().x, 0, (float)_st.fwd().z));
                Sim.Step(dt, focus, fwd);
            }
            if (Grit != null)
            {
                Grit.grainScale = (float)T("dustGritSize", 1.0);
                for (int i = _gritBursts.Count - 1; i >= 0; i--)
                {
                    var b = _gritBursts[i];
                    Grit.Emit(b.p, b.v, b.spread, b.rate, b.col, dt);
                    b.t -= dt;
                    if (b.t <= 0f) _gritBursts.RemoveAt(i); else _gritBursts[i] = b;
                }
                foreach (var c in _clods) Grit.Clod(P(c.p), U(c.v), c.c, c.size);
                _clods.Clear();
                Grit.Update(dt, Sim);
            }
        }

        /// Godot ride_dust.gd _patch: small sources along the path the patch swept this frame, each spraying its own way;
        /// grit flung off the tread (GritSpray). p / prev / v in Godot space. Returns the new "previous" point.
        Vector3 SprayPatch(bool on, Vector3 p, Vector3 prev, Vector3 v, float rate, Color col, bool rear, float dt)
        {
            if (!on || rate <= 0f) return Vector3.positiveInfinity;
            Vector3 from = !float.IsInfinity(prev.x) && (prev - p).magnitude < 2f ? prev : p;
            int k = Mathf.Clamp(Mathf.CeilToInt((p - from).magnitude / 0.15f), 1, 5);
            var mvv = new Vector3(p.x - from.x, 0f, p.z - from.z);
            Vector3 back = Vector3.zero;
            if (mvv.sqrMagnitude > 1e-6f) back = -mvv.normalized * (PATCH_BACK + Sim.speed * PATCH_LAG);
            Vector3 p0 = p;
            from += back; p += back;
            float sp = v.magnitude;
            float cone = (float)T("dustWidth", 8.0) * Mathf.Deg2Rad;
            float throwK = (float)T("dustThrow", 1.0), upK = (float)T("dustKickUp", 1.0), outK = (float)T("dustPushOut", 1.0);
            float fast = Mathf.Clamp01((Sim.speed - 3f) / 9f);
            for (int i = 0; i < k; i++)
            {
                Vector3 at = Vector3.Lerp(from, p, (i + 1f) / k);
                float yaw = (R() - 0.5f) * cone;
                Vector3 jv = Quaternion.AngleAxis(-yaw * Mathf.Rad2Deg, Vector3.up) * v * (0.6f + R() * 0.8f) * throwK + new Vector3(0, R() * (0.45f + sp * 0.12f) * upK, 0);
                Sim.AddSource(P(at), U(jv * (1f + fast * 0.5f)), PATCH_R, rate * 14f / k, 10f, (0.03f + R() * 0.05f + fast * 0.08f) * outK, col);
            }
            // grit: only when the tread scrubs (slide / spin / lock) or a bump kicks it
            bool slipOn = Mathf.Abs(_gLong) + Mathf.Abs(_gLat) > 1f || _gBump > 0.05f;
            float gk = Mathf.Clamp01((Sim.speed - (float)T("dustGritFrom", 30.0) / 3.6f) / 5f);
            if (Grit != null && slipOn && _gDir != Vector3.zero)
            {
                float gRate = rate * 4f * Mathf.Max(gk, 0.6f) * (float)T("dustGrit", 1.0);
                float surf = rear ? Vector3.Dot(_gVb, _gDir) + _gLong : Vector3.Dot(_gVb, _gDir);
                float lat = rear ? _gLat : _gLat * 0.5f;
                var o = _spray.Spray(p.x, p.y, p.z, _gVb.x, _gVb.z, _gDir.x, _gDir.z, -_gDir.z, _gDir.x,
                    Mathf.Max(surf, 0f), lat, _gLoad, _gLoose, gRate, (float)T("dustGritThrow", 1.4) / 1.4f, _gBump);
                float wk = (float)T("dustGritWidth", 1.0);
                for (int i = 0; i < GritSpray.N; i++)
                {
                    int b = i * GritSpray.STRIDE;
                    Grit.Emit(P(new Vector3(o[b], o[b + 1], o[b + 2])), U(new Vector3(o[b + 3], o[b + 4], o[b + 5])), o[b + 6] * wk, o[b + 7], col, dt);
                }
            }
            return p0;
        }

        /// the bike and rider as solids the air goes round: two spinning wheels, the frame, the body (Godot _body_parts)
        void BodyParts()
        {
            var st = _st;
            Vector3 base0 = _draw != null && _draw.HasFollow ? _draw.FollowPos : P(new Vector3((float)st.x, (float)st.y, (float)st.z));
            Vector3 f = U(new Vector3((float)st.fwd().x, 0, (float)st.fwd().z)).normalized;
            Vector3 vel = f * (float)st.v + new Vector3(0, st.air ? (float)st.vy : 0f, 0);
            float rr = (float)st.RWR, rf = (float)st.RWF, bb = (float)st.BB_REAR, L = (float)st.L;
            Vector3 rear = base0 - f * bb + new Vector3(0, rr, 0), front = base0 + f * (L - bb) + new Vector3(0, rf, 0);
            Vector3 axisW = Vector3.Cross(Vector3.up, f);   // (spin x r gives the tread's speed: backwards at the bottom)
            Sim.SetBody(rear, vel, rr * 1.05f, axisW * ((float)st.v / rr), false, 6f);
            Sim.SetBody(front, vel, rf * 1.05f, axisW * ((float)st.v / rf), false, 6f);
            Sim.SetBody((rear + front) * 0.5f + new Vector3(0, 0.08f, 0), vel, 0.24f, Vector3.zero, true, 40f);
            Sim.SetBody(base0 + new Vector3(0, rr + 0.45f, 0) - f * 0.05f, vel, 0.3f, Vector3.zero, true, 40f);
        }

        // the crash: puffs where ragdoll parts slam down / slide, the bike scraping along (Godot _crash_dust)
        bool[] _rdAir;
        Vector3[] _rdPrev;
        void CrashDust(float dt)
        {
            var rv = _draw != null ? _draw.rider : null;
            var rag = rv != null ? rv.ragdoll : null;
            float amt = (float)T("dustLanding", 1.0);
            int made = 0;
            if (rag != null && rag.active && _ground != null && dt > 0f)
            {
                int n = rag.p.Length;
                if (_rdAir == null || _rdAir.Length != n)
                {
                    _rdAir = new bool[n]; _rdPrev = new Vector3[n];
                    for (int i = 0; i < n; i++)
                    {
                        var q = rag.p[i];
                        _rdAir[i] = q.y - _ground.height(q.x, q.z) > 0.3;
                        _rdPrev[i] = new Vector3((float)q.x, (float)q.y, (float)q.z);
                    }
                }
                for (int i = 0; i < n; i++)
                {
                    var q = rag.p[i];
                    var pp = new Vector3((float)q.x, (float)q.y, (float)q.z);
                    Vector3 v = (pp - _rdPrev[i]) / dt;
                    _rdPrev[i] = pp;
                    float g = (float)_ground.height(q.x, q.z);
                    float above = pp.y - g;
                    if (above > 0.3f) { _rdAir[i] = true; continue; }
                    if (above > 0.2f) continue;
                    long s = _ground.surface(q.x, q.z);
                    if (s == 2) continue;
                    float hs = new Vector2(v.x, v.z).magnitude;
                    Vector3 at = P(new Vector3(pp.x, g + 0.1f, pp.z));
                    Color col = GroundDust(q.x, q.z, s);
                    if (_rdAir[i])
                    {
                        _rdAir[i] = false;
                        float hit = Mathf.Max(0f, -v.y) + hs * 0.35f;
                        if (hit > 1.5f && made < 6)
                        {
                            float k = Mathf.Clamp((hit - 1.5f) / 6f, 0.15f, 1f);
                            Vector3 vu = U(v);
                            Sim.Burst(at, new Vector3(vu.x * 0.25f, 0.6f + k * 0.8f, vu.z * 0.25f), 0.3f + k * 0.25f, (50f + 110f * k) * amt * CRASH_DUST_BODY, 1.2f + k * 2.2f, 0.08f + k * 0.05f, col, 20f);
                            GritBurst(at, new Vector3(vu.x * 0.3f, 0.8f + k * 1.6f, vu.z * 0.3f), 1f + k * 2.5f, 600f * k * amt * 0.2f * CRASH_DEBRIS, 0.06f, col);
                            made++;
                        }
                    }
                    else if (hs > 1.2f && made < 10)
                    {
                        Vector3 vu = U(v);
                        Sim.AddSource(at, new Vector3(vu.x * 0.3f, 0.4f, vu.z * 0.3f), 0.25f, Mathf.Min(hs, 6f) * 4f * amt * CRASH_DUST_BODY, 6f, 0.3f, col);
                        made++;
                    }
                }
            }
            var st = _st;
            long bs = _ground != null ? _ground.surface(st.x, st.z) : 1;
            if (Mathf.Abs((float)st.v) > 0.6f && bs != 2 && st.crash_t > 0.25 && _ground != null)
            {
                float g2 = (float)_ground.height(st.x, st.z);
                float ba = bs == 1 ? 1f : (bs == 3 ? 0.85f : 0.3f);
                var f = new Vector3((float)st.fwd().x, 0, (float)st.fwd().z);
                Color col = GroundDust(st.x, st.z, bs);
                foreach (float e in new[] { -0.5f, 0.5f })
                    Sim.AddSource(P(new Vector3((float)st.x + f.x * e, g2 + 0.1f, (float)st.z + f.z * e)), U(f * (float)st.v * 0.3f) + new Vector3(0, 0.6f, 0),
                        0.3f, Mathf.Min(Mathf.Abs((float)st.v), 10f) * 9f * ba * CRASH_DUST_BIKE, 8f, 0.5f, col);
            }
        }

        void OnDestroy()
        {
            Sim?.Dispose();
            Grit?.Dispose();
        }
    }
}
