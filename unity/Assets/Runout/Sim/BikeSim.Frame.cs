// One ride for every angle (2026-11-29, user: "a smart transition based on angles, no matter what", "why different systems").
//
// The ride (BikeSim.cs) reads the ground as one height per spot, with gravity straight down its y. That covers berms and
// steep ground, but not a wallride's 80-90 deg face: a height map can't carry it (the tyre contact turns sideways, the
// face reads as a cliff). So on a surface steeper than FR_FROM the same ride runs in a frame tilted towards the surface:
//   - the frame's up leans from the sky towards the surface's normal by tilt = steepness - FR_FROM (eased), about the bike
//     (the pivot is where the bike is, so its own position doesn't move); the surface reads in it as a bank of at most
//     ~FR_FROM, which the height-field ride rides well;
//   - the ground is read through FrameGround: heights along the frame's up, by casting into the world (the wallride
//     pieces' exact surfaces via IGround.cast, the land by marching its height field);
//   - gravity is turned into the frame: its share along the frame's up drives the springs (_fr_gy), and the frame's own
//     tilt is added wherever the ride weighs the ground against gravity: the slope along the travel (_fr_df) and the bank
//     across it (_fr_dl): climbing, camber pull, the grip the turn needs, how far the rider leans, falling in;
//   - the state is turned into the frame before the step and back after it; the game always sees world numbers.
// On ground under FR_FROM the frame is level and nothing is turned: the ride is the same, bit for bit (the Godot
// reference traces). In the air the frame is always level (the flight is the world's). BMX_OLD_FRAME=1 = never tilted.
using System;
using System.Collections.Generic;
using static Runout.Sim.Gd;

namespace Runout.Sim
{
	public partial class BikeSim
	{
		const double FR_FROM = 45.0 * Math.PI / 180.0;   // a surface steeper than this tilts the frame (by the rest)
		const double FR_RATE = 5.0;                       // rad/s: how fast the frame follows the surface
		static readonly bool _OLD_FRAME = Env.raw("BMX_OLD_FRAME") != "";

		/// the frame is tilted this step (the ride is reading the ground through FrameGround)
		public bool frame_on;
		/// how far the frame is tilted from level (rad; 0 on ordinary ground)
		public double frame_tilt;
		double _fr_ax = 1.0, _fr_az = 0.0;               // the horizontal way the frame tilts (towards the surface's normal)
		double _fr_dl = 0.0, _fr_df = 0.0, _fr_gy = G;    // the frame's tilt across / along the travel, gravity along its up
		readonly double[] _fm = new double[9];            // world -> frame rotation (row-major)
		double _fpx, _fpy, _fpz;                          // the pivot (the bike at the step's start, world)
		FrameGround _frg;

		IGround _terrain => frame_on ? _frg : host.terrain;

		void _frame_step(double dt, RideInput inp)
		{
			double want = 0.0;
			if (!_OLD_FRAME && !air)
			{
				_surface_normal(out double nx, out double ny, out double nz);
				double st = Math.Acos(clampf(ny, -1.0, 1.0));
				if (st > FR_FROM)
				{
					want = st - FR_FROM;
					double hl = Math.Sqrt(nx * nx + nz * nz);
					if (hl > 1e-6) { _fr_ax = nx / hl; _fr_az = nz / hl; }
				}
			}
			frame_tilt = air ? 0.0 : move_toward(frame_tilt, want, FR_RATE * dt);
			if (frame_tilt < 1e-4)
			{
				frame_tilt = 0.0;
				_fr_dl = 0.0; _fr_df = 0.0; _fr_gy = G;
				_fr_vok = false;
				_ride_step(dt, inp);
				return;
			}
			// the frame: its up = the sky leaned by frame_tilt towards (_fr_ax, 0, _fr_az); the rotation taking that up back
			// to (0, 1, 0) is world -> frame (about the horizontal axis k = up_f x sky)
			double sa = Math.Sin(frame_tilt), ca = Math.Cos(frame_tilt);
			double ex = _fr_ax * sa, ey = ca, ez = _fr_az * sa;
			// k = e x (0,1,0) = (-ez, 0, ex) / |..| ; rotate by +frame_tilt about k takes e to the sky
			double kx = -_fr_az, kz = _fr_ax;
			_rot(kx, 0.0, kz, frame_tilt, _fm);
			_fpx = x; _fpy = y; _fpz = z;
			if (_frg == null) _frg = new FrameGround(this);
			_frg.inner = host.terrain;
			_fr_gy = G * ca;
			// world state -> frame
			_to_frame(true);
			frame_on = true;
			// the ground's pitch in the frame (the ride's speed is along its ground)
			_frame_gpitch();
			// the frame-level ground's own tilt against gravity, along / across the travel (as _bank_at / _g_pitch read it)
			double hw = _world_heading;
			double fx = Math.Cos(hw), fz = -Math.Sin(hw);
			double w = 0.5, lx = fz * w, lz = -fx * w;
			_fr_dl = Math.Atan((ex * lx + ez * lz) / (ey * w));
			_fr_df = Math.Atan(-(ex * fx + ez * fz) / ey);
			try { _ride_step(dt, inp); }
			finally
			{
				frame_on = false;
				_to_frame(false);
			}
		}

		double _world_heading;
		double _fr_vsign = 1.0;

		/// the surface's normal under the bike (world): a wallride piece's exact surface, else the land's slope
		void _surface_normal(out double nx, out double ny, out double nz)
		{
			IGround t = host.terrain;
			// (while tilted: along the frame's own down from just off the surface: straight down onto a near-vertical face is
			// ill-conditioned and near its top edge it hit the edge's flat)
			double ux = 0.0, uy = 1.0, uz = 0.0;
			if (frame_tilt > 0.0) { double sa = Math.Sin(frame_tilt); ux = _fr_ax * sa; uy = Math.Cos(frame_tilt); uz = _fr_az * sa; }
			var h = t.cast(new V3(x + ux * 1.2, y + uy * 1.2, z + uz * 1.2), new V3(-ux, -uy, -uz), 2.4);
			if (h.hit) { nx = h.normal.x; ny = h.normal.y; nz = h.normal.z; return; }
			double d = 0.25;
			double gx = (t.height(x + d, z) - t.height(x - d, z)) / (2 * d), gz = (t.height(x, z + d) - t.height(x, z - d)) / (2 * d);
			double l = Math.Sqrt(gx * gx + 1.0 + gz * gz);
			nx = -gx / l; ny = 1.0 / l; nz = -gz / l;
		}

		/// the ride's state into the frame (toF) or back into the world
		void _to_frame(bool toF)
		{
			double[] m = _fm;
			// position about the pivot
			_xf(toF, x, y, z, out double px, out double py, out double pz);
			// y_draw (the drawn height, under the same x, z)
			_xf(toF, x, y_draw, z, out _, out double pyd, out _);
			double dy = py - y;
			// velocity: horizontal along the travel + vy (into the frame: the world vector this ride last handed back, if the
			// game hasn't changed the speed since: rebuilt from a steep world pitch it blew up)
			double c = is_nan(course) ? heading : course;
			double vx, vyy, vz;
			if (toF && _fr_vok && v == _fr_vout && vy == _fr_vyout) { vx = _fr_vwx; vyy = _fr_vwy; vz = _fr_vwz; }
			else
			{
				double vh = air ? v : v * Math.Cos(_g_pitch);
				vx = Math.Cos(c) * vh; vyy = vy; vz = -Math.Sin(c) * vh;
			}
			_vxf(toF, vx, vyy, vz, out double wx, out double wy, out double wz);
			// the bike's orientation (and the drawn one)
			_orient(toF, heading, pitch, lean, out double h2, out double p2, out double l2);
			_orient(toF, heading, pitch_draw, bike_lean, out _, out double pd2, out double bl2);
			if (toF) _world_heading = heading;
			if (v != 0.0) _fr_vsign = Math.Sign(v);
			x = px; y = py; z = pz;
			y_draw = pyd;
			if (!is_nan(body_y)) body_y += dy;
			heading = h2; pitch = p2; lean = l2;
			pitch_draw = pd2; bike_lean = bl2;
			double hh = Math.Sqrt(wx * wx + wz * wz);
			if (hh > 0.3) course = Math.Atan2(-wz, wx);
			else if (!is_nan(course)) { _vxf(toF, Math.Cos(c), 0.0, -Math.Sin(c), out double cx, out _, out double cz); course = Math.Atan2(-cz, cx); }
			body_v += wy - vy;
			vy = wy;
			if (toF)
			{
				v = _fr_vsign * hh;   // (horizontal: _frame_gpitch reads it along this frame's ground)
				_g_pitch = 0.0;
				return;
			}
			// back in the world: the true vector kept for the next step; the game's numbers: in the air horizontal speed +
			// vy (the flight is the world's), on the wall the speed itself
			_world_gpitch();
			_fr_vwx = wx; _fr_vwy = wy; _fr_vwz = wz;
			double sp = Math.Sqrt(wx * wx + wy * wy + wz * wz);
			v = _fr_vsign * (air ? hh : (Math.Cos(_g_pitch) > 0.2 ? hh / Math.Cos(_g_pitch) : sp));
			_fr_vout = v; _fr_vyout = vy; _fr_vok = !air;
		}
		bool _fr_vok; double _fr_vout, _fr_vyout, _fr_vwx, _fr_vwy, _fr_vwz;

		/// the ground's pitch under the wheels in the frame (as the ride reads it) and the speed along it
		void _frame_gpitch()
		{
			double fx = Math.Cos(heading), fz = -Math.Sin(heading);
			double hf = _frg.height(x + fx * (L - BB_REAR), z + fz * (L - BB_REAR)), hr = _frg.height(x - fx * BB_REAR, z - fz * BB_REAR);
			double gp = Math.Atan2(hf - hr, L);
			if (!is_nan(gp))
			{
				// the speed (set from the world's ground pitch) re-read along this frame's ground
				double vh = Math.Abs(v);   // (v as _to_frame left it: the horizontal speed)
				_g_pitch = gp;
				v = _fr_vsign * vh / Math.Max(0.2, Math.Cos(gp));
			}
		}

		void _world_gpitch()
		{
			IGround t = host.terrain;
			double fx = Math.Cos(heading), fz = -Math.Sin(heading);
			double hf = t.height(x + fx * (L - BB_REAR), z + fz * (L - BB_REAR)), hr = t.height(x - fx * BB_REAR, z - fz * BB_REAR);
			double gp = Math.Atan2(hf - hr, L);
			if (!is_nan(gp) && Math.Abs(gp) < 1.2) _g_pitch = gp;
		}

		// ---- maths --------------------------------------------------------------------------------------------------
		/// a rotation matrix (row-major) by `a` about the unit axis (ux, uy, uz)
		static void _rot(double ux, double uy, double uz, double a, double[] m)
		{
			double l = Math.Sqrt(ux * ux + uy * uy + uz * uz); ux /= l; uy /= l; uz /= l;
			double c = Math.Cos(a), s = Math.Sin(a), t = 1 - c;
			m[0] = t * ux * ux + c; m[1] = t * ux * uy - s * uz; m[2] = t * ux * uz + s * uy;
			m[3] = t * ux * uy + s * uz; m[4] = t * uy * uy + c; m[5] = t * uy * uz - s * ux;
			m[6] = t * ux * uz - s * uy; m[7] = t * uy * uz + s * ux; m[8] = t * uz * uz + c;
		}

		/// a direction world -> frame (toF) or back (the transpose)
		void _vxf(bool toF, double ax, double ay, double az, out double bx, out double by, out double bz)
		{
			double[] m = _fm;
			if (toF) { bx = m[0] * ax + m[1] * ay + m[2] * az; by = m[3] * ax + m[4] * ay + m[5] * az; bz = m[6] * ax + m[7] * ay + m[8] * az; }
			else { bx = m[0] * ax + m[3] * ay + m[6] * az; by = m[1] * ax + m[4] * ay + m[7] * az; bz = m[2] * ax + m[5] * ay + m[8] * az; }
		}

		/// a point world -> frame (toF) or back, about the pivot
		void _xf(bool toF, double ax, double ay, double az, out double bx, out double by, out double bz)
		{
			_vxf(toF, ax - _fpx, ay - _fpy, az - _fpz, out bx, out by, out bz);
			bx += _fpx; by += _fpy; bz += _fpz;
		}

		/// the bike's (heading, pitch, lean) turned into the frame or back (forward = (cos h cos p, sin p, -sin h cos p),
		/// + lean = the bike's up turned towards its left)
		void _orient(bool toF, double h, double p, double l, out double h2, out double p2, out double l2)
		{
			double fx = Math.Cos(h) * Math.Cos(p), fy = Math.Sin(p), fz = -Math.Sin(h) * Math.Cos(p);
			double lx = -Math.Sin(h), lz = -Math.Cos(h);
			double ux = fy * lz, uy = fz * lx - fx * lz, uz = -fy * lx;   // u0 = f x left0
			double cl = Math.Cos(l), sl = Math.Sin(l);
			double upx = ux * cl + lx * sl, upy = uy * cl, upz = uz * cl + lz * sl;
			_vxf(toF, fx, fy, fz, out double gx, out double gy, out double gz);
			_vxf(toF, upx, upy, upz, out double qx, out double qy, out double qz);
			p2 = Math.Asin(clampf(gy, -1.0, 1.0));
			double gh = Math.Sqrt(gx * gx + gz * gz);
			h2 = gh > 1e-6 ? Math.Atan2(-gz, gx) : h;
			double nlx = -Math.Sin(h2), nlz = -Math.Cos(h2);
			double nux = gy * nlz, nuy = gz * nlx - gx * nlz, nuz = -gy * nlx;
			l2 = Math.Atan2(qx * nlx + qz * nlz, qx * nux + qy * nuy + qz * nuz);
		}

		/// the ground as the ride sees it in the tilted frame: heights along the frame's up, cast into the world
		sealed class FrameGround : IGround
		{
			readonly BikeSim s;
			public IGround inner;
			const double TOP = 4.0, REACH = 9.0, STEP = 0.12;
			public FrameGround(BikeSim sim) { s = sim; }
			/// where along the ray the last read met the land (this step's frame; NaN = start from the top)
			public double lastT = double.NaN;

			/// how far down the frame's up from (x, pivot + TOP, z) the surface is (NaN = nothing within reach)
			double _down(double xf, double zf, bool land_only, out double wx, out double wz)
			{
				double oy = s._fpy + TOP;
				s._xf(false, xf, oy, zf, out double ox, out double oyw, out double oz);
				s._vxf(false, 0.0, -1.0, 0.0, out double dx, out double dy, out double dz);
				double best = double.NaN;
				if (!land_only)
				{
					var h = inner.cast(new V3(ox, oyw, oz), new V3(dx, dy, dz), REACH);
					if (h.hit) best = h.distance;
				}
				// the land: march its height field (walls are cast() above; land_height leaves them out). The march starts just above
				// where the last read this step met the land (every read is round the bike, within a metre or two of it) and walks
				// up or down from there: ~6 samples instead of ~45 from TOP each time (92 reads a tilted step: 4,200 land samples,
				// 32x a level step; Unity then ran extra physics steps to catch up = the 50-180 ms frames on steep berms)
				double lim = is_nan(best) ? REACH : best;
				double t0 = is_nan(lastT) ? 0.0 : Math.Max(0.0, Math.Floor((lastT - 2.0 * STEP) / STEP) * STEP);
				// above the land at t0? if not, back up the ray until it is (or to the top)
				while (t0 > 0.0 && oyw + dy * t0 <= inner.land_height(ox + dx * t0, oz + dz * t0)) t0 = Math.Max(0.0, t0 - 4.0 * STEP);
				double tp = t0;
				for (double t = t0; t <= lim; t += STEP)
				{
					double px = ox + dx * t, py = oyw + dy * t, pz = oz + dz * t;
					if (py <= inner.land_height(px, pz))
					{
						if (t == t0) { if (is_nan(best) || t < best) best = t; break; }   // (at the top already under the land)
						// the crossing inside [tp, t]: regula falsi (Illinois) on the gap above the land, to the bisection's
						// 0.12 mm (the land is smooth over 12 cm: ~3 samples instead of 10)
						double lo = tp, hi = t;
						double flo = oyw + dy * lo - inner.land_height(ox + dx * lo, oz + dz * lo), fhi = py - inner.land_height(px, pz);
						int side = 0;
						for (int i = 0; i < 12 && hi - lo > STEP / 1024.0; i++)
						{
							double mid = flo - fhi > 1e-12 ? lo + (hi - lo) * flo / (flo - fhi) : 0.5 * (lo + hi);
							mid = Math.Min(Math.Max(mid, lo + 1e-7), hi - 1e-7);
							double fm = oyw + dy * mid - inner.land_height(ox + dx * mid, oz + dz * mid);
							if (fm <= 0.0) { hi = mid; fhi = fm; if (side == -1) flo *= 0.5; side = -1; }
							else { lo = mid; flo = fm; if (side == 1) fhi *= 0.5; side = 1; }
							if (Math.Abs(fm) < 1e-6) { if (fm > 0.0) hi = mid; break; }
						}
						if (is_nan(best) || hi < best) best = hi;
						lastT = hi;
						break;
					}
					tp = t;
				}
				double tb = is_nan(best) ? REACH : best;
				wx = ox + dx * tb; wz = oz + dz * tb;
				return best;
			}

			double _h(double xf, double zf, bool land_only)
			{
				double d = _down(xf, zf, land_only, out _, out _);
				return s._fpy + TOP - (is_nan(d) ? REACH : d);
			}

			public double height(double x, double z) => _h(x, z, false);
			public double deck_height(double x, double z) => _h(x, z, false);
			public double top_height(double x, double z) => _h(x, z, false);
			public double land_height(double x, double z) => _h(x, z, true);
			public long surface(double x, double z) { _down(x, z, false, out double wx, out double wz); return inner.surface(wx, wz); }
			public double jump_mask(double x, double z) { _down(x, z, false, out double wx, out double wz); return inner.jump_mask(wx, wz); }
			public List<GdDict> colliders_near(double x, double z) => _empty;   // (no posts / rocks on a wallride's face)
			public RayHit cast(V3 origin, V3 dir, double max_dist)
			{
				s._xf(false, origin.x, origin.y, origin.z, out double ox, out double oy, out double oz);
				s._vxf(false, dir.x, dir.y, dir.z, out double dx, out double dy, out double dz);
				var h = inner.cast(new V3(ox, oy, oz), new V3(dx, dy, dz), max_dist);
				if (!h.hit) return h;
				s._xf(true, h.point.x, h.point.y, h.point.z, out double px, out double py, out double pz);
				s._vxf(true, h.normal.x, h.normal.y, h.normal.z, out double nx, out double ny, out double nz);
				h.point = new V3(px, py, pz); h.normal = new V3(nx, ny, nz);
				return h;
			}
			static readonly List<GdDict> _empty = new List<GdDict>();
		}
	}
}
