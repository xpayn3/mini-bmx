using System;

namespace Runout.Game
{
    /// Where a tyre flings gravel, and how hard (port of godot/scripts/fx/GritSprayCs.cs, same maths; any space with y up).
    /// Stones ride the tread and let go on the way up the back of the wheel: for surface speed w under a bike at v, a stone
    /// leaving at angle phi from the contact has (v - w cos phi) along the heading and w sin phi up. Rolling (w = v): a gentle
    /// lofted tail; wheelspin: the roost jet; locked: ploughed forward / out. Sideways slip adds the slide speed. How many:
    /// the slip against the speed, the ground's looseness, the load.
    public sealed class GritSpray
    {
        public const int N = 3, STRIDE = 8;   // per bin: pos xyz, velocity xyz, spread (m/s), rate (grains / s)
        static readonly float[] Phi = { 0.22f, 0.62f, 1.05f };
        readonly float[] _out = new float[N * STRIDE];
        readonly Random _rng = new Random(7);

        static float Clamp(float v, float a, float b) => v < a ? a : (v > b ? b : v);

        /// (vx, vz): the bike's velocity over the ground; (fx, fz): heading (unit); (sx, sz): right of the heading (unit);
        /// wheelSurf: omega R (0 locked, > speed = wheelspin); latSlide: + = to the right (m/s)
        public float[] Spray(float px, float py, float pz, float vx, float vz, float fx, float fz, float sx, float sz,
            float wheelSurf, float latSlide, float load, float loose, float rate, float release, float bump)
        {
            float v = vx * fx + vz * fz;
            float slipLong = wheelSurf - v;
            float slipAbs = Math.Abs(slipLong) + Math.Abs(latSlide);
            float slipK = Clamp(slipAbs / (0.18f * Math.Abs(v) + 1.4f), 0f, 1f);
            float slipOnly = Clamp((slipK - 0.3f) / 0.7f, 0f, 1f);
            slipOnly = Math.Max(slipOnly, 0.4f * Clamp(bump, 0f, 1f));
            float amount = 0.5f * slipOnly * Clamp(loose, 0f, 1.6f) * Clamp(load, 0.25f, 1.8f);
            float eject = (0.22f + 0.78f * slipK) * release;
            for (int i = 0; i < N; i++)
            {
                float phi = Phi[i] * (0.8f + 0.5f * (float)_rng.NextDouble());
                float cp = (float)Math.Cos(phi), sp = (float)Math.Sin(phi);
                float rel = Math.Max(wheelSurf, 0.3f * Math.Abs(v)) * eject;
                float back = -rel * cp;
                float up = rel * sp;
                if (slipLong < 0f) back = -slipLong * 0.5f * slipK * cp - rel * cp * (1f - slipK);
                float wx = vx * (1f - 0.55f * slipK) + fx * back;
                float wz = vz * (1f - 0.55f * slipK) + fz * back;
                wx += sx * latSlide * (0.6f + 0.4f * slipK);
                wz += sz * latSlide * (0.6f + 0.4f * slipK);
                float share = i == 0 ? 0.30f + 0.45f * slipK : (i == 1 ? 0.40f : 0.30f - 0.15f * slipK);
                int o = i * STRIDE;
                _out[o] = px; _out[o + 1] = py + 0.03f + 0.07f * i; _out[o + 2] = pz;
                _out[o + 3] = wx; _out[o + 4] = up; _out[o + 5] = wz;
                _out[o + 6] = 0.18f + 0.22f * Math.Abs(rel) * 0.1f + 0.5f * slipK;
                _out[o + 7] = rate * amount * share;
            }
            return _out;
        }
    }
}
