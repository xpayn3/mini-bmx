using System;

namespace Runout.World
{
    /// The trail's surface data for one square of ground, baked from the field for the road shader
    /// (Shaders/Terrain/RunoutRoad.hlsl), the same numbers Godot's chunk bake hands ground.gdshader
    /// (TerrainField.build_ground: trail_tex / trail2_tex / trail3_tex / dirt_tex). Engine-free: the streamer turns the
    /// arrays into textures. One texel per heightmap vertex (n x n over `size` m), so neighbouring tiles share their
    /// border texels exactly (no seams).
    ///
    ///   A (4 floats) across the trail (signed m, smoothed over ~1 m in bends), where the ridden line sits across it,
    ///                metres along it, where a run-off skid sits across it
    ///   B (4 bytes)  road (wide / gravelly), dry country, built jump, run-off skid strength
    ///   C (4 bytes)  dirt weight (trail() / jump_mask), riders in the air (lip .. landing), corner load, how narrow
    ///   D (4 bytes)  trail dirt colour (sRGB, the biome's own), forest
    ///   E (4 floats) the swept edge profile (TerrainField.micro_detail): shoulder width, bank width, shoulder rise, bank step (m)
    ///   F (4 floats) its flat grass top width, gutter depth (m), the trail's half-width, how much applies (1 - jump)
    /// Off the trail (more than ~3 m past its dirt) A / B / C are 0 and the shader draws only the land.
    public sealed class RoadBake
    {
        public int n;
        public float[] a, e, fp;
        public byte[] b, c, d;
        /// any texel near the trail: a tile with none needs no road textures
        public bool any;

        static byte U8(double v) => (byte)Math.Clamp((int)Math.Round(v * 255.0), 0, 255);

        /// sRGB 0..1 from the field's colour (stored as Godot's sRGB colour values: ground.gdshader reads dirt_tex as source_color)
        static byte C8(float v) => U8(Math.Clamp(v, 0f, 1f));

        public void Bake(TerrainField f, double x0, double z0, double size, int n)
        {
            this.n = n;
            int nn = n * n;
            if (a == null || a.Length != nn * 4) { a = new float[nn * 4]; b = new byte[nn * 4]; c = new byte[nn * 4]; d = new byte[nn * 4]; e = new float[nn * 4]; fp = new float[nn * 4]; }
            else { Array.Clear(a, 0, a.Length); Array.Clear(b, 0, b.Length); Array.Clear(c, 0, c.Length); Array.Clear(d, 0, d.Length); Array.Clear(e, 0, e.Length); Array.Clear(fp, 0, fp.Length); }
            any = false;
            double step = size / (n - 1);
            for (int j = 0; j < n; j++)
            {
                // rows run along +z in Unity = -z in the field (Godot)
                double z = -(z0 + j * step);
                for (int i = 0; i < n; i++)
                {
                    double x = x0 + i * step;
                    int o = (j * n + i) * 4;
                    f._cp_h = f.ground(x, z);
                    double t = f.color_pre(x, z);   // (sets cl_d, the biome's trail dirt; baked everywhere: the edge blends into it)
                    var dc = f.cl_d;
                    double forest = f.b_forest, dry = f.b_dry;   // (color_pre read the biome here)
                    d[o] = C8(dc.R); d[o + 1] = C8(dc.G); d[o + 2] = C8(dc.B); d[o + 3] = U8(forest);
                    f.query(x, z);
                    if (f.q_d < f.q_w + 9.0)
                    {
                        // the edge profile's numbers here (they change over metres: 0.5 m texels carry them; the shader draws the
                        // 15-30 cm bank face and the gutter from them at pixel scale)
                        f.drawn_detail(x, z);
                        e[o] = (float)f.pf_sw; e[o + 1] = (float)f.pf_bw; e[o + 2] = (float)f.pf_sh; e[o + 3] = (float)f.pf_bh;
                        fp[o] = (float)f.pf_top; fp[o + 1] = (float)f.pf_gd; fp[o + 2] = (float)f.pf_w; fp[o + 3] = (float)f.pf_k;
                        if (f.pf_k > 0.0) any = true;
                        f.query(x, z);
                    }
                    // the dirt weight averaged over 4 spots in the texel: a side path narrower than the 0.5 m texel otherwise
                    // came out as a dotted line (every other texel hit or missed it)
                    double ts = 0.0;
                    for (int q = 0; q < 4; q++)
                    {
                        double qx = x + ((q & 1) - 0.5) * step * 0.5, qz = z + ((q >> 1) - 0.5) * step * 0.5;
                        ts += Math.Max(f.trail(qx, qz), f.keep_out(qx, qz));   // (built jumps and the dirt berms of wallrides: dirt)
                    }
                    double tAvg = Math.Max(ts * 0.25, t * 0.5);
                    f.query(x, z);
                    if (tAvg <= 0.0 && f.q_d > f.q_w + 3.2) continue;   // plain land: no frame
                    double jm = f.jump_mask(x, z);
                    double fo_air = f.fo_air;
                    double ac = f.across(x, z);
                    f.query(x, z);
                    bool on = f.q_d < f.q_w + 2.6;
                    long qi = f.q_i;
                    double qt = f.q_t, qs = f.q_s, qrd = f.q_rd, qk = f.q_k, qw = f.q_w;
                    double lo = f.line_off(x, z);
                    double ro = on ? f.runoff_place(qi, qt) : 0.0;
                    double ros = on ? f.runoff_strength(qi, qt) : 0.0;
                    double across = Math.Clamp(ac, -20.0, 20.0);
                    if (on)
                    {
                        // the centreline is 2 m straight pieces: the distance to it kinks on every piece (facets in bends).
                        // Averaged over ~1 m where every sample is still on the course (as build_ground)
                        double sum = ac * 0.36;
                        bool all_on = true;
                        for (int s4 = 0; s4 < 4 && all_on; s4++)
                        {
                            double sx = x + (s4 == 0 ? 1.0 : (s4 == 2 ? -1.0 : 0.0));
                            double sz = z + (s4 == 1 ? 1.0 : (s4 == 3 ? -1.0 : 0.0));
                            double a4 = f.across(sx, sz);
                            all_on = f.q_d < f.q_w + 2.6;
                            sum += a4 * 0.16;
                        }
                        if (all_on) across = Math.Clamp(sum, -20.0, 20.0);
                    }
                    a[o] = (float)across;
                    a[o + 1] = (float)lo;
                    a[o + 2] = (float)(on ? qs : x * 0.6 + z * 0.8);
                    a[o + 3] = (float)ro;
                    b[o] = U8(on ? qrd : 0.0);
                    b[o + 1] = U8(dry);
                    b[o + 2] = U8(jm);
                    b[o + 3] = U8(ros);
                    c[o] = U8(tAvg);
                    c[o + 1] = U8(fo_air);
                    c[o + 2] = U8(on ? TerrainField.corner_load(qk) : 0.0);
                    c[o + 3] = U8(on ? Math.Clamp(1.6 - qw, 0.0, 1.0) : 0.0);
                    if (tAvg > 0.0 || ros > 0.0) any = true;
                }
            }
        }
    }
}
