using UnityEngine;

namespace Runout.Game
{
    /// What the player picked in the ride setup (MainMenu), kept across the scene reload that builds that world: the
    /// world's seed, biome and route style (the WorldStreamer reads them before it builds, else its own Inspector values).
    /// Godot: GameState seed + RouteStyle (route.cfg).
    public static class RideSetup
    {
        public static bool has;          // a setup was picked (else the scene's own values)
        public static long seed = 4242;
        public static int biome;         // 0 any, 1 green hills, 2 rocky mountains, 3 dune sea, 4 red canyons (RouteStyle.BIOMES)
        public static float jumps = 1f, twist = 1f, rolling = 1f, grade = 1f;
        public static readonly string[] BIOMES = { "ANY", "GREEN HILLS", "ROCKY MOUNTAINS", "DUNE SEA", "RED CANYONS" };

        // (with domain reload off, statics live from one Play to the next: start each Play fresh)
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        static void Reset()
        {
            has = false; seed = 4242; biome = 0; jumps = twist = rolling = grade = 1f;
        }

        /// the picked world onto the streamer, before it builds (WorldStreamer.Awake)
        public static void Apply(WorldStreamer w)
        {
            if (w == null) return;
            if (!has)
            {
                // the scene's own world: the setup screen starts from it
                seed = w.seed; biome = w.biome; jumps = w.jumps; twist = w.twist; rolling = w.rolling; grade = w.grade;
                return;
            }
            w.seed = seed; w.biome = biome; w.jumps = jumps; w.twist = twist; w.rolling = rolling; w.grade = grade;
        }
    }
}
