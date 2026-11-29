using System;
using System.Collections.Generic;

namespace Runout.World
{
    /// Where the grass tufts and bushes (Megascans scans) grow on one near tile: a list of Tufts (where, how tall, which
    /// way, tilted with the ground). Engine-free, baked on the streamer's workers; Game/World/GrassView draws them with
    /// their LODs. Decided on a grid of 0.5 m cells, each tuft jittered inside its cell.
    /// Rules (Godot: grass_field.gd density + terrain_chunk_builder.gd _roadside_grass):
    ///   - the grass ground layer's own weight (WorldStreamer.Splat: not rock faces, mud at the water, dry gravel country,
    ///     forest floor), so the tufts grow exactly where the ground is painted grass (Green Hills: nearly everywhere)
    ///   - none on the trail's dirt (+ a little margin, the drawn ragged edge) or on built jumps
    ///   - thickest as a verge along the trail, like the stones there: from the dirt's edge out to VERGE_OUT m, up to
    ///     MAX_PER_CELL tufts a 0.5 m cell, in clumps (~2 m noise) and stretches (~30 m, each side on its own)
    ///   - then thinning out gradually: NEAR x the verge's thickness just past it, eased down to OPEN by FADE_TO m out, in
    ///     ~25 m meadow patches (thick / thin / bare); the open land beyond only has the odd tuft
    ///   - bramble bushes (BUSH_*): patches (~12 m noise) BUSH_IN..BUSH_OUT m past the dirt, thinning out the same way;
    ///     no grass tuft inside a bush's cell
    /// (user 2026-11-29: "full on the road side and then slowly less and less", less in the open land; "some bush")
    public static class GrassScatter
    {
        public const double VERGE_OUT = 4.5;   // m past the trail's edge the verge grass reaches
        public const double FADE_TO = 17.0;    // m past the trail's edge: the grass thins out gradually to here
        public const double NEAR = 0.6;        // just past the verge: this share of its thickness (meadow patches), fading to
        public const double OPEN = 0.06;       // the open land: this share, in meadow patches (the odd tuft)
        public const int MAX_PER_CELL = 4;     // tufts a cell holds where the verge is thickest (cells ~0.5 m)

        /// one tuft / bush: Unity absolute position (x, y = the drawn ground, z = -Godot z), turn, size multiplier
        /// (0.8-1.2), the ground's slope (rise per m along Unity x / z) and a variant number 0..31 (the view picks a plant)
        public struct Tuft
        {
            public float x, y, z, yaw, size, gx, gz;
            public byte variant;
            public bool bush;
            public byte biome;   // MEADOW .. FOREST: which family of plants GrassView draws here
        }

        // the plant families (Godot ScanPlants.families / grass_families), picked by the biome weights at the spot
        public const byte MEADOW = 0, DRY = 1, DESERT = 2, COLD = 3, WET = 4, FOREST = 5, BIOMES = 6;
        public const double BUSH_MAX = 3.0;   // the most any biome scales the bushes (Spread's bm)

        /// Godot's family thresholds (dry > 0.45 and not cold: dry scrub, past 0.6 with cacti; cold > 0.4: tundra;
        /// wet > 0.4; forest > 0.45; else meadow); jit -0.5..0.5 dithers the edges so a change of biome isn't a line
        public static byte BiomeOf(TerrainField f, double jit)
        {
            double d = jit * 0.12;
            if (f.b_dry > 0.45 + d && f.b_cold < 0.4 + d) return f.b_dry > 0.6 + d ? DESERT : DRY;
            if (f.b_cold > 0.4 + d) return COLD;
            if (f.b_wet > 0.4 + d) return WET;
            if (f.b_forest > 0.45 + d) return FOREST;
            return MEADOW;
        }

        /// how a biome's plants spread, so the country reads from its plants as well as from which ones:
        ///   gm = x the grass tufts, bm = x the bushes, bspread = 0 bushes in bramble patches .. 1 evenly over the land
        ///   meadow: full verge grass, bramble patches (as before)
        ///   dry:    grass in tussocks with bare ground between, scrub dotted evenly
        ///   desert: sparse tussocks, shrubs and cacti spaced out over the open land
        ///   cold:   low tussocks in patches, dwarf shrubs (crowberry, bearberry...) in mats, the odd willow
        ///   wet:    full grass, willow / elder thickets
        ///   forest: grass only along the trail's edges, fern and bilberry undergrowth under the trees
        public static void Spread(TerrainField f, byte bio, double x, double z, double vk, out double gm, out double bm, out double bspread)
        {
            switch (bio)
            {
                case DRY:
                {
                    double tus = 0.3 + 0.7 * Sm(-0.15, 0.35, f.n(x + 517, z - 1999, 1.0 / 3.5));
                    gm = 0.75 * (tus + (1.0 - tus) * 0.6 * vk); bm = 1.2; bspread = 0.7; return;
                }
                case DESERT:
                {
                    double tus = 0.15 + 0.85 * Sm(0.05, 0.45, f.n(x + 517, z - 1999, 1.0 / 3.5));
                    gm = 0.4 * tus + 0.2 * vk; bm = 1.5; bspread = 0.9; return;
                }
                case COLD:
                {
                    double pat = Sm(-0.2, 0.3, f.n(x - 2203, z + 389, 1.0 / 6.0));
                    gm = 0.35 * (0.25 + 0.75 * pat) + 0.15 * vk; bm = BUSH_MAX; bspread = 0.5; return;
                }
                case WET: gm = 1.0; bm = 1.4; bspread = 0.2; return;
                case FOREST: gm = 0.12 + 0.63 * vk; bm = 2.2; bspread = 0.45; return;
                default: gm = 1.0; bm = 1.0; bspread = 0.0; return;
            }
        }

        /// 0..1 hash of a cell (no draws from the streams: the placement never moves)
        static double Hash01(long a, long b, long seed)
        {
            ulong h = unchecked((ulong)a * 0x9E3779B97F4A7C15UL ^ (ulong)b * 0xC2B2AE3D27D4EB4FUL ^ (ulong)seed * 0x165667B19E3779F9UL);
            h ^= h >> 31; h *= 0xBF58476D1CE4E5B9UL; h ^= h >> 29;
            return (h >> 11) * (1.0 / 9007199254740992.0);
        }

        // bushes (bramble patches): set back from the dirt, in patches along the trail, thinning out like the grass
        public const double BUSH_IN = 1.2, BUSH_OUT = 6.0;   // m past the trail's edge (clear of the rider's line)
        public const double BUSH_CELL = 0.07;                // a bush's chance per 0.5 m cell in the middle of a patch
        public const double BUSH_OPEN = 0.12;                // in the open land: this share of it

        static double Sm(double a, double b, double x) { double t = Math.Clamp((x - a) / (b - a), 0.0, 1.0); return t * t * (3 - 2 * t); }

        /// cells: n x n over the square [ux0, ux0 + size] x [uz0, uz0 + size] (Unity absolute; Godot z = -Unity z).
        /// density: x the tufts per cell (MAX_PER_CELL where the verge is thickest). gridBank: as the streamer's heights
        /// (TerrainField.drawn_detail), so a tuft stands on the ground as drawn.
        public static void Bake(TerrainField f, double ux0, double uz0, double size, int n, long seed, List<Tuft> into, double density = 1.0, double gridBank = 0.0)
        {
            into.Clear();
            double step = size / n;
            long kx = (long)Math.Floor(ux0 / size), kz = (long)Math.Floor(uz0 / size);
            var rn = new WorldRng(unchecked((long)(uint)((uint)(kx * 73856093L) ^ (uint)(kz * 19349663L) ^ (uint)(seed * 83492791L) ^ 0x2545F491u)));
            var rj = new WorldRng(unchecked((long)(uint)((uint)(kx * 2654435761L) ^ (uint)(kz * 40503L) ^ (uint)(seed * 97L) ^ 0x68E31DA4u)));   // (jitter: its own stream)
            for (int j = 0; j < n; j++)
            {
                double uz = uz0 + (j + 0.5) * step;
                for (int i = 0; i < n; i++)
                {
                    double r = rn.next(), rv = rn.next(), rb = rn.next();   // (three draws every cell: the stream never depends on the rules)
                    double x = ux0 + (i + 0.5) * step, z = -uz;
                    // cheap patches first
                    double patch = Sm(-0.35, 0.25, f.n(x + 811, z - 377, 1.0 / 25.0)) * (0.55 + 0.45 * Sm(-0.4, 0.4, f.n(x - 93, z + 1201, 1.0 / 6.0)));
                    f.query(x, z);
                    double o = f.q_d - f.q_w;                  // m past the trail's edge (big = far from any trail)
                    // the verge: a full band from the dirt's edge out to ~4.5 m (thickest to 2.5 m), a little thinner in
                    // some clumps and stretches, each side on its own
                    double verge = 0.0, land0 = OPEN;
                    if (f.q_d < TerrainField.QR)
                    {
                        double k = 1.0 - Sm(1.5, FADE_TO, o);
                        land0 = OPEN + (NEAR - OPEN) * k * k;   // (eased: falls quickly at first, then a long thin tail)
                    }
                    if (f.q_d < TerrainField.QR && o < VERGE_OUT)
                    {
                        double sideN = f.q_a < 0.0 ? 113.0 : -71.0;
                        double stretch = Sm(-0.25, 0.3, f.n(x + 271 + sideN, z - 659, 1.0 / 30.0) + 0.3 * f.n(x - 37, z + 91, 1.0 / 7.0));
                        double clump = Sm(-0.2, 0.35, f.n(x + 1301, z - 211, 1.0 / 2.2));
                        verge = (1.0 - Sm(2.5, VERGE_OUT, o)) * (0.75 + 0.25 * stretch) * (0.7 + 0.3 * clump);   // (full: only a little variation)
                    }
                    double want = density * MAX_PER_CELL * Math.Max(land0 * patch, verge);   // tufts expected here
                    // a bush here? bramble patches (~12 m noise) set back from the dirt; the biome (below) scales it
                    // and may spread it more evenly, so the cheap test first takes the most any biome gives
                    double bushW, bp;
                    {
                        bp = Sm(0.15, 0.45, f.n(x - 4411, z + 733, 1.0 / 12.0));
                        double w = BUSH_OPEN;
                        if (f.q_d < TerrainField.QR)
                        {
                            double band = Sm(BUSH_IN, BUSH_IN + 0.8, o) * (1.0 - Sm(BUSH_OUT - 2.0, BUSH_OUT + 4.0, o));
                            double away = 1.0 - Sm(BUSH_OUT, FADE_TO, o);
                            w = o < BUSH_IN ? 0.0 : Math.Max(band, BUSH_OPEN + (0.5 - BUSH_OPEN) * away * away);
                        }
                        bushW = BUSH_CELL * density * w;
                    }
                    if (rb >= bushW * BUSH_MAX && want < 1.0 && r >= want) continue;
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
                    // the biome: which plants (GrassView's families) and how they spread (Godot: ScanPlants.families
                    // picked a family per plant from the same weights; here the edges are dithered a little per cell)
                    double jit = Hash01(i + (long)kx * 4099, j + (long)kz * 4099, seed) - 0.5;
                    byte bio = BiomeOf(f, jit);
                    double vk = f.q_d < TerrainField.QR ? 1.0 - Sm(1.0, VERGE_OUT + 2.0, o) : 0.0;   // 1 on the verge
                    double gm, bm, bspread;
                    Spread(f, bio, x, z, vk, out gm, out bm, out bspread);
                    double bush = bushW * bm * (bp + (1.0 - bp) * bspread);
                    // slope along Unity x / z (Unity z = -Godot z)
                    float sgx = (float)gx, sgz = (float)(-gz);
                    if (rb < bush * land)
                    {
                        Place(f, into, x, z, step * 0.25, rj, (byte)Math.Min(31, (int)(rv * 32.0)), true, bio, sgx, sgz, gridBank);
                        continue;   // (no grass tufts inside the bush)
                    }
                    double e = want * land * gm;
                    int count = Math.Min(MAX_PER_CELL, (int)e + (r < e - Math.Floor(e) ? 1 : 0));
                    for (int c = 0; c < count; c++)
                    {
                        // each tuft its own variant: the first from the cell's draw, the rest from the jitter stream
                        double v = c == 0 ? rv : rj.next();
                        Place(f, into, x, z, step * 0.5, rj, (byte)Math.Min(31, (int)(v * 32.0)), false, bio, sgx, sgz, gridBank);
                    }
                }
            }
        }

        static void Place(TerrainField f, List<Tuft> into, double cx, double cz, double jit, WorldRng rj, byte variant, bool bush, byte bio, float sgx, float sgz, double gridBank)
        {
            double x = cx + (rj.next() * 2.0 - 1.0) * jit, z = cz + (rj.next() * 2.0 - 1.0) * jit;
            double y = f.height(x, z) + f.drawn_detail(x, z, noFineGrain: true, gridBank: gridBank);
            into.Add(new Tuft
            {
                x = (float)x, y = (float)y, z = (float)(-z),
                yaw = (float)(rj.next() * 6.2831853),
                size = (float)(0.8 + rj.next() * 0.4),
                gx = sgx, gz = sgz,
                variant = variant, bush = bush, biome = bio,
            });
        }
    }
}
