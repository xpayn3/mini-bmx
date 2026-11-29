// Engine-free: nothing in Assets/Runout/Sim may reference the engine (Runout.Sim.asmdef: noEngineReferences). C# 9.
//
// THE RIDE AS ONE 3D RIGID-BODY MODEL (2026-11-29, Unity-only; replaces the height-field ride + its wall mode once it
// rides everything). Nothing here assumes "up is up" or one ground height per spot: it rides flat ground, slopes, berms,
// curbs, jumps, walls and the air with the same physics.
//
//   bike:   a rigid body (mass, inertia, position, orientation, velocity, spin), two wheels on their suspension axes.
//   wheels: each an unsprung mass sliding on its axis (fork along the steering axis, the rear up the frame) on a
//           progressive spring + damper with bump stops; a spinning wheel (spin inertia) driven by the pedals, slowed by
//           its brake; a tyre that finds the surface by a fan of rays in the wheel's plane (so a curb face ahead, a berm,
//           a wall are all just "the nearest surface under the rim").
//   tyre:   normal force from the tyre's squash (spring + damper, rim strike past BD_TYRE_MAX); grip by impulse: the force
//           that would stop the contact patch sliding this substep, capped by mu x the normal force in ONE friction circle
//           (brakes, pedals and cornering share it). Past it the tyre slides.
//   rider:  a second rigid body (75 kg) held to the bike at the hips by a stiff spring-damper (legs / arms) and an
//           orientation spring (the body follows the bike's lean / pitch). Shifting where the hips are held is how a
//           rider pumps, manuals, absorbs: the forces go through the physics.
//   balance: the rider steers to keep the bike's plane on the contact force (the bike falls the way it leans; steering
//           under it catches it). Asking for a turn = asking for a curvature: the controller countersteers to lean in.
//   air:    no contacts, the same two bodies flying; angular momentum is the pair's own.
// Everything is integrated with semi-implicit Euler at BODY_SUB substeps a physics step (960 Hz).
using System;
using System.Collections.Generic;
using static Runout.Sim.Gd;

namespace Runout.Sim
{
	public partial class BikeSim
	{
		/// a double-precision vector for the 3D model (V3 is Godot's float32 vector)
		public struct D3
		{
			public double x, y, z;
			public D3(double x, double y, double z) { this.x = x; this.y = y; this.z = z; }
			public static D3 operator +(D3 a, D3 b) => new D3(a.x + b.x, a.y + b.y, a.z + b.z);
			public static D3 operator -(D3 a, D3 b) => new D3(a.x - b.x, a.y - b.y, a.z - b.z);
			public static D3 operator -(D3 a) => new D3(-a.x, -a.y, -a.z);
			public static D3 operator *(D3 a, double s) => new D3(a.x * s, a.y * s, a.z * s);
			public static D3 operator *(double s, D3 a) => new D3(a.x * s, a.y * s, a.z * s);
			public double Dot(D3 b) => x * b.x + y * b.y + z * b.z;
			public D3 Cross(D3 b) => new D3(y * b.z - z * b.y, z * b.x - x * b.z, x * b.y - y * b.x);
			public double Len => Math.Sqrt(x * x + y * y + z * z);
			public D3 Norm() { double l = Len; return l > 1e-12 ? this * (1.0 / l) : new D3(0, 1, 0); }
			public bool Finite => !(double.IsNaN(x) || double.IsNaN(y) || double.IsNaN(z) || double.IsInfinity(x) || double.IsInfinity(y) || double.IsInfinity(z));
			public V3 V => new V3(x, y, z);
			public static D3 Of(V3 v) => new D3(v.x, v.y, v.z);
			public static readonly D3 UP = new D3(0, 1, 0);
		}

		static D3 Rot(D3 v, D3 axis, double a)   // Rodrigues: v turned by a about the unit axis (+ = left about up)
		{
			double c = Math.Cos(a), s = Math.Sin(a);
			return v * c + axis.Cross(v) * s + axis * (axis.Dot(v) * (1.0 - c));
		}

		// ---- switch -----------------------------------------------------------------------------------------------
		/// the 3D model rides instead of the height-field ride (tests / the playground switch it on)
		public bool body_mode = false;

		// ---- constants (physical: SI units) ------------------------------------------------------------------------
		public const int BODY_SUB = 8;
		const double BD_CG = 0.55;               // m: the bike's centre of mass above the bottom bracket's ground station
		const double BD_B_MASS = 17.0;              // kg: frame, fork, wheels (the wheels' sliding mass is BD_W_MASS of it)
		const double BD_R_MASS = 75.0;              // kg: the rider
		const double BD_W_MASS = 2.0;               // kg: each wheel's unsprung mass (along its suspension axis)
		const double BD_W_SPIN_K = 0.75;            // spin inertia = k m r^2 (a rim + tyre: mass near the rim)
		const double BD_TRAVEL = 0.20;              // m of suspension each end
		const double BD_SAG = 0.28;                 // share of the travel sat in when riding
		const double BD_SUSP_PROG = 1.6;            // progression: rate x (1 + p (s / travel)^2)
		const double BD_SUSP_ZETA = 0.45;           // damping, share of critical (on the sprung share)
		const double BD_TYRE_SQUASH = 0.012;        // m the tyre squashes under its static load
		const double BD_TYRE_MAX = 0.045;           // m: past it the rim (10x stiffer)
		const double BD_TYRE_ZETA = 0.15;
		const double BD_HEAD_ANGLE = 63.5 * Math.PI / 180.0;   // the steering axis from horizontal
		const double BD_STEER_MAX_LOW = 1.1;        // rad of bars at walking pace (the turn asked for uses only BD_TURN_BARS of it: the rest is for balance)
		const double BD_TURN_BARS = 0.75;
		const double BD_STEER_MAX_K = 3.5;          // rad x m/s: max bars ~ this / v (no full lock at speed)
		static double BD_STEER_RATE = TE("SRATE", 12.0);           // rad/s the bars can be turned
		const double BD_CRR = 0.012;                // rolling resistance (x the normal force)
		const double BD_CDA = 0.55;                 // m^2: an upright DH rider
		const double BD_RHO = 1.2;
		const double BD_CRANK_TORQUE = 95.0;        // N m at the cranks, a full push
		const double BD_RIDER_POWER = 650.0;        // W sustained; sprint x BD_SPRINT_POWER
		const double BD_SPRINT_POWER = 1.7;
		const double BD_BRAKE_TORQUE_F = 480.0;     // N m at the wheel, the lever fully in (locks it on dirt)
		const double BD_BRAKE_TORQUE_R = 380.0;
		const double BD_MU_SLIDE = 0.85;            // a sliding tyre keeps this share of its grip
		const double BD_C_ALPHA = 14.0;             // cornering stiffness: sideways force / load per rad of slip angle (peak ~4 deg)
		const double BD_C_KAPPA = 16.0;             // the same along the tyre per unit slip ratio
		const double BD_VREF = 1.0;                 // m/s: slip measured against at least this (walking pace and below)
		const double BD_RAY_REACH = 0.06;           // m past the rim the tyre looks for the surface
		const double BD_HIP_UP = 1.0, BD_HIP_BACK = -0.05;   // m: the rider's centre of mass above / behind the bottom bracket
		const double BD_K_UP = 9000.0, BD_K_FWD = 16000.0, BD_K_SIDE = 16000.0;   // N/m: legs / arms holding the hips
		const double BD_Z_JOINT = 0.6;
		const double BD_K_ROT = 20000.0;             // N m / rad: the body following the bike's orientation
		const double BD_Z_ROT = 0.7;
		const double BD_FOOT_V = 2.0;            // m/s: below it the rider has a foot down holding the bike up
		const double BD_FOOT_K = 2600.0;         // N m / rad of lean the foot pushes back with (the pair's weight ~ 900 N m)
		const double BD_FOOT_C = 420.0;
		const double BD_DOWN_LEAN = 1.25;        // rad laid over against the surface = on its side
		const double BD_DOWN_T = 0.25;
		const double BD_EJECT = 0.45;
		const double BD_LEG_STROKE = 0.3;        // m the legs bend under a landing before they're folded
		D3 _hip_e;            // m the hips can be pulled off their place before the rider lets go
		static double BD_TURN_G = TE("TURNG", 0.72);
		static double BD_K_EASE = TE("EASE", 0.03);
		static double TE(string k, double d) { var e = System.Environment.GetEnvironmentVariable("BT_" + k); return e != null && double.TryParse(e, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var r) ? r : d; }
		static double BD_ROLL_RATE = TE("ROLL", 8.0);         // rad/s: the fastest a rider rolls the bike into / out of a turn           // share of the grip a full-lock turn asks for (the rest is the margin)
		static double BD_BAL_KP = TE("KP", 4.0), BD_BAL_KD = TE("KD", 1.5), BD_BAL_V0 = TE("V0", 6.0);   // the balance controller (see _body_balance)

		// ---- state ------------------------------------------------------------------------------------------------
		struct RBody
		{
			public D3 p, v, w;           // centre of mass, velocity, angular velocity (world)
			public D3 F, U, S;           // orientation: forward, up, right (world unit vectors)
			public double m, Ix, Iy, Iz; // mass, inertia about F, U, S
			public D3 f, t;              // force / torque accumulated this substep
			public D3 ToW(double lx, double ly, double lz) => F * lx + U * ly + S * lz;
			public D3 Pt(double lx, double ly, double lz) => p + ToW(lx, ly, lz);
			/// a point given from the bottom bracket's ground station (the bike's drawing origin), cg = the centre of mass above it
			public D3 PtO(double lx, double ly, double lz, double cg) => p + ToW(lx, ly - cg, lz);
			public D3 VelAt(D3 q) => v + w.Cross(q - p);
			public void Push(D3 force, D3 at) { f = f + force; t = t + (at - p).Cross(force); }
		}

		sealed class Wheel
		{
			public double r;             // m
			public double lx, ly;        // the axle in bike-local (x fwd, y up) at sag
			public double ax, ay;        // the suspension axis (bike-local, unit, + = compressing: towards the frame)
			public double k, c, pre;     // spring rate, damping, preload (force at s = 0 is k * pre)
			public double s, sv;         // compression from sag (m), its speed
			public double spin, spin_a;  // rad/s (+ = rolling forward), the wheel's turned angle
			public double I;             // spin inertia
			public bool contact;
			public double n_force, slip_l, slip_lat, grip_use;
			public D3 c_point, c_normal, c_force;
			public int surf;
			public D3 att_v_prev; public bool att_init;
			public double sq_prev;       // last squash (for the tyre damper)
		}

		RBody _bb, _rb;                     // bike, rider
		Wheel _wr, _wf;
		bool _body_init;
		double _bsteer, _bsteer_v;          // the bars (rad, + = left) and its rate
		double _bal_e_prev;
		double _body_air_t;
		double _body_heading_prev;
		double _bal_lean;
		const double BD_LEAN_BIAS = 0.5;         // rad of lean the right stick adds at full
		double _bv_prev, _brk_shift, _bal_kd, _bal_n_slow, _body_down_t, _bal_kgrav;
		D3 _c_force_sum;                    // all the tyres' forces last substep (world)
		public double body_lean_err;        // rad: the bike's lean off its contact force (+ = support to its right)
		public double body_n_f, body_n_r;   // N on each tyre (last step)
		public double body_grip_f, body_grip_r;
		public double body_susp_f, body_susp_r;   // compression from full extension, 0..1 of the travel (drawing)
		public double body_s_f => _wf != null ? _wf.s : 0.0;   // m of wheel travel from sag (+ = deeper): the drawn suspension
		public double body_s_r => _wr != null ? _wr.s : 0.0;
		public double body_speed;           // m/s of the bike's centre of mass
		public double body_steer => _bsteer;   // rad of bars (+ = left)
		public double body_steer_target;
		public double body_foot;
		/// a tyre on a surface steeper than 40 deg (a wall, a quarter pipe's top): what the drawing / tests call "on the wall"
		public bool body_on_wall => (_wf != null && _wf.contact && _wf.c_normal.y < 0.766) || (_wr != null && _wr.contact && _wr.c_normal.y < 0.766);            // 0..1: the rider's foot down holding the bike up (slow / stopped)

		/// real tyre-on-surface friction (MTB tyres: dry packed dirt ~0.85, grass / loose ground ~0.65, wet ~0.5, sand ~0.45),
		/// x the Tyre grip slider around its default (1.3)
		public static readonly double[] BD_MU = { 0.65, 0.85, 0.5, 0.45 };
		public double body_mu(int surf) => BD_MU[Math.Max(0, Math.Min(3, surf))] * T.get("grip", 1.3) / 1.3;

		static double Sm01(double x) { x = x < 0 ? 0 : (x > 1 ? 1 : x); return x * x * (3 - 2 * x); }

		/// set up the two bodies + wheels where the height-field state says the bike is (spawn, a reset, the switch)
		public void body_reset()
		{
			double m_tot = BD_B_MASS + BD_R_MASS;
			double g = G;
			// on the land where it is (a spawn, back on the bike after a crash): upright, pitched to the ground's slope,
			// never under it; a lean / pitch set just before (tests, a hand-over) is kept
			IGround gr = host.terrain;
			double hx = Math.Cos(heading), hz = -Math.Sin(heading);
			double h_r = gr.land_height(x - hx * BB_REAR, z - hz * BB_REAR), h_f = gr.land_height(x + hx * (L - BB_REAR), z + hz * (L - BB_REAR));
			double g_y = h_r + (h_f - h_r) * (BB_REAR / L);
			if (double.IsNaN(y) || y < g_y) y = g_y;
			if (crash_on || double.IsNaN(pitch) || Math.Abs(bike_lean) > 1.0) { pitch = Math.Atan2(h_f - h_r, L); bike_lean = 0.0; }
			// the bike frame: forward from heading / pitch, up from lean
			double cp = Math.Cos(pitch), sp = Math.Sin(pitch);
			D3 F = new D3(Math.Cos(heading) * cp, sp, -Math.Sin(heading) * cp).Norm();
			D3 left0 = new D3(-Math.Sin(heading), 0, -Math.Cos(heading));
			D3 U0 = F.Cross(left0).Norm();
			D3 U = Rot(U0, F, -bike_lean).Norm();   // (+ lean = left: turned towards left0, i.e. -angle about F)
			D3 S = F.Cross(U).Norm();
			D3 O = new D3(x, y, z);                // the bottom bracket's ground station
			_bb = new RBody { m = BD_B_MASS, Ix = 1.0, Iy = 2.4, Iz = 2.6, F = F, U = U, S = S };
			_bb.p = O + _bb.ToW(0.0, BD_CG, 0.0);
			_rb = new RBody { m = BD_R_MASS, Ix = 8.0, Iy = 3.0, Iz = 8.0, F = F, U = U, S = S };
			_rb.p = O + _bb.ToW(-BD_HIP_BACK, BD_HIP_UP, 0.0);
			D3 vel = F * v;
			_bb.v = vel; _rb.v = vel; _bb.w = new D3(0, 0, 0); _rb.w = new D3(0, 0, 0);
			// wheels: sag sized from the static load each end carries (the pair's centre of mass vs the axles)
			double xr = -BB_REAR, xf = L - BB_REAR;
			double cmx = (BD_B_MASS * 0.0 + BD_R_MASS * -BD_HIP_BACK) / m_tot;
			double share_f = (cmx - xr) / (xf - xr);
			_wr = MakeWheel(RWR, xr, 0.0, 1.0, m_tot * g * (1 - share_f), m_tot * (1 - share_f));
			double ha = BD_HEAD_ANGLE;
			_wf = MakeWheel(RWF, xf, -Math.Cos(ha), Math.Sin(ha), m_tot * g * share_f, m_tot * share_f);
			_wr.spin = v / RWR; _wf.spin = v / RWF;
			_bsteer = 0.0; _bsteer_v = 0.0; _bal_e_prev = 0.0; _steer_draw = 0.0; _bal_ff = 0.0; _hip_side = 0.0; _under = 0.0; _bike_lean_now = 0.0; _bal_kscale = 1.0; _bal_acc = 0.0; _bal_vf_init = false;
			_body_air_t = 0.0;
			_c_force_sum = new D3(0, m_tot * g, 0);
			_body_init = true;
		}

		Wheel MakeWheel(double r, double lx, double ax, double ay, double load, double sprung_m)
		{
			var w = new Wheel { r = r, lx = lx, ly = r, ax = ax, ay = ay };
			double sag = BD_TRAVEL * BD_SAG;
			// k so that k * (sag + pre) * (1 + p (sag / T)^2) = load, with no preload
			w.pre = 0.0;
			w.k = load / (sag * (1 + BD_SUSP_PROG * BD_SAG * BD_SAG));
			w.c = 2.0 * BD_SUSP_ZETA * Math.Sqrt(w.k * Math.Max(1.0, sprung_m));
			w.s = 0.0; w.sv = 0.0;
			w.I = BD_W_SPIN_K * BD_W_MASS * r * r;
			return w;
		}

		// ---- the surface ------------------------------------------------------------------------------------------
		/// the nearest surface along a ray: the world's objects (cast) or the height-field land (land_height), whichever
		/// comes first. t = distance, n = the surface normal (out of it).
		bool _body_ray(D3 o, D3 d, double max, out double t, out D3 n, out int surf)
		{
			t = max; n = D3.UP; surf = 0;
			bool hit = false;
			var h = host.terrain.cast(o.V, d.V, max);
			if (h.hit && h.distance >= 0.0 && h.distance <= max)
			{
				var hn = D3.Of(h.normal);
				if (hn.Finite && hn.Len > 0.5) { t = h.distance; n = hn.Norm(); surf = h.surface; hit = true; }
			}
			// the land: march the ray against land_height, then bisect (a ray from a wheel's axle reaches < ~0.5 m)
			IGround g = host.terrain;
			double step = 0.04, prevT = 0.0;
			double h0 = g.land_height(o.x, o.z);
			if (o.y - h0 <= 0.0)
			{
				// the axle itself is under the land (deep in a rut / a bad spawn): the surface is straight up
				if (!hit || 0.0 < t) { t = 0.0; n = _land_normal(o.x, o.z); surf = (int)g.surface(o.x, o.z); hit = true; }
				return hit;
			}
			for (double s = step; s <= Math.Min(max, t) + 1e-9; s += step)
			{
				D3 q = o + d * s;
				if (q.y - g.land_height(q.x, q.z) <= 0.0)
				{
					double a = prevT, b = s;
					for (int i = 0; i < 6; i++)
					{
						double mid = 0.5 * (a + b);
						D3 qm = o + d * mid;
						if (qm.y - g.land_height(qm.x, qm.z) <= 0.0) b = mid; else a = mid;
					}
					if (!hit || b < t)
					{
						t = b; D3 hp = o + d * b;
						n = _land_normal(hp.x, hp.z);
						surf = (int)g.surface(hp.x, hp.z);
						hit = true;
					}
					break;
				}
				prevT = s;
			}
			return hit;
		}

		D3 _land_normal(double x0, double z0)
		{
			IGround g = host.terrain;
			const double e = 0.08;
			double hx = g.land_height(x0 + e, z0) - g.land_height(x0 - e, z0);
			double hz = g.land_height(x0, z0 + e) - g.land_height(x0, z0 - e);
			return new D3(-hx, 2 * e, -hz).Norm();
		}

		// ---- the step ---------------------------------------------------------------------------------------------
		bool _bfeel_f = true, _bfeel_r = true;

		void _body_step(double dt, RideInput inp)
		{
			if (!_body_init) body_reset();
			double throttle = clampf(inp.f("throttle"), 0, 1);
			double brake_all = clampf(inp.f("brake"), 0, 1);
			double bf = Math.Max(brake_all * 0.85, inp.get("brake_front", 0.0));
			double br = Math.Max(brake_all, inp.get("brake_rear", 0.0));
			// the brake key = both levers with the rider's feel (kept to the grip left after the turn); a bare lever has none
			_bfeel_f = brake_all * 0.85 >= inp.get("brake_front", 0.0);
			_bfeel_r = brake_all >= inp.get("brake_rear", 0.0);
			double steer_in = clampf(inp.f("steer"), -1, 1);
			_bal_lean = clampf(inp.get("body_lean", 0.0), -1, 1);   // the right stick sideways: lean the bike yourself (+ = left)
			sprint = inp.get_b("sprint", false) ? Math.Min(1.0, sprint + dt * 3) : Math.Max(0.0, sprint - dt * 3);
			// the rider's feel for the front brake: eased off as the rear goes light (it is about to go over the bars)
			double m_all = BD_B_MASS + BD_R_MASS;
			double rear_k = _wr.contact ? Sm01(_wr.n_force / (m_all * G * 0.12)) : 0.0;
			bf *= 0.25 + 0.75 * rear_k;
			pedal = throttle;
			double h = dt / BODY_SUB;
			for (int k = 0; k < BODY_SUB; k++) _body_sub(h, throttle, bf, br, steer_in, inp);
			_body_publish(dt);
			_body_crash_check(dt);
		}

		void _body_sub(double h, double throttle, double bf, double br, double steer_in, RideInput inp)
		{
			D3 g = new D3(0, -G, 0);
			_bb.f = g * _bb.m; _bb.t = new D3(0, 0, 0);
			_rb.f = g * _rb.m; _rb.t = new D3(0, 0, 0);
			// ---- the bars: the balance controller
			_body_balance(h, steer_in);
			// ---- the wheels
			D3 csum = new D3(0, 0, 0);
			bool any = false;
			any |= _body_wheel(_wr, h, false, throttle, br, ref csum);
			any |= _body_wheel(_wf, h, true, 0.0, bf, ref csum);
			_c_force_sum = csum;
			_body_air_t = any ? 0.0 : _body_air_t + h;
			// ---- the rider held at the hips
			_body_joint(h, inp);
			// ---- in the air the rider places the bike: level side to side, its nose on the slope he'll land on
			// (one wheel down, the other up: his weight holds the pitch the same way, at half the strength, roll left to the
			// balance)
			bool one = _wf.contact != _wr.contact;
			if (!any || one) _body_air_aim(h, inp, !any ? 1.0 : BD_ONE_WHEEL_AIM); else _air_aim_init = false;
			// ---- a foot down: below walking pace the rider holds the bike up off the ground (a dab), fading out by BD_FOOT_V
			_body_foot(h, any);
			// ---- air drag on the rider (the bike's share is small)
			double sp = _rb.v.Len;
			if (sp > 0.01) _rb.f = _rb.f - _rb.v * (0.5 * BD_RHO * BD_CDA * sp);
			// ---- integrate
			Integrate(ref _bb, h);
			Integrate(ref _rb, h);
		}

		static void Integrate(ref RBody b, double h)
		{
			b.v = b.v + b.f * (h / b.m);
			// angular: in the body's axes (diagonal inertia), with the gyroscopic term
			double wx = b.w.Dot(b.F), wy = b.w.Dot(b.U), wz = b.w.Dot(b.S);
			double tx = b.t.Dot(b.F), ty = b.t.Dot(b.U), tz = b.t.Dot(b.S);
			double ax = (tx - (b.Iz - b.Iy) * wy * wz) / b.Ix;
			double ay = (ty - (b.Ix - b.Iz) * wz * wx) / b.Iy;
			double az = (tz - (b.Iy - b.Ix) * wx * wy) / b.Iz;
			b.w = b.w + b.ToW(ax, ay, az) * h;
			b.p = b.p + b.v * h;
			// orientation: the basis turned by w h, then made orthonormal again
			double ang = b.w.Len * h;
			if (ang > 1e-12)
			{
				D3 axis = b.w * (1.0 / b.w.Len);
				b.F = Rot(b.F, axis, ang); b.U = Rot(b.U, axis, ang);
			}
			b.F = b.F.Norm();
			b.U = (b.U - b.F * b.U.Dot(b.F)).Norm();
			b.S = b.F.Cross(b.U).Norm();
		}

		/// one wheel: suspension, tyre contact, grip, spin. Pushes its forces into the bike body. true = in contact
		bool _body_wheel(Wheel w, double h, bool front, double throttle, double brake, ref D3 csum)
		{
			ref RBody B = ref _bb;
			D3 axis = B.ToW(w.ax, w.ay, 0).Norm();
			D3 att = B.PtO(w.lx, w.ly, 0.0, BD_CG);         // the axle at sag on the frame
			D3 att_v = B.VelAt(att);
			D3 A = att + axis * w.s;                        // the axle now
			D3 Av = att_v + axis * w.sv;
			// the wheel's plane (the front turned on the steering axis)
			D3 Fw = B.F, Sw = B.S;
			if (front && Math.Abs(_bsteer) > 1e-6) { Fw = Rot(B.F, axis, _bsteer); Sw = Rot(B.S, axis, _bsteer); }
			D3 Uw = Sw.Cross(Fw).Norm();
			// ---- find the surface: a fan of rays from the axle in the wheel's plane
			double best = 1e9; D3 bn = D3.UP, bd = -Uw; int bsurf = 0;
			for (int k = -3; k <= 3; k++)
			{
				double th = k * (25.0 * Math.PI / 180.0);
				D3 d = ((-Uw) * Math.Cos(th) + Fw * Math.Sin(th)).Norm();
				if (_body_ray(A, d, w.r + BD_RAY_REACH, out double t, out D3 n, out int sf))
				{
					// the depth the surface reaches into the rim's circle along this ray (a slanted face counts less)
					if (t < best) { best = t; bn = n; bd = d; bsurf = sf; }
				}
			}
			// ---- the wheel's spin torques: pedals (rear), the brake
			double I = w.I;
			double t_drive = 0.0;
			if (!front && throttle > 0.0)
			{
				double ratio = Math.Max(0.5, drive_ratio());
				double crank_w = Math.Max(0.0, w.spin) / ratio;   // rad/s at the cranks (the wheel turns ratio x faster)
				double pw = BD_RIDER_POWER * (1.0 + (BD_SPRINT_POWER - 1.0) * sprint);
				double tq = Math.Min(BD_CRANK_TORQUE * (1.0 + 0.3 * sprint), pw / Math.Max(crank_w, 0.5));
				double top_w = spin_top(sprint) / w.r;              // the wheel's spin at the legs' top cadence in this gear
				double spin_out = Sm01((top_w - Math.Max(0.0, w.spin)) / (2.5 / w.r));
				t_drive = throttle * tq / ratio * spin_out;          // (the wheel turns ratio x faster than the cranks: 1 / ratio of the torque)
			}
			double t_brake = brake * (front ? BD_BRAKE_TORQUE_F : BD_BRAKE_TORQUE_R);
			// ---- the tyre
			w.contact = false; w.n_force = 0.0; w.c_force = new D3(0, 0, 0); w.grip_use = 0.0;
			D3 Ftyre = new D3(0, 0, 0);
			double f_long = 0.0;
			bool spun = false;
			if (best <= w.r)
			{
				double sq = w.r - best;                       // squash along the ray
				D3 cp = A + bd * best;                        // the contact
				double m_tot = BD_B_MASS + BD_R_MASS;
				double kt = (m_tot * G * 0.5) / BD_TYRE_SQUASH;
				double sq_n = sq * Math.Max(0.2, -bd.Dot(bn));  // (the squash measured square to the surface)
				w.sq_prev = sq_n;
				D3 vc = Av;                                   // the contact patch moves with the axle (its rolling is the spin)
				double fn = kt * sq_n + (sq_n > BD_TYRE_MAX ? kt * 9.0 * (sq_n - BD_TYRE_MAX) : 0.0) + 2.0 * BD_TYRE_ZETA * Math.Sqrt(kt * BD_W_MASS * 6.0) * (-vc.Dot(bn));
				fn = Math.Max(0.0, fn);
				D3 tl = Fw - bn * Fw.Dot(bn);
				double f_lat = 0.0;
				D3 tlat = new D3(0, 0, 0);
				if (tl.Len > 0.2 && fn > 0.0)
				{
					// grip from slip (the way tyres work): sideways force from the slip angle (cornering stiffness), along the
					// tyre from the slip ratio (the wheel's rolling vs the ground passing); one friction circle caps both
					tl = tl.Norm();
					tlat = bn.Cross(tl).Norm();
					double v_long = vc.Dot(tl), v_lat = vc.Dot(tlat);
					double mu = body_mu(bsurf);
					double cap = mu * fn;
					double vref = Math.Max(Math.Abs(v_long), BD_VREF);
					f_lat = -BD_C_ALPHA * fn * Math.Atan2(v_lat, vref);
					// the spin, solved implicitly with the tyre's pull (stiff at low speed): I dw = (T - r k (w r - v)) h
					double k = BD_C_KAPPA * fn / vref;
					double tb_dir = Math.Abs(w.spin) > 0.05 ? Math.Sign(w.spin) : Math.Sign(v_long);
					if (t_brake > 0.0 && (front ? _bfeel_f : _bfeel_r))
					{
						// the rider's feel: squeezes only as hard as the grip left beside the turn (front just under, rear a touch over
						// on the straight = a light skid), eased off in a lean
						double lat_k = Math.Min(1.0, Math.Abs(f_lat) / Math.Max(cap, 1e-6));
						double kf = front ? 0.9 : 1.0 + 0.12 * (1.0 - lat_k) - 0.1 * lat_k;
						double room = Math.Sqrt(Math.Max(0.0, kf * kf * cap * cap - f_lat * f_lat));
						t_brake = Math.Min(t_brake, w.r * room + BD_CRR * fn * w.r);
					}
					double w1 = (w.spin + h / I * (t_drive - t_brake * tb_dir + w.r * k * v_long)) / (1.0 + h * w.r * w.r * k / I);
					if (t_brake > 0.0 && Math.Sign(w1) != Math.Sign(w.spin) && Math.Abs(w.spin) > 1e-6) w1 = 0.0;   // (the brake holds it locked, never spins it back)
					double fl = k * (w1 * w.r - v_long);
					double fm = Math.Sqrt(fl * fl + f_lat * f_lat);
					w.grip_use = cap > 1e-6 ? fm / cap : 0.0;
					if (fm > cap)
					{
						double kk = cap * (fm > cap * 1.05 ? BD_MU_SLIDE : 1.0) / fm;
						fl *= kk; f_lat *= kk;
						// the wheel turns only as far as the (capped) ground force lets it
						w1 = w.spin + h / I * (t_drive - t_brake * tb_dir - w.r * fl);
						if (t_brake > 0.0 && Math.Sign(w1) != Math.Sign(w.spin) && Math.Abs(w.spin) > 1e-6) w1 = 0.0;
					}
					// rolling resistance
					double rr = BD_CRR * fn * Math.Sign(w1) * Math.Min(1.0, Math.Abs(w1 * w.r) * 4.0);
					w1 -= rr * w.r * h / I;
					w.spin = w1;
					spun = true;
					f_long = fl;
					w.slip_l = w1 * w.r - v_long; w.slip_lat = v_lat;
					Ftyre = bn * fn + tl * fl + tlat * f_lat;
				}
				else Ftyre = bn * fn;
				w.contact = true; w.n_force = fn; w.c_point = cp; w.c_normal = bn; w.surf = bsurf;
				w.c_force = Ftyre;
				csum = csum + Ftyre;
				// the part along the suspension axis goes into the wheel (below), the rest straight into the frame at the patch
				D3 f_ax = axis * Ftyre.Dot(axis);
				B.Push(Ftyre - f_ax, cp);
			}
			else w.sq_prev = 0.0;
			if (!spun)
			{
				// in the air: the pedals spin it up, the brake stops it, the bearings and air slow it a little
				double w1 = w.spin + h / I * (t_drive - t_brake * Math.Sign(w.spin));
				if (t_brake > 0.0 && Math.Sign(w1) != Math.Sign(w.spin)) w1 = 0.0;
				w.spin = w1 * (1.0 - 0.05 * h);
			}
			// ---- the suspension: the wheel's mass on its axis, frame-relative
			D3 att_a = w.att_init ? (att_v - w.att_v_prev) * (1.0 / h) : new D3(0, 0, 0);
			w.att_v_prev = att_v; w.att_init = true;
			double sag = BD_TRAVEL * BD_SAG;
			double sc = w.s + sag;                            // from full extension
			double prog = 1.0 + BD_SUSP_PROG * (sc / BD_TRAVEL) * (sc / BD_TRAVEL);
			double fs = w.k * (sc + w.pre) * prog + w.c * w.sv;
			D3 gW = new D3(0, -G, 0) * BD_W_MASS;
			double acc = ((Ftyre + gW).Dot(axis) - fs) / BD_W_MASS - att_a.Dot(axis);
			w.sv += acc * h;
			w.s += w.sv * h;
			// the stops: the travel ends hand the wheel's momentum to the frame
			double smin = -sag, smax = BD_TRAVEL - sag;
			if (w.s > smax) { if (w.sv > 0) B.Push(axis * (BD_W_MASS * w.sv / h), att); w.s = smax; w.sv = Math.Min(0.0, w.sv); }
			if (w.s < smin) { if (w.sv < 0) B.Push(axis * (BD_W_MASS * w.sv / h), att); w.s = smin; w.sv = Math.Max(0.0, w.sv); }
			// the spring + damper push the frame up its axis
			B.Push(axis * fs, att);
			w.spin_a += w.spin * h;
			return w.contact;
		}

		/// the rider: hips held at their place on the bike (legs / arms as springs), the body following the bike's turn
		void _body_joint(double h, RideInput inp)
		{
			ref RBody B = ref _bb;
			ref RBody R = ref _rb;
			// where the hips are asked to be (bike-local): the body stick moves them fore / aft, a crouch lowers them
			double fwd = clampf(inp.get("body_fwd", 0.0), -1, 1);
			double lat = clampf(inp.get("body_lean", 0.0), -1, 1);
			double crouch = inp.b("hop") ? 1.0 : 0.0;
			// braking, the rider pushes back against the bars and sinks (the reflex that keeps him on the bike)
			double decel = Math.Max(0.0, -(_bb.v.Dot(_bb.F) - _bv_prev) / Math.Max(h, 1e-6)) / G;
			_brk_shift += (clampf(decel, 0.0, 1.0) - _brk_shift) * Math.Min(1.0, h / 0.12);
			_bv_prev = _bb.v.Dot(_bb.F);
			double lx = -BD_HIP_BACK + 0.22 * fwd - 0.28 * _brk_shift;
			double ly = BD_HIP_UP - 0.25 * crouch - 0.08 * Math.Abs(fwd) - 0.15 * _brk_shift;
			double lz = 0.14 * lat + _hip_side;   // (+ the balance controller's hip shift: weight moved to drop the bike in / stand it up)
			D3 anchor = B.PtO(lx, ly, lz, BD_CG);
			D3 av = B.VelAt(anchor);
			D3 e = anchor - R.p, ev = av - R.v;
			// in the bike's axes: stiffer fore / aft and sideways than up / down (the legs)
			double ef = e.Dot(B.F), eu = e.Dot(B.U), es = e.Dot(B.S);
			double vf = ev.Dot(B.F), vu = ev.Dot(B.U), vs = ev.Dot(B.S);
			double m = R.m * B.m / (R.m + B.m);
			double cF = 2 * BD_Z_JOINT * Math.Sqrt(BD_K_FWD * m), cU = 2 * BD_Z_JOINT * Math.Sqrt(BD_K_UP * m), cS = 2 * BD_Z_JOINT * Math.Sqrt(BD_K_SIDE * m);
			// (the legs: soft over their stroke, stiffening hard over its last part, the hips squatted BD_LEG_STROKE down)
			double leg_end = eu > BD_LEG_STROKE ? BD_K_UP * 12.0 * (eu - BD_LEG_STROKE) : 0.0;
			D3 force = B.F * (BD_K_FWD * ef + cF * vf) + B.U * (BD_K_UP * eu + leg_end + cU * vu) + B.S * (BD_K_SIDE * es + cS * vs);
			_hip_e = new D3(ef, eu, es);
			R.f = R.f + force;
			B.Push(-force, anchor);
			// orientation: the body turned towards the bike's (the rotation from the body's axes to the bike's)
			D3 rotv = R.F.Cross(B.F) + R.U.Cross(B.U) + R.S.Cross(B.S);   // ~ 2 sin(angle) x axis, summed over the axes
			double Ieq = 6.0;
			double cR = 2 * BD_Z_ROT * Math.Sqrt(BD_K_ROT * Ieq);
			D3 tq = rotv * (0.5 * BD_K_ROT) + (B.w - R.w) * cR;
			R.t = R.t + tq;
			B.t = B.t - tq;
		}

		bool _air_aim_init = false;
		double _air_target_pitch = 0.0;
		static double BD_AIR_AIM = TE("AIRK", 1.0), BD_AIR_WN = TE("AIRWN", 7.0);

		/// the skilled rider in the air: what a pro does with arms and legs to put the bike down square. Pitch aimed at the
		/// ground where the flight comes down (predicted from the pair's centre of mass, refreshed every few hundredths of a
		/// second), roll brought upright; the body stick tilts the aim (nose up / down) like the old ride's air control.
		/// Applied to both bodies by their own inertia (they turn together).
		static double BD_ONE_WHEEL_AIM = TE("ONEAIM", 0.5);
		void _body_air_aim(double h, RideInput inp, double k)
		{
			if (BD_AIR_AIM <= 0.0) return;
			ref RBody B = ref _bb;
			ref RBody R = ref _rb;
			// the landing: the centre of mass flown forward until it's ~0.7 m over the land, the slope there along the travel
			if (!_air_aim_init || _air_aim_t <= 0.0)
			{
				double M = B.m + R.m;
				D3 p = (B.p * B.m + R.p * R.m) * (1.0 / M), v = (B.v * B.m + R.v * R.m) * (1.0 / M);
				D3 vh = new D3(v.x, 0, v.z);
				double sp = vh.Len;
				double tp = _air_target_pitch;
				if (sp > 0.5)
				{
					D3 dir = vh * (1.0 / sp);
					for (int i = 1; i <= 150; i++)
					{
						double t = i * 0.02;
						D3 q = p + v * t + new D3(0, -0.5 * G * t * t, 0);
						if (q.y - host.terrain.land_height(q.x, q.z) < 0.75)
						{
							const double e = 0.6;
							double ha = host.terrain.land_height(q.x + dir.x * e, q.z + dir.z * e);
							double hb = host.terrain.land_height(q.x - dir.x * e, q.z - dir.z * e);
							tp = Math.Atan2(ha - hb, 2 * e);
							break;
						}
						if (i == 150) tp = Math.Atan2(v.y, sp) * 0.5;
					}
				}
				_air_target_pitch = tp;
				_air_aim_t = 0.04;
				_air_aim_init = true;
			}
			_air_aim_t -= h;
			double fwd = clampf(inp.get("body_fwd", 0.0), -1, 1);
			double target = _air_target_pitch + 0.06 - 0.6 * fwd;   // (a touch nose up: back wheel first; stick forward = nose down)
			double pitch_now = Math.Asin(clampf(B.F.y, -1, 1));
			double lean_now = Math.Asin(clampf(B.S.y, -1, 1));
			double wn = BD_AIR_WN, kp = wn * wn * BD_AIR_AIM * k, kd = 2.0 * 0.9 * wn * Math.Sqrt(BD_AIR_AIM * k);
			bool air_all = k >= 1.0;
			double pr = B.w.Dot(B.S), lr = -B.w.Dot(B.F);
			double a_p = kp * clampf(target - pitch_now, -0.8, 0.8) - kd * pr;
			double a_l = air_all ? kp * clampf(-lean_now, -0.8, 0.8) - kd * lr : 0.0;
			B.t = B.t + B.S * (B.Iz * a_p) - B.F * (B.Ix * a_l);
			R.t = R.t + B.S * (R.Iz * a_p) - B.F * (R.Ix * a_l);
		}
		double _air_aim_t = 0.0;

		void _body_foot(double h, bool grounded)
		{
			ref RBody B = ref _bb;
			double va = Math.Abs(B.v.Dot(B.F));
			double k = grounded ? 1.0 - Sm01((va - 0.4) / (BD_FOOT_V - 0.4)) : 0.0;
			body_foot = k;
			if (k <= 0.0) return;
			// the bike's lean off the vertical (about F, + = towards its right) and its roll rate
			D3 upw = D3.UP - B.F * B.F.Dot(D3.UP);
			if (upw.Len < 0.2) return;   // (pointing straight up / down: no foot reaches)
			upw = upw.Norm();
			double ang = Math.Atan2(upw.Cross(B.U).Dot(B.F), upw.Dot(B.U));
			double rate = B.w.Dot(B.F);
			double tq = -(BD_FOOT_K * ang + BD_FOOT_C * rate) * k;
			B.t = B.t + B.F * tq;
		}

		/// the rider's steering: keep the bike's plane on the contact force (it falls the way it leans off it; steering
		/// that way puts the wheels back under it), plus the turn asked for. Gains fade with speed (the same bars throw
		/// a fast bike harder).
		static double BD_MASS_LINE = TE("MLINE", 0.0);
		double _bal_ff = 0.0, _steer_draw = 0.0;
		static double BD_BAR_DRAW_FB = TE("BARFB", 0.3);
		static double BD_CS_K = TE("CSK", 99.0), BD_CS_MIN = TE("CSMIN", 0.04);
		static double BD_STEER_CURVE = TE("CURVE", 0.6);
		double _hip_side = 0.0, _under = 0.0, _bal_v2 = 0.0, _bal_steep = 0.0, _bike_lean_now = 0.0;
		static double BD_BODY_SHARE_SLOW = TE("SHSLOW", 0.5), BD_BODY_SHARE_FAST = TE("SHFAST", 0.75), BD_UNDER_MAX = TE("UMAX", 0.45), BD_UNDER_RATE = TE("URATE", 3.0);
		static double BD_HIP_GAIN = TE("HIPG", 0.0), BD_HIP_MAX = TE("HIPMAX", 0.15), BD_HIP_RATE = TE("HIPRATE", 1.5);
		double _bal_kscale = 1.0, _bal_acc = 0.0, _bal_vf_prev = 0.0;
		bool _bal_vf_init = false;
		const double BD_SLOW_LOOK = 0.7;   // s: how far ahead a slowing rider sets his lean for

		void _body_balance(double h, double steer_in)
		{
			ref RBody B = ref _bb;
			double vf = B.v.Dot(B.F);
			double va = Math.Abs(vf);
			double m = BD_B_MASS + BD_R_MASS;
			if (_bal_vf_init) _bal_acc += ((vf - _bal_vf_prev) / h - _bal_acc) * Math.Min(1.0, h / 0.15);
			_bal_vf_prev = vf; _bal_vf_init = true;
			double smax = clampf(BD_STEER_MAX_K / Math.Max(va, 0.5), 0.12, BD_STEER_MAX_LOW);
			// the turn asked for: a curvature (1/m, + = left), up to what the grip allows at this speed (~0.8 g) or the
			// bars at walking pace
			// (the rider keeps a margin under the tyres' grip: full lock asks for BD_TURN_G of the grip there)
			double mu_here = body_mu(_wf.contact ? _wf.surf : 1);
			// (and leaves 30 % of the bars for balancing: at walking pace full lock is the turn's own steer otherwise)
			double k_max = Math.Min(Math.Tan(0.7 * Math.Min(smax, BD_TURN_BARS)) / L, BD_TURN_G * mu_here * G / Math.Max(va * va + Math.Max(0.0, 2.0 * _bal_acc * BD_SLOW_LOOK * va), 0.5));   // (speeding up: for the speed he'll have)
			// (eased in: a rider rolls into a turn over ~0.25 s, never snaps the target lean)
			// (and never rolled faster than BD_ROLL_RATE: the target lean, atan(v^2 k / g), moves at most that many rad/s)
			// (a turn the bars can't hold any more, out of lock or the front tyre past its grip, is opened up: the rider runs
			// wider rather than fall in; back to the full turn once the bars have room again)
			// (a pro's half lock is most of a turn: the steer curve gives the first half of the stick more)
			double s_eff = steer_in * (1.0 + BD_STEER_CURVE * (1.0 - Math.Abs(steer_in)));
			double k_want = s_eff * k_max * _bal_kscale;
			double k_step = BD_ROLL_RATE * G / Math.Max(va * va, 4.0) * h;
			_bal_kd += clampf((k_want - _bal_kd) * Math.Min(1.0, h / BD_K_EASE), -k_step, k_step);
			double kd = _bal_kd;
			// where the bike's up has to be for that turn: on the contact force that turn needs. The surface gives its
			// normal push (measured), the tyres must give the turn's pull plus hold the bike against gravity's slide
			// across the surface (a side slope, a wall). On flat ground this is atan(v^2 k / g); on a wall it is whatever
			// keeps the bike on its line.
			D3 sup = _c_force_sum;
			D3 n = _wf.contact ? _wf.c_normal : (_wr.contact ? _wr.c_normal : D3.UP);
			if (_wf.contact && _wr.contact) n = (_wf.c_normal + _wr.c_normal).Norm();
			bool grounded = sup.Len > m * G * 0.15 && (_wf.contact || _wr.contact) && va > 0.6;
			double e = 0.0;
			if (grounded)
			{
				D3 left_s = n.Cross(B.F).Norm();                       // left along the surface
				D3 g = new D3(0, -G, 0);
				D3 g_side = left_s * g.Dot(left_s);                     // gravity across the surface (+ = towards left)
				// on a steep face (a wall) nothing holds the bike up against gravity: it rides the arc gravity draws on the
				// face, wheels square to it, the bars following the curve (the turn gravity makes is added to the one asked
				// for). On gentler side slopes the rider holds his line against it, as on a camber.
				double steep = Sm01((0.85 - n.y) / 0.35);
				_bal_kgrav = steep * g.Dot(left_s) / Math.Max(vf * vf, 1.0);
				// the surface's push the rider counts on: gravity's share into it, or (a curved wall, where speed presses the
				// tyres in) the push felt over the last ~0.3 s, whichever is more. Never the instant load: a bike that starts
				// to fall unloads its tyres, and a target built on that would lean it further over (it ran away)
				_bal_n_slow += (Math.Max(0.0, sup.Dot(n)) - _bal_n_slow) * Math.Min(1.0, h / 0.3);
				double n_ref = Math.Max(m * Math.Max(0.0, -g.Dot(n)), _bal_n_slow);
				// (slowing down, the rider leans for the speed he'll have in a moment: the lean has to come off before the speed
				// does, or he is left leaned over at walking pace with the bars at lock)
				double v2 = vf * vf;
				if (_bal_acc < 0.0) v2 = Math.Max(0.25 * v2, v2 + 2.0 * _bal_acc * BD_SLOW_LOOK * va);
				_bal_v2 = v2; _bal_steep = steep;
				D3 need = n * n_ref + (left_s * (v2 * kd) - g_side * (1.0 - steep)) * m;
				D3 ud = need - B.F * need.Dot(B.F);
				if (ud.Len > 1e-6)
				{
					ud = ud.Norm();
					// balanced on the mass line (bike + rider over the tyres' contacts), not the frame: the bike laid further
					// under a more upright body (_under) leaves that line where it is
					D3 up_c = B.U;
					if (BD_MASS_LINE > 0.0)
					{
						D3 mid = _wf.contact && _wr.contact ? (_wf.c_point + _wr.c_point) * 0.5 : (_wf.contact ? _wf.c_point : _wr.c_point);
						D3 cm = (B.p * B.m + _rb.p * _rb.m) * (1.0 / (B.m + _rb.m));
						D3 rv = cm - mid; rv = rv - B.F * rv.Dot(B.F);
						if (rv.Len > 0.3) up_c = rv.Norm();
					}
					e = Math.Atan2(up_c.Cross(ud).Dot(B.F), up_c.Dot(ud));   // + = where the mass should be is to its right
				}
			}
			// felt, not differentiated: the error smoothed (the contact force rattles with the ground), its rate = the bike's
			// own roll rate (rolling left, about -F, puts the target further to its right: e grows)
			_bal_e_prev += (e - _bal_e_prev) * Math.Min(1.0, h / 0.02);
			e = _bal_e_prev;
			// the player's own lean (right stick): the bike laid that much further over than balance alone would
			if (grounded) e -= _bal_lean * BD_LEAN_BIAS;
			// the pro's style: the bike laid over under a more upright body. The mass line stays where balance wants it (the
			// hips go to the outside, _body_joint), the bike leans BD_BIKE_UNDER further: share of the lean the body takes,
			// less when slow (bike thrown under an upright rider), never past BD_UNDER_MAX more than the mass line
			{
				double lean_c = grounded ? Math.Atan(_bal_v2 * kd / G) * (1.0 - _bal_steep) : 0.0;
				double share = clampf(BD_BODY_SHARE_SLOW + (BD_BODY_SHARE_FAST - BD_BODY_SHARE_SLOW) * (va - 3.0) / 8.0, BD_BODY_SHARE_SLOW, BD_BODY_SHARE_FAST);
				double want = clampf(lean_c * (1.0 / share - 1.0), -BD_UNDER_MAX, BD_UNDER_MAX);
				_under += clampf(want - _under, -BD_UNDER_RATE * h, BD_UNDER_RATE * h);
			}
			double ed = grounded ? -B.w.Dot(B.F) : 0.0;
			double ff = Math.Atan((kd + (grounded ? _bal_kgrav : 0.0)) * L);
			// (the bars' effect on the lean grows with v^2: the same error wants v0^2 / v^2 of the bars)
			double vk = clampf(BD_BAL_V0 * BD_BAL_V0 / Math.Max(va * va, 1.0), 0.04, 3.0);
			// the bike's up to the right of where it should be... e > 0: it leans too far left: steer left (+), the wheels go
			// under it and stand it up; e < 0 the other way. That is countersteering: asking for a left turn puts the target
			// to the left first, the bars go right, the bike falls left into the turn, then the bars follow it round.
			// (the balancing part of the bars kept to what a rider uses: a countersteer of a few degrees at speed, more slow;
			// a flick of the whole bars the wrong way skids the front and reads as a twitch)
			double fb = (BD_BAL_KP * e + BD_BAL_KD * ed) * vk;
			double cs = clampf(BD_CS_K / Math.Max(va, 0.5), BD_CS_MIN, 9.0);
			fb = clampf(fb, -cs, cs);
			double target = grounded ? ff + fb : 0.0;
			_bal_ff = grounded ? ff : 0.0;
			if (vf < -0.3) target = -target * 0.5;           // (rolling backwards the bars work the other way round)
			bool sat = (Math.Abs(target) > 0.92 * smax && target * kd > 0.0) || (_wf.contact && _wf.grip_use > 1.0 && _bsteer * kd > 0.0);
			_bal_kscale = clampf(_bal_kscale + (sat ? -2.0 : 0.6) * h, 0.3, 1.0);
			target = clampf(target, -smax, smax);
			body_steer_target = target;
			double dv = clampf((target - _bsteer) / h, -BD_STEER_RATE, BD_STEER_RATE);
			_bsteer += dv * h;
			body_lean_err = e;
			// the hips: a skilled rider moves his weight across the bike as well as steering: hips to the side the bike should
			// go puts the mass off the wheels' line at once (the bike drops into a turn / comes up without waiting for the
			// countersteer); never more than BD_HIP_MAX either side, at most BD_HIP_RATE m/s
			double hip_t = grounded ? clampf(BD_HIP_GAIN * (e + 0.25 * ed * vk), -BD_HIP_MAX, BD_HIP_MAX) : 0.0;
			_hip_side += clampf(hip_t - _hip_side, -BD_HIP_RATE * h, BD_HIP_RATE * h);
		}

		/// what ends a ride on the 3D model (then the ride's crash takes over: the crashed bike, the ragdoll):
		///   the rider's head reaches a surface (HEAD HIT); the bike lies on its side on the ground (LOWSIDE: laid past
		///   BD_DOWN_LEAN off the surface it's on for BD_DOWN_T); the rider is thrown off the bike (his hips pulled more than
		///   BD_EJECT from where he holds them: the legs / arms can't hold on)
		void _body_crash_check(double dt)
		{
			if (crash_pending != "") return;
			ref RBody R = ref _rb;
			ref RBody B = ref _bb;
			// the head: ~0.7 m up the rider's body from his centre of mass
			D3 head = R.p + R.U * 0.7;
			IGround g = host.terrain;
			if (head.y < g.land_height(head.x, head.z) + 0.12) { _body_crash("HEAD HIT!"); return; }
			var hc = g.cast(head.V, new V3(0, -1, 0), 0.12);
			if (hc.hit && hc.distance < 0.1) { _body_crash("HEAD HIT!"); return; }
			// laid down on the ground
			bool contact = _wf.contact || _wr.contact;
			D3 n = _wf.contact ? _wf.c_normal : (_wr.contact ? _wr.c_normal : D3.UP);
			double off = Math.Acos(clampf(B.U.Dot(n), -1.0, 1.0));
			_body_down_t = contact && off > BD_DOWN_LEAN ? _body_down_t + dt : Math.Max(0.0, _body_down_t - dt * 2);
			if (_body_down_t > BD_DOWN_T) { _body_crash("LOWSIDE!"); return; }
			// thrown off
			// (measured from where he holds his hips now; squatting down into the bike is the legs soaking a landing, not
			// being thrown: only past the legs' whole bend does it count)
			double squat = Math.Max(0.0, _hip_e.y - BD_LEG_STROKE - 0.12);
			double sep = Math.Sqrt(_hip_e.x * _hip_e.x + _hip_e.z * _hip_e.z + Math.Pow(Math.Min(0.0, _hip_e.y), 2) + squat * squat);
			if (sep > BD_EJECT) { _body_crash("THROWN OFF!"); return; }
		}

		void _body_crash(string reason)
		{
			// the crash step reads the height-field fields: published already; the speed along the travel, the climb
			D3 vh = new D3(_bb.v.x, 0, _bb.v.z);
			v = vh.Len; vy = _bb.v.y;
			course = vh.Len > 0.2 ? Math.Atan2(-vh.z, vh.x) : heading;
			air = _body_air_t > 0.05;
			host.log(Gd.fmt("BODY crash %s v=%.1f lean=%.2f pitch=%.2f", reason, body_speed, bike_lean, pitch));
			_crash(reason);
			_body_init = false;   // (back on the bike after: set up fresh from where it lies)
		}

		/// the height-field ride's fields from the bodies (drawing, camera, sound, HUD read these)
		void _body_publish(double dt)
		{
			ref RBody B = ref _bb;
			D3 O = B.PtO(0.0, 0.0, 0.0, BD_CG);              // the bottom bracket's ground station
			D3 f = B.F, u = B.U;
			x = O.x; y = O.y; z = O.z;
			double fh = Math.Sqrt(f.x * f.x + f.z * f.z);
			double hd = fh > 0.15 ? Math.Atan2(-f.z, f.x) : _body_heading_prev;
			if (fh <= 0.15)
			{
				double uh = Math.Sqrt(u.x * u.x + u.z * u.z);
				double sg = f.y > 0 ? -1.0 : 1.0;
				if (uh > 0.15) hd = Math.Atan2(-(u.z * sg), u.x * sg);
			}
			_body_heading_prev = hd;
			double pt = Math.Asin(clampf(f.y, -1.0, 1.0));
			D3 left0 = new D3(-Math.Sin(hd), 0, -Math.Cos(hd));
			D3 f0 = new D3(Math.Cos(hd) * Math.Cos(pt), Math.Sin(pt), -Math.Sin(hd) * Math.Cos(pt));
			D3 u0 = f0.Cross(left0);
			double ln = Math.Atan2(u.Dot(left0), u.Dot(u0));
			heading = hd; pitch = pt; pitch_draw = pt; y_draw = y;
			// drawn: the bike laid _under further than the mass line, the body on it (the pro's bike-under-body look; the
			// physics balances the mass line)
			bike_lean = ln + _under; lean = ln; counter = _under;
			_bike_lean_now = ln;
			D3 vel = B.v;
			v = vel.Dot(f);
			vy = vel.y;
			body_speed = vel.Len;
			D3 vh = new D3(vel.x, 0, vel.z);
			course = vh.Len > 0.2 ? Math.Atan2(-vh.z, vh.x) : hd;
			slip = ang_diff(hd, course);
			if (Math.Abs(v) < 0.5) slip = 0.0;
			// drawn bars: what the rider steers for (the turn) plus only a share of the quick balancing flicks (they are real,
			// but at full size they read as the bars twitching the wrong way before every turn)
			double sd = _bal_ff + (_bsteer - _bal_ff) * BD_BAR_DRAW_FB;
			_steer_draw += (sd - _steer_draw) * Math.Min(1.0, dt / 0.05);
			steer = _steer_draw;
			air = _body_air_t > 0.05;
			front_air = !_wf.contact; rear_air = !_wr.contact;
			c_f = _wf.contact; c_r = _wr.contact;
			if (air) air_time += dt; else air_time = 0.0;
			wheel_f = _wf.spin_a; wheel_r = _wr.spin_a;
			crank += Math.Max(0.0, _wr.spin) / Math.Max(0.5, drive_ratio()) * dt * (pedal > 0.05 ? 1.0 : 0.0);
			distance += Math.Abs(v) * dt;
			pitch_v = B.w.Dot(B.S);
			// the legs for the drawing: how far the hips sit below where the rider holds them, along the bike (not the world's
			// up: on a landing slope that read the slope as a squat), the physics' 0.3 m stroke into the drawn legs' range,
			// eased into its end (the drawn legs stopped dead at their limit: a one-frame jolt on every landing)
			{
				const double draw_end = 0.18;
				double sq = _hip_e.y * (draw_end / BD_LEG_STROKE) * 1.2;
				body_y = y - draw_end * Math.Tanh(sq / draw_end);
			}
			body_v = _rb.v.y;
			body_n_f = _wf.n_force; body_n_r = _wr.n_force;
			body_grip_f = _wf.grip_use; body_grip_r = _wr.grip_use;
			body_susp_f = (_wf.s + BD_TRAVEL * BD_SAG) / BD_TRAVEL; body_susp_r = (_wr.s + BD_TRAVEL * BD_SAG) / BD_TRAVEL;
			n_front = _wf.n_force / (BD_B_MASS + BD_R_MASS); n_rear = _wr.n_force / (BD_B_MASS + BD_R_MASS);
			skid = _wr.contact && _wr.grip_use > 1.0 && Math.Abs(_wr.spin) < 0.5 && Math.Abs(v) > 1.0;
		}
	}
}
