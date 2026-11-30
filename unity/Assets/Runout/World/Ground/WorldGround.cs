using System;
using System.Collections.Generic;
using Runout.Sim;

namespace Runout.World
{
    /// The ride physics' ground (IGround) over the procedural world, engine-free: Godot's Terrain query side
    /// (terrain.gd height / deck_height / surface / jump_mask) on the C# TerrainField. Sim coordinates (Godot's:
    /// y up, the Unity side maps z -> -z). One instance per thread (the field has per-instance caches).
    /// Not yet: rope bridge decks, ruts, the scatter's colliders (trees: step 7), the drawn micro
    /// detail in top_height.
    public sealed class WorldGround : IGround, ITrailWidth
    {
        /// the trail's half-width here (m), NaN when more than 2.5 m past its edge (ITrailWidth, the narrow-berm lock)
        public double trail_half_width(double x, double z)
        {
            field.query(x, z);
            double w = field.q_w;
            return !double.IsNaN(w) && field.q_d < w + 2.5 ? w : double.NaN;
        }

        public readonly TerrainField field;
        static readonly List<GdDict> NONE = new List<GdDict>();

        /// the drawn surface where the host draws one (Unity: the terrain tile there), NaN = none: then the field
        public Func<double, double, double> drawn;

        public WorldGround(TerrainField f) { field = f; }

        /// the drawn rocks' domes (RockDomes: the tyres roll over them, a boulder is a wall), null = none
        public RockDomes rocks;

        /// the ruts dug by the tyres (RutField, Godot Terrain.rut_at): every height the ride reads is that much lower, so a
        /// wheel drops into a groove and its walls steer the bike along it. null = none
        public RutField ruts;
        double Rut(double x, double z) => ruts != null ? ruts.Depth(x, z) : 0.0;

        /// the plank wallrides (FieldTables.walls, built by the host as Levels/WallRide): their surface as the height
        /// field's ride sees it (NaN = no wall here) and their exact surface for the tilted-frame ride (cast). null = none
        public Func<double, double, double> wallHeight;
        public Func<V3, V3, double, RayHit> wallCast;
        double Wall(double x, double z, double h)
        {
            if (wallHeight == null) return h;
            double w = wallHeight(x, z);
            return !double.IsNaN(w) && w > h ? w : h;
        }

        public double height(double x, double z)
        {
            double g = field.height(x, z);
            if (rocks != null) { double r = rocks.height(x, z); if (r > g) g = r; }
            return Wall(x, z, g - Rut(x, z));
        }
        public double deck_height(double x, double z) => Wall(x, z, field.deck(x, z) - Rut(x, z));
        /// what is drawn (tyres, feet, ragdoll and the ride's ground knock touch this): the host's surface, else the field
        public double top_height(double x, double z)
        {
            if (drawn != null)
            {
                double d = drawn(x, z);
                if (!double.IsNaN(d))
                {
                    if (rocks != null) { double r = rocks.FullHeight(x, z); if (r > d) d = r; }   // (the drawn rocks stick up out of it: the whole stone)
                    return Wall(x, z, d - Rut(x, z));
                }
            }
            return height(x, z);
        }
        public long surface(double x, double z)
        {
            double g = field.height(x, z);
            if (wallHeight != null) { double w = wallHeight(x, z); if (!double.IsNaN(w) && w > g + 0.01) return 1; }   // (planks / packed transition: trail grip)
            return field.surface_at(x, z, g);
        }
        public double jump_mask(double x, double z) => field.jump_mask(x, z);
        /// what the ride can hit near (x, z) (the trail's tape and fences: MarkState), null = nothing
        public Func<double, double, List<GdDict>> colliders;
        public List<GdDict> colliders_near(double x, double z)
        {
            if (rocks == null || rocks.Count == 0) return colliders != null ? colliders(x, z) : NONE;
            // (MarkState hands back a fresh list each call: the rocks go on the end of it)
            var l = colliders != null ? colliders(x, z) : new List<GdDict>();
            rocks.NearRocks(x, z, l);
            return l;
        }
        public RayHit cast(V3 origin, V3 dir, double max_dist) => wallCast != null ? wallCast(origin, dir, max_dist) : new RayHit { hit = false };
        /// the land the 3D ride marches its tyre rays on (rock domes and ruts in it; the wallrides answer cast())
        public double land_height(double x, double z)
        {
            double g = field.height(x, z);
            if (rocks != null) { double r = rocks.height(x, z); if (r > g) g = r; }
            return g - Rut(x, z);
        }

        /// where a ride starts: `along` metres down the trail, on its centreline, facing down it.
        /// Returns (x, z, heading) in sim coordinates (heading 0 = +x, forward = (cos h, 0, -sin h)).
        public static (double x, double z, double heading) TrailStart(FieldTables t, double along = 24.0)
        {
            int i = 0;
            double s = 0.0;
            while (i + 1 < t.cX.Length && s < along)
            {
                s += Math.Sqrt((t.cX[i + 1] - t.cX[i]) * (t.cX[i + 1] - t.cX[i]) + (t.cZ[i + 1] - t.cZ[i]) * (t.cZ[i + 1] - t.cZ[i]));
                i++;
            }
            return (t.cX[i], t.cZ[i], Math.Atan2(-t.cTZ[i], t.cTX[i]));
        }

        /// the trail's centreline point nearest (x, z), facing down the trail (sim coordinates): where a reset puts
        /// the rider back. A plain scan of the course points (a button press, not per frame).
        public static (double x, double z, double heading) TrailNear(FieldTables t, double x, double z)
        {
            int best = 0;
            double bd = double.MaxValue;
            for (int i = 0; i < t.cX.Length; i++)
            {
                double dx = t.cX[i] - x, dz = t.cZ[i] - z, d = dx * dx + dz * dz;
                if (d < bd) { bd = d; best = i; }
            }
            return (t.cX[best], t.cZ[best], Math.Atan2(-t.cTZ[best], t.cTX[best]));
        }
    }
}
