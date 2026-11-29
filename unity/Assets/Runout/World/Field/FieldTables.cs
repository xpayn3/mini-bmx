using System.Collections.Generic;

namespace Runout.World
{
	/// Everything the world setup builds that the height field reads (terrain_field.gd setup(): the noise lattice,
	/// the mountain's pitches, the course's query tables, the route spine, B-lines, route features, colours, the Land
	/// Lab knobs). Names = the GDScript variables. Filled by WorldSetup (the C# port of setup) or, in the tests, from
	/// Godot's dump (godot/tools/world_dump.gd).
	public sealed class FieldTables
	{
		public long seed_value;
		public double sz, rp_a, rp_sg, pitch_share, grade_k = 1.0, biome_dry, biome_rug;
		public double[] NT, pitches;
		public double[] cX, cZ, cTX, cTZ, cKAP, cW, cBT, cE, cRD, cRK, cLN, cRO, cROS, cDL, c_drops, c_seg, c_far;
		public int[] cKD, c_run_start, c_runs;
		public long c_gx0, c_gz0, c_gnx, c_gnz, c_far_x0, c_far_z0, c_far_nx, c_far_nz;
		public double[] sX, sZ, sS;
		public long s_gx0, s_gz0, s_gnx, s_gnz;
		public int[] s_start, s_items;
		public double[] alt_pts, alt_lines;
		public List<long[]> alt_feats = new List<long[]>();
		public List<FeatDesc> route_feats = new List<FeatDesc>();
		/// the plank wallrides on the outside of bends (WorldSetup.BuildWalls): no berm on that side there, nothing placed on them
		public List<WallDesc> walls = new List<WallDesc>();
		public Dictionary<string, TfColor> col = new Dictionary<string, TfColor>();
		public TfColor[] red_bands, grey_bands;
		public Dictionary<string, double> land = new Dictionary<string, double>();
		public object course;
	}

	/// a route feature as the setup places it (TerrainField.Feat's placement; its shape is made from the type)
	public sealed class FeatDesc
	{
		public double x, z, dx, dz, b0, b1, s;
		public string type;
		public int size = 3;
	}

	/// a plank wallride on the trail (Levels/WallRide's numbers, sim coordinates) + where it sits on the course:
	/// course arc s0..s1, `side` = the sign of TerrainField.q_a on its side, o0..o1 = how far out from the centreline
	public sealed class WallDesc
	{
		public string kind = "wallberm";
		public double s0, s1, side, o0, o1;
		public double x0, z0, y0 = double.NaN, yaw, length, height, faceDeg, radius, planRadius, rampLen, endDeg, endHeight, grade;
		/// the foot line, following the trail's edge (world x, z every ~0.5 m; its first point = x0, z0): the riding side
		/// is its left, Levels/WallRide.SetFoot
		public double[] fx, fz;
		/// the packed-dirt berm the planks stand in: up to bermHeight (<= bermShare of the wall's height there), part of
		/// the ground (TerrainField.deck reads it, the terrain draws it)
		public double bermHeight = 0.8, bermShare = 0.5;
		WallGeo _g;
		public WallGeo Geo => _g ??= new WallGeo(this);
		public double minX, minZ, maxX, maxZ;   // its footprint's box (+ margin)
	}

	/// a WallDesc's foot line as a frame (a = metres along it, u = out towards the riding side) and the dirt berm it
	/// stands in as ground (Levels/WallRide's section: the foot's arc of `radius`, then the face at its angle; the berm
	/// is that surface up to BermAt, a 12 cm cap behind the planks and a back slope down to the land)
	public sealed class WallGeo
	{
		readonly WallDesc w;
		readonly double[] fx, fz, fs;
		public double Length => fs[fs.Length - 1];
		public WallGeo(WallDesc d)
		{
			w = d; fx = d.fx; fz = d.fz;
			fs = new double[fx.Length];
			for (int i = 1; i < fx.Length; i++) fs[i] = fs[i - 1] + System.Math.Sqrt((fx[i] - fx[i - 1]) * (fx[i] - fx[i - 1]) + (fz[i] - fz[i - 1]) * (fz[i] - fz[i - 1]));
		}
		void Tan(int i, out double tx, out double tz)
		{
			int a = System.Math.Max(0, i - 1), b = System.Math.Min(fx.Length - 1, i + 1);
			tx = fx[b] - fx[a]; tz = fz[b] - fz[a];
			double l = System.Math.Sqrt(tx * tx + tz * tz); tx /= l; tz /= l;
		}
		/// the foot at a: point and unit direction (smooth: vertex directions blended)
		public void Foot(double a, out double x, out double z, out double tx, out double tz)
		{
			int n = fx.Length;
			int k = 0;
			if (a >= fs[n - 1]) k = n - 2;
			else if (a > 0) { int lo = 0, hi = n - 1; while (hi - lo > 1) { int m = (lo + hi) >> 1; if (fs[m] <= a) lo = m; else hi = m; } k = lo; }
			double sl = fs[k + 1] - fs[k], t = (a - fs[k]) / System.Math.Max(1e-9, sl);
			x = fx[k] + (fx[k + 1] - fx[k]) * t; z = fz[k] + (fz[k + 1] - fz[k]) * t;
			Tan(k, out double ax, out double az); Tan(k + 1, out double bx, out double bz);
			double tt = System.Math.Max(0.0, System.Math.Min(1.0, t));
			tx = ax + (bx - ax) * tt; tz = az + (bz - az) * tt;
			double l = System.Math.Sqrt(tx * tx + tz * tz); tx /= l; tz /= l;
		}
		/// (a, u) -> world x, z (u along the riding side's normal = the foot's left: (tz, -tx))
		public void Point(double a, double u, out double x, out double z)
		{
			Foot(a, out double px, out double pz, out double tx, out double tz);
			x = px + tz * u; z = pz - tx * u;
		}
		/// world -> (a, u): the nearest point of the foot line (past the ends: along the end's direction)
		public void Frame(double x, double z, out double a, out double u)
		{
			int n = fx.Length, best = 0; double bd = double.MaxValue, bt = 0;
			for (int i = 0; i + 1 < n; i++)
			{
				double sx = fx[i + 1] - fx[i], sz = fz[i + 1] - fz[i], l2 = sx * sx + sz * sz;
				double t = ((x - fx[i]) * sx + (z - fz[i]) * sz) / l2;
				double tc = t < 0 ? (i == 0 ? t : 0) : (t > 1 ? (i == n - 2 ? t : 1) : t);
				double qx = fx[i] + sx * tc - x, qz = fz[i] + sz * tc - z, d = qx * qx + qz * qz;
				if (d < bd) { bd = d; best = i; bt = tc; }
			}
			a = fs[best] + (fs[best + 1] - fs[best]) * bt;
			Foot(System.Math.Max(0, System.Math.Min(Length, a)), out double px, out double pz, out double tx, out double tz);
			if (a < 0) { px += tx * a; pz += tz * a; } else if (a > Length) { px += tx * (a - Length); pz += tz * (a - Length); }
			u = (x - px) * tz - (z - pz) * tx;
		}

		static double Sm(double e0, double e1, double v) { double t = (v - e0) / (e1 - e0); t = t < 0 ? 0 : (t > 1 ? 1 : t); return t * t * (3 - 2 * t); }
		double Ramp(double a)
		{
			double r = System.Math.Max(1e-3, w.rampLen);
			double k0 = System.Math.Max(0, System.Math.Min(1, a / r)), k1 = System.Math.Max(0, System.Math.Min(1, (w.length - a) / r));
			return k0 * k0 * (3 - 2 * k0) * k1 * k1 * (3 - 2 * k1);
		}
		public double AngleAt(double a) => (w.endDeg + (w.faceDeg - w.endDeg) * Ramp(a)) * System.Math.PI / 180.0;
		public double HeightAt(double a) => w.endHeight + (w.height - w.endHeight) * Ramp(a);
		public double BermAt(double a) => w.bermHeight <= 0 ? 0.0 : System.Math.Min(w.bermHeight, HeightAt(a) * w.bermShare);
		public const double END_FADE = 2.0, CAP = 0.12;

		/// the section's surface height at u (from the foot) where it is no higher than y: NaN past it (u in front of R = 0)
		double FaceU(double a, double y)
		{
			double R = w.radius, th = AngleAt(a);
			double y1 = R - R * System.Math.Cos(th);
			if (y <= y1) return R - System.Math.Sqrt(System.Math.Max(0, R * R - (R - y) * (R - y)));
			double u1 = R - R * System.Math.Sin(th);
			return u1 - (y - y1) / System.Math.Tan(th);
		}
		double FaceY(double a, double u)
		{
			double R = w.radius, th = AngleAt(a);
			if (u >= R) return 0.0;
			double u1 = R - R * System.Math.Sin(th);
			if (u >= u1) return R - System.Math.Sqrt(System.Math.Max(0, R * R - (R - u) * (R - u)));
			return R - R * System.Math.Cos(th) + (u1 - u) * System.Math.Tan(th);
		}

		/// the dirt berm's absolute height at (x, z), NaN = not on it (the land answers)
		public double Ground(double x, double z)
		{
			if (double.IsNaN(w.y0)) return double.NaN;
			if (x < w.minX || x > w.maxX || z < w.minZ || z > w.maxZ) return double.NaN;
			Frame(x, z, out double a, out double u);
			if (a < -END_FADE || a > Length + END_FADE || u > w.radius) return double.NaN;
			double ac = System.Math.Max(0, System.Math.Min(Length, a));
			double fade = a < 0 ? Sm(-END_FADE, 0, a) : (a > Length ? 1.0 - Sm(Length, Length + END_FADE, a) : 1.0);
			double yb = BermAt(ac) * fade;
			if (yb <= 1e-4) return double.NaN;
			double ub = FaceU(ac, yb);
			double back = 0.35 + 1.6 * yb;
			double y;
			if (u >= ub) y = System.Math.Min(yb, FaceY(ac, u));
			else if (u >= ub - CAP) y = yb;
			else if (u >= ub - CAP - back) y = yb * (1.0 - Sm(0, back, ub - CAP - u));
			else return double.NaN;
			return w.y0 + w.grade * ac + y;
		}
	}
}
