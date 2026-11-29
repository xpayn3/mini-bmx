// Engine-free (C# 9). A wallride as they are built on trails (reference photos, 2026-11-29):
//   - a WALL BERM: a long plank wall that curves round the rider in plan like a berm; at each end its face lies low and
//     gentle and it twists up to steep (near vertical) in the middle, so you ride in, up, along and out without a hop;
//   - a BIG WALL: a tall near-vertical plank face on a timber frame, fed by a long curved transition from the ground.
// Both are this one shape: a foot line (straight or an arc of planRadius, curving round the riding side), and along it a
// cross-section that eases from (endDeg, endHeight) at the ends to (faceDeg, height) over rampLen: a curved foot (radius,
// tangent to the ground) and a straight face on to the top. Built of vertical planks (with gaps) on posts.
// The physics reads it exactly: Cast() (the ride in its tilted frame, BikeSim.Frame.cs) on a fine triangle grid of the surface with
// smooth normals, Height() (the height-field ride's view: the rideable foot, and the face where it isn't too steep).
//
// Frame: u = out from the foot line towards the riding side, y = up, a = along the foot line (0 .. length).
// Sim / Godot convention: right-handed, y up; at a = 0 the wall runs along (cos yaw, 0, -sin yaw) and the riding side is
// its left (out = (-sin yaw, 0, -cos yaw)).
using System;
using System.Collections.Generic;
using Runout.Sim;

namespace Runout.Levels
{
	public sealed class WallRide
	{
		public string id = "wallride";
		public double x0, z0, y0;        // the foot line's start (a = 0, u = 0), sim coordinates
		public double yaw;               // the direction the foot line starts off in (0 = +x)
		public double length = 12.0;     // m along the foot line
		public double height = 3.0;      // m: the face's top in the middle
		public double faceDeg = 80.0;    // the face's angle from the ground in the middle (90 = vertical)
		public double radius = 1.6;      // m: the curved foot (transition) from the ground
		public double planRadius = 0.0;  // m: the foot line's curve round the riding side (0 = straight)
		public double rampLen = 3.0;     // m at each end over which the face eases in from (endDeg, endHeight)
		public double endDeg = 25.0;     // the face's angle at the very ends
		public double endHeight = 0.35;  // m: its height at the very ends
		public double thick = 0.12;      // m: the planks + their rails (the top edge's width)
		public int surface = 1;          // what the tyres feel (1 = packed / plywood: trail grip)
		public double grade = 0.0;       // the foot line's rise per metre along it (a wall on a descending trail: < 0)
		// the wall as the extension of a dirt berm (drawing only: the ride reads the one smooth section either way):
		public double bermHeight = 0.0;  // m: the section is packed dirt up to here (a berm), planks above it (0 = all planks)
		public double bermShare = 0.5;   // ... but never more than this share of the section's height (the low ends)
		public double plankOver = 0.0;   // m: the most a plank sticks out past the ridden top (each plank its own, ragged tops)
		public double plankOverMin = 0.0;// m: the least

		/// the steepest part the height-field ride reads as ground (rad)
		public const double SLOPE_HF = 70.0 * Math.PI / 180.0;

		public WallRide() { }
		public WallRide(double x0, double z0, double yaw, double length = 12.0, double height = 3.0, double faceDeg = 80.0, double radius = 1.6)
		{
			this.x0 = x0; this.z0 = z0; this.yaw = yaw; this.length = length; this.height = height; this.faceDeg = faceDeg; this.radius = radius;
		}

		// ---- the base frame (at a = 0) ------------------------------------------------------------------------------
		public double DirX => Math.Cos(yaw);
		public double DirZ => -Math.Sin(yaw);
		public double OutX => -Math.Sin(yaw);
		public double OutZ => -Math.Cos(yaw);

		/// world -> the base frame (along a = 0's direction, out, up): for straight walls this is (a, u, y)
		public void ToLocal(double x, double y, double z, out double a, out double u, out double ly)
		{
			double dx = x - x0, dz = z - z0;
			a = dx * DirX + dz * DirZ;
			u = dx * OutX + dz * OutZ;
			ly = y - y0;
		}
		public void ToWorld(double a, double u, double ly, out double x, out double y, out double z)
		{
			x = x0 + DirX * a + OutX * u;
			z = z0 + DirZ * a + OutZ * u;
			y = y0 + ly;
		}
		public void DirToWorld(double da, double du, double dy, out double x, out double y, out double z)
		{
			x = DirX * da + OutX * du;
			z = DirZ * da + OutZ * du;
			y = dy;
		}

		// ---- the wall's own frame along its (maybe curved) foot line --------------------------------------------------
		bool Curved => planRadius > 1e-3;
		// a foot line of points (SetFoot: following a trail's edge), in the base frame (along, out) + arc length
		double[] _pa, _pu, _ps;
		bool Poly => _pa != null;

		/// the foot line as world points (sim x, z; the riding side is its left): x0, z0, yaw and length follow from it
		public void SetFoot(double[] wx, double[] wz)
		{
			x0 = wx[0]; z0 = wz[0];
			yaw = Math.Atan2(-(wz[1] - wz[0]), wx[1] - wx[0]);
			planRadius = 0.0;
			int n = wx.Length;
			_pa = new double[n]; _pu = new double[n]; _ps = new double[n];
			for (int i = 0; i < n; i++) { ToLocal(wx[i], 0, wz[i], out _pa[i], out _pu[i], out _); if (i > 0) _ps[i] = _ps[i - 1] + Math.Sqrt((_pa[i] - _pa[i - 1]) * (_pa[i] - _pa[i - 1]) + (_pu[i] - _pu[i - 1]) * (_pu[i] - _pu[i - 1])); }
			length = _ps[n - 1];
			_footSig = n + ":" + _pa[n - 1].ToString("R") + "," + _pu[n - 1].ToString("R");
		}
		string _footSig = "";
		void PTan(int i, out double ta, out double tu)
		{
			int a = Math.Max(0, i - 1), b = Math.Min(_pa.Length - 1, i + 1);
			ta = _pa[b] - _pa[a]; tu = _pu[b] - _pu[a];
			double l = Math.Sqrt(ta * ta + tu * tu); ta /= l; tu /= l;
		}

		/// the foot line's point at a, in the base frame (along, out)
		void Foot(double a, out double fa, out double fu, out double ta, out double tu, out double na, out double nu)
		{
			if (Poly)
			{
				int n = _pa.Length, k = 0;
				if (a >= _ps[n - 1]) k = n - 2;
				else if (a > 0) { int lo = 0, hi = n - 1; while (hi - lo > 1) { int m = (lo + hi) >> 1; if (_ps[m] <= a) lo = m; else hi = m; } k = lo; }
				double t = (a - _ps[k]) / Math.Max(1e-9, _ps[k + 1] - _ps[k]);
				fa = _pa[k] + (_pa[k + 1] - _pa[k]) * t; fu = _pu[k] + (_pu[k + 1] - _pu[k]) * t;
				PTan(k, out double aa, out double au); PTan(k + 1, out double ba, out double bu);
				double tt = Clamp01(t);
				ta = aa + (ba - aa) * tt; tu = au + (bu - au) * tt;
				double l = Math.Sqrt(ta * ta + tu * tu); ta /= l; tu /= l;
				na = -tu; nu = ta;
				return;
			}
			if (!Curved) { fa = a; fu = 0; ta = 1; tu = 0; na = 0; nu = 1; return; }
			double p = a / planRadius;
			fa = planRadius * Math.Sin(p); fu = planRadius * (1.0 - Math.Cos(p));
			ta = Math.Cos(p); tu = Math.Sin(p);       // (the line's direction)
			na = -Math.Sin(p); nu = Math.Cos(p);      // (out: towards the riding side, the curve's centre)
		}
		/// world (x, z) -> (a, u) in the wall's own frame
		public void Frame(double x, double z, out double a, out double u)
		{
			ToLocal(x, 0, z, out double la, out double lu, out _);
			if (Poly)
			{
				int n = _pa.Length, best = 0; double bd = double.MaxValue, bt = 0;
				for (int i = 0; i + 1 < n; i++)
				{
					double sa = _pa[i + 1] - _pa[i], su = _pu[i + 1] - _pu[i], l2 = sa * sa + su * su;
					double t = ((la - _pa[i]) * sa + (lu - _pu[i]) * su) / l2;
					double tc = t < 0 ? (i == 0 ? t : 0) : (t > 1 ? (i == n - 2 ? t : 1) : t);
					double qa = _pa[i] + sa * tc - la, qu = _pu[i] + su * tc - lu, d = qa * qa + qu * qu;
					if (d < bd) { bd = d; best = i; bt = tc; }
				}
				a = _ps[best] + (_ps[best + 1] - _ps[best]) * bt;
				Foot(Math.Max(0, Math.Min(length, a)), out double fa, out double fu, out double ta, out double tu, out double na, out double nu);
				double ex = a < 0 ? a : (a > length ? a - length : 0);
				fa += ta * ex; fu += tu * ex;
				u = (la - fa) * na + (lu - fu) * nu;
				return;
			}
			if (!Curved) { a = la; u = lu; return; }
			double cx = la, cy = lu - planRadius;     // from the centre (0, planRadius)
			double p = Math.Atan2(cx, -cy);
			a = p * planRadius;
			u = planRadius - Math.Sqrt(cx * cx + cy * cy);
		}
		/// (a, u, y) in the wall's frame -> world
		public void At(double a, double u, double y, out double x, out double wy, out double z)
		{
			Foot(a, out double fa, out double fu, out _, out _, out double na, out double nu);
			ToWorld(fa + na * u, fu + nu * u, y + grade * a, out x, out wy, out z);
		}
		/// the out direction (towards the riding side) at a, world
		public void OutAt(double a, out double x, out double z)
		{
			Foot(a, out _, out _, out _, out _, out double na, out double nu);
			DirToWorld(na, nu, 0, out x, out _, out z);
		}
		/// the foot line's direction at a, world
		public void DirAt(double a, out double x, out double z)
		{
			Foot(a, out _, out _, out double ta, out double tu, out _, out _);
			DirToWorld(ta, tu, 0, out x, out _, out z);
		}

		// ---- the cross-section at a ---------------------------------------------------------------------------------
		double Ramp(double a)
		{
			double r = Math.Max(1e-3, rampLen);
			double k0 = Clamp01(a / r), k1 = Clamp01((length - a) / r);
			return Smooth(k0) * Smooth(k1);
		}
		static double Clamp01(double v) => v < 0 ? 0 : (v > 1 ? 1 : v);
		static double Smooth(double k) => k * k * (3 - 2 * k);
		public double AngleAt(double a) => (endDeg + (faceDeg - endDeg) * Ramp(a)) * Math.PI / 180.0;
		public double HeightAt(double a) => endHeight + (height - endHeight) * Ramp(a);

		/// the section's points from the ground up: (u, y, normal u, normal y); the foot's arc then the face
		void Section(double a, List<double[]> o, int arcN = 8, int faceN = 6)
		{
			o.Clear();
			double th = AngleAt(a), h = HeightAt(a), R = radius;
			double tTop = R > 1e-6 && h < R - R * Math.Cos(th) ? Math.Acos(Math.Max(-1.0, 1.0 - h / R)) : th;
			for (int i = 0; i <= arcN; i++)
			{
				double t = tTop * i / arcN;
				o.Add(new[] { R - R * Math.Sin(t), R - R * Math.Cos(t), Math.Sin(t), Math.Cos(t) });
			}
			double u1 = R - R * Math.Sin(tTop), y1 = R - R * Math.Cos(tTop);
			if (h > y1 + 1e-3)
				for (int i = 1; i <= faceN; i++)
				{
					double y = y1 + (h - y1) * i / faceN;
					o.Add(new[] { u1 - (y - y1) / Math.Tan(th), y, Math.Sin(th), Math.Cos(th) });
				}
		}

		/// the surface's height in the height-field ride's view (NaN = not here): the foot and any face no steeper than
		/// SLOPE_HF as ground, the steep part held at its SLOPE_HF height (no ledge), the top edge over the planks
		public double Height(double x, double z)
		{
			Frame(x, z, out double a, out double u);
			double R = radius;
			if (a < 0.0 || a > length || u > R) return double.NaN;
			double th = AngleAt(a), h = HeightAt(a), y0 = this.y0 + grade * a;
			double tc = Math.Min(th, SLOPE_HF);
			double u1 = R - R * Math.Sin(th), y1 = R - R * Math.Cos(th);
			double uTop = h > y1 ? u1 - (h - y1) / Math.Tan(th) : R - Math.Sqrt(Math.Max(0, R * R - (R - h) * (R - h)));
			if (u < uTop - thick) return double.NaN;          // (behind the wall)
			if (u <= uTop) return y0 + h;                      // (the top edge)
			double uc = R - R * Math.Sin(tc);
			if (u >= uc)                                       // the foot's arc
			{
				double du = u - R;
				return y0 + Math.Min(h, R - Math.Sqrt(Math.Max(0.0, R * R - du * du)));
			}
			if (th <= SLOPE_HF + 1e-6) return y0 + Math.Min(h, y1 + (u1 - u) * Math.Tan(th));   // a rideable face
			return y0 + R - R * Math.Cos(tc);                  // the steep face: held at its SLOPE_HF height
		}

		/// a cheap footprint test (m of margin)
		public bool Near(double x, double z, double margin)
		{
			Frame(x, z, out double a, out double u);
			return a > -margin && a < length + margin && u > -height - margin && u < radius + margin;
		}

		// ---- the surface as a fine triangle grid (the physics' cast; built once, again if the numbers change) ---------
		int _na, _ns;
		double[] _px, _py, _pz, _nx, _ny, _nz;               // grid points + smooth normals, [i * _ns + j]
		double[] _cbMinX, _cbMaxX, _cbMinY, _cbMaxY, _cbMinZ, _cbMaxZ;   // each column's bounds
		string _sig;

		string Sig() => $"{_footSig},{x0},{z0},{y0},{grade},{yaw},{length},{height},{faceDeg},{radius},{planRadius},{rampLen},{endDeg},{endHeight}";

		void Build()
		{
			string s = Sig();
			if (s == _sig) return;
			_sig = s;
			_na = Math.Max(8, (int)Math.Ceiling(length / 0.2)) + 1;
			var sec = new List<double[]>();
			Section(length * 0.5, sec);
			_ns = sec.Count;
			int n = _na * _ns;
			_px = new double[n]; _py = new double[n]; _pz = new double[n]; _nx = new double[n]; _ny = new double[n]; _nz = new double[n];
			for (int i = 0; i < _na; i++)
			{
				double a = length * i / (_na - 1);
				Section(a, sec);
				Foot(a, out _, out _, out _, out _, out double na, out double nu);
				for (int j = 0; j < _ns; j++)
				{
					var q = sec[Math.Min(j, sec.Count - 1)];
					At(a, q[0], q[1], out double x, out double y, out double z);
					int k = i * _ns + j;
					_px[k] = x; _py[k] = y; _pz[k] = z;
				}
			}
			// smooth normals from the grid (out of the solid: towards the riding side / up)
			for (int i = 0; i < _na; i++)
				for (int j = 0; j < _ns; j++)
				{
					int i0 = Math.Max(0, i - 1), i1 = Math.Min(_na - 1, i + 1), j0 = Math.Max(0, j - 1), j1 = Math.Min(_ns - 1, j + 1);
					double ax = _px[i1 * _ns + j] - _px[i0 * _ns + j], ay = _py[i1 * _ns + j] - _py[i0 * _ns + j], az = _pz[i1 * _ns + j] - _pz[i0 * _ns + j];
					double bx = _px[i * _ns + j1] - _px[i * _ns + j0], by = _py[i * _ns + j1] - _py[i * _ns + j0], bz = _pz[i * _ns + j1] - _pz[i * _ns + j0];
					// up the section x along the wall (a then s): with along = +a and up-the-section, this points out of the solid
					double cx = by * az - bz * ay, cy = bz * ax - bx * az, cz = bx * ay - by * ax;
					double l = Math.Sqrt(cx * cx + cy * cy + cz * cz);
					int k = i * _ns + j;
					if (l > 1e-9) { _nx[k] = cx / l; _ny[k] = cy / l; _nz[k] = cz / l; } else { _nx[k] = 0; _ny[k] = 1; _nz[k] = 0; }
				}
			// orient: the first column's foot normal must point up (out of the solid)
			if (_ny[0] < 0) for (int k = 0; k < n; k++) { _nx[k] = -_nx[k]; _ny[k] = -_ny[k]; _nz[k] = -_nz[k]; }
			_cbMinX = new double[_na - 1]; _cbMaxX = new double[_na - 1]; _cbMinY = new double[_na - 1]; _cbMaxY = new double[_na - 1]; _cbMinZ = new double[_na - 1]; _cbMaxZ = new double[_na - 1];
			for (int i = 0; i + 1 < _na; i++)
			{
				double mnx = 1e9, mxx = -1e9, mny = 1e9, mxy = -1e9, mnz = 1e9, mxz = -1e9;
				for (int ii = i; ii <= i + 1; ii++)
					for (int j = 0; j < _ns; j++)
					{
						int k = ii * _ns + j;
						mnx = Math.Min(mnx, _px[k]); mxx = Math.Max(mxx, _px[k]); mny = Math.Min(mny, _py[k]); mxy = Math.Max(mxy, _py[k]); mnz = Math.Min(mnz, _pz[k]); mxz = Math.Max(mxz, _pz[k]);
					}
				_cbMinX[i] = mnx - 0.01; _cbMaxX[i] = mxx + 0.01; _cbMinY[i] = mny - 0.01; _cbMaxY[i] = mxy + 0.01; _cbMinZ[i] = mnz - 0.01; _cbMaxZ[i] = mxz + 0.01;
			}
		}

		/// the first riding surface a ray from the air meets (hits from behind it are ignored): point + smooth normal
		public RayHit Cast(double ox, double oy, double oz, double dx, double dy, double dz, double max)
		{
			Build();
			double bt = max; int bk = -1; double bu = 0, bv = 0; int btri = 0;
			double ex = ox + dx * max, ey = oy + dy * max, ez = oz + dz * max;
			double rminX = Math.Min(ox, ex), rmaxX = Math.Max(ox, ex), rminY = Math.Min(oy, ey), rmaxY = Math.Max(oy, ey), rminZ = Math.Min(oz, ez), rmaxZ = Math.Max(oz, ez);
			for (int i = 0; i + 1 < _na; i++)
			{
				if (rmaxX < _cbMinX[i] || rminX > _cbMaxX[i] || rmaxY < _cbMinY[i] || rminY > _cbMaxY[i] || rmaxZ < _cbMinZ[i] || rminZ > _cbMaxZ[i]) continue;
				for (int j = 0; j + 1 < _ns; j++)
				{
					int k00 = i * _ns + j, k10 = (i + 1) * _ns + j, k01 = i * _ns + j + 1, k11 = (i + 1) * _ns + j + 1;
					for (int tr = 0; tr < 2; tr++)
					{
						int a0 = k00, a1 = tr == 0 ? k10 : k11, a2 = tr == 0 ? k11 : k01;
						if (!Tri(ox, oy, oz, dx, dy, dz, a0, a1, a2, out double t, out double uu, out double vv)) continue;
						if (t < 0.0 || t >= bt) continue;
						// from the air only: against the smooth normal there
						double nx = _nx[a0] * (1 - uu - vv) + _nx[a1] * uu + _nx[a2] * vv, ny = _ny[a0] * (1 - uu - vv) + _ny[a1] * uu + _ny[a2] * vv, nz = _nz[a0] * (1 - uu - vv) + _nz[a1] * uu + _nz[a2] * vv;
						if (nx * dx + ny * dy + nz * dz >= 0.0) continue;
						bt = t; bk = a0; btri = (a1 << 16) ^ a2; bu = uu; bv = vv;
						_lastA1 = a1; _lastA2 = a2;
					}
				}
			}
			if (bk < 0) return new RayHit { hit = false };
			int b1 = _lastA1, b2 = _lastA2;
			double w0 = 1 - bu - bv;
			double fx = _nx[bk] * w0 + _nx[b1] * bu + _nx[b2] * bv, fy = _ny[bk] * w0 + _ny[b1] * bu + _ny[b2] * bv, fz = _nz[bk] * w0 + _nz[b1] * bu + _nz[b2] * bv;
			double fl = Math.Sqrt(fx * fx + fy * fy + fz * fz);
			return new RayHit
			{
				hit = true,
				point = new V3(ox + dx * bt, oy + dy * bt, oz + dz * bt),
				normal = new V3(fx / fl, fy / fl, fz / fl),
				surface = surface,
				distance = bt,
			};
		}
		int _lastA1, _lastA2;

		bool Tri(double ox, double oy, double oz, double dx, double dy, double dz, int a0, int a1, int a2, out double t, out double u, out double v)
		{
			t = u = v = 0;
			double e1x = _px[a1] - _px[a0], e1y = _py[a1] - _py[a0], e1z = _pz[a1] - _pz[a0];
			double e2x = _px[a2] - _px[a0], e2y = _py[a2] - _py[a0], e2z = _pz[a2] - _pz[a0];
			double px = dy * e2z - dz * e2y, py = dz * e2x - dx * e2z, pz = dx * e2y - dy * e2x;
			double det = e1x * px + e1y * py + e1z * pz;
			if (Math.Abs(det) < 1e-12) return false;
			double inv = 1.0 / det;
			double sx = ox - _px[a0], sy = oy - _py[a0], sz = oz - _pz[a0];
			u = (sx * px + sy * py + sz * pz) * inv;
			if (u < -1e-9 || u > 1 + 1e-9) return false;
			double qx = sy * e1z - sz * e1y, qy = sz * e1x - sx * e1z, qz = sx * e1y - sy * e1x;
			v = (dx * qx + dy * qy + dz * qz) * inv;
			if (v < -1e-9 || u + v > 1 + 1e-9) return false;
			t = (e2x * qx + e2y * qy + e2z * qz) * inv;
			return true;
		}

		// ---- drawing: planks with gaps, the top rail, posts and braces behind (sim coordinates) ------------------------
		public void Mesh(List<V3> verts, List<V3> norms, List<int> tris, int arcSegs = 12)
		{
			const double PLANK = 0.14, GAP = 0.025, DEPTH = 0.035;
			var sa = new List<double[]>(); var sb = new List<double[]>();
			int nPl = Math.Max(1, (int)Math.Floor(length / (PLANK + GAP)));
			double pitch = length / nPl;
			for (int p = 0; p < nPl; p++)
			{
				double a0 = p * pitch + GAP * 0.5, a1 = (p + 1) * pitch - GAP * 0.5;
				Section(a0, sa, arcSegs, 6); Section(a1, sb, arcSegs, 6);
				double over = plankOverMin + (plankOver - plankOverMin) * Hash01(p);
				PlankPart(sa, BermAt(a0) - PLANK_BURY, over); PlankPart(sb, BermAt(a1) - PLANK_BURY, over);
				int m = Math.Min(sa.Count, sb.Count);
				if (m < 2) continue;
				// the plank's face (the riding surface) and its back (DEPTH behind), sides along both long edges
				int c = verts.Count;
				for (int j = 0; j < m; j++)
				{
					foreach (var (sec, a) in new[] { (sa, a0), (sb, a1) })
					{
						var q = sec[j];
						At(a, q[0], q[1], out double x, out double y, out double z);
						Foot(a, out _, out _, out _, out _, out double na, out double nu);
						DirToWorld(na * q[2], nu * q[2], q[3], out double nx, out double ny, out double nz);
						verts.Add(new V3(x, y, z)); norms.Add(new V3(nx, ny, nz));
						verts.Add(new V3(x - nx * DEPTH, y - ny * DEPTH, z - nz * DEPTH)); norms.Add(new V3(-nx, -ny, -nz));
					}
				}
				// vertex layout per j: [front a0, back a0, front a1, back a1]
				for (int j = 0; j + 1 < m; j++)
				{
					int f0 = c + j * 4, f1 = c + (j + 1) * 4;
					// front (seen from the riding side)
					tris.Add(f0); tris.Add(f1); tris.Add(f0 + 2);
					tris.Add(f0 + 2); tris.Add(f1); tris.Add(f1 + 2);
					// back
					tris.Add(f0 + 1); tris.Add(f0 + 3); tris.Add(f1 + 1);
					tris.Add(f0 + 3); tris.Add(f1 + 3); tris.Add(f1 + 1);
				}
				// the long edges (a0 side, a1 side): own vertices with sideways normals
				for (int side = 0; side < 2; side++)
				{
					var sec = side == 0 ? sa : sb; double a = side == 0 ? a0 : a1;
					DirAt(a, out double tx, out double tz);
					double sgn = side == 0 ? -1.0 : 1.0;
					int e = verts.Count;
					for (int j = 0; j < m; j++)
					{
						var q = sec[j];
						At(a, q[0], q[1], out double x, out double y, out double z);
						Foot(a, out _, out _, out _, out _, out double na, out double nu);
						DirToWorld(na * q[2], nu * q[2], q[3], out double nx, out double ny, out double nz);
						verts.Add(new V3(x, y, z)); norms.Add(new V3(tx * sgn, 0, tz * sgn));
						verts.Add(new V3(x - nx * DEPTH, y - ny * DEPTH, z - nz * DEPTH)); norms.Add(new V3(tx * sgn, 0, tz * sgn));
					}
					for (int j = 0; j + 1 < m; j++)
					{
						int g0 = e + j * 2, g1 = e + (j + 1) * 2;
						if (side == 0) { tris.Add(g0); tris.Add(g0 + 1); tris.Add(g1); tris.Add(g1); tris.Add(g0 + 1); tris.Add(g1 + 1); }
						else { tris.Add(g0); tris.Add(g1); tris.Add(g0 + 1); tris.Add(g1); tris.Add(g1 + 1); tris.Add(g0 + 1); }
					}
				}
			}
			// posts behind the face (every ~1.2 m) from the ground up to the face's top, + a back brace down to the ground
			int nPost = Math.Max(2, (int)Math.Round(length / 1.2) + 1);
			for (int p = 0; p < nPost; p++)
			{
				double a = length * p / (nPost - 1);
				a = Math.Min(length - 0.05, Math.Max(0.05, a));
				double th = AngleAt(a), h = HeightAt(a), R = radius;
				if (h < 0.5) continue;
				double u1 = R - R * Math.Sin(th), y1 = R - R * Math.Cos(th);
				double uTop = h > y1 ? u1 - (h - y1) / Math.Tan(th) : u1;
				double ub = uTop - DEPTH - 0.06;                 // (just behind the planks at the top)
				Box(verts, norms, tris, a, ub, 0.0, ub, h - 0.02, 0.09, 0.09);               // the upright
				Box(verts, norms, tris, a, ub, h * 0.85, ub - h * 0.55, 0.0, 0.07, 0.09);   // the brace
			}
		}

		const double PLANK_BURY = 0.12;   // m: how far a plank runs down into the dirt berm
		/// the dirt berm's top at a (0 = none)
		public double BermAt(double a) => bermHeight <= 0 ? 0.0 : Math.Min(bermHeight, HeightAt(a) * bermShare);
		static double Hash01(int i)
		{
			uint h = (uint)i * 2654435761u; h ^= h >> 15; h *= 2246822519u; h ^= h >> 13;
			return (h & 0xffffff) / 16777216.0;
		}
		/// cut a section's points to those above y0 (the first one moved onto y0), then run the top on by `over` along the face
		static void PlankPart(List<double[]> sec, double yCut, double over)
		{
			if (sec.Count < 2) return;
			if (yCut > 0.0)
			{
				int i = 1;
				while (i < sec.Count && sec[i][1] <= yCut) i++;
				if (i >= sec.Count) { sec.Clear(); return; }
				var p0 = sec[i - 1]; var p1 = sec[i];
				double t = (yCut - p0[1]) / Math.Max(1e-9, p1[1] - p0[1]);
				var c = new double[4];
				for (int k = 0; k < 4; k++) c[k] = p0[k] + (p1[k] - p0[k]) * t;
				sec.RemoveRange(0, i);
				sec.Insert(0, c);
			}
			if (over > 1e-3)
			{
				var q = sec[sec.Count - 1];
				double tu = -q[3], ty = q[2];        // (up the section: square to the normal)
				sec.Add(new[] { q[0] + tu * over, q[1] + ty * over, q[2], q[3] });
			}
		}

		/// the dirt berm the planks stand on: its ridden face (the same section as the physics, up to BermAt) and a back
		/// slope behind the planks down to the ground; normals are left to the caller (sim coordinates)
		public void DirtMesh(List<V3> verts, List<int> tris, int arcSegs = 16)
		{
			if (bermHeight <= 0) return;
			const double STEP = 0.25;
			int na = Math.Max(2, (int)Math.Ceiling(length / STEP) + 1);
			var sec = new List<double[]>();
			const int NF = 10, NB = 5;                  // points up the face, down the back
			for (int i = 0; i < na; i++)
			{
				double a = length * i / (na - 1);
				double yb = BermAt(a);
				Section(a, sec, arcSegs, 6);
				// the face's u at height y (the section is monotonic: u falls as y rises)
				double UAt(double y)
				{
					for (int k = 1; k < sec.Count; k++)
						if (sec[k][1] >= y) { var p0 = sec[k - 1]; var p1 = sec[k]; double t = (y - p0[1]) / Math.Max(1e-9, p1[1] - p0[1]); return p0[0] + (p1[0] - p0[0]) * t; }
					return sec[sec.Count - 1][0];
				}
				double uTop = UAt(yb);
				double back = 0.35 + 1.6 * yb;             // the back slope's run (~ 30 deg, rounded over the top)
				for (int k = 0; k < NF; k++)
				{
					double y = yb * k / (NF - 1);
					At(a, UAt(y), y, out double x, out double wy, out double z);
					verts.Add(new V3(x, wy, z));
				}
				for (int k = 1; k <= NB; k++)
				{
					double t = (double)k / NB;
					double u = uTop - 0.12 - back * t;    // (from just behind the planks)
					double y = yb * (1.0 - t * t * (3 - 2 * t)) ;
					At(a, u, y, out double x, out double wy, out double z);
					verts.Add(new V3(x, wy, z));
				}
			}
			int ns = NF + NB;
			int c0 = verts.Count - na * ns;
			for (int i = 0; i + 1 < na; i++)
				for (int j = 0; j + 1 < ns; j++)
				{
					int k00 = c0 + i * ns + j, k10 = k00 + ns, k01 = k00 + 1, k11 = k10 + 1;
					tris.Add(k00); tris.Add(k10); tris.Add(k01);
					tris.Add(k01); tris.Add(k10); tris.Add(k11);
				}
		}

		/// a beam of w x d (across x along the wall) between two section points (u, y) at a
		void Box(List<V3> verts, List<V3> norms, List<int> tris, double a, double ua, double ya, double ub, double yb, double w, double d)
		{
			// the beam's axis in the section plane, its width along the wall
			double du = ub - ua, dy = yb - ya, l = Math.Sqrt(du * du + dy * dy);
			if (l < 1e-6) return;
			double pu = -dy / l * d * 0.5, py = du / l * d * 0.5;   // (square to the axis in the section)
			DirAt(a, out double tx, out double tz);
			double hw = w * 0.5;
			var c = new (double u, double y, double s)[] { (ua + pu, ya + py, -hw), (ua - pu, ya - py, -hw), (ua - pu, ya - py, hw), (ua + pu, ya + py, hw),
				(ub + pu, yb + py, -hw), (ub - pu, yb - py, -hw), (ub - pu, yb - py, hw), (ub + pu, yb + py, hw) };
			var P = new V3[8];
			for (int i = 0; i < 8; i++)
			{
				At(a, c[i].u, c[i].y, out double x, out double y, out double z);
				P[i] = new V3(x + tx * c[i].s, y, z + tz * c[i].s);
			}
			int[][] faces = { new[] { 0, 1, 2, 3 }, new[] { 4, 7, 6, 5 }, new[] { 0, 4, 5, 1 }, new[] { 1, 5, 6, 2 }, new[] { 2, 6, 7, 3 }, new[] { 3, 7, 4, 0 } };
			foreach (var f in faces)
			{
				V3 p0 = P[f[0]], p1 = P[f[1]], p2 = P[f[2]];
				double ax = p1.x - p0.x, ay = p1.y - p0.y, az = p1.z - p0.z, bx = p2.x - p0.x, by = p2.y - p0.y, bz = p2.z - p0.z;
				double nx = ay * bz - az * by, ny = az * bx - ax * bz, nz = ax * by - ay * bx, nl = Math.Sqrt(nx * nx + ny * ny + nz * nz);
				if (nl < 1e-12) continue;
				int cc = verts.Count;
				for (int k = 0; k < 4; k++) { verts.Add(P[f[k]]); norms.Add(new V3(nx / nl, ny / nl, nz / nl)); }
				tris.Add(cc); tris.Add(cc + 1); tris.Add(cc + 2); tris.Add(cc); tris.Add(cc + 2); tris.Add(cc + 3);
			}
		}
	}
}
