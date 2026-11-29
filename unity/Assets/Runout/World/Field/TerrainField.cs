using System;
using System.Collections.Generic;
using Runout.Sim;

namespace Runout.World
{

// C# port of TerrainField (terrain_field.gd): the same height / surface / colour functions, the same float64
// arithmetic in the same order (GDScript floats are doubles, ints are int64), so the results match the
// GDScript field bit for bit. Only the query side is ported: setup() stays in GDScript (course layout,
// marking, route features) and hands its finished tables over with setup_from(). The GDScript TerrainField
// remains the reference; Terrain.USE_CS switches between the two.
//
// Threading: like the GDScript field, one instance per thread. The seed data (noise lattice, course arrays,
// route features, profiles, colours) is immutable and shared between fork()s; the little caches (course
// query, jump cells, memos) are per instance.
//
// Member names are snake_case on purpose: GDScript (terrain.gd, terrain_chunk_builder.gd) duck-types this
// object and the GDScript TerrainField through the same calls.

public abstract class TfProfile
{
	public double length;
	public abstract double ev(double u);
}

public sealed class TfFlat : TfProfile
{
	public TfFlat(double l) { length = l; }
	public override double ev(double u) => 0.0;
}

public sealed class TfHermite : TfProfile
{
	private readonly double[] ku, kh, ksi, kso;

	// knots: [u, h, slopeIn, (slopeOut)]
	public TfHermite(double[][] knots)
	{
		int n = knots.Length;
		ku = new double[n]; kh = new double[n]; ksi = new double[n]; kso = new double[n];
		for (int i = 0; i < n; i++)
		{
			var k = knots[i];
			ku[i] = k[0]; kh[i] = k[1]; ksi[i] = k[2];
			kso[i] = k.Length > 3 ? k[3] : k[2];
		}
		length = ku[n - 1];
	}

	public override double ev(double u)
	{
		if (u <= 0.0 || u >= length)
			return 0.0;
		int i = 0;
		while (ku[i + 1] < u)
			i++;
		double u0 = ku[i];
		double h0 = kh[i];
		double so0 = kso[i];
		double u1 = ku[i + 1];
		double h1 = kh[i + 1];
		double si1 = ksi[i + 1];
		double d = u1 - u0;
		double t = (u - u0) / d;
		double t2 = t * t;
		double t3 = t2 * t;
		return (2 * t3 - 3 * t2 + 1) * h0 + (t3 - 2 * t2 + t) * d * so0 + (-2 * t3 + 3 * t2) * h1 + (t3 - t2) * d * si1;
	}
}

public sealed class TfRollers : TfProfile
{
	private readonly TfHermite w;
	private readonly long n;

	public TfRollers(long count, double amp)
	{
		var ks = new double[TfSet.WHOOP.Length][];
		for (int i = 0; i < ks.Length; i++)
		{
			var k = TfSet.WHOOP[i];
			ks[i] = new[] { k[0], k[1] * amp / 0.48, k[2] * amp / 0.48 };
		}
		w = new TfHermite(ks);
		n = count;
		length = n * w.length;
	}

	public override double ev(double u)
	{
		if (u <= 0.0 || u >= n * w.length)
			return 0.0;
		return w.ev(u % w.length);   // fmod
	}
}

public sealed class TfLine : TfProfile
{
	private readonly double[] starts;
	private readonly TfProfile[] parts;

	// items: TfProfile or a double gap
	public TfLine(params object[] items)
	{
		var st = new List<double>();
		var ps = new List<TfProfile>();
		double at = 0.0;
		foreach (var p in items)
		{
			if (p is double g)
			{
				at += g;
				continue;
			}
			var pr = (TfProfile)p;
			st.Add(at);
			ps.Add(pr);
			at += pr.length;
		}
		starts = st.ToArray();
		parts = ps.ToArray();
		length = at;
	}

	public override double ev(double u)
	{
		for (int i = 0; i < parts.Length; i++)
		{
			double s = starts[i];
			var p = parts[i];
			if (u > s && u < s + p.length)
				return p.ev(u - s);
		}
		return 0.0;
	}
}

/// wooden deck: top(u) above the flattened ground for u0 <= u <= u1, |w| <= half
public sealed class TfWood
{
	public readonly long kind;   // 0 woodKicker, 1 skinny, 2 bridge
	public readonly double u0, u1, half;
	public readonly bool back_wall;
	private readonly TfProfile kick, skin;

	public TfWood(long k, double a, double b, double hf, bool bw, TfProfile kk, TfProfile sk)
	{
		kind = k; u0 = a; u1 = b; half = hf; back_wall = bw; kick = kk; skin = sk;
	}

	public double top(double u)
	{
		if (kind == 0)
			return u >= 3.8 ? 0.95 : kick.ev(u);
		if (kind == 1)
		{
			if (u < 4.0)
				return skin.ev(u);
			if (u < 15.0)
				return 0.85;
			return skin.ev(TerrainField.maxf(0.001, 19.0 - u));
		}
		if (kind == 4)   // (trail_features.gd Wood.top: a wooden drop)
			return u < 5.0 ? ease(0.0, 5.0, 0.02, 1.0, u) : 1.0;
		if (kind == 3)
		{
			double t = (u - 2.0) / 5.5;
			t -= Math.Floor(t);
			double bw = 0.3 + 0.32 * 16.0 * t * t * (1.0 - t) * (1.0 - t);
			if (u < 2.0)
				return ramp(0.0, 2.0, 0.02, 0.3, u);
			if (u < u1 - 2.0)
				return bw;
			return ramp(u1 - 2.0, u1, 0.3, 0.02, u);
		}
		// (trail_features.gd Wood.top: eased on / off over up to 9 m, no corner; BMX_OLD_BRIDGE=1 = the old 2 m ramp)
		double L = OLD_BRIDGE ? 2.0 : TerrainField.minf(9.0, TerrainField.maxf(0.5, u1 * 0.5 - 1.0));   // (>= 0.5 m, as trail_features.gd)
		if (u < L)
			return OLD_BRIDGE ? ramp(0.0, L, 0.02, 0.45, u) : ease(0.0, L, 0.02, 0.45, u);
		if (u < u1 - L)
			return 0.45;
		return OLD_BRIDGE ? ramp(u1 - L, u1, 0.45, 0.02, u) : ease(u1 - L, u1, 0.45, 0.02, u);
	}

	private static readonly bool OLD_BRIDGE = WorldFlags.Env("BMX_OLD_BRIDGE") is { Length: > 0 };

	private static double ease(double a, double b, double h0, double h1, double u)
	{
		double t = TerrainField.minf(1.0, TerrainField.maxf(0.0, (u - a) / (b - a)));
		return h0 + (h1 - h0) * (t * t * (3.0 - 2.0 * t));
	}

	private static double ramp(double a, double b, double h0, double h1, double u)
	{
		return h0 + (h1 - h0) * TerrainField.minf(1.0, TerrainField.maxf(0.0, (u - a) / (b - a)));
	}
}

/// trail_features.gd make_set(): immutable, so one set serves every thread
public static class TfSet
{
	public const double WOOD_EDGE = 0.12, WOOD_BEVEL = 1.2, WOOD_BEVEL_MAX = 0.44;
	public static readonly double[][] TABLE = { new[] { 0.0, 0.0, 0.0, 0.0 }, new[] { 1.8, 0.0004, 0.0016, 0.0016 }, new[] { 2.6, 0.0033, 0.0063, 0.0063 }, new[] { 3.4, 0.0113, 0.0141, 0.0141 }, new[] { 4.25, 0.028, 0.0258, 0.0258 }, new[] { 5.05, 0.0541, 0.0401, 0.0401 }, new[] { 5.9, 0.0959, 0.0588, 0.0588 }, new[] { 6.75, 0.155, 0.081, 0.081 }, new[] { 7.55, 0.2294, 0.1054, 0.1054 }, new[] { 8.4, 0.3313, 0.135, 0.135 }, new[] { 9.2, 0.4517, 0.1666, 0.1666 }, new[] { 10.05, 0.6091, 0.2044, 0.2044 }, new[] { 10.85, 0.7883, 0.2444, 0.2444 }, new[] { 11.7, 1.0159, 0.292, 0.292 }, new[] { 12.55, 1.2865, 0.346, 0.346 }, new[] { 13.35, 1.5858, 0.4035, 0.4035 }, new[] { 13.4, 1.606, 0.404, 0.404 }, new[] { 15.85, 2.5774, 0.404, 0.0 }, new[] { 27.6, 2.5774, 0.0, 0.0 }, new[] { 28.4, 2.4377, -0.3371, -0.3371 }, new[] { 28.6, 2.3584, -0.4291, -0.4291 }, new[] { 31.7, 1.031, -0.4291, -0.4291 }, new[] { 32.55, 0.7039, -0.3466, -0.3466 }, new[] { 33.4, 0.4441, -0.27, -0.27 }, new[] { 34.2, 0.2574, -0.2017, -0.2017 }, new[] { 35.05, 0.1175, -0.132, -0.132 }, new[] { 35.9, 0.0359, -0.0642, -0.0642 }, new[] { 36.7, 0.0113, -0.0012, -0.0012 }, new[] { 36.75, 0.0, 0.0, 0.0 }, new[] { 37.75, 0.0, 0.0, 0.0 } };   // baked: tools/bake_jumps.gd
	public static readonly double[][] DOUBLE = { new[] { 0.0, 0.0, 0.0, 0.0 }, new[] { 1.8, 0.0004, 0.0016, 0.0016 }, new[] { 2.6, 0.0033, 0.0063, 0.0063 }, new[] { 3.4, 0.0113, 0.0141, 0.0141 }, new[] { 4.25, 0.028, 0.0258, 0.0258 }, new[] { 5.05, 0.0541, 0.0401, 0.0401 }, new[] { 5.9, 0.0959, 0.0588, 0.0588 }, new[] { 6.75, 0.155, 0.081, 0.081 }, new[] { 7.55, 0.2294, 0.1054, 0.1054 }, new[] { 8.4, 0.3313, 0.135, 0.135 }, new[] { 9.2, 0.4517, 0.1666, 0.1666 }, new[] { 10.05, 0.6091, 0.2044, 0.2044 }, new[] { 10.85, 0.7883, 0.2444, 0.2444 }, new[] { 11.7, 1.0159, 0.292, 0.292 }, new[] { 12.55, 1.2865, 0.346, 0.346 }, new[] { 13.35, 1.5858, 0.4035, 0.4035 }, new[] { 13.4, 1.606, 0.404, 0.404 }, new[] { 15.85, 2.5774, 0.404, -1.1918 }, new[] { 16.2, 2.2, -1.1918, 0.0 }, new[] { 26.45, 2.2, 0.0, 0.7002 }, new[] { 27.0, 2.5774, 0.7002, 0.0 }, new[] { 27.6, 2.5774, 0.0, 0.0 }, new[] { 28.4, 2.4377, -0.3371, -0.3371 }, new[] { 28.6, 2.3584, -0.4291, -0.4291 }, new[] { 31.7, 1.031, -0.4291, -0.4291 }, new[] { 32.55, 0.7039, -0.3466, -0.3466 }, new[] { 33.4, 0.4441, -0.27, -0.27 }, new[] { 34.2, 0.2574, -0.2017, -0.2017 }, new[] { 35.05, 0.1175, -0.132, -0.132 }, new[] { 35.9, 0.0359, -0.0642, -0.0642 }, new[] { 36.7, 0.0113, -0.0012, -0.0012 }, new[] { 36.75, 0.0, 0.0, 0.0 }, new[] { 37.75, 0.0, 0.0, 0.0 } };   // baked: tools/bake_jumps.gd
	public static readonly double[][] KICKER = { new[] { 0.0, 0.0, 0.0, 0.0 }, new[] { 1.8, 0.0007, 0.0026, 0.0026 }, new[] { 2.6, 0.0056, 0.0105, 0.0105 }, new[] { 3.4, 0.0189, 0.0236, 0.0236 }, new[] { 4.25, 0.0469, 0.0434, 0.0434 }, new[] { 5.05, 0.0909, 0.0674, 0.0674 }, new[] { 5.9, 0.1612, 0.099, 0.099 }, new[] { 6.75, 0.2609, 0.1369, 0.1369 }, new[] { 7.55, 0.3868, 0.1789, 0.1789 }, new[] { 8.4, 0.5604, 0.2308, 0.2308 }, new[] { 9.2, 0.7671, 0.2876, 0.2876 }, new[] { 9.45, 0.8415, 0.3057, 0.3057 }, new[] { 11.45, 1.438, 0.3057, 0.0 }, new[] { 21.7, 1.438, 0.0, 0.0 }, new[] { 22.45, 1.3155, -0.3064, -0.3064 }, new[] { 25.0, 0.5381, -0.3064, -0.3064 }, new[] { 25.8, 0.3241, -0.2338, -0.2338 }, new[] { 26.6, 0.1666, -0.1646, -0.1646 }, new[] { 27.4, 0.0635, -0.0976, -0.0976 }, new[] { 28.2, 0.0133, -0.032, -0.032 }, new[] { 28.6, 0.0, 0.0, 0.0 }, new[] { 29.6, 0.0, 0.0, 0.0 } };   // baked: tools/bake_jumps.gd
	public static readonly double[][] WHOOP = { new[] { 0.0, 0, 0 }, new[] { 1.6, 0.3, 0.3 }, new[] { 2.6, 0.48, 0 }, new[] { 8.6, 0.08, -0.09 }, new[] { 10.0, 0, 0 } };

	public static readonly string[] FEATURE_TYPES = { "table", "table", "double", "kicker", "rhythm", "tableLine", "flow", "doubleLine",
		"woodKicker", "woodKicker", "skinny", "bridge" };
	public static readonly string[] ROUTE_TYPES = { "table", "table", "kicker", "rhythm", "tableLine", "flow", "woodKicker", "bridge" };

	// the same three at their old size, for the free-ride jumps out in the land (see trail_features.gd)
	public static readonly double[][] TABLE_S = { new[] { 0.0, 0.0, 0.0, 0.0 }, new[] { 1.8, 0.0023, 0.0087, 0.0087 }, new[] { 2.6, 0.0186, 0.0349, 0.0349 }, new[] { 3.4, 0.0628, 0.0786, 0.0786 }, new[] { 4.25, 0.1564, 0.1453, 0.1453 }, new[] { 5.05, 0.3047, 0.2293, 0.2293 }, new[] { 5.9, 0.5471, 0.3468, 0.3468 }, new[] { 6.05, 0.6008, 0.364, 0.364 }, new[] { 7.4, 1.0847, 0.364, 0.0 }, new[] { 13.1, 1.0847, 0.0, 0.0 }, new[] { 13.95, 0.9269, -0.3608, -0.3608 }, new[] { 14.05, 0.888, -0.3943, -0.3943 }, new[] { 15.3, 0.4134, -0.3943, -0.3943 }, new[] { 16.1, 0.1657, -0.2382, -0.2382 }, new[] { 16.9, 0.0357, -0.0972, -0.0972 }, new[] { 17.5, 0.0, 0.0, 0.0 }, new[] { 18.5, 0.0, 0.0, 0.0 } };   // baked: tools/bake_jumps.gd
	public static readonly double[][] DOUBLE_S = { new[] { 0.0, 0.0, 0.0, 0.0 }, new[] { 1.8, 0.0026, 0.0098, 0.0098 }, new[] { 2.6, 0.0209, 0.0392, 0.0392 }, new[] { 3.4, 0.0707, 0.0885, 0.0885 }, new[] { 4.25, 0.1762, 0.164, 0.164 }, new[] { 5.05, 0.344, 0.2599, 0.2599 }, new[] { 5.9, 0.6201, 0.3971, 0.3971 }, new[] { 6.15, 0.7255, 0.4452, 0.4452 }, new[] { 7.15, 1.1651, 0.4452, -1.1918 }, new[] { 7.3, 1.0, -1.1918, 0.0 }, new[] { 12.0, 1.0, 0.0, 0.7002 }, new[] { 12.25, 1.1651, 0.7002, 0.0 }, new[] { 12.85, 1.1651, 0.0, 0.0 }, new[] { 13.7, 1.0073, -0.3608, -0.3608 }, new[] { 13.95, 0.8984, -0.4865, -0.4865 }, new[] { 14.8, 0.4925, -0.4865, -0.4865 }, new[] { 15.6, 0.192, -0.2843, -0.2843 }, new[] { 16.4, 0.0397, -0.1103, -0.1103 }, new[] { 16.95, 0.0, 0.0, 0.0 }, new[] { 17.95, 0.0, 0.0, 0.0 } };   // baked: tools/bake_jumps.gd
	public static readonly double[][] KICKER_S = { new[] { 0.0, 0.0, 0.0, 0.0 }, new[] { 1.8, 0.0058, 0.0219, 0.0219 }, new[] { 2.6, 0.0469, 0.0881, 0.0881 }, new[] { 3.4, 0.1593, 0.2016, 0.2016 }, new[] { 3.85, 0.2692, 0.2867, 0.2867 }, new[] { 4.85, 0.5551, 0.2867, 0.0 }, new[] { 8.6, 0.5551, 0.0, 0.0 }, new[] { 9.35, 0.4325, -0.3082, -0.3082 }, new[] { 10.2, 0.1813, -0.3082, -0.3082 }, new[] { 11.05, 0.021, -0.0866, -0.0866 }, new[] { 11.45, 0.0, 0.0, 0.0 }, new[] { 12.45, 0.0, 0.0, 0.0 } };   // baked: tools/bake_jumps.gd
	public static readonly Dictionary<string, TfProfile> SMALL;
	public static readonly Dictionary<string, TfProfile> PROFILES;
	public static readonly Dictionary<string, TfWood> WOOD;
	public static readonly Dictionary<string, TfProfile> DIG;
	// trail_features.gd make_set()["sized"]: the route's jumps (and the lines made of them) at their speed sizes
	public static readonly Dictionary<string, TfProfile[]> SIZED;

	static TfSet()
	{
		var table = new TfHermite(TABLE);
		var dbl = new TfHermite(DOUBLE);
		var kicker = new TfHermite(KICKER);
		var tableS = new TfHermite(TABLE_S);
		var dblS = new TfHermite(DOUBLE_S);
		var kickerS = new TfHermite(KICKER_S);
		SMALL = new Dictionary<string, TfProfile>
		{
			["table"] = tableS, ["double"] = dblS, ["kicker"] = kickerS, ["tableLine"] = new TfLine(tableS, 3.0, kickerS),
			["flow"] = new TfLine(kickerS, 3.0, new TfRollers(3, 0.45)), ["doubleLine"] = new TfLine(dblS, 3.0, kickerS),
		};
		SIZED = new Dictionary<string, TfProfile[]> { ["table"] = new TfProfile[4], ["kicker"] = new TfProfile[4], ["tableLine"] = new TfProfile[4], ["flow"] = new TfProfile[4] };
		for (int i = 0; i < 3; i++)
		{
			var t = new TfHermite(TfSizes.TABLE[i]);
			var k = new TfHermite(TfSizes.KICKER[i]);
			SIZED["table"][i] = t; SIZED["kicker"][i] = k;
			SIZED["tableLine"][i] = new TfLine(t, 3.0, k);
			SIZED["flow"][i] = new TfLine(k, 3.0, new TfRollers(3, 0.45));
		}
		PROFILES = new Dictionary<string, TfProfile>
		{
			["table"] = table, ["double"] = dbl, ["kicker"] = kicker,
			["rhythm"] = new TfRollers(4, 0.5),
			["tableLine"] = new TfLine(table, 3.0, kicker),
			["flow"] = new TfLine(kicker, 3.0, new TfRollers(3, 0.45)),
			["doubleLine"] = new TfLine(dbl, 3.0, kicker),
			["woodKicker"] = new TfHermite(new[] { new[] { 0.0, 0, 0 }, new[] { 4.6, 0, 0 }, new[] { 6.4, 0.9, 0.1, 0 }, new[] { 7.4, 0.9, 0, 0 }, new[] { 10.0, 0.72, -0.17 }, new[] { 20.0, 0.14, -0.08 }, new[] { 26.0, 0, 0 } }),
			["skinny"] = new TfFlat(19.0),
			["woodDrop"] = new TfFlat(14.0),
			["bridge"] = new TfFlat(15.0),
			["gorge"] = new TfFlat(36.0),
			["rope"] = new TfFlat(72.0),
		};
		foreach (var key in new[] { "table", "kicker", "tableLine", "flow" }) SIZED[key][3] = PROFILES[key];
		var kick = new TfHermite(new[] { new[] { 0.0, 0, 0.1 }, new[] { 3.8, 0.95, 0.4 } });
		var skin = new TfHermite(new[] { new[] { 0.0, 0.02, 0.05 }, new[] { 2.0, 0.42, 0.3 }, new[] { 4.0, 0.85, 0 } });
		WOOD = new Dictionary<string, TfWood>
		{
			["woodKicker"] = new TfWood(0, 0.0, 3.8, 0.85, true, kick, skin),
			["skinny"] = new TfWood(1, 0.0, 19.0, 0.33, false, kick, skin),
			["woodDrop"] = new TfWood(4, 0.0, 9.0, 0.9, true, kick, skin),
			["bridge"] = new TfWood(2, 0.0, 15.0, 1.0, false, kick, skin),
			["bridgeW"] = new TfWood(3, 0.0, 15.0, 1.0, false, kick, skin),
			["gorge"] = new TfWood(2, 0.0, 36.0, 1.4, false, kick, skin),
		};
		DIG = new Dictionary<string, TfProfile>
		{
			// (no gorge dig any more, 2026-11-25: the 9 m slot under the long bridge was a hole in the ground, like the plain bridge's pit)
		};
	}
}

/// a designed feature (TerrainField.Feat); immutable once made
public sealed class TfFeat
{
	public double x, z, dx, dz, len, b0, b1, half, s;
	public double[] air = System.Array.Empty<double>();   // TrailFeatures.AIR of its type
	public bool canyon;   // rope bridge: a canyon across the land (TerrainField.canyon_rims)
	public double ramp = 6.0;   // TerrainField.Feat.ramp: the trail eased onto the feature's plane over this
	public int size = 3;   // TerrainField.Feat.size: a route jump's speed size (TrailJumpSizes / TfSizes; 3 = the big one)
	public TfProfile prof;
	public string type;
	public TfWood wood;
	public TfProfile dig;
}

/// mulberry32 exactly as WorldRng (uint arithmetic == the GDScript int32 emulation)
public struct TfRng
{
	private uint a;

	public TfRng(int seed) { a = (uint)seed; }

	public double next()
	{
		a += 0x6D2B79F5u;
		uint t = a;
		t = (t ^ (t >> 15)) * (1u | t);
		t = (t + (t ^ (t >> 7)) * (61u | t)) ^ t;
		return (t ^ (t >> 14)) / 4294967296.0;
	}

	public static int i32(long v) => unchecked((int)v);
}

/// sin / exp / log as GDScript computes them. Godot's official Windows build (MinGW) evaluates libm on the
/// x87 FPU: the result is (almost exactly) the true value rounded to the 64-bit x87 mantissa, then to a double
/// (and for sin the argument is reduced with the x87's 66-bit pi). .NET's Math.Sin / Exp / Log differ from
/// that by 1 ulp in ~3% / 0.6% / 0.1% of cases, so here they are rebuilt in double-double arithmetic and
/// rounded the x87 way. Where the true value lies within 2 x87 ulps of a double rounding tie (~0.2% of
/// calls) the x87's own last-bit error decides, so `amb` is set and the caller asks the engine itself.
public static class TfX87
{
	// pi/2 as the x87 holds it (66 bits): C_HI + C_LO exactly
	private static readonly double C_HI = BitConverter.Int64BitsToDouble(0x3FF921FB54442D18);
	private static readonly double C_LO = BitConverter.Int64BitsToDouble(0x3C91A60000000000);
	private static readonly double LN2_HI = BitConverter.Int64BitsToDouble(0x3FE62E42FEFA39EF);
	private static readonly double LN2_LO = BitConverter.Int64BitsToDouble(0x3C7ABC9E3B39803F);
	// (x87 ln2 constant) / ln2 - 1: log = ln2_x87 * log2(x)
	private static readonly double LN2_X87_REL = BitConverter.Int64BitsToDouble(0x3BD384291B5EE917);
	// 1/n! as double-doubles
	private static readonly double[] IFH = new double[10], IFL = new double[10];

	static TfX87()
	{
		double f = 1.0;
		for (int n = 0; n < 10; n++)
		{
			if (n > 0)
				f *= n;
			IFH[n] = 1.0 / f;
			IFL[n] = SimCompat.Fma(-IFH[n], f, 1.0) / f;
		}
	}

	// ---- double-double helpers ----
	private static void TwoSum(double a, double b, out double s, out double e)
	{
		s = a + b;
		double bb = s - a;
		e = (a - (s - bb)) + (b - bb);
	}

	private static void Mul(double ah, double al, double bh, double bl, out double h, out double l)
	{
		double p = ah * bh;
		double e = SimCompat.Fma(ah, bh, -p) + (ah * bl + al * bh);
		h = p + e;
		l = e - (h - p);
	}

	private static void Add(double ah, double al, double bh, double bl, out double h, out double l)
	{
		TwoSum(ah, bh, out double s, out double e);
		e += al + bl;
		h = s + e;
		l = e - (h - s);
	}

	/// round hi + lo (normalised double-double) to the 64-bit x87 mantissa, then to a double (nearest-even both);
	/// amb: within 2 x87 ulps of a tie, where the x87's own error could tip it
	private static double Round64To53(double hi, double lo, out bool amb)
	{
		amb = false;
		if (lo == 0.0 || double.IsNaN(lo) || double.IsInfinity(hi))
			return hi;
		long bits = BitConverter.DoubleToInt64Bits(hi);
		double ah = Math.Abs(hi);
		double U = SimCompat.BitIncrement(ah) - ah;
		if ((bits & 0xFFFFFFFFFFFFFL) == 0 && (lo < 0) != (hi < 0))
		{
			// just below a power of two: the grid there is twice as fine and can only tie back to hi (even)
			amb = U / 4 - Math.Abs(lo) < 2.0 * U / 4096.0;
			return hi;
		}
		double u64 = U / 2048.0;
		amb = U / 2 - Math.Abs(lo) < 2.0 * u64;
		double q = Math.Round(lo / u64, MidpointRounding.ToEven);
		if (Math.Abs(q) < 1024.0)
			return hi;
		if ((bits & 1) == 0)
			return hi;
		return lo > 0 ? SimCompat.BitIncrement(hi) : SimCompat.BitDecrement(hi);
	}

	public static double Sin(double x, out bool amb)
	{
		amb = false;
		if (!(Math.Abs(x) < 1e5) || x == 0.0)
		{
			amb = x != 0.0;
			return Math.Sin(x);
		}
		double k = Math.Round(x / C_HI);
		// r = x - k * (C_HI + C_LO), as a double-double
		double p = k * C_HI;
		double pe = SimCompat.Fma(k, C_HI, -p);
		double s = x - p;   // exact (Sterbenz)
		TwoSum(s, -(pe + k * C_LO), out double rh, out double rl);
		Mul(rh, rl, rh, rl, out double r2h, out double r2l);
		long q = (long)k & 3;
		double h, l;
		if ((q & 1) == 0)
		{
			// sin r = r + r^3 (-1/3! + r^2 (1/5! + r^2 (-1/7! + r^2 (1/9! - r^2 tail))))
			double z = r2h;
			double tail = 1.0 / 39916800.0 - z * (1.0 / 6227020800.0 - z * (1.0 / 1307674368000.0 - z * (1.0 / 355687428096000.0
				- z * (1.0 / 121645100408832000.0 - z * (1.0 / 51090942171709440000.0 - z * (1.0 / 25852016738884976640000.0
				- z * (1.0 / 15511210043330985984000000.0 - z * (1.0 / 10888869450418352160768000000.0))))))));
			Mul(r2h, r2l, -tail, 0.0, out h, out l);
			Add(IFH[9], IFL[9], h, l, out h, out l);
			Mul(r2h, r2l, h, l, out h, out l);
			Add(-IFH[7], -IFL[7], h, l, out h, out l);
			Mul(r2h, r2l, h, l, out h, out l);
			Add(IFH[5], IFL[5], h, l, out h, out l);
			Mul(r2h, r2l, h, l, out h, out l);
			Add(-IFH[3], -IFL[3], h, l, out h, out l);
			Mul(r2h, r2l, h, l, out h, out l);
			Mul(rh, rl, h, l, out h, out l);
			Add(rh, rl, h, l, out h, out l);
		}
		else
		{
			// cos r = 1 + r^2 (-1/2 + r^2 (1/4! + r^2 (-1/6! + r^2 (1/8! - r^2 tail))))
			double z = r2h;
			double tail = 1.0 / 3628800.0 - z * (1.0 / 479001600.0 - z * (1.0 / 87178291200.0 - z * (1.0 / 20922789888000.0
				- z * (1.0 / 6402373705728000.0 - z * (1.0 / 2432902008176640000.0 - z * (1.0 / 1124000727777607680000.0
				- z * (1.0 / 620448401733239439360000.0 - z * (1.0 / 403291461126605635584000000.0))))))));
			Mul(r2h, r2l, -tail, 0.0, out h, out l);
			Add(IFH[8], IFL[8], h, l, out h, out l);
			Mul(r2h, r2l, h, l, out h, out l);
			Add(-IFH[6], -IFL[6], h, l, out h, out l);
			Mul(r2h, r2l, h, l, out h, out l);
			Add(IFH[4], IFL[4], h, l, out h, out l);
			Mul(r2h, r2l, h, l, out h, out l);
			Add(-0.5, 0.0, h, l, out h, out l);
			Mul(r2h, r2l, h, l, out h, out l);
			Add(1.0, 0.0, h, l, out h, out l);
		}
		if (q >= 2)
		{
			h = -h; l = -l;
		}
		return Round64To53(h, l, out amb);
	}

	/// e^x as a double-double (unrounded)
	private static void ExpDD(double x, out double h, out double l)
	{
		double m = Math.Round(x / LN2_HI);
		double p = m * LN2_HI;
		double pe = SimCompat.Fma(m, LN2_HI, -p);
		TwoSum(x - p, -(pe + m * LN2_LO), out double rh, out double rl);   // x - p exact for |m| >= 1 (Sterbenz)
		// e^r = 1 + r + r^2/2 + ... : r^7.. in double, the rest double-double
		double z = rh;
		double tail = 1.0 / 5040.0 + z * (1.0 / 40320.0 + z * (1.0 / 362880.0 + z * (1.0 / 3628800.0 + z * (1.0 / 39916800.0
			+ z * (1.0 / 479001600.0 + z * (1.0 / 6227020800.0 + z * (1.0 / 87178291200.0 + z * (1.0 / 1307674368000.0
			+ z * (1.0 / 20922789888000.0 + z * (1.0 / 355687428096000.0 + z * (1.0 / 6402373705728000.0
			+ z * (1.0 / 121645100408832000.0 + z * (1.0 / 2432902008176640000.0)))))))))))));
		Mul(rh, rl, tail, 0.0, out h, out l);
		Add(IFH[6], IFL[6], h, l, out h, out l);
		Mul(rh, rl, h, l, out h, out l);
		Add(IFH[5], IFL[5], h, l, out h, out l);
		Mul(rh, rl, h, l, out h, out l);
		Add(IFH[4], IFL[4], h, l, out h, out l);
		Mul(rh, rl, h, l, out h, out l);
		Add(IFH[3], IFL[3], h, l, out h, out l);
		Mul(rh, rl, h, l, out h, out l);
		Add(0.5, 0.0, h, l, out h, out l);
		Mul(rh, rl, h, l, out h, out l);
		Add(1.0, 0.0, h, l, out h, out l);
		Mul(rh, rl, h, l, out h, out l);
		Add(1.0, 0.0, h, l, out h, out l);
		int mi = (int)m;
		h = SimCompat.ScaleB(h, mi);
		l = SimCompat.ScaleB(l, mi);
	}

	public static double Exp(double x, out bool amb)
	{
		if (!(Math.Abs(x) < 700.0))
		{
			amb = true;
			return Math.Exp(x);
		}
		ExpDD(x, out double h, out double l);
		return Round64To53(h, l, out amb);
	}

	public static double Log(double x, out bool amb)
	{
		amb = false;
		if (!(x > 1e-300) || double.IsInfinity(x))
		{
			amb = true;
			return Math.Log(x);
		}
		if (x == 1.0)
			return 0.0;
		// one Newton step from Math.Log in double-double: y = y0 + (x - e^y0) / e^y0
		double y0 = Math.Log(x);
		ExpDD(y0, out double eh, out double el);
		Add(x, 0.0, -eh, -el, out double dh, out double dl);
		double c = (dh + dl) / eh;
		TwoSum(y0, c, out double h, out double l);
		// the x87 multiplies log2(x) by its rounded ln2
		l += h * LN2_X87_REL;
		double hh = h + l;
		l -= hh - h;
		return Round64To53(hh, l, out amb);
	}
}

/// immutable seed data shared between forks
public sealed class TfShared
{
	public WallDesc[] walls = new WallDesc[0];
	public long seed_value;
	public double sz;
	public double[] NT;
	public double rp_a, rp_sg;
	public double[] pitches;
	public double pitch_share;
	public double grade_k = 1.0;
	public double biome_dry, biome_rug;
	public double[] cX, cZ, cTX, cTZ, cKAP, cW, cBT, cE, cRD, cRK, cLN, cRO, cROS;
	public double[] cDL, c_drops;
	public int[] cKD;
	public long c_gx0, c_gz0, c_gnx, c_gnz;
	public double[] c_seg;
	public int[] c_run_start, c_runs;
	public double[] c_far; public long c_far_x0, c_far_z0, c_far_nx, c_far_nz;
	public TfFeat[] route_feats;
	// colours (linear, float32 like Godot's TfColor)
	public TfColor needle, marsh, savanna, frost, ash, ashLight;
	public TfColor grassA, grassB, meadow, alpine, dryGrass, litter, clover, dune, duneDark, dirt, dirtDark, desertDirt,
		gravel, greyDark, snow, sand, bed;
	public TfColor[] red_bands, grey_bands;
	public Dictionary<string, TfColor> col;
	public object course;   // the TrailCourse (Runout.World) the chunk builder reads
	public double[] sX, sZ, sS;
	public double[] alt_pts, alt_lines;
	public List<long[]> alt_feats;   // [route feature index, B-line index]
	public long s_gx0, s_gz0, s_gnx, s_gnz;
	public int[] s_start, s_items;

	public TfShared Clone() => (TfShared)MemberwiseClone();
}

public sealed partial class TerrainField
{
	public const double WATER = -2.2;
	public const double JC = 34.0;
	private static readonly bool OLD_RIDGE = WorldFlags.Env("BMX_OLD_RIDGE") is { Length: > 0 };
	private const double RIDGE_E2 = 0.01, RIDGE_TOP = 1.1, RIDGE_K2 = 0.2;
	public static readonly bool OLD_PEAK = WorldFlags.Env("BMX_OLD_PEAK") is { Length: > 0 };
	public static double HILL_TOP = 450.0, HILL_LEN = 2800.0, START_K = 1.0;   // (TerrainField: the start peak; set in _land_from)
	public static double SNOW_H = 280.0;   // (TerrainField.SNOW_H: Land Lab "snow_h", set in _land_from)
	public const double MTN_W = 150.0;
	public const double QR = 19.0;
	public const double CELL = 16.0;
	public const double CSTEP = 2.0;

	private const double I42 = 1.0 / 42.0;
	private const double I23 = 1.0 / 23.0;
	private const double I55 = 1.0 / 55.0;
	private const double I260 = 1.0 / 260.0;
	private const double I90 = 1.0 / 90.0;
	private const double I240 = 1.0 / 240.0;
	private const double I150 = 1.0 / 150.0;
	// land shaping v2 (terrain_field.gd LAND_*; BMX_OLD_LAND=1 = the old land)
	private const double BIO_A = 1.0 / 1300.0, BIO_M = 1.0 / 1700.0, BIO_F = 1.0 / 900.0, BIO_S = 1.0 / 2200.0;
	// the Land Lab's knobs (land_params.gd): set from the GDScript field in setup_from (land_get); defaults = terrain_field.gd's
	private static double LAND_WARP = 38.0, LAND_TALUS = 0.30, LAND_DETAIL_S = 0.30, LAND_FINE_S = 0.55, LAND_VALLEY_FLAT = 0.65, LAND_VALLEY_MACRO = 0.40,
		LAND_VI = 1.0 / 420.0, LAND_CR = 1.0 / 2600.0, LAND_CM = 1.0 / 1800.0, LAND_STRATA_STEP = 3.2, LAND_STRATA = 0.7,
		L_A240 = 16.0, L_ARDG = 14.0, L_A90 = 10.0, L_A28 = 3.2, L_REL = 1.3,
		L_I240 = 1.0 / 240.0, L_I150 = 1.0 / 150.0, L_I90 = 1.0 / 90.0, L_I28 = 1.0 / 28.0, L_I700 = 1.0 / 700.0, L_I260 = 1.0 / 260.0, L_I170 = 1.0 / 170.0,
		PK_H = 140.0, PK_I = 1.0 / 700.0, PK_RI = 1.0 / 3000.0, PK_NEAR = 60.0, PK_FAR = 300.0, ER_H = 6.0, ER_C = 48.0, ER_SP = 0.5,
		VL_D = 10.0, VL_W = 45.0, VL_I = 1.0 / 1100.0, VL_BD = 1.2, VL_BW = 4.0;
	public static void _land_from(Dictionary<string, double> d)
	{
		double G(string k, double v) => d != null && d.TryGetValue(k, out var x) ? x : v;
		LAND_WARP = G("LAND_WARP", 38.0); LAND_TALUS = G("LAND_TALUS", 0.30); LAND_DETAIL_S = G("LAND_DETAIL_S", 0.30);
		LAND_FINE_S = G("LAND_FINE_S", 0.55); LAND_VALLEY_FLAT = G("LAND_VALLEY_FLAT", 0.65); LAND_VALLEY_MACRO = G("LAND_VALLEY_MACRO", 0.40);
		LAND_VI = G("LAND_VI", 1.0 / 420.0); LAND_CR = G("LAND_CR", 1.0 / 2600.0); LAND_CM = G("LAND_CM", 1.0 / 1800.0);
		LAND_STRATA_STEP = G("LAND_STRATA_STEP", 3.2); LAND_STRATA = G("LAND_STRATA", 0.7);
		L_A240 = G("L_A240", 16.0); L_ARDG = G("L_ARDG", 14.0); L_A90 = G("L_A90", 10.0); L_A28 = G("L_A28", 3.2); L_REL = G("L_REL", 1.3);
		L_I240 = G("L_I240", 1.0 / 240.0); L_I150 = G("L_I150", 1.0 / 150.0); L_I90 = G("L_I90", 1.0 / 90.0); L_I28 = G("L_I28", 1.0 / 28.0);
		L_I700 = G("L_I700", 1.0 / 700.0); L_I260 = G("L_I260", 1.0 / 260.0); L_I170 = G("L_I170", 1.0 / 170.0);
		PK_H = G("PK_H", 140.0); PK_I = G("PK_I", 1.0 / 700.0); PK_RI = G("PK_RI", 1.0 / 3000.0); PK_NEAR = G("PK_NEAR", 60.0); PK_FAR = G("PK_FAR", 300.0);
		ER_H = G("ER_H", 6.0); ER_C = G("ER_C", 48.0); ER_SP = G("ER_SP", 0.5);
		VL_D = G("VL_D", 10.0); VL_W = G("VL_W", 45.0); VL_I = G("VL_I", 1.0 / 1100.0); VL_BD = G("VL_BD", 1.2); VL_BW = G("VL_BW", 4.0);
		HILL_TOP = G("HILL_TOP", 450.0); HILL_LEN = G("HILL_LEN", 2800.0); RANGE_X0 = G("RANGE_X0", 3500.0); START_K = G("START_K", 1.0); SNOW_H = G("SNOW_H", 280.0);
	}
	private static readonly bool OLD_LAND = WorldFlags.Env("BMX_OLD_LAND") is { Length: > 0 };
	private const double I700 = 1.0 / 700.0;
	private const double I28 = 1.0 / 28.0;
	private const double I8 = 1.0 / 8.0;
	private const double I1_5 = 1.0 / 1.5;
	private const double I3_4 = 1.0 / 3.4;
	private const double I160 = 1.0 / 160.0;
	private const double I380 = 1.0 / 380.0;
	private const double I300 = 1.0 / 300.0;
	private const double I7 = 1.0 / 7.0;
	private const double I95 = 1.0 / 95.0;
	private const double I40 = 1.0 / 40.0;
	private const double I115 = 1.0 / 115.0;
	private const double I45 = 1.0 / 45.0;
	private const double I60 = 1.0 / 60.0;
	private const double I26 = 1.0 / 26.0;
	private const double I170 = 1.0 / 170.0;
	private const double I6 = 1.0 / 6.0;
	private const double I38 = 1.0 / 38.0;
	private const double I5 = 1.0 / 5.0;
	private const double I2_3 = 1.0 / 2.3;
	private const double I9 = 1.0 / 9.0;
	private const double I0_9 = 1.0 / 0.9;
	private const double I2 = 1.0 / 2.0;
	private const double I1_3 = 1.0 / 1.3;

	// ---------------- shared seed data (local refs for speed) ----------------
	private TfShared _sh;
	private double[] NT;
	private double rp_a, rp_sg, _sin_rp_a;
	internal double[] pitches;
	private double pitch_share;
	private double biome_dry, biome_rug;   // RouteStyle.biome (TerrainField.biome_dry / biome_rug)
	private double grade_k = 1.0;   // RouteStyle.grade (TerrainField.grade_k)
	private double[] cX, cZ, cTX, cTZ, cKAP, cW, cBT, cE, cRD, cRK, cLN, cRO, cROS;
	private double[] cDL, c_drops;
	private int[] cKD;
	private long c_gx0, c_gz0, c_gnx, c_gnz;
	private double[] c_seg;
	private int[] c_run_start, c_runs;
	private double[] c_far; private long c_far_x0, c_far_z0, c_far_nx, c_far_nz;
	private double _lf_gx, _lf_gz;
	private TfFeat[] _route;

	public long seed_value;
	public double sz;

	// ---------------- per-instance state ----------------
	public double q_x = double.NaN, q_z = double.NaN, q_d = double.PositiveInfinity, q_a, q_t, q_w = double.NaN, q_k, q_bt, q_s, q_rd, q_rk, q_bench, q_mask;
	public long q_i, q_kind;
	private double[] _qp = new double[15];
	private int[] _cand = new int[64];
	private int _cand_n;
	public double fo_h, fo_m, fo_plane, fo_dig, fo_wood, fo_air;
	public bool fo_has_wood;
	private double _fo_x = double.NaN, _fo_z = double.NaN;
	public double wood;
	public bool has_wood;
	private readonly Dictionary<long, TfFeat> _jc = new Dictionary<long, TfFeat>();
	private double _pn_x = double.NaN, _pn_z = double.NaN, _pn_v;
	private double _mt_x = double.NaN, _mt_z = double.NaN, _mt_v;
	private double _zc_x = double.NaN, _zc_v;
	public double b_dry, b_rug;
	public double b_cold, b_wet, b_forest, b_sav, b_ash;   // climate biomes (terrain_field.gd biome())
	private double _bi_x = double.NaN, _bi_z = double.NaN;
	private double _g_x = double.NaN, _g_z = double.NaN, _g_v, _g_wood;
	private bool _g_has_wood;
	private double _gr_x = double.NaN, _gr_z = double.NaN, _gx, _gz;
	public TfColor cl_g, cl_d;
	public double cl_steep;
	public double cl_snow;   // (TerrainField.cl_snow)
	public double cp_dry, cp_rug, cp_cold, cp_ash;
	public double _cp_h;
	private Dictionary<string, TfColor> _col;
	/// the TrailCourse (fences, stakes, arrays) the chunk builder reads
	public object course => _sh?.course;
	/// per-instance copy of TerrainField.col (linear colours by name)
	public Dictionary<string, TfColor> col => _col;
	/// the route features (designed jumps, drops, bridges...) in course order
	public TfFeat[] route_feats => _route;

	// ======================================================================
	// helpers: Godot's semantics (minf/maxf/signf are the C macros, not Math.Min/Max/Sign)
	// ======================================================================
	internal static double minf(double a, double b) => a < b ? a : b;
	internal static double maxf(double a, double b) => a > b ? a : b;
	internal static double clampf(double v, double lo, double hi) => v < lo ? lo : (v > hi ? hi : v);
	private static double signf(double v) => v == 0 ? 0.0 : (v < 0 ? -1.0 : 1.0);
	private static long floori(double v) => (long)Math.Floor(v);
	private static long posmod(long a, long b)
	{
		long v = a % b;
		if ((v < 0 && b > 0) || (v > 0 && b < 0))
			v += b;
		return v;
	}

	public static double sm(double a, double b, double x)
	{
		double t = (x - a) / (b - a);
		t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
		return t * t * (3.0 - 2.0 * t);
	}

	// Godot TfColor (float32): lerp / scale exactly like TfColor::lerp(TfColor, float) and TfColor * float
	private static TfColor clerp(TfColor a, TfColor b, double w)
	{
		float f = (float)w;
		return new TfColor(a.R + (b.R - a.R) * f, a.G + (b.G - a.G) * f, a.B + (b.B - a.B) * f, a.A + (b.A - a.A) * f);
	}

	private static TfColor cmul(TfColor c, double s)
	{
		float f = (float)s;
		return new TfColor(c.R * f, c.G * f, c.B * f, c.A * f);
	}

	// ======================================================================
	// setup: take over the tables of a set-up GDScript TerrainField
	// ======================================================================
	/// take over the setup's finished tables (FieldTables: what terrain_field.gd setup() builds)
	public void setup_from(FieldTables f)
	{
		var sh = new TfShared();
		_land_from(f.land);
		sh.seed_value = f.seed_value;
		sh.sz = f.sz;
		sh.NT = f.NT;
		sh.rp_a = f.rp_a;
		sh.rp_sg = f.rp_sg;
		sh.pitches = f.pitches;
		sh.pitch_share = f.pitch_share;
		sh.grade_k = f.grade_k;
		sh.biome_dry = f.biome_dry; sh.biome_rug = f.biome_rug;
		_course_from(sh, f);
		var col = f.col;
		sh.col = new Dictionary<string, TfColor>(col);
		TfColor C(string k) => col[k];
		sh.needle = C("needle"); sh.marsh = C("marsh"); sh.savanna = C("savanna"); sh.frost = C("frost"); sh.ash = C("ash"); sh.ashLight = C("ashLight");
		sh.grassA = C("grassA"); sh.grassB = C("grassB"); sh.meadow = C("meadow"); sh.alpine = C("alpine");
		sh.dryGrass = C("dryGrass"); sh.litter = C("litter"); sh.clover = C("clover"); sh.dune = C("dune");
		sh.duneDark = C("duneDark"); sh.dirt = C("dirt"); sh.dirtDark = C("dirtDark"); sh.desertDirt = C("desertDirt");
		sh.gravel = C("gravel"); sh.greyDark = C("greyDark"); sh.snow = C("snow"); sh.sand = C("sand"); sh.bed = C("bed");
		sh.red_bands = f.red_bands;
		sh.grey_bands = f.grey_bands;
		_bind(sh);
	}

	// the course tables (layout, query grid, route features)
	private void _course_from(TfShared sh, FieldTables f)
	{
		sh.cX = f.cX; sh.cZ = f.cZ; sh.cKD = f.cKD;
		sh.cTX = f.cTX; sh.cTZ = f.cTZ; sh.cKAP = f.cKAP; sh.cW = f.cW; sh.cBT = f.cBT; sh.cE = f.cE;
		sh.cRD = f.cRD; sh.cRK = f.cRK; sh.cLN = f.cLN; sh.cRO = f.cRO; sh.cROS = f.cROS; sh.cDL = f.cDL;
		sh.c_drops = f.c_drops;
		sh.c_gx0 = f.c_gx0; sh.c_gz0 = f.c_gz0; sh.c_gnx = f.c_gnx; sh.c_gnz = f.c_gnz;
		sh.c_seg = f.c_seg; sh.c_run_start = f.c_run_start; sh.c_runs = f.c_runs;
		sh.c_far = f.c_far; sh.c_far_x0 = f.c_far_x0; sh.c_far_z0 = f.c_far_z0; sh.c_far_nx = f.c_far_nx; sh.c_far_nz = f.c_far_nz;
		sh.course = f.course;
		sh.sX = f.sX; sh.sZ = f.sZ; sh.sS = f.sS;
		sh.s_gx0 = f.s_gx0; sh.s_gz0 = f.s_gz0; sh.s_gnx = f.s_gnx; sh.s_gnz = f.s_gnz;
		sh.s_start = f.s_start; sh.s_items = f.s_items;
		sh.alt_pts = f.alt_pts; sh.alt_lines = f.alt_lines; sh.alt_feats = new List<long[]>(f.alt_feats ?? new List<long[]>());
		sh.walls = f.walls != null ? f.walls.ToArray() : new WallDesc[0];
		var rf = f.route_feats;
		sh.route_feats = new TfFeat[rf.Count];
		for (int i = 0; i < rf.Count; i++)
		{
			var j = rf[i];
			var c = make_feat(j.x, j.z, j.dx, j.dz, j.type, j.b0, j.b1, false, j.size);
			c.s = j.s;
			sh.route_feats[i] = c;
		}
	}

	/// take over a grown course (TerrainField.adopt_course): everything else is kept.
	/// Forks made before keep the old tables (they are never changed in place).
	public void rebind_course(FieldTables f)
	{
		var sh = (TfShared)_sh.Clone();
		_course_from(sh, f);
		_bind(sh);
	}

	private void _bind(TfShared sh)
	{
		_sh = sh;
		seed_value = sh.seed_value; sz = sh.sz; NT = sh.NT; rp_a = sh.rp_a; rp_sg = sh.rp_sg;
		_sin_rp_a = gd_sin(rp_a);
		pitches = sh.pitches; pitch_share = sh.pitch_share; grade_k = sh.grade_k; biome_dry = sh.biome_dry; biome_rug = sh.biome_rug;
		cX = sh.cX; cZ = sh.cZ; cKD = sh.cKD; cTX = sh.cTX; cTZ = sh.cTZ; cKAP = sh.cKAP; cW = sh.cW; cBT = sh.cBT;
		cE = sh.cE; cRD = sh.cRD; cRK = sh.cRK; cLN = sh.cLN; cRO = sh.cRO; cROS = sh.cROS;
		cDL = sh.cDL; c_drops = sh.c_drops;
		c_gx0 = sh.c_gx0; c_gz0 = sh.c_gz0; c_gnx = sh.c_gnx; c_gnz = sh.c_gnz;
		c_seg = sh.c_seg; c_run_start = sh.c_run_start; c_runs = sh.c_runs;
		c_far = sh.c_far; c_far_x0 = sh.c_far_x0; c_far_z0 = sh.c_far_z0; c_far_nx = sh.c_far_nx; c_far_nz = sh.c_far_nz;
		_route = sh.route_feats;
		walls = sh.walls ?? new WallDesc[0];
		sX = sh.sX; sZ = sh.sZ; sS = sh.sS; s_gx0 = sh.s_gx0; s_gz0 = sh.s_gz0; s_gnx = sh.s_gnx; s_gnz = sh.s_gnz;
		s_start = sh.s_start; s_items = sh.s_items;
		alt_pts = sh.alt_pts; alt_lines = sh.alt_lines; alt_feats = sh.alt_feats ?? new();
		_index_canyons();
		_col = new Dictionary<string, TfColor>(sh.col);
		_reset_caches();
	}

	/// a new instance sharing the seed data, with its own caches (one per worker thread)
	public TerrainField fork()
	{
		var f = new TerrainField();
		f._bind(_sh);
		return f;
	}

	internal void _reset_caches()
	{
		_jc.Clear();
		q_x = double.NaN; q_z = double.NaN; q_d = double.PositiveInfinity;
		_qp[0] = double.NaN; _qp[1] = double.NaN; _qp[2] = double.PositiveInfinity;
		_fo_x = double.NaN; _gr_x = double.NaN; _pn_x = double.NaN; _mt_x = double.NaN; _zc_x = double.NaN; _bi_x = double.NaN; _g_x = double.NaN;
		_sd_x = double.NaN; _sn_key.Clear(); _sn_n = 0;
	}

	// ---------------- Perlin (three.js ImprovedNoise, z fixed at sz) ----------------
	public double noise(double x, double y)
	{
		double fx = Math.Floor(x);
		double fy = Math.Floor(y);
		long X = (long)fx & 255;
		long Y = (long)fy & 255;
		x -= fx;
		y -= fy;
		double u = x * x * x * (x * (x * 6.0 - 15.0) + 10.0);
		double v = y * y * y * (y * (y * 6.0 - 15.0) + 10.0);
		long X1 = (X + 1) & 255;
		long Y1 = (Y + 1) & 255;
		long i00 = ((X << 8) | Y) * 3;
		long i10 = ((X1 << 8) | Y) * 3;
		long i01 = ((X << 8) | Y1) * 3;
		long i11 = ((X1 << 8) | Y1) * 3;
		double x1 = x - 1.0;
		double y1 = y - 1.0;
		var nt = NT;
		double c00 = nt[i00] * x + nt[i00 + 1] * y + nt[i00 + 2];
		double c10 = nt[i10] * x1 + nt[i10 + 1] * y + nt[i10 + 2];
		double c01 = nt[i01] * x + nt[i01 + 1] * y1 + nt[i01 + 2];
		double c11 = nt[i11] * x1 + nt[i11 + 1] * y1 + nt[i11 + 2];
		double a = c00 + u * (c10 - c00);
		return a + v * (c01 + u * (c11 - c01) - a);
	}

	/// noise() with its gradient (d/dx, d/dy of the arguments in _ndx / _ndy); same lattice and operations as terrain_field.gd noise_d
	public double _ndx, _ndy;
	public double noise_d(double x, double y)
	{
		double fx = Math.Floor(x);
		double fy = Math.Floor(y);
		long X = (long)fx & 255;
		long Y = (long)fy & 255;
		x -= fx;
		y -= fy;
		double u = x * x * x * (x * (x * 6.0 - 15.0) + 10.0);
		double v = y * y * y * (y * (y * 6.0 - 15.0) + 10.0);
		long X1 = (X + 1) & 255;
		long Y1 = (Y + 1) & 255;
		long i00 = ((X << 8) | Y) * 3;
		long i10 = ((X1 << 8) | Y) * 3;
		long i01 = ((X << 8) | Y1) * 3;
		long i11 = ((X1 << 8) | Y1) * 3;
		double x1 = x - 1.0;
		double y1 = y - 1.0;
		var nt = NT;
		double c00 = nt[i00] * x + nt[i00 + 1] * y + nt[i00 + 2];
		double c10 = nt[i10] * x1 + nt[i10 + 1] * y + nt[i10 + 2];
		double c01 = nt[i01] * x + nt[i01 + 1] * y1 + nt[i01 + 2];
		double c11 = nt[i11] * x1 + nt[i11 + 1] * y1 + nt[i11 + 2];
		double du = 30.0 * x * x * x1 * x1;
		double dv = 30.0 * y * y * y1 * y1;
		double a = c00 + u * (c10 - c00);
		double b = c01 + u * (c11 - c01);
		double dax = nt[i00] + u * (nt[i10] - nt[i00]) + du * (c10 - c00);
		double dbx = nt[i01] + u * (nt[i11] - nt[i01]) + du * (c11 - c01);
		double day = nt[i00 + 1] + u * (nt[i10 + 1] - nt[i00 + 1]);
		double dby = nt[i01 + 1] + u * (nt[i11 + 1] - nt[i01 + 1]);
		_ndx = dax + v * (dbx - dax);
		_ndy = day + v * (dby - day) + dv * (b - a);
		return a + v * (b - a);
	}

	public double n(double x, double z, double s) => noise(x * s, z * s);

	// GDScript's sin / exp / log: the x87 emulation; for the rare near-tie (~0.2 % of calls) SimMath.TieBreak is
	// asked when a host set one, else the emulation's answer is kept (deterministic on every platform)
	public long libm_ties;

	private double _engine(int fn, double x)
	{
		libm_ties++;
		var tb = SimMath.TieBreak;
		int id = fn == 0 ? SimMath.F_SIN : (fn == 1 ? SimMath.F_EXP : SimMath.F_LOG);
		if (tb != null) return tb(id, x, 0.0);
		return fn == 0 ? TfX87.Sin(x, out _) : (fn == 1 ? TfX87.Exp(x, out _) : TfX87.Log(x, out _));
	}

	/// true while the paper map samples: near ties keep the emulation's result
	private bool _approx;

	private double gd_sin(double x)
	{
		double v = TfX87.Sin(x, out bool amb);
		return amb && !_approx ? _engine(0, x) : v;
	}

	private double gd_exp(double x)
	{
		double v = TfX87.Exp(x, out bool amb);
		return amb && !_approx ? _engine(1, x) : v;
	}

	private double gd_log(double x)
	{
		double v = TfX87.Log(x, out bool amb);
		return amb && !_approx ? _engine(2, x) : v;
	}

	/// GDScript's sin / exp / log (fn 0 / 1 / 2), for the tests
	public double x87(long fn, double x)
	{
		bool amb;
		double v = fn == 0 ? TfX87.Sin(x, out amb) : (fn == 1 ? TfX87.Exp(x, out amb) : TfX87.Log(x, out amb));
		return amb ? _engine((int)fn, x) : v;
	}

	/// the emulation alone (no engine fallback)
	public double x87_raw(long fn, double x)
	{
		return fn == 0 ? TfX87.Sin(x, out _) : (fn == 1 ? TfX87.Exp(x, out _) : TfX87.Log(x, out _));
	}

	// ======================================================================
	// the mountain
	// ======================================================================
	public double zc(double x)
	{
		if (x == _zc_x)
			return _zc_v;
		_zc_x = x;
		_zc_v = rp_sg * 40.0 * (gd_sin(x / 260.0 + rp_a) - _sin_rp_a);
		return _zc_v;
	}

	// ---------------- B-lines (terrain_field.gd _build_alts / alt_near) ----------------
	private const double ALT_W = 0.9, ALT_REACH = 9.0;
	private double[] alt_pts;
	public double[] alt_lines;
	public List<long[]> alt_feats = new List<long[]>();

	/// distance to the nearest B-line (INF: none within ALT_REACH): the chunk builder leaves gaps in tape / fences there
	public double alt_dist(double x, double z)
	{
		if (alt_lines == null || alt_lines.Length == 0)
			return double.PositiveInfinity;
		alt_near(x, z);
		return a_d;
	}
	private double a_d = double.PositiveInfinity, a_e;

	private void alt_near(double x, double z)
	{
		a_d = double.PositiveInfinity;
		long nl = alt_lines.Length / 7;
		for (long l = 0; l < nl; l++)
		{
			long o = l * 7;
			if (x < alt_lines[o + 2] || z < alt_lines[o + 3] || x > alt_lines[o + 4] || z > alt_lines[o + 5])
				continue;
			long k0 = (long)alt_lines[o];
			long k1 = k0 + (long)alt_lines[o + 1] - 1;
			for (long k = k0; k < k1; k++)
			{
				double ax = alt_pts[k * 3], az = alt_pts[k * 3 + 1];
				double vx = alt_pts[k * 3 + 3] - ax, vz = alt_pts[k * 3 + 4] - az;
				double l2 = vx * vx + vz * vz;
				if (l2 <= 0.0)
					continue;
				double t = ((x - ax) * vx + (z - az) * vz) / l2;
				t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
				double ex = x - (ax + vx * t), ez = z - (az + vz * t);
				double d = Math.Sqrt(ex * ex + ez * ez);
				if (d < a_d)
				{
					a_d = d;
					a_e = alt_pts[k * 3 + 2] + (alt_pts[k * 3 + 5] - alt_pts[k * 3 + 2]) * t;
				}
			}
		}
	}

	// ---------------- the route spine (terrain_field.gd spine_sd / _sp_node, RouteSpine): s along, |d| across ----------------
	private const double SP_NODE = 8.0, RS_R = 450.0, RS_CELL = 160.0;
	private static readonly bool OLD_ROUTE = WorldFlags.Env("BMX_OLD_ROUTE") is { Length: > 0 };
	private double[] sX, sZ, sS;
	private long s_gx0, s_gz0, s_gnx, s_gnz;
	private int[] s_start, s_items;
	private readonly Dictionary<long, int> _sn_key = new();
	private double[] _sn_buf = new double[256];
	private int _sn_n;
	private double _sd_x = double.NaN, _sd_z = double.NaN, r_s, r_ad;

	/// (s, |d|) for the land: bilinear between SP_NODE lattice nodes -> r_s, r_ad
	public void spine_sd(double x, double z)
	{
		if (x == _sd_x && z == _sd_z)
			return;
		_sd_x = x; _sd_z = z;
		if (OLD_ROUTE)
		{
			r_s = x; r_ad = Math.Abs(z - zc(x));
			return;
		}
		double fx = x / SP_NODE;
		double fz = z / SP_NODE;
		long ix = floori(fx);
		long iz = floori(fz);
		double tx = fx - ix;
		double tz = fz - iz;
		int a = _sp_node(ix, iz);
		int b = _sp_node(ix + 1, iz);
		int c = _sp_node(ix, iz + 1);
		int d = _sp_node(ix + 1, iz + 1);
		var B = _sn_buf;
		r_s = (B[a] * (1.0 - tx) + B[b] * tx) * (1.0 - tz) + (B[c] * (1.0 - tx) + B[d] * tx) * tz;
		r_ad = (B[a + 1] * (1.0 - tx) + B[b + 1] * tx) * (1.0 - tz) + (B[c + 1] * (1.0 - tx) + B[d + 1] * tx) * tz;
	}

	private int _sp_node(long ix, long iz)
	{
		long key = (ix + 1048576) * 2097152 + (iz + 1048576);
		if (_sn_key.TryGetValue(key, out int at))
			return at;
		double px = ix * SP_NODE;
		double pz = iz * SP_NODE;
		const double R2 = RS_R * RS_R;
		double best = R2;
		double ws = 0.0;
		double wsum = 0.0;
		long cx = floori(px / RS_CELL) - s_gx0;
		long cz = floori(pz / RS_CELL) - s_gz0;
		if (sX != null && cx >= 0 && cz >= 0 && cx < s_gnx && cz < s_gnz)
		{
			long ci = cz * s_gnx + cx;
			for (int k = s_start[ci]; k < s_start[ci + 1]; k++)
			{
				int i = s_items[k];
				double ax = sX[i], az = sZ[i];
				double vx = sX[i + 1] - ax, vz = sZ[i + 1] - az;
				double t = ((px - ax) * vx + (pz - az) * vz) / (vx * vx + vz * vz);
				t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
				double ex = px - (ax + vx * t), ez = pz - (az + vz * t);
				double d2 = ex * ex + ez * ez;
				if (d2 < best)
					best = d2;
				if (d2 < R2)
				{
					double q = 1.0 - d2 / R2;
					double w = q * q / (d2 + 25.0);
					ws += w * (sS[i] + t * (sS[i + 1] - sS[i]));
					wsum += w;
				}
			}
		}
		at = _sn_n;
		if (_sn_n + 2 > _sn_buf.Length)
			Array.Resize(ref _sn_buf, _sn_buf.Length * 2);
		_sn_buf[_sn_n] = wsum > 0.0 ? ws / wsum : 0.0;
		_sn_buf[_sn_n + 1] = Math.Sqrt(best);
		_sn_n += 2;
		_sn_key[key] = at;
		return at;
	}

	// ---------------- the mountains after the first (TerrainField.range_at) ----------------
	public static double RANGE_X0 = 3500.0;
	public const double RANGE_P = 2800.0, RANGE_UP = 0.042, RANGE_DOWN = 0.075;
	private double _rg_x = double.NaN, _rg_h, _rg_m;
	public double rg_down;

	private double _range_hash(long k, long ch)
		=> (double)(((k * 73856093) ^ (ch * 19349663) ^ (seed_value * 2654435761)) & 0xffff) / 65536.0;

	public void range_at(double x)
	{
		if (x == _rg_x)
			return;
		_rg_x = x;
		_rg_h = 0.0; _rg_m = 0.0; rg_down = 0.0;
		if (x <= RANGE_X0)
			return;
		long k = floori((x - RANGE_X0) / RANGE_P);
		double u = x - RANGE_X0 - k * RANGE_P;
		double hh0 = 40.0 + 14.0 * _range_hash(k, 1);
		double hh = hh0 * grade_k;
		double a0 = 120.0 + 260.0 * _range_hash(k, 2);
		double lc = hh0 / RANGE_UP;
		double lp = 50.0 + 40.0 * _range_hash(k, 3);
		double ld = hh0 / RANGE_DOWN;
		double e = a0 + lc + lp + ld;
		if (u <= a0 - 140.0 || u >= e + 140.0)
			return;
		double up = sm(a0, a0 + lc, u);
		double dn = sm(a0 + lc + lp, e, u);
		_rg_h = hh * up * (1.0 - dn);
		_rg_m = sm(a0 - 140.0, a0, u) * (1.0 - sm(e, e + 140.0, u));
		rg_down = sm(a0 + lc + lp - 30.0, a0 + lc + lp + 20.0, u) * (1.0 - sm(e - 40.0, e + 20.0, u));
	}

	public double mtn(double x, double z)
	{
		if (x == _mt_x && z == _mt_z)
			return _mt_v;
		double v = 0.0;
		if (bare)
			return 0.0;
		spine_sd(x, z);
		double px = x;
		x = r_s;
		double ad = r_ad;
		if (x > RANGE_X0)
		{
			range_at(x);
			if (_rg_m > 0.0)
				v = _rg_m * (1.0 - sm(MTN_W - 20, MTN_W + 90, ad));
		}
		if (x > -300.0 && x < HILL_LEN + 150)
		{
			double t = (ad - (MTN_W - 20)) / ((MTN_W + 90) - (MTN_W - 20));
			if (t < 1.0)
			{
				t = t < 0.0 ? 0.0 : t;
				double a = 1.0 - t * t * (3.0 - 2.0 * t);
				t = (x - -300.0) / (-170.0 - -300.0);
				t = t > 1.0 ? 1.0 : t;
				a *= t * t * (3.0 - 2.0 * t);
				t = (x - HILL_LEN) / ((HILL_LEN + 150) - HILL_LEN);
				t = t < 0.0 ? 0.0 : t;
				v = a * (1.0 - t * t * (3.0 - 2.0 * t));
			}
		}
		_mt_x = px; _mt_z = z; _mt_v = v;
		return v;
	}

	/// (RouteSpine's walker) the land without the mountains it carries: mtn / hill = 0
	public bool bare;

	public double hill(double x, double z)
	{
		if (bare)
			return 0.0;
		spine_sd(x, z);
		double ho = 0.0;
		if (START_K < 1.0)
		{
			double top = hill_top(r_s);
			if (top > 0.0)
				ho = top * (1.0 - sm(MTN_W, MTN_W + 260, r_ad));
			if (START_K <= 0.0)
				return ho;
		}
		double hm = _massif(x, z);
		if (r_s > RANGE_X0)
		{
			range_at(r_s);
			if (_rg_h > 0.0)
				hm = maxf(hm, _rg_h * (1.0 - sm(MTN_W, MTN_W + 260, r_ad)));
		}
		if (START_K < 1.0)
			return ho + (hm - ho) * START_K;
		return hm;
	}

	// (TerrainField._massif: the start peak round its ridge line, same operation order)
	private const double MASSIF_CREST = 45.0;
	private double[] _pk_x, _pk_z, _pk_top, _pk_fall, _pk_box;
	private double[] _pk_src;   // (the spine array they were built from)
	private void _massif_build()
	{
		var lx = new System.Collections.Generic.List<double>(); var lz = new System.Collections.Generic.List<double>();
		var lt = new System.Collections.Generic.List<double>(); var lf = new System.Collections.Generic.List<double>();
		double mnx = double.PositiveInfinity, mnz = double.PositiveInfinity, mxx = double.NegativeInfinity, mxz = double.NegativeInfinity;
		for (int i = 0; i < sS.Length; i++)
		{
			double sv = sS[i];
			if (sv < 0.0 || sv > HILL_LEN + 150.0 || i % 2 != 0)
				continue;
			double top = hill_top(sv);
			if (top <= 0.0)
				continue;
			double fall = (150.0 + 2.2 * top) * (1.0 + 0.25 * noise((sv + 37.1) * I115, 3.7));
			lx.Add(sX[i]); lz.Add(sZ[i]); lt.Add(top); lf.Add(fall);
			double rr = MASSIF_CREST + fall;
			mnx = minf(mnx, sX[i] - rr); mnz = minf(mnz, sZ[i] - rr); mxx = maxf(mxx, sX[i] + rr); mxz = maxf(mxz, sZ[i] + rr);
		}
		_pk_x = lx.ToArray(); _pk_z = lz.ToArray(); _pk_top = lt.ToArray(); _pk_fall = lf.ToArray();
		_pk_box = new[] { mnx, mnz, mxx, mxz };
		_pk_src = sS;
	}

	private double _massif(double x, double z)
	{
		if (_pk_box == null || !ReferenceEquals(_pk_src, sS))
			_massif_build();
		if (_pk_x.Length == 0 || x < _pk_box[0] || z < _pk_box[1] || x > _pk_box[2] || z > _pk_box[3])
			return 0.0;
		double best = 0.0;
		for (int i = 0; i < _pk_x.Length; i++)
		{
			double top = _pk_top[i];
			if (top <= best)
				continue;
			double dx = x - _pk_x[i];
			double dz = z - _pk_z[i];
			double rr = MASSIF_CREST + _pk_fall[i];
			double d2 = dx * dx + dz * dz;
			if (d2 >= rr * rr)
				continue;
			double t = (Math.Sqrt(d2) - MASSIF_CREST) / _pk_fall[i];
			t = t < 0.0 ? 0.0 : t;
			double u = 1.0 - t;
			double v = top * u * Math.Sqrt(u);
			if (v > best)
				best = v;
		}
		return best;
	}

	public double hill_top(double x)
	{
		if (x <= -330.0)
			return 0.0;
		double steep = 0.0;
		double t;
		var P = pitches;
		for (int k = 0; k < P.Length; k += 3)
		{
			double c = P[k];
			double l = P[k + 1];
			double a = c - l / 2;
			if (x <= a)
				continue;
			double b = c + l / 2;
			t = (x - a) / (b - a);
			t = t > 1.0 ? 1.0 : t;
			steep += P[k + 2] * (t * t * (3.0 - 2.0 * t));
		}
		double lin_ = minf(1.0, maxf(0.0, x / HILL_LEN));
		t = (x - -10.0) / (HILL_LEN - -10.0);
		t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
		double s1 = t * t * (3.0 - 2.0 * t);
		t = (x - -330.0) / (-90.0 - -330.0);
		t = t > 1.0 ? 1.0 : t;
		double along = (1.0 - steep - (1.0 - pitch_share) * (0.6 * s1 + 0.4 * lin_)) * (t * t * (3.0 - 2.0 * t));
		if (START_K > 0.0)
		{
			double cv = 1.0 - (1.0 - lin_) * (1.0 - lin_);
			double an = (1.0 - steep - (1.0 - pitch_share) * (0.65 * lin_ + 0.35 * cv)) * (t * t * (3.0 - 2.0 * t));
			along = START_K >= 1.0 ? an : along + (an - along) * START_K;
		}
		double top = along > 0.0 ? HILL_TOP * along * grade_k : 0.0;
		if (x > RANGE_X0)
		{
			range_at(x);
			top += _rg_h;
		}
		return top;
	}

	public double route_dist(double x, double z)
	{
		query(x, z);
		return q_d;
	}

	public double pathN(double x, double z)
	{
		if (x == _pn_x && z == _pn_z)
			return _pn_v;
		double v = noise((x + 211.3) * I42, (z - 97.1) * I42);
		double t = (mtn(x, z) - 0.3) / (0.75 - 0.3);
		if (t > 0.0)
		{
			t = t > 1.0 ? 1.0 : t;
			double o = 0.3 * (t * t * (3.0 - 2.0 * t));
			v = v < 0.0 ? v - o : v + o;
		}
		_pn_x = x; _pn_z = z; _pn_v = v;
		return v;
	}

	private void _grad_at(double x, double z)
	{
		if (x == _gr_x && z == _gr_z)
			return;
		_gx = pathN(x + 0.5, z) - pathN(x - 0.5, z);
		_gz = pathN(x, z + 0.5) - pathN(x, z - 0.5);
		_gr_x = x; _gr_z = z;
	}

	public double trail(double x, double z)
	{
		double p = Math.Abs(pathN(x, z));
		query(x, z);
		double main = q_d < 12.0 ? (1.0 - sm(q_w, q_w + minf(1.2, 0.35 + q_w), q_d)) : 0.0;
		if (alt_lines != null && alt_lines.Length > 0)
		{
			alt_near(x, z);
			if (a_d < ALT_W + 0.9)
				main = maxf(main, 1.0 - sm(ALT_W, ALT_W + 0.9, a_d));
		}
		double t = (p - 0.03) / (0.075 - 0.03);
		if (t >= 1.0)
			return maxf(0.0, main);
		t = t < 0.0 ? 0.0 : t;
		return maxf(1.0 - t * t * (3.0 - 2.0 * t), main);
	}

	public double across(double x, double z)
	{
		query(x, z);
		if (q_d < q_w + 2.6)
			return q_a;
		_grad_at(x, z);
		return pathN(x, z) / maxf(Math.Sqrt(_gx * _gx + _gz * _gz), 0.012);
	}

	/// how hard riders press the ground at a point of the trail, 0 on a straight .. 1 in a tight bend (TerrainField.corner_load).
	/// They arrive fast and the bend turns them, so the lateral force grows with the curvature k (1 / radius, 1 / m): nothing
	/// below ~80 m radius, full from ~14 m. The ground shader sinks the ridden line and the tyre prints deeper with it.
	public static double corner_load(double k)
	{
		double t = (Math.Abs(k) - CORNER_K0) / (CORNER_K1 - CORNER_K0);
		t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
		return t * t * (3.0 - 2.0 * t);
	}
	const double CORNER_K0 = 0.0125;
	const double CORNER_K1 = 0.07;

	/// (road bake) where a run-off skid sits across the trail / how strong it is, at course point i + t (after query())
	public double runoff_place(long i, double t) => cRO[i] + (cRO[i + 1] - cRO[i]) * t;
	public double runoff_strength(long i, double t) => cROS[i] + (cROS[i + 1] - cROS[i]) * t;

	/// where the ridden line sits across the trail (TerrainField.line_off)
	public double line_off(double x, double z)
	{
		double wob = noise((x + 91.7) * I23, (z - 13.3) * I23);
		query(x, z);
		if (q_d < q_w + 2.6)
			return cLN[q_i] + (cLN[q_i + 1] - cLN[q_i]) * q_t + wob * 0.18;
		return wob * 1.5;
	}

	/// (TerrainField._spur: the land lifted round a drop's ridge, same operation order)
	internal const double SPUR_R = 36.0;
	private static readonly bool OLD_SPUR = WorldFlags.Env("BMX_OLD_SPUR") is { Length: > 0 };

	private double _spur(double x, double z)
	{
		double best = 0.0;
		for (long k = 0; k < c_drops.Length; k += 6)
		{
			if (x >= c_drops[k + 2] && x <= c_drops[k + 4] && z >= c_drops[k + 3] && z <= c_drops[k + 5])
			{
				double bd = double.PositiveInfinity;
				double bl = 0.0;
				long i1 = (long)c_drops[k + 1];
				for (long i = (long)c_drops[k]; i < i1; i++)
				{
					double ax = cX[i];
					double az = cZ[i];
					double bx = cX[i + 1] - ax;
					double bz = cZ[i + 1] - az;
					double l2 = bx * bx + bz * bz;
					double t = 0.0;
					if (l2 > 0.0)
					{
						t = ((x - ax) * bx + (z - az) * bz) / l2;
						t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
					}
					double ex = x - ax - bx * t;
					double ez = z - az - bz * t;
					double d2 = ex * ex + ez * ez;
					if (d2 < bd)
					{
						bd = d2;
						bl = cDL[i] + (cDL[i + 1] - cDL[i]) * t;
					}
				}
				if (bl > 0.0)
				{
					double r = SPUR_R * (1.0 + 0.25 * noise((x + 13.7) * I23, (z - 5.1) * I23));
					double v = bl * (1.0 - sm(3.0, r, Math.Sqrt(bd)));
					if (v > best)
						best = v;
				}
			}
		}
		return best;
	}

	public double line_dist(double x, double z)
	{
		double off = line_off(x, z);
		double a = across(x, z);
		return Math.Abs(a - off);
	}

	public double line(double x, double z)
	{
		double off = line_off(x, z);
		double a = across(x, z);
		// one ridden line everywhere: only bikes use these trails, so a road has no pair of wheel ruts
		return 1.0 - sm(0.25, 0.7, Math.Abs(a - off));
	}

	// ---------------- berms ----------------
	private double berm_shape(double o, double tn)
	{
		if (o < -1.6)
			return 0.0;
		double edge = 2.7;
		if (o < 0.0)
			return tn * (o + 1.6) * (o + 1.6) / 3.2;
		double om = edge - gd_log(1.0 + gd_exp(2.0 * (edge - o))) / 2.0;
		return tn * (om + 0.8) * (1.0 - sm(edge - 0.5, edge + 6.5, o));
	}

	private static readonly bool OLD_BERM = WorldFlags.Env("BMX_OLD_BERM") is { Length: > 0 };
	private static readonly bool OLD_NARROWBERM = WorldFlags.Env("BMX_OLD_NARROWBERM") is { Length: > 0 };
	private static readonly bool OLD_WEAR = WorldFlags.Env("BMX_OLD_WEAR") is { Length: > 0 };
	/// berm v3 (Unity, 2026-11-30): a face that steepens all the way up (no flat plane), its height kept to what the
	/// bank needs (BERM_HMAX), a rounded crest, a back that lies at the dirt's angle of repose and a lip only on real
	/// berms. BMX_OLD_BERM3=1 = berm v2 as Godot has it.
	public static bool OLD_BERM3 = WorldFlags.Env("BMX_OLD_BERM3") is { Length: > 0 };   // (settable: BermTests shoots both)
	public const double BERM_HMAX = 1.45, BERM_HMIN = 0.6, BERM_REPOSE = 0.6;
	private double bs_c, bs_F = 2.7, bs_cw = 0.5, bs_lip, bs_scoop;

	/// terrain_field.gd berm_style / berm_shape2 (berm v2)
	private void berm_style(double a, double b, double w)
	{
		double n1 = noise(a / 70.0 + 11.0, b / 70.0 + 5.3);
		double n2 = noise(a / 45.0 - 3.1, b / 45.0 + 7.7);
		double n3 = noise(a / 90.0 + 41.0, b / 90.0 - 9.0);
		double g = sm(0.05, 0.4, noise(a / 130.0 + 71.0, b / 130.0 - 12.5));
		double wn = sm(0.30, 0.55, noise(a / 11.0 - 5.0, b / 11.0 + 19.0));
		bs_c = 0.75 * sm(-0.25, 0.3, n1);
		bs_F = clampf(w + 0.1 + 0.8 * sm(-0.3, 0.3, n2), minf(2.0, w + 0.75), 3.5);
		bs_cw = 0.8 + 0.6 * (bs_c / 0.75);
		bs_lip = 0.18 * sm(0.0, 0.35, n3);
		bs_scoop = 0.5 * g * wn;
		if (!OLD_BERM3) bs_c = 0.3 + 0.5 * sm(-0.4, 0.4, n1);   // always some curve in the face (0.3 .. 0.8)
		if (!OLD_NARROWBERM)   // narrow trails: rim further out, curved face, no scoop (terrain_field.gd berm_style)
		{
			double nk = 1.0 - sm(0.35, 0.85, w);
			if (nk > 0.0)
			{
				bs_F = Math.Max(bs_F, w + 0.75 + 0.6 * nk);
				bs_c = Math.Max(bs_c, 0.4 * nk);
				bs_cw = Math.Max(bs_cw, 0.8 + 0.4 * nk);
				bs_scoop = bs_scoop * (1.0 - nk);
			}
		}
	}

	private double berm_shape2(double o, double tn)
	{
		if (o < -1.6)
			return 0.0;
		if (o < 0.0)
			return tn * (o + 1.6) * (o + 1.6) / 3.2;
		double F = bs_F;
		double c = bs_c;
		double cw = bs_cw;
		double h0 = tn * 0.8;
		double lip = bs_lip;
		if (!OLD_BERM3)
		{
			// the rim no higher above the racing line than the bank needs: steep banks get a short tall face, gentle
			// ones a low one; the face then reaches it (the rim moves in, never inside the line + 0.6 m)
			// (the face's top: h0 + tn (F + c (F - 0.9) / 2) = hmax, solved for F)
			double hmax = BERM_HMIN + (BERM_HMAX - BERM_HMIN) * sm(0.1, 0.6, tn);
			double fmax = (hmax / Math.Max(1e-3, tn) - 0.8 + 0.45 * c) / (1.0 + 0.5 * c);
			F = Math.Max(1.4, Math.Min(F, fmax));
			cw = Math.Max(cw, 0.6 + 0.5 * tn);                       // a rounded crest, wider on steep berms
			lip *= sm(0.06, 0.3, tn);                                 // no lip roll left where the bank fades out
			if (bs_wall > 0.0)
			{
				// a plank wall berm: the same berm grown taller, its face curving up to WALL_MAX_SLOPE at the top (the
				// planks are drawn on it: Game/World/WallView), a crisp top edge behind them, no lip
				double k = bs_wall;
				double cw2 = Math.Max(0.3, Math.Min(1.8, Math.Tan(WALL_MAX_SLOPE) / Math.Max(1e-3, tn) - 1.0));
				c = c + (cw2 - c) * k;
				double hw = bs_wallH;
				double fw = (hw / Math.Max(1e-3, tn) - 0.8 + 0.45 * c) / (1.0 + 0.5 * c);
				fw = Math.Max(1.6, Math.Min(3.4, fw));
				F = F + (fw - F) * k;
				cw = cw + (0.35 - cw) * k;
				lip *= 1.0 - k;
			}
		}
		double fo = minf(o, F);
		double g = 0.0;
		if (fo > 0.9)
		{
			double t = (fo - 0.9) / (F - 0.9);
			g = (F - 0.9) * (t * t * t - t * t * t * t * 0.5);
		}
		double hF = h0 + tn * (F + c * (F - 0.9) * 0.5);
		double slope_f = tn * (1.0 + c);
		double hrim = hF + slope_f * cw * 0.5;
		double h;
		if (o <= F)
			h = h0 + tn * (fo + c * g);
		else
		{
			double d = o - F;
			if (d <= cw)
			{
				double tc = d / cw;
				h = hF + slope_f * (d - cw * (tc * tc * tc - tc * tc * tc * tc * 0.5));
			}
			else
			{
				// (smoothstep's steepest = 1.5 x its rise / run: v3 keeps that at the dirt's repose, tan ~31 deg)
				double lb = OLD_BERM3 ? clampf(hrim / 0.5, 2.5, 6.0) : clampf(hrim * 1.5 / BERM_REPOSE, 2.5, 9.0);
				if (bs_wall > 0.0) lb += (Math.Max(1.5, hrim * 1.1) - lb) * bs_wall;   // (a wall berm: dirt banked up behind its posts)
				double t2 = sm(0.0, lb, d - cw);
				h = hrim * (1.0 - t2);
			}
		}
		if (lip > 0.0)
			h += lip * (1.0 - sm(0.0, 1.1, Math.Abs(o - (F + cw * 0.6))));
		if (bs_scoop > 0.0)
			h -= bs_scoop * sm(F - 1.4, F, o) * (1.0 - sm(F + cw, F + cw + 1.2, o));
		return maxf(h, 0.0);
	}

	// ---------------- wallrides (WorldSetup.BuildWalls) ----------------
	/// the plank wallrides on the course (shared, read only)
	public WallDesc[] walls = new WallDesc[0];
	/// how much the berm here is a plank wall berm (0 .. 1, eased in / out over the wall's first / last WALL_EASE m)
	public const double WALL_EASE = 4.0;
	/// the steepest a wall berm's face gets (rad): one smooth berm the height-field ride rides like any other (user,
	/// 2026-11-30: "the bike sees one smooth berm, only the look is planks"; the tilted-frame wall ride threw riders off)
	public const double WALL_MAX_SLOPE = 60.0 * Math.PI / 180.0;
	private double bs_wall, bs_wallH;
	private double _wall_k(out double height)
	{
		height = 0.0;
		for (int i = 0; i < walls.Length; i++)
		{
			var w = walls[i];
			if (q_s < w.s0 || q_s > w.s1) continue;
			// (the berm stands on the side where q_a < 0 when q_bt > 0)
			if ((q_bt > 0.0 ? -1.0 : 1.0) != w.side) continue;
			height = w.height;
			return Math.Min(sm(w.s0, w.s0 + WALL_EASE, q_s), 1.0 - sm(w.s1 - WALL_EASE, w.s1, q_s));
		}
		return 0.0;
	}
	/// 1 on and round a wallride (its transition, planks, posts, the dirt behind): nothing is placed there
	public double wall_mask(double x, double z)
	{
		if (walls.Length == 0) return 0.0;
		for (int i = 0; i < walls.Length; i++)
		{
			var w = walls[i];
			if (x < w.minX || x > w.maxX || z < w.minZ || z > w.maxZ) continue;
			w.Geo.Frame(x, z, out double a, out double u);
			// from the transition's start (in the trail) to past the dirt behind the planks, its ends + a margin
			if (a > -WallGeo.END_FADE - 1.0 && a < w.length + WallGeo.END_FADE + 1.0 && u < w.radius + 0.1 && u > -3.4) return 1.0;
		}
		return 0.0;
	}
	/// what the scatter (rocks, grass, tape, signs) keeps off: built jumps and wallrides
	public double keep_out(double x, double z) => Math.Max(jump_mask(x, z), wall_mask(x, z));

	public double berm(double x, double z)
	{
		double h = 0.0;
		query(x, z);
		// q_bt is signed (> 0 left berm, < 0 right) and already smooth along the course
		double bt = Math.Abs(q_bt) - 0.004;
		bs_wall = 0.0;
		if (walls.Length > 0 && bt > 0.0) bs_wall = _wall_k(out bs_wallH);
		if (q_d < 12.0 && bt > 0.0)
		{
			if (OLD_BERM)
				h = maxf(h, q_bt > 0.0 ? berm_shape(-q_a, bt) : berm_shape(q_a, bt));
			else
			{
				berm_style(q_s, 0.0, q_w);
				h = maxf(h, berm_shape2(q_bt > 0.0 ? -q_a : q_a, bt));
			}
		}
		double p = pathN(x, z);
		if (Math.Abs(p) < 0.2)
		{
			_grad_at(x, z);
			double gx0 = _gx;
			double gz0 = _gz;
			double g0 = maxf(Math.Sqrt(gx0 * gx0 + gz0 * gz0), 1e-6);
			double s = p / g0;
			double cx = x - s * gx0 / g0;
			double cz = z - s * gz0 / g0;
			double e = 2.0;
			double pc = pathN(cx, cz);
			double pe = pathN(cx + e, cz);
			double pw = pathN(cx - e, cz);
			double pn = pathN(cx, cz + e);
			double ps = pathN(cx, cz - e);
			double px = (pe - pw) / (2 * e);
			double pz = (pn - ps) / (2 * e);
			double pxx = (pe - 2 * pc + pw) / (e * e);
			double pzz = (pn - 2 * pc + ps) / (e * e);
			double pxz = (pathN(cx + e, cz + e) - pathN(cx + e, cz - e) - pathN(cx - e, cz + e) + pathN(cx - e, cz - e)) / (4 * e * e);
			double g = Math.Sqrt(px * px + pz * pz);
			if (g == 0.0)
				g = 1e-6;
			double kap = (pxx * pz * pz - 2 * pxz * px * pz + pzz * px * px) / (g * g * g);
			double ak = Math.Abs(kap);
			double ok = sm(0.012, 0.02, g) * sm(12, 22, route_dist(cx, cz)) * (1.0 - sm(0.12, 0.2, Math.Abs(p)));
			double tn = minf(0.55, 17 * ak) * sm(0.012, 0.03, ak) * (1.0 - sm(0.07, 0.1, ak)) * ok;
			if (tn > 0.0 && Math.Abs(s) < 10.0)
			{
				double bon = sm(0.2, 0.36, noise((cx + 777) * I55, (cz - 333) * I55));
				if (OLD_BERM)
					h = maxf(h, berm_shape(s * signf(kap), tn) * bon);
				else
				{
					berm_style(cx, cz, 1.9);
					bs_wall = 0.0;
					h = maxf(h, berm_shape2(s * signf(kap), tn) * bon);
				}
			}
		}
		return h;
	}

	// ---------------- the land ----------------
	public double landform(double x, double z)
	{
		if (OLD_LAND)
			return _landform_old(x, z);
		double calm = 1.0 - 0.85 * mtn(x, z);
		double relief = 1.0 + L_REL * sm(0.0, 0.35, noise((x + 5000) * L_I260, (z - 800) * L_I260));
		double big = sm(-0.15, 0.3, noise((x + 2600) * L_I700, (z - 3100) * L_I700));
		double rdg = sm(0.05, 0.35, noise((x - 4100) * L_I700, (z + 1500) * L_I700));
		double kd = spl(noise((x + 4400.0) * LAND_CR, (z - 3700.0) * LAND_CR), -0.45, 0.45, -0.1, 0.75, 0.15, 1.0, 0.45, 1.4);
		double km = spl(noise((x - 1300.0) * LAND_CM, (z + 2900.0) * LAND_CM), -0.4, 0.55, 0.0, 1.0, 0.2, 1.25, 0.45, 1.6);
		big *= km;
		rdg *= km;
		double wk = LAND_WARP * calm;
		double wx = x + noise((x + 1900.0) * L_I170, (z - 640.0) * L_I170) * wk;
		double wz = z + noise((x - 2300.0) * L_I170, (z + 1100.0) * L_I170) * wk;
		double n240 = noise_d((wx - 1700) * L_I240, (wz + 900) * L_I240);
		double g240x = _ndx * L_I240;
		double g240z = _ndy * L_I240;
		double n150 = noise_d((wx + 820) * L_I150, (wz - 2300) * L_I150);
		double g150x = _ndx * L_I150;
		double g150z = _ndy * L_I150;
		double rr = 1.0 - Math.Abs(n150);
		double m0 = n240 * L_A240 * big + (rr * rr - 0.45) * L_ARDG * rdg;
		double sg = signf(n150);
		double mx = g240x * L_A240 * big - 2.0 * rr * sg * g150x * L_ARDG * rdg;
		double mz = g240z * L_A240 * big - 2.0 * rr * sg * g150z * L_ARDG * rdg;
		double sl = Math.Sqrt(mx * mx + mz * mz) * calm;
		double vk = sm(0.10, 0.40, -noise((x + 7100.0) * LAND_VI, (z - 2600.0) * LAND_VI));
		double tk = (1.0 - LAND_VALLEY_MACRO * vk) / Math.Sqrt(1.0 + (sl / LAND_TALUS) * (sl / LAND_TALUS));
		double ds = sl / LAND_DETAIL_S;
		double dk = (1.0 - LAND_VALLEY_FLAT * vk) / (1.0 + ds * ds);
		double a90 = L_A90 * relief * kd * dk;
		double n90 = noise_d(wx * L_I90, wz * L_I90);
		double g90x = _ndx * L_I90;
		double g90z = _ndy * L_I90;
		double tx = (mx * tk + g90x * a90) * calm;
		double tz = (mz * tk + g90z * a90) * calm;
		double slt = Math.Sqrt(tx * tx + tz * tz);
		double fs = slt / LAND_FINE_S;
		double a28 = L_A28 * (0.6 + 0.4 * relief) * kd * dk / (1.0 + fs * fs);
		_lf_gx = tx; _lf_gz = tz;
		double h = (n90 * a90 + noise((wx + 31.7) * L_I28, (wz - 17.2) * L_I28) * a28) * calm + m0 * tk * calm + hill(x, z);
		double wm = wild_mask(x, z);
		if (wm == 0.0)
			return h;
		h += wild(x, z) * wm;
		double rug = b_rug;
		double sk = rug * sm(0.10, 0.35, slt) * sm(6.0, 30.0, trail_metres(x, z)) * LAND_STRATA;
		if (sk > 0.0)
		{
			double ph = h / LAND_STRATA_STEP + noise((x + 3.3) * I60, (z - 8.1) * I60) * 0.4;
			double fl = Math.Floor(ph);
			double st = fl + sm(0.35, 0.65, ph - fl);
			h += sk * LAND_STRATA_STEP * (st - ph);
		}
		return h;
	}

	// ---------------- relief layers (terrain_field.gd _relief / _gully / trail_far: same operations, same order) ----------------
	internal const double FAR_CELL = 32.0, FAR_MAX = 640.0;

	public double trail_far(double x, double z)
	{
		if (c_far == null || c_far_nx < 2)
			return FAR_MAX;
		double fx = x / FAR_CELL - c_far_x0 - 0.5;
		double fz = z / FAR_CELL - c_far_z0 - 0.5;
		if (fx < 0.0 || fz < 0.0 || fx >= c_far_nx - 1 || fz >= c_far_nz - 1)
			return FAR_MAX;
		long ix = (long)Math.Floor(fx);
		long iz = (long)Math.Floor(fz);
		fx -= ix;
		fz -= iz;
		long k = iz * c_far_nx + ix;
		double a = c_far[k] + (c_far[k + 1] - c_far[k]) * fx;
		double b = c_far[k + c_far_nx] + (c_far[k + c_far_nx + 1] - c_far[k + c_far_nx]) * fx;
		return a + (b - a) * fz;
	}

	private double _cell_hash(long ix, long iz, long ch)
	{
		return (double)(((ix * 73856093L) ^ (iz * 19349663L) ^ (seed_value * 2654435761L) ^ (ch * 83492791L)) & 0xffff) / 65536.0;
	}

	private double _gully(double x, double z, double ux, double uz, double c, long ch)
	{
		long ix = floori(x / c);
		long iz = floori(z / c);
		double r2 = c * c;
		double sp = c * ER_SP;
		double acc = 0.02 / 3.0, ws = 0.02;
		for (long dj = -1; dj < 2; dj++)
		{
			for (long di = -1; di < 2; di++)
			{
				long cx = ix + di;
				long cz = iz + dj;
				double px = (cx + _cell_hash(cx, cz, ch)) * c;
				double pz = (cz + _cell_hash(cx, cz, ch + 1)) * c;
				double dx = x - px;
				double dz = z - pz;
				double w = 1.0 - (dx * dx + dz * dz) / r2;
				if (w <= 0.0)
					continue;
				w *= w;
				double s = (dz * ux - dx * uz) / sp;
				double u = 2.0 * (s - Math.Floor(s)) - 1.0;
				acc += w * u * u;
				ws += w;
			}
		}
		return acc / ws;
	}

	private double _relief(double x, double z)
	{
		double gx = _lf_gx;
		double gz = _lf_gz;
		double wm = wild_mask(x, z);
		if (wm == 0.0)
			return 0.0;
		double far = trail_far(x, z);
		double side = sm(3.0, 14.0, trail_metres(x, z));
		double h = 0.0;
		if (PK_H > 0.0)
		{
			double fk = sm(PK_NEAR, PK_FAR, far) * wm;
			if (fk > 0.0)
			{
				double reg = sm(-0.35, 0.15, noise((x + 9100.0) * PK_RI, (z - 5300.0) * PK_RI));
				if (reg > 0.0)
				{
					double n1 = noise_d((x - 3300.0) * PK_I, (z + 1700.0) * PK_I);
					double g1x = _ndx * PK_I;
					double g1z = _ndy * PK_I;
					// (TerrainField._relief: rounded crests, quieter fine octave; BMX_OLD_RIDGE)
					double an1 = OLD_RIDGE ? Math.Abs(n1) : Math.Sqrt(n1 * n1 + RIDGE_E2);
					double r1 = OLD_RIDGE ? 1.0 - an1 : RIDGE_TOP - an1;
					double s1 = OLD_RIDGE ? signf(n1) : n1 / an1;
					double n2 = noise_d((x + 2100.0) * PK_I * 2.17, (z - 600.0) * PK_I * 2.17);
					double g2x = _ndx * PK_I * 2.17;
					double g2z = _ndy * PK_I * 2.17;
					double an2 = OLD_RIDGE ? Math.Abs(n2) : Math.Sqrt(n2 * n2 + RIDGE_E2);
					double r2 = OLD_RIDGE ? 1.0 - an2 : RIDGE_TOP - an2;
					double s2 = OLD_RIDGE ? signf(n2) : n2 / an2;
					double k2 = OLD_RIDGE ? 0.45 : RIDGE_K2;
					double r1q = r1 * r1;
					double pk = r1q * (1.0 + k2 * r2 * r2);
					double a = PK_H * fk * reg;
					h += a * (pk - 0.3);
					gx += a * (-2.0 * r1 * s1 * g1x * (1.0 + k2 * r2 * r2) + r1q * 2.0 * k2 * r2 * -s2 * g2x);
					gz += a * (-2.0 * r1 * s1 * g1z * (1.0 + k2 * r2 * r2) + r1q * 2.0 * k2 * r2 * -s2 * g2z);
				}
			}
		}
		if (VL_D > 0.0)
		{
			double vf = sm(15.0, 60.0, far) * side * wm;
			if (vf > 0.0)
			{
				double vx = x + noise((x - 700.0) * VL_I * 3.1, (z + 260.0) * VL_I * 3.1) * 0.12 / VL_I;
				double vz = z + noise((x + 1500.0) * VL_I * 3.1, (z - 900.0) * VL_I * 3.1) * 0.12 / VL_I;
				double nv = noise_d((vx + 4700.0) * VL_I, (vz - 2900.0) * VL_I);
				double gl = Math.Sqrt(_ndx * _ndx + _ndy * _ndy) * VL_I;
				double dv = Math.Abs(nv) / Math.Max(gl, 0.00005);
				if (dv < VL_W)
				{
					double q = 1.0 - dv / VL_W;
					double cut = VL_D * q * q * (3.0 - 2.0 * q);
					if (dv < VL_BW)
					{
						double qb = 1.0 - dv / VL_BW;
						cut += VL_BD * qb * qb;
					}
					h -= cut * vf;
				}
			}
		}
		if (ER_H > 0.0)
		{
			double ef = sm(12.0, 40.0, far) * side * wm;
			double sl = Math.Sqrt(gx * gx + gz * gz);
			if (ef > 0.0 && sl > 0.06)
			{
				double ux = gx / sl;
				double uz = gz / sl;
				double a = ER_H * ef * sm(0.06, 0.4, sl);
				double g1 = _gully(x, z, ux, uz, ER_C, 11);
				double g2 = _gully(x, z, ux, uz, ER_C * 0.43, 23);
				h += a * ((g1 - 0.3333333333333333) + 0.4 * g1 * (g2 - 0.3333333333333333));
			}
		}
		return h;
	}

	private double _landform_old(double x, double z)
	{
		double calm = 1.0 - 0.85 * mtn(x, z);
		double relief = 1.0 + 1.3 * sm(0.0, 0.35, noise((x + 5000) * I260, (z - 800) * I260));
		double big = sm(-0.15, 0.3, noise((x + 2600) * I700, (z - 3100) * I700));
		double rdg = sm(0.05, 0.35, noise((x - 4100) * I700, (z + 1500) * I700));
		double rr = 1.0 - Math.Abs(noise((x + 820) * I150, (z - 2300) * I150));
		double h = (noise(x * I90, z * I90) * 10 * relief + noise((x + 31.7) * I28, (z - 17.2) * I28) * 3.2 * (0.6 + 0.4 * relief)
			+ noise((x - 1700) * I240, (z + 900) * I240) * 16 * big + (rr * rr - 0.45) * 14 * rdg) * calm + hill(x, z);
		double wm = wild_mask(x, z);
		if (wm == 0.0)
			return h;
		return h + wild(x, z) * wm;
	}

	/// piecewise smoothstep through four (t, value) knots, flat outside (terrain_field.gd spl)
	public static double spl(double t, double a0, double b0, double a1, double b1, double a2, double b2, double a3, double b3)
	{
		if (t <= a0)
			return b0;
		if (t >= a3)
			return b3;
		if (t < a1)
			return b0 + (b1 - b0) * sm(a0, a1, t);
		if (t < a2)
			return b1 + (b2 - b1) * sm(a1, a2, t);
		return b2 + (b3 - b2) * sm(a2, a3, t);
	}

	private double _macro(double wx, double wz, double big, double rdg)
	{
		double rr = 1.0 - Math.Abs(noise((wx + 820) * I150, (wz - 2300) * I150));
		return noise((wx - 1700) * I240, (wz + 900) * I240) * 16 * big + (rr * rr - 0.45) * 14 * rdg;
	}

	public double @base(double x, double z)
	{
		double t = trail(x, z);
		double h = landform(x, z);
		if (!OLD_LAND)
			h += _relief(x, z);
		double p = pathN(x, z);
		double ap = Math.Abs(p);
		double dist = 99.0;
		if (ap < 0.25)
		{
			_grad_at(x, z);
			double gx = _gx;
			double gz = _gz;
			double g = maxf(Math.Sqrt(gx * gx + gz * gz), 0.012);
			dist = ap / g;
			double bench = (1.0 - sm(3, 9.5, dist)) * sm(6, 16, route_dist(x, z)) * (1.0 - sm(0.15, 0.25, ap));
			if (bench > 0.0)
			{
				double sd = p / g;
				double cx = x - sd * gx / g;
				double cz = z - sd * gz / g;
				double d = (landform(cx, cz) - h) * bench;
				h += d / (1.0 + Math.Abs(d) / 1.1);
			}
		}
		if (!OLD_SPUR && c_drops != null && c_drops.Length > 0)
			h += _spur(x, z);
		query(x, z);
		if (q_mask > 0.0)
			h += (q_bench - h) * q_mask;
		if (alt_lines != null && alt_lines.Length > 0)
		{
			alt_near(x, z);
			if (a_d < ALT_REACH)
			{
				double am = (1.0 - sm(ALT_W + 1.0, ALT_REACH, a_d)) * (1.0 - q_mask);
				h += (a_e - h) * am;
			}
		}
		h += noise((x - 5.3) * I8, (z + 9.1) * I8) * 0.5 * maxf(sm(2.5, 7, dist), sm(0.15, 0.25, ap)) * (1.0 - t);
		h -= 0.15 * t;
		if (t > 0.0)
		{
			if (OLD_WEAR)
			{
				double ln = line(x, z);
				h += t * (noise((x + 7.1) * I1_5, (z + 3.3) * I1_5) * 0.028 + noise((x - 2.9) * I3_4, (z + 8.4) * I3_4) * 0.04 * (0.6 + 0.6 * ln) - 0.035 * ln);
			}
			else
			{
				// (TerrainField.base: the line worn smooth, bumpiness + groove depth varying along the route)
				double ld = line_dist(x, z);
				double ln = 1.0 - sm(0.25, 0.7, ld);
				double wear = 1.0 - sm(0.35, 1.5, ld);
				double rf = 0.25 + 1.5 * sm(-0.35, 0.45, noise((x + 31.7) * I60, (z - 12.9) * I60));
				double gk = 0.015 + 0.05 * sm(-0.4, 0.4, noise((x - 17.3) * I95, (z + 41.1) * I95));
				double bump = noise((x + 7.1) * I1_5, (z + 3.3) * I1_5) * 0.028 + noise((x - 2.9) * I3_4, (z + 8.4) * I3_4) * 0.04;
				h += t * (bump * rf * (1.0 - 0.8 * wear) - gk * (0.6 * ln + 0.4 * wear));
			}
		}
		double dry = WATER + 0.5;
		if (h < dry)
		{
			query(x, z);
			double bank = maxf(1.0 - sm(0.05, 0.14, ap), q_d < 20.0 ? (1.0 - sm(q_w, q_w + 4.5, q_d)) : 0.0);
			h += (dry - h) * bank;
		}
		return h;
	}

	// ---------------- biomes ----------------
	public void biome(double x, double z)
	{
		if (x == _bi_x && z == _bi_z)
			return;
		double wx = x + noise(x * I160, (z + 500) * I160) * 60;
		double wz = z + noise((x - 500) * I160, z * I160) * 60;
		b_dry = sm(-0.12, 0.16, noise((wx + 3000) * I380, (wz - 1200) * I380) + biome_dry);
		b_rug = sm(-0.08, 0.2, noise((wx - 700) * I300, (wz + 2200) * I300) + biome_rug);
		double an = noise((wx + 1700.0) * BIO_A, (wz - 3100.0) * BIO_A);
		double mn = noise((wx - 2500.0) * BIO_M, (wz + 900.0) * BIO_M);
		double fn = noise((wx + 600.0) * BIO_F, (wz - 1400.0) * BIO_F);
		double sn = noise((wx - 4300.0) * BIO_S, (wz + 2600.0) * BIO_S);
		double pin = (biome_dry != 0.0 || biome_rug != 0.0) ? 1.0 : 0.0;
		double a = an * 0.7 + b_rug * 0.45 - b_dry * 0.5;
		b_cold = sm(0.25, 0.55, a) * (1.0 - pin);
		double w = mn * 0.8 - an * 0.5 - b_dry * 0.9 - b_rug * 0.5;
		b_wet = sm(0.10, 0.36, w) * (1.0 - b_cold) * (1.0 - pin);
		double fo = fn * 0.7 + mn * 0.3 - b_dry * 1.0 - b_rug * 0.3;
		b_forest = sm(-0.30, 0.0, fo) * (1.0 - b_cold) * (1.0 - b_wet) * (1.0 - pin);
		b_sav = sm(0.15, 0.3, b_dry) * (1.0 - sm(0.45, 0.65, b_dry)) * (1.0 - b_rug) * (1.0 - pin);
		b_ash = sm(0.27, 0.39, sn) * (1.0 - b_dry * 0.7) * (1.0 - pin);
		_bi_x = x; _bi_z = z;
	}

	public string biome_name(double x, double z)
	{
		biome(x, z);
		if (b_ash > 0.5)
			return "Ash Fields";
		if (b_dry > 0.6)
			return b_rug > 0.5 ? "Red Canyons" : "Dune Sea";
		if (b_cold > 0.5)
			return "Alpine Peaks";
		if (b_wet > 0.5)
			return "Wetlands";
		if (b_forest > 0.5)
			return "Pine Forest";
		if (b_sav > 0.5)
			return "Savanna";
		if (b_dry > 0.35)
			return "Dry Plains";
		return b_rug > 0.5 ? "Rocky Mountains" : "Green Hills";
	}

	public double wild_mask(double x, double z) => (1.0 - mtn(x, z)) * sm(45, 90, Math.Sqrt(x * x + z * z));

	public double trail_metres(double x, double z) => Math.Abs(pathN(x, z)) / 0.022;

	private static double _tier(double f, double t, double k) => k * (0.35 * sm(t - 0.14, t, f) + 0.65 * sm(t, t + 0.06, f));

	public double wild(double x, double z)
	{
		biome(x, z);
		double dry = b_dry;
		double rug = b_rug;
		double h = 0.0;
		double tm = trail_metres(x, z);
		if (rug > 0.0)
		{
			double ex = x + noise(x * I23, (z - 77) * I23) * 7 + noise(x * I7, (z + 31) * I7) * 1.5;
			double ez = z + noise((x + 77) * I23, z * I23) * 7 + noise((x - 31) * I7, z * I7) * 1.5;
			double r = sm(0.15, 1, 1.0 - Math.Abs(noise((x + 1300) * I95, (z - 40) * I95)));
			double peaks = r * 13 + noise((x - 90) * I40, (z + 400) * I40) * 3;
			double f = noise((ex + 900) * I115, (ez - 400) * I115);
			double vary = sm(-0.25, 0.3, noise((x + 55) * I45, (z - 210) * I45));
			double rm = sm(6, 30, tm);
			double kc = vary * rm;
			double cliffs = _tier(f, 0.0, 5.5 * kc) + _tier(f, 0.22, 4.5 * kc);
			double km = (0.4 + 0.6 * vary) * rm;
			double mesas = _tier(f, 0.05, 6.5 * km) + _tier(f, 0.27, 4 * km);
			h += rug * ((1.0 - dry) * (peaks + cliffs) + dry * mesas);
		}
		if (dry > 0.0)
		{
			double dx = x * 0.8 + z * 0.6;
			double dz = -x * 0.6 + z * 0.8;
			double d = 1.0 - Math.Abs(noise((dx / 1.0 + noise(x * I60, z * I60) * 20) * I26, (dz * 0.35) * I26));
			h += dry * (1.0 - rug * 0.7) * (d * d * 3.6 * (0.45 + 0.55 * sm(3, 25, tm)) + noise((x + 40) * I60, z * I60) * 3);
		}
		return h;
	}

	// ======================================================================
	// designed features
	// ======================================================================
	/// TrailFeatures.AIR: where riders are in the air over each feature, [from, to, ...] along it (m)
	private static readonly System.Collections.Generic.Dictionary<string, double[]> AIR = new()
	{
		["table"] = new[] { 15.85, 31.99 }, ["double"] = new[] { 15.85, 31.99 }, ["kicker"] = new[] { 11.45, 25.63 },
		["woodKicker"] = new[] { 3.8, 9.0 }, ["woodDrop"] = new[] { 9.0, 12.5 }, ["tableLine"] = new[] { 15.85, 31.99, 52.2, 66.38 }, ["flow"] = new[] { 11.45, 25.63 },
		["doubleLine"] = new[] { 15.85, 31.99, 52.2, 66.38 },
	};

	private static readonly System.Collections.Generic.Dictionary<string, double[]> AIR_S = new()
	{
		["table"] = new[] { 7.4, 16.88 }, ["double"] = new[] { 7.15, 16.39 }, ["kicker"] = new[] { 4.85, 11.45 },
		["tableLine"] = new[] { 7.4, 16.88, 26.35, 32.95 }, ["flow"] = new[] { 4.85, 11.45 }, ["doubleLine"] = new[] { 7.15, 16.39, 25.8, 32.4 },
	};

	/// TrailFeatures.sized_air: the AIR spans of a route jump at a speed size
	private static double[] SizedAir(string type, int size)
	{
		var ta = TfSizes.AIR_TABLE[size]; var ka = TfSizes.AIR_KICKER[size];
		switch (type)
		{
			case "table": return ta;
			case "kicker": case "flow": return ka;
			case "tableLine":
				var kn = TfSizes.TABLE[size];
				double tl = kn[kn.Length - 1][0];
				// (GDScript snappedf(v, 0.01) = floor(v / 0.01 + 0.5) * 0.01, exactly)
				return new[] { ta[0], ta[1], Math.Floor((tl + 3.0 + ka[0]) / 0.01 + 0.5) * 0.01, Math.Floor((tl + 3.0 + ka[1]) / 0.01 + 0.5) * 0.01 };
		}
		return System.Array.Empty<double>();
	}

	internal static TfFeat make_feat(double x, double z, double dx, double dz, string type, double b0, double b1, bool oldSize = false, int size = 3)
	{
		bool old = oldSize && TfSet.SMALL.ContainsKey(type);
		var prof = old ? TfSet.SMALL[type] : TfSet.PROFILES[type];
		bool sz = !old && size < 3 && TfSet.SIZED.ContainsKey(type);
		if (sz) prof = TfSet.SIZED[type][size];
		var f = new TfFeat { x = x, z = z, dx = dx, dz = dz, len = prof.length, prof = prof, b0 = b0, b1 = b1, type = type };
		TfSet.WOOD.TryGetValue(type, out f.wood);
		if (type == "bridge" && ((((long)Math.Floor(x) * 7 + (long)Math.Floor(z) * 13) % 3) + 3) % 3 == 0)
			f.wood = TfSet.WOOD["bridgeW"];
		TfSet.DIG.TryGetValue(type, out f.dig);
		f.canyon = type == "rope";
		if ((old ? AIR_S : AIR).TryGetValue(type, out var airv)) f.air = airv;
		if (sz) { f.size = size; f.air = SizedAir(type, size); }
		f.ramp = type == "rope" ? ROPE_RAMP : 6.0;
		if (type == "rhythm" || type == "flow")
			f.half = 2.3;
		else if (type == "bridge")
			f.half = 2.4;
		else if (type == "gorge")
			f.half = 3.2;
		else if (type == "rope")
			f.half = 3.0;
		else if (type == "skinny")
			f.half = 1.4;
		else
			f.half = 1.9;
		return f;
	}

	private const double SITE_SIDE = 3.0, SITE_RISE = 1.3, SITE_DROP = 1.8;
	private static readonly bool OLD_SITING = WorldFlags.Env("BMX_OLD_SITING") is { Length: > 0 };

	private TfFeat _jump_at(long cx, long cz)
	{
		long key = cx * 1048576 + cz;
		if (_jc.TryGetValue(key, out var cached))
			return cached;
		if (_jc.Count > 4096)
			_jc.Clear();
		var rnd = new TfRng(TfRng.i32(cx * 92837111) ^ TfRng.i32(cz * 689287499) ^ TfRng.i32(seed_value * 2654435761));
		TfFeat best = null;
		if (rnd.next() < 0.85)
		{
			double best_v = 0.02;
			bool found = false;
			double bx = 0.0;
			double bz = 0.0;
			for (int i = 0; i < 24; i++)
			{
				double x = (cx + 0.2 + rnd.next() * 0.6) * JC;
				double z = (cz + 0.2 + rnd.next() * 0.6) * JC;
				double pv = Math.Abs(pathN(x, z));
				if (pv < best_v && Math.Sqrt(x * x + z * z) > 20 && route_dist(x, z) > 14)
				{
					best_v = pv; bx = x; bz = z; found = true;
				}
			}
			if (found)
			{
				var types = TfSet.FEATURE_TYPES;
				string type = types[(long)(rnd.next() * types.Length)];
				double len = (TfSet.SMALL.ContainsKey(type) ? TfSet.SMALL[type] : TfSet.PROFILES[type]).length;   // (old-size jumps out here)
				double gx = pathN(bx + 0.5, bz) - pathN(bx - 0.5, bz);
				double gz = pathN(bx, bz + 0.5) - pathN(bx, bz - 0.5);
				double l = Math.Sqrt(gx * gx + gz * gz);
				if (l == 0.0)
					l = 1.0;
				double dx = -gz / l;
				double dz = gx / l;
				double b0 = @base(bx - dx * len / 2, bz - dz * len / 2);
				double b1 = @base(bx + dx * len / 2, bz + dz * len / 2);
				if (b1 > b0)
				{
					dx = -dx; dz = -dz;
					double tmp = b0;
					b0 = b1; b1 = tmp;
				}
				double sx = bx - dx * len / 2;
				double szz = bz - dz * len / 2;
				bool ok = Math.Abs(b1 - b0) / len < 0.14;
				var cand = make_feat(sx, szz, dx, dz, type, b0, b1, true);
				long k = 0;
				while (ok && k <= 10)
				{
					double f = k / 10.0;
					double px = sx + dx * len * f;
					double pz = szz + dz * len * f;
					double b = @base(px, pz);
					double pl = b0 + (b1 - b0) * f;
					if (pl < WATER + 0.6 || Math.Abs(b - pl) > 1.8 || route_dist(px, pz) < 12)
						ok = false;
					// smart siting (terrain_field.gd SITE_*): no hill wall / drop-off beside the footprint
					if (ok && !OLD_SITING)
					{
						double sw = cand.half + SITE_SIDE;
						double d1 = @base(px - dz * sw, pz + dx * sw) - pl;
						double d2 = @base(px + dz * sw, pz - dx * sw) - pl;
						if (d1 > SITE_RISE || d2 > SITE_RISE || -d1 > SITE_DROP || -d2 > SITE_DROP)
							ok = false;
					}
					k++;
				}
				if (ok && Math.Sqrt(sx * sx + szz * szz) > 34)
					best = cand;
			}
		}
		_jc[key] = best;
		return best;
	}

	/// the free-ride jump feature of cell (cx, cz), or null
	public TfFeat jump_at(long cx, long cz) => _jump_at(cx, cz);

	// ---------------- rope bridge canyons (TerrainField.canyon_rims: same arithmetic, same order) ----------------
	internal const double CANYON_W = 90.0, CANYON_D = 20.0, CANYON_RIM = 4.2, CANYON_CELL = 64.0, ROPE_RAMP = 22.0;
	private System.Collections.Generic.Dictionary<long, System.Collections.Generic.List<TfFeat>> _canyons = new();

	private void _index_canyons()
	{
		_canyons = new();
		foreach (var j in _route)
		{
			if (!j.canyon)
				continue;
			double mx = j.x + j.dx * j.len * 0.5, mz = j.z + j.dz * j.len * 0.5;
			double r = j.len * 0.5 + CANYON_W + 8.0;
			for (long cx = floori((mx - r) / CANYON_CELL); cx <= floori((mx + r) / CANYON_CELL); cx++)
				for (long cz = floori((mz - r) / CANYON_CELL); cz <= floori((mz + r) / CANYON_CELL); cz++)
				{
					long key = cx * 1048576 + cz;
					if (!_canyons.TryGetValue(key, out var l))
						_canyons[key] = l = new();
					l.Add(j);
				}
		}
	}

	private double _canyon_n(long k, long ch, double t)
	{
		long i = floori(t);
		double f = t - i;
		double h0 = (double)(((k * 73856093) ^ (ch * 19349663) ^ (i * 83492791) ^ (seed_value * 2654435761)) & 0xffff) / 32768.0 - 1.0;
		double h1 = (double)(((k * 73856093) ^ (ch * 19349663) ^ ((i + 1) * 83492791) ^ (seed_value * 2654435761)) & 0xffff) / 32768.0 - 1.0;
		return h0 + (h1 - h0) * (f * f * (3.0 - 2.0 * f));
	}

	internal double _canyon_dig(double s, double len, double u, double ws)
	{
		double aw = Math.Abs(ws);
		if (aw >= CANYON_W)
			return 0.0;
		long k = (long)(s * 8.0);
		long sd = ws < 0.0 ? 0 : 3;
		double amp = sm(4.0, 22.0, aw);
		double cen = len * 0.5 + amp * 6.0 * _canyon_n(k, sd, aw / 16.0);
		double hw = (len * 0.5 - CANYON_RIM) * (1.0 - 0.6 * sm(8.0, CANYON_W, aw));
		double a = cen - hw + amp * 3.0 * _canyon_n(k, sd + 1, aw / 7.0);
		double b = cen + hw - amp * 3.0 * _canyon_n(k, sd + 2, aw / 7.0);
		double ww = 30.0 + amp * 10.0;
		double dep = CANYON_D * (1.0 - sm(CANYON_W - 50.0, CANYON_W, aw)) * (1.0 + 0.2 * amp * _canyon_n(k, 6, aw / 11.0));
		double v = Math.Min(sm(a, a + ww, u), 1.0 - sm(b - ww, b, u));
		return v > 0.0 ? -dep * v : 0.0;
	}

	private void _feat_at(TfFeat j, double x, double z)
	{
		double rx = x - j.x;
		double rz = z - j.z;
		double u = rx * j.dx + rz * j.dz;
		if (u < -j.ramp || u > j.len + j.ramp)
			return;
		double w = Math.Abs(-rx * j.dz + rz * j.dx);
		if (w > j.half + 2.5)
			return;
		double acr = 1.0 - sm(j.half, j.half + 1.2, w);
		double ph = j.prof.ev(u) * acr;
		if (ph > fo_h)
			fo_h = ph;
		for (int k = 0; k < j.air.Length; k += 2)
		{
			double av = sm(j.air[k], j.air[k] + 0.35, u) * (1.0 - sm(j.air[k + 1] - 0.9, j.air[k + 1] + 0.9, u)) * acr;
			if (av > fo_air)
				fo_air = av;
		}
		if (j.dig != null)
		{
			double dh = j.dig.ev(u) * acr;
			if (dh < fo_dig)
				fo_dig = dh;
		}
		double cu = u / j.len;
		cu = cu < 0.0 ? 0.0 : (cu > 1.0 ? 1.0 : cu);
		double pl = j.b0 + (j.b1 - j.b0) * cu;
		double mk = (1.0 - sm(j.half + 0.6, j.half + 2.5, w)) * sm(-j.ramp, -1, u) * (1.0 - sm(j.len + 1, j.len + j.ramp, u));
		if (mk > fo_m)
		{
			fo_m = mk;
			fo_plane = pl;
		}
		var wd = j.wood;
		if (wd != null && u >= wd.u0 && u <= wd.u1)
		{
			// grace past the plank edge, then a soft bevel on the low ramp parts (see trail_features.gd)
			double wt = wd.top(u);
			double over = w - wd.half - TfSet.WOOD_EDGE;
			if (over > 0.0 && (wt >= TfSet.WOOD_BEVEL_MAX || over * TfSet.WOOD_BEVEL >= wt))
				return;
			double top = pl + wt - (over > 0.0 ? over : 0.0) * TfSet.WOOD_BEVEL;
			if (!fo_has_wood || top > fo_wood)
			{
				fo_wood = top;
				fo_has_wood = true;
			}
		}
	}

	/// fills fo_h, fo_m, fo_plane, fo_dig, fo_wood/fo_has_wood
	public void jump_eval(double x, double z)
	{
		if (x == _fo_x && z == _fo_z)
			return;
		long cx = floori(x / JC);
		long cz = floori(z / JC);
		fo_h = 0.0; fo_m = 0.0; fo_plane = 0.0; fo_dig = 0.0; fo_wood = 0.0; fo_has_wood = false; fo_air = 0.0;
		for (long dz = -1; dz < 2; dz++)
		{
			for (long dx = -1; dx < 2; dx++)
			{
				long key = (cx + dx) * 1048576 + cz + dz;
				if (!_jc.TryGetValue(key, out var j))
					j = _jump_at(cx + dx, cz + dz);
				if (j == null)
					continue;
				double rx = x - j.x;
				double rz = z - j.z;
				double u = rx * j.dx + rz * j.dz;
				if (u < -j.ramp || u > j.len + j.ramp)
					continue;
				_feat_at(j, x, z);
			}
		}
		query(x, z);
		if (q_d < 12.0)
		{
			double s = q_s;
			// _route is in course order and doesn't overlap: binary search the first one that ends past s
			int lo = 0, hi = _route.Length;
			while (lo < hi)
			{
				int mid = (lo + hi) >> 1;
				var fm = _route[mid];
				if (fm.s + fm.len + fm.ramp + 4.0 > s)
					hi = mid;
				else
					lo = mid + 1;
			}
			for (int k = lo; k < _route.Length; k++)
			{
				var f = _route[k];
				if (f.s - f.ramp - 4.0 >= s)
					break;
				if (s > f.s - f.ramp - 4.0 && s < f.s + f.len + f.ramp + 4.0)
					_feat_at(f, x, z);
			}
		}
		// rope canyons: looked up by place (TerrainField._canyons)
		if (_canyons.Count > 0 && _canyons.TryGetValue(floori(x / CANYON_CELL) * 1048576 + floori(z / CANYON_CELL), out var cl))
		{
			foreach (var j in cl)
			{
				double u = (x - j.x) * j.dx + (z - j.z) * j.dz;
				if (u > -6.0 && u < j.len + 6.0)
				{
					double cd = _canyon_dig(j.s, j.len, u, -(x - j.x) * j.dz + (z - j.z) * j.dx);
					if (cd < fo_dig)
						fo_dig = cd;
				}
			}
		}
		_fo_x = x; _fo_z = z;
	}

	/// [feature height, mask, flattened ground height, dug depth, wood deck top or null]
	public double[] jump(double x, double z)
	{
		jump_eval(x, z);
		return new[] { fo_h, fo_m, fo_plane, fo_dig, fo_has_wood ? fo_wood : double.NaN };
	}

	public double jump_mask(double x, double z)
	{
		jump_eval(x, z);
		return fo_m;
	}

	// ======================================================================
	// ground / deck
	// ======================================================================
	public double ground(double x, double z)
	{
		if (x == _g_x && z == _g_z)
		{
			wood = _g_wood; has_wood = _g_has_wood;
			return _g_v;
		}
		double h = @base(x, z);
		jump_eval(x, z);
		double jm = fo_m;
		if (jm > 0.0)
			h += (fo_plane - h) * jm;
		h += fo_h + fo_dig;
		double w = fo_wood;
		bool hw = fo_has_wood;
		if (jm < 1.0)
			h += berm(x, z) * (1.0 - jm);
		double f = sm(5, 28, Math.Sqrt(x * x + z * z));
		if (f < 1.0)
			h = h * f + (1.0 - f) * (0.8 + hill(x, z));
		double flo = WATER + 0.75;
		if (h < flo)
		{
			double dry_up = 1.0 - sm(-0.05, 0.2, noise((x - 911.3) * I170, (z + 613.7) * I170));
			if (dry_up > 0.0)
				h += (flo - h) * dry_up * 0.92;
		}
		double bed = WATER - 0.35;
		if (h < bed)
			h = bed + (h - bed) * 0.08;
		wood = w; has_wood = hw;
		_g_x = x; _g_z = z; _g_v = h; _g_wood = w; _g_has_wood = hw;
		return h;
	}

	/// ground or a wooden deck where there is one (no rock / log domes)
	public double deck(double x, double z)
	{
		double g = ground(x, z);
		return has_wood && wood > g ? wood : g;
	}

	// ---------------- rock / log / stump domes of the loaded chunks (Terrain._rock_grid) ----------------
	private const double ROCK_CELL = 2.0;
	private sealed class Dome
	{
		public double x, z, r, b, top, sink;   // sink: how far the stone's middle lies under the ground (0 = a half dome)
		public long chunk;
	}
	private readonly Dictionary<long, List<Dome>> _domes = new Dictionary<long, List<Dome>>();
	private readonly Dictionary<long, List<long>> _dome_keys = new Dictionary<long, List<long>>();

	private static long _dome_key(long gx, long gz) => gx * 4294967296L + gz;

	/// a chunk's domes: data = (x, z, r, base, top, sink) per rock / log / stump, registered in every 2 m cell their
	/// bounding square touches (same cells as Terrain._finalize)
	public void domes_add(long chunk, double[] data)
	{
		domes_remove(chunk);
		var keys = new List<long>();
		for (int i = 0; i + 5 < data.Length; i += 6)
		{
			var d = new Dome { x = data[i], z = data[i + 1], r = data[i + 2], b = data[i + 3], top = data[i + 4], sink = data[i + 5], chunk = chunk };
			for (long gx = floori((d.x - d.r) / ROCK_CELL); gx < floori((d.x + d.r) / ROCK_CELL) + 1; gx++)
			{
				for (long gz = floori((d.z - d.r) / ROCK_CELL); gz < floori((d.z + d.r) / ROCK_CELL) + 1; gz++)
				{
					long key = _dome_key(gx, gz);
					if (!_domes.TryGetValue(key, out var l))
						_domes[key] = l = new List<Dome>();
					l.Add(d);
					keys.Add(key);
				}
			}
		}
		_dome_keys[chunk] = keys;
	}

	public void domes_remove(long chunk)
	{
		if (!_dome_keys.TryGetValue(chunk, out var keys))
			return;
		_dome_keys.Remove(chunk);
		foreach (long key in keys)
		{
			if (!_domes.TryGetValue(key, out var l))
				continue;
			l.RemoveAll(d => d.chunk == chunk);
			if (l.Count == 0)
				_domes.Remove(key);
		}
	}

	// ---- the drawn ground mesh of the loaded chunks (Terrain.mesh_height), for the drawn tyres' fit ----
	private const double CHUNK = 48.0;   // Terrain.SIZE
	private readonly Dictionary<long, (int n, float[] g)> _mesh = new Dictionary<long, (int, float[])>();
	private static long _mesh_key(long kx, long kz) => kx * 4294967296L + kz;

	/// a chunk's full-detail height grid (Terrain._finalize: rec N / G); removed by mesh_remove (Terrain._unload)
	public void mesh_add(int kx, int kz, int n, float[] g) => _mesh[_mesh_key(kx, kz)] = (n, g);
	public void mesh_remove(int kx, int kz) => _mesh.Remove(_mesh_key(kx, kz));

	/// Terrain.mesh_height(): the chunk mesh's own triangles; -inf where no chunk is loaded
	public double mesh_height(double x, double z)
	{
		long kx = (long)Math.Floor(x / CHUNK + 0.5), kz = (long)Math.Floor(z / CHUNK + 0.5);
		if (!_mesh.TryGetValue(_mesh_key(kx, kz), out var c))
			return double.NegativeInfinity;
		int N = c.n;
		double d = CHUNK / N;
		int W = N + 3;
		float[] G = c.g;
		double gx = (x - (kx * CHUNK - CHUNK / 2)) / d;
		double gz = (z - (kz * CHUNK - CHUNK / 2)) / d;
		int ix = Math.Clamp((int)Math.Floor(gx), 0, N - 1);
		int iz = Math.Clamp((int)Math.Floor(gz), 0, N - 1);
		double tx = gx - ix, tz = gz - iz;
		int b = (iz + 1) * W + ix + 1;
		double h00 = G[b], h10 = G[b + 1], h01 = G[b + W], h11 = G[b + W + 1];
		if (tx + tz <= 1.0)
			return h00 + (h10 - h00) * tx + (h01 - h00) * tz;
		return h11 + (h01 - h11) * (1.0 - tx) + (h10 - h11) * (1.0 - tz);
	}

	private static readonly double[] ACROSS = { -0.8, 0.0, 0.8 };   // BikeRig.TYRE_ACROSS
	private static readonly bool OLD_TOPFIT = WorldFlags.Env("BMX_OLD_TOPFIT") is { Length: > 0 };

	/// BikeRig.tyre_depth's sample loop in one call: how deep the tyre (centre c, axle ax, d0 = down in the wheel's
	/// plane, side = ax x d0, radius R, casing half width hw) sits inside max(height, mesh_height). n points round the
	/// lower half (full = all the way round), three across the casing each. Same points / order as the GDScript loop.
	/// the ruts (world/ruts.gd): the drawn tyres sit in them too (null = none)
	private IRutDepth _ruts;
	public void set_ruts(IRutDepth r) { _ruts = r; }

	public double tyre_worst(Vec3 c, Vec3 ax, Vec3 d0, Vec3 side, double R, double hw, int n, bool full)
	{
		double worst = double.NegativeInfinity;
		for (int i = 0; i < n; i++)
		{
			double a = full ? (2.0 * Math.PI) * i / n : -1.4 + 2.8 * i / (n - 1);
			double ca = Math.Cos(a), sa = Math.Sin(a);
			double dx = d0.X * ca + side.X * sa, dy = d0.Y * ca + side.Y * sa, dz = d0.Z * ca + side.Z * sa;
			foreach (double wo in ACROSS)
			{
				double off = wo * hw;
				double r = R - hw + Math.Sqrt(hw * hw - off * off);
				double px = c.X + dx * r + ax.X * off, py = c.Y + dy * r + ax.Y * off, pz = c.Z + dz * r + ax.Z * off;
				// the drawn ground = the mesh (also where it dips under the smooth field); a rock / log / deck standing up out
				// of the plain ground still counts (Terrain.top_height; OLD_TOPFIT = the old max(field, mesh))
				double hs = height(px, pz);
				double m = mesh_height(px, pz);
				double h;
				if (OLD_TOPFIT || double.IsNegativeInfinity(m)) h = Math.Max(hs, m);
				else h = hs > ground(px, pz) + 0.001 ? Math.Max(hs, m) : m;   // (ground: cached by height's read)
				if (_ruts != null) h -= _ruts.Depth((float)px, (float)pz);
				if (h - py > worst) worst = h - py;
			}
		}
		return worst;
	}

	/// Terrain.top_height() at one point (the drawn ground, the same rule as tyre_worst's): the crashed bike (CrashBikeCs)
	public double top_height(double px, double pz)
	{
		double hs = height(px, pz);
		double m = mesh_height(px, pz);
		double h;
		if (OLD_TOPFIT || double.IsNegativeInfinity(m)) h = Math.Max(hs, m);
		else h = hs > ground(px, pz) + 0.001 ? Math.Max(hs, m) : m;
		if (_ruts != null) h -= _ruts.Depth((float)px, (float)pz);
		return h;
	}

	/// Terrain.height(): ground, a wooden deck, and a dome over every rock / log / stump of the loaded chunks
	public double height(double x, double z)
	{
		double g = deck(x, z);
		if (_domes.Count == 0 || !_domes.TryGetValue(_dome_key(floori(x / ROCK_CELL), floori(z / ROCK_CELL)), out var list))
			return g;
		foreach (var c in list)
		{
			double dx = x - c.x;
			double dz = z - c.z;
			double r = c.r;
			double q = (dx * dx + dz * dz) / (r * r);
			if (q < 1.0)
			{
				// the visible cap of a stone whose middle is `sink` under the ground: it meets the ground at an angle
				// (~50 deg for a rock) instead of the half dome's vertical wall (see Terrain.dome_h)
				double a = c.top - c.b + c.sink;
				double k = a > 1e-9 ? c.sink / a : 0.0;
				double h = c.b - c.sink + a * Math.Sqrt(1.0 - q * (1.0 - k * k));
				if (h > g)
					g = h;
			}
		}
		return g;
	}

	/// Terrain.surface() after its height: 0 grass, 1 trail, 2 water, 3 sand
	public long surface_at(double x, double z, double h)
	{
		if (h < WATER - 0.05)
			return 2;
		if (trail(x, z) > 0.5)
			return 1;
		if (h < WATER + 0.45)
			return 3;
		biome(x, z);
		if (b_dry > 0.7)
			return 3;
		return 0;
	}

	// ======================================================================
	// colour (terrain.js colorLayers, split like the GDScript field)
	// ======================================================================
	/// part 1 (no normal needed): land colour up to the dunes -> cl_g, trail dirt -> cl_d; returns t
	public double color_pre(double x, double z)
	{
		var C = _sh;
		double v = noise((x + 50) * I6, (z + 50) * I6) * 0.5 + 0.5;
		biome(x, z);
		double dry = b_dry;
		double rug = b_rug;
		cp_dry = dry;
		cp_rug = rug;
		cp_cold = b_cold;
		cp_ash = b_ash;
		TfColor g = clerp(C.grassA, C.grassB, v);
		double hh = _cp_h;
		g = clerp(g, C.meadow, sm(3.5, 8, hh) * 0.8 * (1.0 - rug));
		g = clerp(g, C.alpine, rug * (1.0 - dry) * 0.6);
		g = clerp(g, C.needle, b_forest * 0.55);
		g = clerp(g, C.marsh, b_wet * 0.7);
		g = clerp(g, C.savanna, b_sav * 0.65);
		g = clerp(g, C.frost, b_cold * 0.55);
		g = clerp(g, C.dryGrass, sm(0.15, 0.55, dry));
		double wd = sm(0.0, 0.35, noise((x + 400) * I38, z * I38)) * (1.0 - dry);
		g = clerp(g, C.litter, wd * 0.38 * (1.0 - rug * 0.5));
		g = clerp(g, C.clover, sm(0.25, 0.5, noise((x - 71) * I5, (z + 23) * I5)) * 0.35 * (1.0 - dry) * (1.0 - wd));
		g = cmul(g, 1.0 + noise((x + 17) * I2_3, (z - 29) * I2_3) * 0.08);
		TfColor dune = clerp(C.dune, C.duneDark, v);
		g = clerp(g, dune, sm(0.5, 0.85, dry));
		g = clerp(g, clerp(C.ash, C.ashLight, sm(-0.2, 0.5, noise((x + 7.7) * I9, (z - 3.1) * I9))), b_ash * 0.92);
		double tr = trail(x, z);
		double t = maxf(tr, jump_mask(x, z));
		TfColor d = clerp(clerp(C.dirt, C.dirtDark, sm(-0.4, 0.4, noise(x * I7, z * I7)) * 0.7), C.desertDirt, dry * 0.6);
		if (t > 0.0)
		{
			double ln = line(x, z) * tr;
			double grit = noise((x + 13.7) * I0_9, (z - 4.1) * I0_9);
			d = cmul(d, (1.0 - 0.2 * ln) * (1.0 + (1.0 - ln) * (0.07 + grit * 0.09)));
		}
		query(x, z);
		if (q_d < q_w + 3.0)
		{
			if (q_rd > 0.0)
			{
				TfColor gv = clerp(C.gravel, C.desertDirt, dry * 0.4);
				d = clerp(d, gv, q_rd * 0.6 * (0.85 + 0.15 * noise(x * 3 * I2, z * 3 * I2)));
			}
			if (q_rk > 0.0)
				d = clerp(d, C.greyDark, q_rk * 0.45 * (0.6 + 0.4 * sm(-0.3, 0.3, noise((x - 9) * I1_3, (z + 4) * I1_3))));
		}
		cl_g = g;
		cl_d = d;
		return t;
	}

	/// part 2: snow, rock faces, beach sand, lake bed (needs h and the normal's y)
	public void color_post(double x, double z, double h, double ny, double dry, double rug, double cold = 0.0, double ash = 0.0)
	{
		var C = _sh;
		TfColor g = cl_g;
		double snow_k = maxf(rug, cold);
		double s_keep = 1.0;   // (TerrainField.color_post: 1 - snow cover, for cl_snow)
		if (snow_k > 0.0 && dry < 1.0)
		{
			double lo = 11.0 - 7.0 * cold;
			double s1 = sm(lo, lo + 8.0, h - hill(x, z) + noise(x * I9, z * I9) * 3) * snow_k * (1.0 - dry) * sm(0.75, 0.9, ny);
			g = clerp(g, C.snow, s1);
			s_keep *= 1.0 - s1;
		}
		if (!OLD_PEAK && h > SNOW_H - 40.0 && dry < 1.0)
		{
			// (TerrainField.color_post: the high peaks' snowline)
			double sh = h + noise(x * I40, z * I40) * 25.0 + noise(x * I9, z * I9) * 4.0;
			double sk = sm(SNOW_H, SNOW_H + 60.0, sh) * sm(0.72, 0.88, ny) * (1.0 - dry);
			sk *= sm(-0.25, 0.15, noise((x + 77.0) * I26, (z - 31.0) * I26) + sm(SNOW_H, SNOW_H + 150.0, h) * 0.6);
			g = clerp(g, C.snow, sk);
			s_keep *= 1.0 - sk;
		}
		double steep = sm(0.86, 0.6, ny);
		if (steep > 0.0)
		{
			double bh = h * 0.3 + noise(x * I40, z * I40) * 0.5;
			long bi = floori(bh);
			double bf = bh - bi;
			double k = sm(0.75, 1, bf);
			TfColor gb = clerp(C.grey_bands[posmod(bi, 5)], C.grey_bands[posmod(bi + 1, 5)], k);
			TfColor rb = clerp(C.red_bands[posmod(bi, 6)], C.red_bands[posmod(bi + 1, 6)], k);
			g = clerp(g, clerp(gb, rb, sm(0.35, 0.65, dry)), steep);
		}
		cl_steep = steep;
		cl_snow = (1.0 - s_keep) * (1.0 - steep);
		if (h < WATER + 0.7)
		{
			cl_snow = 0.0;
			g = clerp(g, C.sand, sm(WATER + 0.7, WATER + 0.2, h));
		}
		if (h < WATER)
		{
			g = clerp(g, C.bed, 0.6);
			cl_d = clerp(cl_d, C.bed, 0.6);
		}
		cl_g = g;
	}

	/// terrain.js colorLayers: cl_g = land, cl_d = trail dirt, cl_steep = rock-face weight; returns the dirt weight
	public double color_layers(double x, double z, double h, double ny)
	{
		_cp_h = h;
		double t = color_pre(x, z);
		color_post(x, z, h, ny, cp_dry, cp_rug, cp_cold, cp_ash);
		return t;
	}

	/// the two layers flattened (linear colour, like JS color())
	public TfColor color(double x, double z, double h, double ny)
	{
		double t = color_layers(x, z, h, ny);
		TfColor c = clerp(cl_g, cl_d, t);
		c.A = 1.0f;
		return c;
	}

	// ======================================================================
	// chunk builder: the ground + colour stages of TerrainChunkBuilder._build() in one call
	// (same loops, same order, same float32 roundings as the GDScript)
	// ======================================================================
	/// the paper map (ui/paper_map.gd): ground heights for `rows` rows of nx samples every `step` m, the first at
	/// (ox, oz + row0 * step). Batched: per-point calls from GDScript left C# objects behind (crashed the quit).
	public float[] map_heights(double ox, double oz, double step, long nx, long row0, long rows)
	{
		var o = new float[nx * rows];
		_approx = true;
		try
		{
			for (long r = 0; r < rows; r++)
			{
				double z = oz + (row0 + r) * step;
				for (long i = 0; i < nx; i++)
					o[r * nx + i] = (float)ground(ox + i * step, z);
			}
		}
		finally { _approx = false; }
		return o;
	}

	/// far_hills.gd (worker): the backdrop's n x n ground grid in one call (approximate near-ties, like the map)
	public float[] far_ground(double ox, double oz, double step, long n) => map_heights(ox, oz, step, n, 0, n);

	/// far_hills.gd: colours for that grid, h / slope per cell as far_hills computed them
	public TfColor[] far_colors(double ox, double oz, double step, long n, float[] h, float[] slope)
	{
		var o = new TfColor[n * n];
		_approx = true;
		try
		{
			for (long iz = 0; iz < n; iz++)
				for (long ix = 0; ix < n; ix++)
				{
					long i = iz * n + ix;
					o[i] = color(ox + ix * step, oz + iz * step, h[i], slope[i]);
				}
		}
		finally { _approx = false; }
		return o;
	}

	/// the paper map: linear ground colours on the same kind of grid; under `water` the alpha is 0
	public TfColor[] map_colors(double ox, double oz, double step, long nx, long row0, long rows, double water)
	{
		var o = new TfColor[nx * rows];
		_approx = true;
		try
		{
			for (long r = 0; r < rows; r++)
			{
				double z = oz + (row0 + r) * step;
				for (long i = 0; i < nx; i++)
				{
					double x = ox + i * step;
					double h = ground(x, z);
					o[r * nx + i] = h < water ? new TfColor(0, 0, 0, 0) : color(x, z, h, 1.0);
				}
			}
		}
		finally { _approx = false; }
		return o;
	}

	private static readonly bool NO_MICRO = WorldFlags.Env("BMX_NO_MICRO") is { Length: > 0 };
	private static readonly bool OLD_VERGE = WorldFlags.Env("BMX_OLD_VERGE") is { Length: > 0 };
	private static readonly string EDGE_STYLE = WorldFlags.Env("BMX_EDGE_STYLE") ?? "";   // test: smooth | bank | gutter everywhere
	private static readonly bool OLD_CUT = WorldFlags.Env("BMX_OLD_CUT") is { Length: > 0 };

	/// Imperfections of the ground, in metres, for the finer mesh only (visual: tyres and physics read the smooth ground, so it is kept to
	/// a few cm): fine roughness near the trail (0.3 m and 1 m grain), now and then a pothole / washout on the road (hash of the 37 m stretch), a ragged dirt edge, and rills
	/// running down banked faces. Zero away from the trail.
	private double _gut_last;
	private double _bank_last;   // micro_detail's bank step face at the last point (0..1): ground.gdshader draws bare soil there   // micro_detail's gutter at the last point asked, 0..1 of a deep one (fine_ground passes it to the shader)
	/// (Unity) the drawn ground's detail at a point (micro_detail: grain, potholes, ragged edge, rills, the swept edge profile);
	/// afterwards pf_* hold the edge profile's numbers there (0 = no profile: away from the trail / on a jump)
	/// (Unity: noFineGrain leaves out the 0.3 m grain: on a 0.25 m heightmap it aliases into rows of dots; the shader draws it)
	/// gridBank > 0 widens the bank step and the gutter to at least that (m) for a heightmap: a 15 cm step one 0.25 m cell
	/// wide caught the sun as rows of single bright pixels far off; the road shader draws the sharp part per pixel
	public double drawn_detail(double x, double z, bool noFineGrain = false, double gridBank = 0.0)
	{
		_no_fine = noFineGrain;
		_grid_bank = gridBank;
		double d = micro_detail(x, z);
		_no_fine = false;
		_grid_bank = 0.0;
		return d;
	}
	private bool _no_fine;
	private double _grid_bank;
	/// the swept edge profile at the last drawn_detail point (m): shoulder width / rise, bank width / step, flat top, gutter
	/// depth, the trail's half-width, how much of it applies (1 - jump)
	public double pf_sw, pf_sh, pf_bw, pf_bh, pf_top, pf_gd, pf_w, pf_k;

	private double micro_detail(double x, double z)
	{
		_gut_last = 0.0;
		_bank_last = 0.0;
		pf_sw = pf_sh = pf_bw = pf_bh = pf_top = pf_gd = pf_w = pf_k = 0.0;
		query(x, z);
		double w = q_w;
		double dtr = q_d;
		if (double.IsNaN(w) || double.IsNaN(dtr) || double.IsInfinity(dtr)) return 0.0;   // (no trail near: Godot only asked near one)
		double near = 1.0 - sm(w + 5.0, w + 16.0, dtr);
		if (near <= 0.0)
			return 0.0;
		double onT = 1.0 - sm(w, w + 1.5, dtr);
		double qs = q_s, qa = q_a, qk = q_k, qbt = q_bt;
		// the ridden line worn smooth (grain, rills mostly gone on it) and the grain varying along the route (as TerrainField.base)
		double wear = 0.0, rf = 1.0;
		if (!OLD_WEAR)
		{
			wear = 1.0 - sm(0.35, 1.5, line_dist(x, z));
			rf = 0.25 + 1.5 * sm(-0.35, 0.45, noise((x + 31.7) * I60, (z - 12.9) * I60));
			query(x, z);
		}
		double keep = (1.0 - 0.85 * wear) * rf;
		double d = ((_no_fine ? 0.0 : 0.012 * noise(x * 3.1 + 7.7, z * 3.1 - 2.3)) + 0.026 * noise(x * 0.9 + 3.1, z * 0.9 + 11.3)) * near * (0.35 + 0.65 * onT) * keep;
		// (no washboard: a 0.75 m ripple is finer than this 0.25 m mesh can carry and aliased into ~2 m stripes across the trail)
		// potholes / washouts on the road
		double cell = Math.Floor(qs / 37.0);
		double hh = ((long)(cell * 73856093.0 + seed_value * 19349663.0) & 0xffff) / 65536.0;
		if (hh > 0.55 && onT > 0.0)
		{
			double h2 = ((long)(cell * 83492791.0 + seed_value * 73856093.0) & 0xffff) / 65536.0;
			double h3 = ((long)(cell * 2654435761.0 + seed_value * 668265263.0) & 0xffff) / 65536.0;
			double ds = qs - (cell + 0.15 + 0.7 * h2) * 37.0;
			double da = qa - (h3 - 0.5) * 2.0 * minf(w - 0.3, 1.6);
			double rad = 0.45 + 0.35 * hh;
			double t = 1.0 - Math.Sqrt(ds * ds + da * da) / rad;
			if (t > 0.0)
				d -= (0.03 + 0.07 * h2) * t * t * (3.0 - 2.0 * t) * (1.0 - 0.6 * wear);
		}
		// ragged dirt edge
		d += 0.03 * noise(x * 2.3 + 1.9, z * 2.3 - 6.1) * (1.0 - sm(0.0, 1.3, Math.Abs(dtr - w)));
		// rills down banked faces
		double bm = sm(0.08, 0.2, Math.Abs(qbt)) * (1.0 - sm(2.2, 3.4, dtr));
		if (bm > 0.0)
			d += 0.014 * bm * noise(qs * 0.45 + 4.0, qa * 5.0 + 2.0) * (1.0 - 0.9 * wear) * rf;
		// the grass verge stands a few cm above the worn trail (the trail is ridden down into the land): a lip where the
		// grass begins (terrain_chunk_builder grows it from ~w + 0.15 x the dirt fade), easing back to the land over ~1.5 m.
		// Outside the trail only, so the ridden surface stays the physics ground; none on built jumps.
		if (!OLD_VERGE)
		{
			double fade = Math.Min(1.2, 0.35 + w);
			double e0 = w + 0.05 * fade;
			// 2026-11-27: the trail's edge as ONE cross-section swept along it (user sketch: trail bed -> a dirt shoulder rising
			// gently -> a steep bank step -> the flat grass top, easing back to the land), like racing games' road profiles. o =
			// metres past the trail's half-width. Each stretch and each side picks its numbers from slow noises: a smooth edge
			// (no bank), a raised grass bank (step up to ~22 cm), or a lower bank with a gutter dug along its foot. Drawn mesh only
			// (the physics rides the smooth ground). BMX_OLD_CUT=1 = the old even 3.5-7 cm lip
			double nv = sm(-0.4, 0.4, noise((x - 5.3) * 0.31, (z + 8.9) * 0.31));
			if (OLD_CUT)
			{
				double vg = sm(e0, e0 + 0.25 * fade + 0.08, dtr) * (1.0 - sm(e0 + 0.6, e0 + 2.2, dtr));
				d += (0.035 + 0.035 * Math.Min(1.0, w / 1.2)) * (0.75 + 0.5 * nv) * vg * (1.0 - jump_mask(x, z));
			}
			else
			{
				double o = dtr - w;
				double side = qa < 0.0 ? -1.0 : 1.0;
				double es = noise((x + 17.1) * 0.035, (z - 3.3) * 0.035) + 0.55 * side * noise((x - 61.7) * 0.05, (z + 23.9) * 0.05);
				if (EDGE_STYLE.Length > 0) es = EDGE_STYLE == "smooth" ? -1.0 : (EDGE_STYLE == "gutter" ? 1.0 : 0.0);   // test
				double wSm = 1.0 - sm(-0.4, -0.1, es);
				double wGu = sm(0.12, 0.4, es);
				double wBk = Math.Max(0.0, 1.0 - wSm - wGu);
				double wk = Math.Min(1.0, w / 1.2);   // narrow singletracks: a smaller profile
				double n2 = sm(-0.4, 0.4, noise((x + 2.9) * 0.09, (z - 14.1) * 0.09));
				// the profile's numbers (m)
				double sw = (0.25 + 0.55 * nv) * (0.5 + 0.5 * wk) + 0.4 * wSm;             // shoulder width
				double sh = (0.025 + 0.035 * n2) * wk * (1.0 - 0.6 * wGu);                 // shoulder rise
				double bw = 0.14 + 0.16 * (1.0 - n2) + 0.6 * wSm;                          // bank width (steep = narrow)
				double bh = (0.06 + 0.16 * n2) * (0.5 + 0.5 * wk) * (wBk + 0.6 * wGu);     // bank step
				double top = 1.5 + 1.5 * nv;                                               // flat grass top before it eases out
				double jmk = 1.0 - jump_mask(x, z);
				pf_sw = sw; pf_sh = sh; pf_bw = bw; pf_bh = bh; pf_top = top; pf_w = w; pf_k = jmk;
				pf_gd = (wGu > 0.0 && w > 0.5) ? (0.03 + 0.04 * n2) * wGu : 0.0;
				query(x, z);   // (jump_mask moved the trail lookup)
				if (bh > 0.015)
					_bank_last = Math.Clamp(1.0 - Math.Abs(o - (sw + bw * 0.5)) / (bw * 0.5 + 0.03), 0.0, 1.0) * Math.Min(1.0, bh / 0.07) * (1.0 - jump_mask(x, z));
				double bwg = Math.Max(bw, _grid_bank);   // (Unity heightmap: the step widened, the shader sharpens it)
				double prof = sh * sm(-0.15, sw, o)
					+ bh * sm(sw, sw + bwg, o)
					- (sh + bh) * sm(sw + bwg + top, sw + bwg + top + 2.0, o);
				// the gutter: dug along the foot of the bank
				if (wGu > 0.0 && w > 0.5)
				{
					double gw = Math.Max(0.24, _grid_bank * 0.8);
					double gc = 1.0 - Math.Abs(o - (sw - 0.12)) / gw;
					if (gc > 0.0)
					{
						double gd = (0.03 + 0.04 * n2) * wGu * gc * gc * (3.0 - 2.0 * gc);
						prof -= gd;
						_gut_last = gd / 0.07 * (1.0 - jump_mask(x, z));
					}
				}
				if (prof != 0.0)
					d += prof * (1.0 - jump_mask(x, z));
			}
		}
		return d;
	}

	/// a finer ground mesh for the near chunks (terrain_chunk_builder.gd MESH_K): vertices / normals / uvs of an (N * K) grid over the
	/// chunk, heights straight from ground(); the colour textures keep their N + 1 texels (uvs map onto them). Normals as build_ground.
	public Dictionary<string, object> fine_ground(double ox, double oz, long N, long K)
	{
		const double S = 48.0;
		long M = N * K;
		long MV = M + 1;
		long W = M + 3;
		double d = S / M;
		long NV = N + 1;
		var H = new float[W * W];
		var GU = new float[MV * MV];
		var BK = new float[MV * MV];   // the bank step's face (0..1)   // the gutter's depth at each vertex (0..1): ground.gdshader fills the deepest with water
		for (long iz = -1; iz < M + 2; iz++)
			for (long ix = -1; ix < M + 2; ix++)
				H[(iz + 1) * W + ix + 1] = (float)ground(ox - S / 2 + ix * d, oz - S / 2 + iz * d);
		if (!NO_MICRO)
		{
			// micro detail the 0.5 m grid could not show: DRAWN ONLY (the physics ground stays smooth), centimetres
			for (long iz = -1; iz < M + 2; iz++)
				for (long ix = -1; ix < M + 2; ix++)
				{
					H[(iz + 1) * W + ix + 1] += (float)micro_detail(ox - S / 2 + ix * d, oz - S / 2 + iz * d);
					if (ix >= 0 && iz >= 0 && ix <= M && iz <= M)
					{
						GU[iz * MV + ix] = (float)_gut_last;
						BK[iz * MV + ix] = (float)_bank_last;
					}
				}
		}
		var verts = new Vec3[MV * MV];
		var norms = new Vec3[MV * MV];
		var uvs = new Vec2[MV * MV];
		for (long iz = 0; iz < MV; iz++)
		{
			for (long ix = 0; ix < MV; ix++)
			{
				long k = (iz + 1) * W + ix + 1;
				long o = iz * MV + ix;
				verts[o] = new Vec3((float)(-S / 2 + ix * d), H[k], (float)(-S / 2 + iz * d));
				var nv = new Vec3((float)((double)H[k - 1] - H[k + 1]), (float)(2 * d), (float)((double)H[k - W] - H[k + W]));
				float lsq = nv.X * nv.X + nv.Y * nv.Y + nv.Z * nv.Z;
				float len = MathF.Sqrt(lsq);
				norms[o] = lsq == 0f ? new Vec3(0, 0, 0) : new Vec3(nv.X / len, nv.Y / len, nv.Z / len);
				uvs[o] = new Vec2((float)(((double)ix / K + 0.5) / NV), (float)(((double)iz / K + 0.5) / NV));
			}
		}
		// H = the drawn heights ((M + 3)^2, one ring outside): the drawn tyres' fit reads them (Terrain.mesh_height / mesh_add)
		var cols = new TfColor[MV * MV];   // r = 1 - gutter (no colour array = 1 = none)
		for (long i = 0; i < MV * MV; i++)
			cols[i] = new TfColor(1f - Math.Clamp(GU[i], 0f, 1f), 1f - Math.Clamp(BK[i], 0f, 1f), 1f, 1f);
		var res = new Dictionary<string, object> { ["verts"] = verts, ["norms"] = norms, ["uvs"] = uvs, ["H"] = H, ["cols"] = cols };
		if (!NO_MICRO && !OLD_CUT && !NO_BANKSPLIT)
			bank_split(ox, oz, N, K, H, norms, GU, BK, res);
		return res;
	}

	private static readonly bool NO_BANKSPLIT = WorldFlags.Env("BMX_NO_BANKSPLIT") is { Length: > 0 };
	private const int BS = 4;   // a bank cell is split BS x BS

	/// the drawn height (ground + micro detail) at a world point
	private double drawn_h(double x, double z) => ground(x, z) + micro_detail(x, z);

	/// 2026-11-27 (user: "finer mesh at the banks if not too heavy"): the trail edge's bank step (micro_detail's swept profile) is
	/// sharper than the 0.25 m grid. Only the grid cells near the trail's edge where the drawn surface bends away from the cell's
	/// flat (bilinear) surface by more than SPLIT_TOL are split BS x BS; their own vertices + triangles go in res["sv"] / ["sn"] /
	/// ["suv"] / ["sidx"] (indices into sv), the split cells in ["scell"] (iz * M + ix: the base mesh's LOD 0 leaves them out),
	/// the largest bend in ["serr"] (the LODs' error). Crack-free: a vertex on an edge shared with an unsplit cell (or the chunk's
	/// border) lies on that edge's straight line; one shared by two split cells gets the true height on both sides.
	private void bank_split(double ox, double oz, long N, long K, float[] H, Vec3[] norms, float[] GU, float[] BK, Dictionary<string, object> res)
	{
		const double S = 48.0;
		const double SPLIT_TOL = 0.015;
		long M = N * K, MV = M + 1, W = M + 3;
		double d = S / M;
		var split = new bool[M * M];
		double serr = 0.0;
		int count = 0;
		for (long cz = 0; cz < M; cz++)
		{
			for (long cx = 0; cx < M; cx++)
			{
				double x0 = ox - S / 2 + cx * d, z0 = oz - S / 2 + cz * d;
				query(x0 + d / 2, z0 + d / 2);
				double o = q_d - q_w;
				if (o < -0.4 || o > 2.0 || q_w < 0.2)
					continue;
				float h00 = H[(cz + 1) * W + cx + 1], h10 = H[(cz + 1) * W + cx + 2];
				float h01 = H[(cz + 2) * W + cx + 1], h11 = H[(cz + 2) * W + cx + 2];
				double dev = 0.0;
				// the middle and the four edge midpoints against the cell's bilinear surface
				for (int t = 0; t < 5; t++)
				{
					double u = t == 0 ? 0.5 : (t == 1 ? 0.5 : (t == 2 ? 0.5 : (t == 3 ? 0.0 : 1.0)));
					double v = t == 0 ? 0.5 : (t == 1 ? 0.0 : (t == 2 ? 1.0 : 0.5));
					double hb = (h00 * (1 - u) + h10 * u) * (1 - v) + (h01 * (1 - u) + h11 * u) * v;
					dev = Math.Max(dev, Math.Abs(drawn_h(x0 + u * d, z0 + v * d) - hb));
				}
				if (dev > SPLIT_TOL)
				{
					split[cz * M + cx] = true;
					serr = Math.Max(serr, dev);
					count++;
				}
			}
		}
		if (count == 0)
			return;
		const int SV = BS + 1;
		var sv = new Vec3[count * SV * SV];
		var sn = new Vec3[count * SV * SV];
		var suv = new Vec2[count * SV * SV];
		var scol = new TfColor[count * SV * SV];
		var sidx = new int[count * BS * BS * 6];
		var scell = new int[count];
		long NV = N + 1;
		double e = d / BS;
		int vi = 0, ii = 0, ci = 0;
		bool is_split(long x, long z) => x >= 0 && z >= 0 && x < M && z < M && split[z * M + x];
		for (long cz = 0; cz < M; cz++)
		{
			for (long cx = 0; cx < M; cx++)
			{
				if (!split[cz * M + cx])
					continue;
				scell[ci++] = (int)(cz * M + cx);
				double x0 = -S / 2 + cx * d, z0 = -S / 2 + cz * d;   // chunk-local
				long g00 = cz * MV + cx;
				float h00 = H[(cz + 1) * W + cx + 1], h10 = H[(cz + 1) * W + cx + 2];
				float h01 = H[(cz + 2) * W + cx + 1], h11 = H[(cz + 2) * W + cx + 2];
				Vec3 n00 = norms[g00], n10 = norms[g00 + 1], n01 = norms[g00 + MV], n11 = norms[g00 + MV + 1];
				float u00 = GU[g00], u10 = GU[g00 + 1], u01 = GU[g00 + MV], u11 = GU[g00 + MV + 1];
				float k00 = BK[g00], k10 = BK[g00 + 1], k01 = BK[g00 + MV], k11 = BK[g00 + MV + 1];
				int v0 = vi;
				for (int b = 0; b < SV; b++)
				{
					for (int a = 0; a < SV; a++)
					{
						double u = (double)a / BS, v = (double)b / BS;
						double lx = x0 + a * e, lz = z0 + b * e;
						bool corner = (a == 0 || a == BS) && (b == 0 || b == BS);
						bool edge = !corner && (a == 0 || a == BS || b == 0 || b == BS);
						// an edge vertex takes the true height only if the cell across that edge is split too
						bool truth = !corner && (!edge
							|| (b == 0 && is_split(cx, cz - 1)) || (b == BS && is_split(cx, cz + 1))
							|| (a == 0 && is_split(cx - 1, cz)) || (a == BS && is_split(cx + 1, cz)));
						float hy, gu, bk;
						Vec3 nn;
						if (truth)
						{
							double wx = ox + lx, wz = oz + lz;
							hy = (float)drawn_h(wx, wz);
							gu = (float)_gut_last;
							bk = (float)_bank_last;
							double hl = drawn_h(wx - e, wz), hr = drawn_h(wx + e, wz), hd = drawn_h(wx, wz - e), hu = drawn_h(wx, wz + e);
							var q = new Vec3((float)(hl - hr), (float)(2 * e), (float)(hd - hu));
							nn = q.Normalized();
						}
						else
						{
							hy = (float)((h00 * (1 - u) + h10 * u) * (1 - v) + (h01 * (1 - u) + h11 * u) * v);
							gu = (float)((u00 * (1 - u) + u10 * u) * (1 - v) + (u01 * (1 - u) + u11 * u) * v);
							bk = (float)((k00 * (1 - u) + k10 * u) * (1 - v) + (k01 * (1 - u) + k11 * u) * v);
							nn = ((n00 * (float)(1 - u) + n10 * (float)u) * (float)(1 - v) + (n01 * (float)(1 - u) + n11 * (float)u) * (float)v).Normalized();
						}
						sv[vi] = new Vec3((float)lx, hy, (float)lz);
						sn[vi] = nn;
						scol[vi] = new TfColor(1f - Math.Clamp(gu, 0f, 1f), 1f - Math.Clamp(bk, 0f, 1f), 1f, 1f);
						suv[vi] = new Vec2((float)(((cx + u) / K + 0.5) / NV), (float)(((cz + v) / K + 0.5) / NV));
						vi++;
					}
				}
				for (int b = 0; b < BS; b++)
				{
					for (int a = 0; a < BS; a++)
					{
						int q00 = v0 + b * SV + a, q10 = q00 + 1, q01 = q00 + SV, q11 = q01 + 1;
						sidx[ii++] = q00; sidx[ii++] = q10; sidx[ii++] = q01;
						sidx[ii++] = q10; sidx[ii++] = q11; sidx[ii++] = q01;
					}
				}
			}
		}
		res["sv"] = sv; res["sn"] = sn; res["suv"] = suv; res["scol"] = scol; res["sidx"] = sidx; res["scell"] = scell; res["serr"] = serr;
	}

	public Dictionary<string, object> build_ground(double ox, double oz, long N)
	{
		const double S = 48.0;
		double d = S / N;
		long W = N + 3;
		long NV = N + 1;
		var G = new float[W * W];
		var pre_g = new TfColor[NV * NV];
		var pre_d = new TfColor[NV * NV];
		var pre_t = new float[NV * NV];
		var pre_b = new double[NV * NV * 4];
		var TR = new float[NV * NV * 4];   // trail frame for ground.gdshader: across, line offset, along, run-off skid's place
		var T2 = new float[NV * NV * 4];   // road, dry biome, built jump, run-off skid's strength
		var T3 = new float[NV * NV];       // riders in the air over a jump here
			var T4 = new float[NV * NV];       // corner load: how hard riders press the line here (0 straight .. 1 tight bend)
		var T5 = new float[NV * NV];       // how narrow the trail is (0 a road .. 1 a forest singletrack)
		for (long iz = -1; iz < N + 2; iz++)
		{
			for (long ix = -1; ix < N + 2; ix++)
			{
				double x = ox - S / 2 + ix * d;
				double z = oz - S / 2 + iz * d;
				double h = ground(x, z);
				G[(iz + 1) * W + ix + 1] = (float)h;
				if (ix >= 0 && ix <= N && iz >= 0 && iz <= N)
				{
					long o = iz * NV + ix;
					_cp_h = G[(iz + 1) * W + ix + 1];
					pre_t[o] = (float)color_pre(x, z);
					pre_g[o] = cl_g;
					pre_d[o] = cl_d;
					pre_b[o * 4] = cp_dry;
					pre_b[o * 4 + 1] = cp_rug;
					pre_b[o * 4 + 2] = cp_cold;
					pre_b[o * 4 + 3] = cp_ash;
					double jm = jump_mask(x, z);
					double ac = across(x, z);
					query(x, z);
					bool on = q_d < q_w + 2.6;
					TR[o * 4] = (float)Math.Clamp(ac, -20.0, 20.0);
					TR[o * 4 + 1] = (float)line_off(x, z);
					TR[o * 4 + 2] = (float)(on ? q_s : x * 0.6 + z * 0.8);
					TR[o * 4 + 3] = (float)(on ? cRO[q_i] + (cRO[q_i + 1] - cRO[q_i]) * q_t : 0.0);
					T2[o * 4] = (float)(on ? q_rd : 0.0);
					T2[o * 4 + 1] = (float)cp_dry;
					T2[o * 4 + 2] = (float)jm;
					T3[o] = (float)fo_air;
						T4[o] = on ? (float)corner_load(q_k) : 0f;
					T5[o] = on ? (float)Math.Clamp(1.6 - q_w, 0.0, 1.0) : 0f;
					T2[o * 4 + 3] = (float)(on ? cROS[q_i] + (cROS[q_i + 1] - cROS[q_i]) * q_t : 0.0);
						if (on)
						{
							// the centreline is 2 m straight pieces: the distance to it kinks on every piece, which drew the
							// ridden lines / tracks as low-poly facets in bends. Average it over ~1 m (only where every sample
							// is still on the course). Last in the block: these calls move the q_* state.
							double sum = ac * 0.36;
							bool all_on = true;
							for (int s4 = 0; s4 < 4 && all_on; s4++)
							{
								double sx = x + (s4 == 0 ? 1.0 : (s4 == 2 ? -1.0 : 0.0));
								double sz = z + (s4 == 1 ? 1.0 : (s4 == 3 ? -1.0 : 0.0));
								double a4 = across(sx, sz);
								all_on = q_d < q_w + 2.6;
								sum += a4 * 0.16;
							}
							if (all_on)
								TR[o * 4] = (float)Math.Clamp(sum, -20.0, 20.0);
						}
				}
			}
		}
		var verts = new Vec3[NV * NV];
		var norms = new Vec3[NV * NV];
		var uvs = new Vec2[NV * NV];
		var LG = new TfColor[NV * NV];
		var LD = new TfColor[NV * NV];
		var TW = new float[NV * NV];
		var SW = new float[NV * NV];
		var DRY = new float[NV * NV];   // biome dryness (grass field density, GrassField)
		var SN = new float[NV * NV];    // snow cover (cl_snow): ground.gdshader snow layer
		for (long iz = 0; iz < NV; iz++)
		{
			for (long ix = 0; ix < NV; ix++)
			{
				long k = (iz + 1) * W + ix + 1;
				long o = iz * NV + ix;
				double lx = -S / 2 + ix * d;
				double lz = -S / 2 + iz * d;
				double h = G[k];
				verts[o] = new Vec3((float)lx, (float)h, (float)lz);
				var nv = new Vec3((float)((double)G[k - 1] - G[k + 1]), (float)(2 * d), (float)((double)G[k - W] - G[k + W]));
				float lsq = nv.X * nv.X + nv.Y * nv.Y + nv.Z * nv.Z;
				if (lsq == 0f)
				{
					nv = new Vec3(0, 0, 0);
				}
				else
				{
					float len = MathF.Sqrt(lsq);
					nv = new Vec3(nv.X / len, nv.Y / len, nv.Z / len);
				}
				norms[o] = nv;
				uvs[o] = new Vec2((float)((ix + 0.5) / NV), (float)((iz + 0.5) / NV));
				cl_g = pre_g[o];
				cl_d = pre_d[o];
				color_post(lx + ox, lz + oz, h, nv.Y, pre_b[o * 4], pre_b[o * 4 + 1], pre_b[o * 4 + 2], pre_b[o * 4 + 3]);
				TW[o] = pre_t[o];
				SW[o] = (float)cl_steep;
				SN[o] = (float)cl_snow;
				DRY[o] = (float)maxf(pre_b[o * 4], pre_b[o * 4 + 3]);   // (no grass on ash)
				LG[o] = cl_g;
				LD[o] = cl_d;
			}
		}
		return new Dictionary<string, object>
		{
			["G"] = G, ["verts"] = verts, ["norms"] = norms, ["uvs"] = uvs,
			["LG"] = LG, ["LD"] = LD, ["TW"] = TW, ["SW"] = SW, ["DRY"] = DRY, ["TR"] = TR, ["T2"] = T2, ["T3"] = T3, ["T4"] = T4, ["T5"] = T5, ["SN"] = SN,
		};
	}

	// ======================================================================
	// the course query (course.js query())
	// ======================================================================
	private void _save_slot(double[] arr)
	{
		arr[0] = q_x; arr[1] = q_z; arr[2] = q_d; arr[3] = q_a; arr[4] = q_i; arr[5] = q_t; arr[6] = q_w;
		arr[7] = q_kind; arr[8] = q_k; arr[9] = q_bt; arr[10] = q_s; arr[11] = q_rd; arr[12] = q_rk;
		arr[13] = q_bench; arr[14] = q_mask;
	}

	private void _load_slot(double[] arr)
	{
		q_x = arr[0]; q_z = arr[1]; q_d = arr[2]; q_a = arr[3]; q_i = (long)arr[4]; q_t = arr[5]; q_w = arr[6];
		q_kind = (long)arr[7]; q_k = arr[8]; q_bt = arr[9]; q_s = arr[10]; q_rd = arr[11]; q_rk = arr[12];
		q_bench = arr[13]; q_mask = arr[14];
	}

	private double[] _qtmp = new double[15];

	public void query(double x, double z)
	{
		if (x == q_x && z == q_z)
			return;
		if (x == _qp[0] && z == _qp[1])
		{
			var tmp = _qtmp;
			_save_slot(tmp);
			_load_slot(_qp);
			_qtmp = _qp;
			_qp = tmp;
			return;
		}
		_save_slot(_qp);
		q_x = x; q_z = z;
		q_d = double.PositiveInfinity; q_mask = 0.0;
		long g0x = Math.Max(floori((x - QR) / CELL), c_gx0);
		long g1x = Math.Min(floori((x + QR) / CELL), c_gx0 + c_gnx - 1);
		long g0z = Math.Max(floori((z - QR) / CELL), c_gz0);
		long g1z = Math.Min(floori((z + QR) / CELL), c_gz0 + c_gnz - 1);
		if (g1x < g0x || g1z < g0z)
			return;
		_cand_n = 0;
		for (long gx = g0x; gx < g1x + 1; gx++)
		{
			long row = (gx - c_gx0) * c_gnz - c_gz0;
			for (long gz = g0z; gz < g1z + 1; gz++)
			{
				long ci = row + gz;
				for (int k = c_run_start[ci]; k < c_run_start[ci + 1]; k++)
				{
					if (_cand_n == _cand.Length)
						Array.Resize(ref _cand, _cand.Length * 2);
					_cand[_cand_n++] = c_runs[k];
				}
			}
		}
		if (_cand_n == 0)
			return;
		Array.Sort(_cand, 0, _cand_n);
		double sw = 0.0;
		double se = 0.0;
		double sk = 0.0;
		double sb = 0.0;
		double leg_d = double.PositiveInfinity;
		long leg_i = 0;
		double leg_t = 0.0;
		long prev = -9;
		double skip_r = QR + 1.03;
		var seg = c_seg;
		for (int ri = 0; ri < _cand_n; ri++)
		{
			long run = _cand[ri];
			long i = run >> 8;
			long i_end = i + (run & 0xFF);
			if (i - prev > 2)
			{
				if (leg_d != double.PositiveInfinity)
					_q_close(leg_d, leg_i, leg_t, x, z);
				leg_d = double.PositiveInfinity;
			}
			while (i <= i_end)
			{
				long o = i * 6;
				double mdx = x - seg[o + 3];
				double mdz = z - seg[o + 4];
				double m2 = mdx * mdx + mdz * mdz;
				if (m2 > seg[o + 5])
				{
					long kk = floori((Math.Sqrt(m2) - skip_r) / 2.002);
					i += 1 + Math.Max(0, kk);
					continue;
				}
				double ax = cX[i];
				double az = cZ[i];
				double bx = seg[o];
				double bz = seg[o + 1];
				double t = ((x - ax) * bx + (z - az) * bz) / seg[o + 2];
				t = t < 0.0 ? 0.0 : (t > 1.0 ? 1.0 : t);
				double ex = x - ax - bx * t;
				double ez = z - az - bz * t;
				double d2 = ex * ex + ez * ez;
				double sd = Math.Sqrt(d2);
				double tt = (sd - (QR - 9)) / ((QR - 2) - (QR - 9));
				if (tt < 1.0)
				{
					tt = tt < 0.0 ? 0.0 : tt;
					double wt = (1.0 - tt * tt * (3.0 - 2.0 * tt)) / ((d2 + 1) * (d2 + 1));
					if (wt > 0.0)
					{
						sw += wt;
						se += wt * (cE[i] + (cE[i + 1] - cE[i]) * t);
						sk += wt * (cKAP[i] + (cKAP[i + 1] - cKAP[i]) * t);
						sb += wt * (cBT[i] + (cBT[i + 1] - cBT[i]) * t);
					}
				}
				if (d2 < leg_d)
				{
					leg_d = d2; leg_i = i; leg_t = t;
				}
				i += 1;
			}
			prev = i_end;
		}
		if (leg_d != double.PositiveInfinity)
			_q_close(leg_d, leg_i, leg_t, x, z);
		if (q_d > QR)
		{
			q_d = double.PositiveInfinity; q_mask = 0.0;
			return;
		}
		if (sw > 0.0)
		{
			q_bench = se / sw;
			q_k = sk / sw;
			q_bt = sb / sw;
		}
		else
		{
			q_bench = cE[q_i] + (cE[q_i + 1] - cE[q_i]) * q_t;
		}
	}

	private void _q_close(double leg_d2, long i, double t, double x, double z)
	{
		double ld = Math.Sqrt(leg_d2);
		double wl = cW[i] + (cW[i + 1] - cW[i]) * t;
		double m = 1.0 - sm(wl + 1.5, wl + 8, ld);
		if (m > q_mask)
			q_mask = m;
		if (ld < q_d)
		{
			q_d = ld; q_i = i; q_t = t; q_w = wl;
			double px = cX[i] + (cX[i + 1] - cX[i]) * t;
			double pz = cZ[i] + (cZ[i + 1] - cZ[i]) * t;
			double tx = cTX[i];
			double tz = cTZ[i];
			q_a = (-(x - px) * tz + (z - pz) * tx < 0.0 ? -1.0 : 1.0) * ld;
			q_kind = cKD[t < 0.5 ? i : i + 1];
			q_k = cKAP[i] + (cKAP[i + 1] - cKAP[i]) * t;
			q_bt = cBT[i] + (cBT[i + 1] - cBT[i]) * t;
			q_s = (i + t) * CSTEP;
			q_rd = cRD[i] + (cRD[i + 1] - cRD[i]) * t;
			q_rk = cRK[i] + (cRK[i + 1] - cRK[i]) * t;
		}
	}
}
}
