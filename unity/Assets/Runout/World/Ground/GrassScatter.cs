using System;

namespace Runout.World
{
    /// Where the grass tufts (Megascans clumps) grow on one near tile: one byte per detail cell, 0 = none, else
    /// 1 + a variant number (the view takes it modulo the variants it has). Engine-free, baked on the streamer's workers
    /// and handed to Unity's Terrain detail system (WorldStreamer.ApplyGrass), which draws, culls and fades them.
    /// Rules (Godot: grass_field.gd density + terrain_chunk_builder.gd _roadside_grass):
    ///   - the grass ground layer's own weight (WorldStreamer.Splat: not rock faces, mud at the water, dry gravel country,
    ///     forest floor), so the tufts grow exactly where the ground is painted grass (Green Hills: nearly everywhere)
    ///   - none on the trail's dirt (+ a little margin, the drawn ragged edge) or on built jumps
    ///   - mostly a verge along the trail, like the stones there: from the dirt's edge out to VERGE_OUT m, in clumps
    ///     (~2 m noise) and stretches (~30 m, each side on its own)
    ///   - the open land only has the odd tuft: OPEN x the verge's thickness, in ~25 m meadow patches
    public static class GrassScatter
    {
        public const double VERGE_OUT = 4.5;   // m past the trail's edge the verge grass reaches
        public const double OPEN = 0.07;       // the open land: this share of the verge's thickness, in meadow patches

        static double Sm(double a, double b, double x) { double t = Math.Clamp((x - a) / (b - a), 0.0, 1.0); return t * t * (3 - 2 * t); }

        /// cells: n x n over the square [ux0, ux0 + size] x [uz0, uz0 + size] (Unity absolute; Godot z = -Unity z), row = z.
        /// density: the chance of a tuft in a cell where the meadow is thickest (cells ~0.67 m). Returns null when no
        /// cell has grass.
        public static byte[] Bake(TerrainField f, double ux0, double uz0, double size, int n, long seed, double density = 0.95)
        {
            byte[] cells = null;
            double step = size / n;
            long kx = (long)Math.Floor(ux0 / size), kz = (long)Math.Floor(uz0 / size);
            var rn = new WorldRng(unchecked((long)(uint)((uint)(kx * 73856093L) ^ (uint)(kz * 19349663L) ^ (uint)(seed * 83492791L) ^ 0x2545F491u)));
            for (int j = 0; j < n; j++)
            {
                double uz = uz0 + (j + 0.5) * step;
                for (int i = 0; i < n; i++)
                {
                    double r = rn.next(), rv = rn.next();   // (two draws every cell: the stream never depends on the rules)
                    double x = ux0 + (i + 0.5) * step, z = -uz;
                    // cheap patches first
                    double patch = Sm(-0.35, 0.25, f.n(x + 811, z - 377, 1.0 / 25.0)) * (0.55 + 0.45 * Sm(-0.4, 0.4, f.n(x - 93, z + 1201, 1.0 / 6.0)));
                    f.query(x, z);
                    double o = f.q_d - f.q_w;                  // m past the trail's edge (big = far from any trail)
                    // the verge: like the stones along the trail (RoadRocks), a band from the dirt's edge out to ~4.5 m,
                    // thickest 0.5-2 m out, in clumps and stretches, each side on its own (user 2026-11-29: grass is a
                    // detail along the trail, the open land only has the odd tuft)
                    double verge = 0.0;
                    if (f.q_d < TerrainField.QR && o < VERGE_OUT)
                    {
                        double sideN = f.q_a < 0.0 ? 113.0 : -71.0;
                        double stretch = Sm(-0.25, 0.3, f.n(x + 271 + sideN, z - 659, 1.0 / 30.0) + 0.3 * f.n(x - 37, z + 91, 1.0 / 7.0));
                        double clump = Sm(-0.2, 0.35, f.n(x + 1301, z - 211, 1.0 / 2.2));
                        verge = (1.0 - Sm(1.8, VERGE_OUT, o)) * (0.25 + 0.75 * stretch) * (0.35 + 0.65 * clump);
                    }
                    double want = density * Math.Max(OPEN * patch, verge);
                    if (r >= want) continue;
                    if (f.q_d < TerrainField.QR && o < 0.3) continue;
                    if (f.trail(x, z) > 0.02 || f.jump_mask(x, z) > 0.0) continue;
                    double h = f.height(x, z);
                    if (h < TerrainField.WATER + 0.5) continue;
                    double gx = f.height(x + 0.5, z) - f.height(x - 0.5, z), gz = f.height(x, z + 0.5) - f.height(x, z - 0.5);
                    double slope = Math.Sqrt(gx * gx + gz * gz);   // (rise over 1 m)
                    // the grass layer's weight, as WorldStreamer.Splat paints it
                    f.biome(x, z);
                    double land = 1.0 - Sm(0.62, 0.9, slope);
                    land *= 1.0 - Math.Min(1.0, Sm(TerrainField.WATER + 0.9, TerrainField.WATER + 0.15, h) + 0.25 * f.b_wet);
                    land *= 1.0 - Sm(0.35, 0.85, f.b_dry) * 0.8;
                    land *= 1.0 - f.b_forest;
                    land *= 1.0 - 0.9 * Sm(0.4, 0.8, f.b_cold);   // (tundra: its own mosses, no lush meadow tufts)
                    if (r >= want * land) continue;
                    cells ??= new byte[n * n];
                    cells[j * n + i] = (byte)(1 + (int)(rv * 255.0));
                }
            }
            return cells;
        }
    }
}
