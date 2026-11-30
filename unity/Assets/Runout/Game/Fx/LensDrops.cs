using System;

namespace Runout.Game
{
    /// Water drops on the camera lens as mass points (port of Godot fx/LensDropsCs.cs, same numbers; after Nakata, Kakimoto &
    /// Nishita, "Real-Time Animation of Droplets on a Hydrophobic Windshield", and Kaneda et al. 1993):
    ///  * pinning (contact-angle hysteresis) holds a drop until the push beats it: ~ radius, noisy over the glass, so drops
    ///    stop and go and meander
    ///  * gravity ~ r^3, the air over the glass ~ r^2 x airspeed^2: at speed the big drops let go first, small beads stay
    ///  * a fresh drop clings (`hold`), sags toward the push as it nears letting go, then runs with a small wander + stick-slip
    ///  * a running drop leaves beads behind it and swallows what it hits (volume kept); its path is a rivulet (Trails)
    /// Units: screen heights; x in 0..aspect, y 0..1 DOWN the screen. Plain C# (no Unity): LensFx steps it and uploads Drops /
    /// Trails to the GPU (Resources/Lens/LensDrop.shader draws them into the lens normal map).
    public sealed class LensDrops
    {
        public const int MAX = 1800;
        /// floats a drawn instance: along (x, y), across (x, y) | centre (x, y), 0, 0 | k (0 round .. 1 streak, 2 = rivulet),
        /// height, heading (cos, sin)
        public const int STRIDE = 12;
        const float SIZE = 1.215f;
        const float G = 1.4f;
        const float PIN = 0.00028f * SIZE * SIZE;
        const float AIR = 0.43f * SIZE;
        const float FRICTION = 0.0019f * SIZE * SIZE;
        const float KINETIC = 0.65f;
        const float R_MIN = 0.0012f * SIZE;
        const float V_MAX = 3.0f;
        const float FAN = 0.55f;
        const float HOLD_EASE = 0.3f;
        const float WANDER = 0.12f;
        const float GLASS_TURN = 0.15f;
        const float PATH_TURN = 0.1f;
        const float WANDER_RATE = 5f;
        const float STUTTER = 0.8f;
        const float TAU = 6.2831853f;

        readonly float[] _x = new float[MAX], _y = new float[MAX], _r = new float[MAX];
        readonly float[] _vx = new float[MAX], _vy = new float[MAX], _trav = new float[MAX];
        readonly float[] _px = new float[MAX], _py = new float[MAX];
        readonly bool[] _mov = new bool[MAX];
        readonly float[] _age = new float[MAX], _hold = new float[MAX], _wan = new float[MAX], _seed = new float[MAX];
        readonly float[] _fx = new float[MAX], _fy = new float[MAX], _load = new float[MAX];
        readonly bool[] _splat = new bool[MAX];
        int _n, _tn;
        readonly Random _rng = new Random(1234);
        float _rainAcc;
        /// what LensFx uploads: Count() drops / TrailCount() rivulet segments, STRIDE floats each
        public readonly float[] Drops = new float[MAX * STRIDE], Trails = new float[MAX * STRIDE];
        const float CELL = 0.04f;
        int[] _head = Array.Empty<int>();
        readonly int[] _next = new int[MAX];

        public int Count => _n;
        public int TrailCount => _tn;
        public void Clear() { _n = 0; _tn = 0; _rainAcc = 0f; }

        float Rnd() => (float)_rng.NextDouble();
        float RandR(float rmin, float rmax) => (rmin + (rmax - rmin) * MathF.Pow(Rnd(), 2.6f)) * SIZE;

        public void Add(float x, float y, float r, float hold = 0f)
        {
            if (r < R_MIN) return;
            if (_n >= MAX)
            {   // full: drop the smallest of a few
                int lo = _rng.Next(_n);
                for (int k = 0; k < 6; k++) { int j = _rng.Next(_n); if (_r[j] < _r[lo]) lo = j; }
                if (_r[lo] >= r) return;
                Set(lo, x, y, r, hold);
                return;
            }
            Set(_n++, x, y, r, hold);
        }

        void Set(int i, float x, float y, float r, float hold)
        {
            _age[i] = 0f; _hold[i] = hold; _fx[i] = 0f; _fy[i] = 1f; _load[i] = 0f; _splat[i] = hold > 0.25f; _wan[i] = (Rnd() - 0.5f) * WANDER; _seed[i] = Rnd() * 100f;
            _x[i] = x; _y[i] = y; _px[i] = x; _py[i] = y; _r[i] = r; _vx[i] = 0f; _vy[i] = 0f; _trav[i] = 0f; _mov[i] = false;
        }

        /// a splash: count drops over the screen (more low down), sized rmin..rmax (screen heights)
        public void Splash(int count, float aspect, float rmin, float rmax)
        {
            for (int k = 0; k < count; k++)
            {
                float x = Rnd() * aspect, y = 1f - MathF.Pow(Rnd(), 0.7f), r = RandR(rmin, rmax);
                Add(x, y, r, 0.45f + 0.35f * Rnd());
                if (r > 0.006f * SIZE)
                {   // a big splat throws a ring of fine mist beads round it
                    int sat = 3 + _rng.Next(5);
                    for (int j = 0; j < sat; j++)
                    {
                        float a = Rnd() * TAU, d = r * (1.4f + 1.6f * Rnd());
                        Add(x + MathF.Cos(a) * d, y + MathF.Sin(a) * d, r * (0.1f + 0.14f * Rnd()), 0.6f);
                    }
                }
            }
        }

        static float Hash(int x, int y)
        {
            uint h = (uint)(x * 374761393 + y * 668265263);
            h = (h ^ (h >> 13)) * 1274126177u;
            return ((h ^ (h >> 16)) & 0xffffff) / 16777215f;
        }

        static float Noise(float x, float y)
        {
            int ix = (int)MathF.Floor(x), iy = (int)MathF.Floor(y);
            float fx = x - ix, fy = y - iy;
            fx = fx * fx * (3f - 2f * fx); fy = fy * fy * (3f - 2f * fy);
            float a = Hash(ix, iy), b = Hash(ix + 1, iy), c = Hash(ix, iy + 1), d = Hash(ix + 1, iy + 1);
            return a + (b - a) * fx + (c - a) * fy + (a - b - c + d) * fx * fy;
        }

        /// rain: drops per second landing; wind 0..1 = the air over the glass; (fx, fy) the view's middle; (flowX, flowY) = the
        /// air's direction over the glass on screen (unit, y down: moving forward = streaming down the glass)
        public void Step(float dt, float rain, float wind, float aspect, float fx, float fy, float dryRate, float flowX, float flowY)
        {
            if (dt <= 0f) return;
            _rainAcc += dt * rain * 140f;
            while (_rainAcc >= 1f) { _rainAcc -= 1f; Add(Rnd() * aspect, Rnd(), RandR(0.0015f, 0.011f), 0.1f + 0.25f * Rnd()); }

            int born = _n;
            for (int i = 0; i < born; i++)
            {
                _px[i] = _x[i]; _py[i] = _y[i];
                float r = _r[i];
                float m = r * r * r;
                float dx = _x[i] - fx;
                float ax = flowX + dx * FAN * MathF.Max(flowY, 0f), ay = flowY;
                float al = MathF.Sqrt(ax * ax + ay * ay) + 1e-5f;
                float u = wind * (0.85f + 0.35f * MathF.Min(MathF.Abs(dx), 1f));
                float fa = AIR * u * u * r * r;
                float Fx = fa * ax / al, Fy = fa * ay / al + G * m;
                float F = MathF.Sqrt(Fx * Fx + Fy * Fy);
                if (F > 1e-9f) { _fx[i] = Fx / F; _fy[i] = Fy / F; }
                _age[i] += dt;
                _wan[i] += ((Rnd() - 0.5f) * 2f * WANDER * MathF.Sqrt(WANDER_RATE * dt * 2f)) - _wan[i] * WANDER_RATE * dt * 0.5f;
                _wan[i] = Math.Clamp(_wan[i], -1.2f * WANDER, 1.2f * WANDER);
                float pin = PIN * r * (0.45f + 1.1f * Noise(_x[i] * 45f, _y[i] * 45f)) * (_mov[i] ? KINETIC : 1f);
                float ho = _age[i] - _hold[i];
                if (ho < HOLD_EASE) { float e = ho <= 0f ? 1f : 1f - ho / HOLD_EASE; pin *= 1f + 40f * e * e; }
                _load[i] += (Math.Clamp(F / (pin / (_mov[i] ? KINETIC : 1f) + 1e-12f), 0f, 1f) - _load[i]) * MathF.Min(1f, dt * 8f);
                if (F <= pin)
                {
                    _mov[i] = false;
                    _vx[i] *= MathF.Max(0f, 1f - dt * 25f); _vy[i] *= MathF.Max(0f, 1f - dt * 25f);
                }
                else
                {
                    _mov[i] = true;
                    float vt = MathF.Min((F - pin) / (FRICTION * r), V_MAX);
                    float turn = (Noise(_x[i] * 80f + 17f, _y[i] * 80f) - 0.5f) * GLASS_TURN + _wan[i]
                        + (Noise(_seed[i], _age[i] * 3f) - 0.5f) * PATH_TURN;
                    vt *= 1f - STUTTER * Noise(_seed[i] + 31f, _age[i] * 4.5f) * Noise(_x[i] * 140f, _y[i] * 140f + _seed[i]);
                    float cx = Fx / F, cy = Fy / F;
                    float cs = MathF.Cos(turn), sn = MathF.Sin(turn);
                    float tx = (cx * cs - cy * sn) * vt, ty = (cx * sn + cy * cs) * vt;
                    float k = MathF.Min(1f, dt * 9f);
                    _vx[i] += (tx - _vx[i]) * k; _vy[i] += (ty - _vy[i]) * k;
                }
                float sx = _vx[i] * dt, sy = _vy[i] * dt;
                _x[i] += sx; _y[i] += sy;
                if (_mov[i])
                {
                    _trav[i] += MathF.Sqrt(sx * sx + sy * sy);
                    if (_trav[i] > r * 2.2f && r > 0.004f * SIZE)
                    {   // the trail: a bead left behind every couple of radii
                        _trav[i] = 0f;
                        if (Rnd() < 0.75f)
                        {
                            float rb = r * (0.2f + 0.18f * Rnd());
                            _r[i] = MathF.Cbrt(r * r * r - rb * rb * rb);
                            Add(_x[i] - sx * 2f + (Rnd() - 0.5f) * r * 0.6f, _y[i] - sy * 2f + (Rnd() - 0.5f) * r * 0.6f, rb);
                        }
                    }
                }
                else _r[i] -= dt * dryRate * (0.00008f + 0.0004f * wind) * SIZE;   // still drops dry slowly
            }
            Merge(aspect);
            int w = 0;
            for (int i = 0; i < _n; i++)
            {
                if (_r[i] < R_MIN || _y[i] > 1.08f || _y[i] < -0.08f || _x[i] < -0.08f || _x[i] > aspect + 0.08f) continue;
                if (w != i) Copy(i, w);
                w++;
            }
            _n = w;
        }

        void Copy(int i, int w)
        {
            _px[w] = _px[i]; _py[w] = _py[i];
            _age[w] = _age[i]; _hold[w] = _hold[i]; _wan[w] = _wan[i]; _seed[w] = _seed[i];
            _fx[w] = _fx[i]; _fy[w] = _fy[i]; _load[w] = _load[i]; _splat[w] = _splat[i];
            _x[w] = _x[i]; _y[w] = _y[i]; _r[w] = _r[i]; _vx[w] = _vx[i]; _vy[w] = _vy[i]; _trav[w] = _trav[i]; _mov[w] = _mov[i];
        }

        void Merge(float aspect)
        {
            int gw = (int)(aspect / CELL) + 4, gh = (int)(1f / CELL) + 4;
            if (_head.Length < gw * gh) _head = new int[gw * gh];
            Array.Fill(_head, -1, 0, gw * gh);
            for (int i = 0; i < _n; i++)
            {
                int c = Math.Clamp((int)((_x[i] + 0.08f) / CELL), 0, gw - 1) + Math.Clamp((int)((_y[i] + 0.08f) / CELL), 0, gh - 1) * gw;
                _next[i] = _head[c]; _head[c] = i;
            }
            for (int i = 0; i < _n; i++)
            {
                if (_r[i] <= 0f) continue;
                int cx = Math.Clamp((int)((_x[i] + 0.08f) / CELL), 0, gw - 1);
                int cy = Math.Clamp((int)((_y[i] + 0.08f) / CELL), 0, gh - 1);
                for (int oy = -1; oy <= 1; oy++)
                for (int ox = -1; ox <= 1; ox++)
                {
                    int gx = cx + ox, gy = cy + oy;
                    if (gx < 0 || gy < 0 || gx >= gw || gy >= gh) continue;
                    for (int j = _head[gx + gy * gw]; j >= 0; j = _next[j])
                    {
                        if (j <= i || _r[j] <= 0f || _r[i] <= 0f) continue;
                        float dx = _x[j] - _x[i], dy = _y[j] - _y[i];
                        float rr = (_r[i] + _r[j]) * 0.85f;
                        if (dx * dx + dy * dy > rr * rr) continue;
                        int a = _r[i] >= _r[j] ? i : j, b = a == i ? j : i;
                        float va = _r[a] * _r[a] * _r[a], vb = _r[b] * _r[b] * _r[b], vs = va + vb;
                        _x[a] = (_x[a] * va + _x[b] * vb) / vs; _y[a] = (_y[a] * va + _y[b] * vb) / vs;
                        _vx[a] = (_vx[a] * va + _vx[b] * vb) / vs; _vy[a] = (_vy[a] * va + _vy[b] * vb) / vs;
                        _r[a] = MathF.Cbrt(vs);
                        _mov[a] = _mov[a] || _mov[b];
                        if (_mov[a]) _hold[a] = MathF.Min(_hold[a], _age[a]);
                        _r[b] = 0f;
                    }
                }
            }
        }

        static void Put(float[] buf, int o, float c, float s, float len, float wid, float x, float y, float k, float h)
        {
            buf[o + 0] = c * len; buf[o + 1] = s * len; buf[o + 2] = -s * wid; buf[o + 3] = c * wid;
            buf[o + 4] = x; buf[o + 5] = y; buf[o + 6] = 0f; buf[o + 7] = 0f;
            buf[o + 8] = k; buf[o + 9] = h; buf[o + 10] = c; buf[o + 11] = s;
        }

        /// the rivulets: every running drop's stretch this step, a thin wet channel (painted into a map that only dries)
        public void FillTrails()
        {
            _tn = 0;
            for (int i = 0; i < _n; i++)
            {
                if (!_mov[i] || _r[i] < 0.003f * SIZE) continue;
                float dx = _x[i] - _px[i], dy = _y[i] - _py[i];
                float d = MathF.Sqrt(dx * dx + dy * dy);
                if (d < 1e-5f) continue;
                float wob = 0.75f + 0.5f * Noise(_x[i] * 120f, _y[i] * 120f);
                Put(Trails, _tn * STRIDE, dx / d, dy / d, d + _r[i] * 0.4f, 2f * _r[i] * 0.32f * wob,
                    (_x[i] + _px[i]) * 0.5f, (_y[i] + _py[i]) * 0.5f, 2f, MathF.Min(_r[i] * 12f * 0.7f, 1f));
                _tn++;
            }
        }

        /// the drops: drawn out along their path when running, sagging toward the push when about to go, a splash ringing
        /// into its bead
        public void FillDrops()
        {
            for (int i = 0; i < _n; i++)
            {
                float r = _r[i];
                float sp = MathF.Sqrt(_vx[i] * _vx[i] + _vy[i] * _vy[i]);
                float k = Math.Clamp(sp * 1.1f, 0f, 1f);
                float c = _fx[i], s = _fy[i];
                if (sp > 1e-4f) { c = _vx[i] / sp; s = _vy[i] / sp; }
                float sag = _mov[i] ? 0f : 0.35f * MathF.Max(0f, _load[i] - 0.45f) / 0.55f;
                k = MathF.Max(k, sag);
                float spl = 1f, wsp = 1f, hk = 1f;
                if (_splat[i] && _age[i] < 0.35f)
                {
                    float e = MathF.Exp(-_age[i] * 14f);
                    spl = 1f + 0.75f * e * MathF.Cos(_age[i] * 38f);
                    wsp = 1f + 0.75f * e * MathF.Cos(_age[i] * 38f + 1.4f);
                    hk = 1f - 0.7f * e;
                }
                Put(Drops, i * STRIDE, c, s, 2f * r * (1f + 1.8f * k) * spl, 2f * r * (1f - 0.25f * k) * wsp, _x[i], _y[i], k, MathF.Min(r * 12f, 1f) * hk);
            }
        }
    }
}
