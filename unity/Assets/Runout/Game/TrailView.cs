using System;
using System.Collections.Generic;
using Runout.Sim;

namespace Runout.Game
{
    /// The Trail camera's director, ported from godot/scripts/game/trail_view.gd (engine-free, sim / Godot coordinates:
    /// y up, heading 0 = +x, forward = (cos h, 0, -sin h)). It works from the things that must be SEEN:
    ///  - points up the trail (5 .. 39 m, more at speed) and, in a flight, the spot the bike comes down on (ballistic)
    ///  - yaw: toward the middle of them, never more than YAW_MAX off the way you ride
    ///  - height: raised just enough that the ground doesn't hide them (nor the rider), a bit more in a sharp bend
    ///  - distance: pulled back for a bend, a big flight, or when they don't fit the frame
    ///  - aim: the rider low in the frame, the view tipped / turned so the trail and the landing are in it
    /// Not ported: rope-bridge aiming (no rope bridges in Unity yet).
    public sealed class TrailView
    {
        /// the trail's centreline, a point every STEP m (TrailCourse X / Z and the unit tangent TX / TZ)
        public sealed class Course
        {
            public double[] X, Z, TX, TZ;
            public int n => X != null ? X.Length : 0;
        }
        public const double STEP = 2.0;   // TrailCourse.STEP

        static readonly double[] S = { 5.0, 9.0, 13.0, 18.0, 24.0, 31.0, 39.0 };   // m up the trail
        static readonly double[] W_YAW = { 0.5, 0.9, 1.0, 1.0, 0.9, 0.65, 0.4 };    // their pull on the view's direction
        static readonly double[] W_SEE = { 0.8, 1.0, 1.0, 1.0, 0.9, 0.6, 0.0 };     // how hard the camera works to see them
        const double YAW_MAX = 1.3, YAW_W = 3.6, YAW_RATE = 2.4;
        const double EXTRA_MAX = 30.0, BEND_PITCH = 9.0, BEND_ZOOM = 0.22, AIR_ZOOM = 0.25, ZOOM_MAX = 1.6;
        const double NEAR_SIDE = 0.07, AIR_SIDE = 0.22, HEAD = 2.0, RIDER_LOW = 0.36;

        public double yaw;                    // the view's direction (rad, like heading), without the user's drag
        public double from_yaw = double.NaN;  // starting up: ease round from this direction (NaN = take the new one at once)
        public double extra;                  // deg added to the camera's pitch
        public double zoom = 1.0;             // x the camera's distance
        public double side = NEAR_SIDE;       // rad the camera swings further round to the side

        double _yv, _ev, _zv, _fit, _over, _el, _az;
        bool _aim_init, _started;
        int _i = -1;
        readonly V3[] _pts = new V3[S.Length];
        readonly double[] _h = new double[S.Length];
        bool _h_fresh = true;
        double _bend;
        V3 _land;
        double _land_w;

        public void reset()
        {
            _started = false; _aim_init = false; _i = -1; _h_fresh = true;
            _land_w = 0.0; _fit = 0.0; _over = 0.0; _bend = 0.0;
        }

        static double clamp(double x, double a, double b) => x < a ? a : (x > b ? b : x);
        static double sstep(double e0, double e1, double x) { double t = clamp((x - e0) / (e1 - e0), 0.0, 1.0); return t * t * (3.0 - 2.0 * t); }
        static double lerp(double a, double b, double t) => a + (b - a) * t;
        static double angle_to(double ax, double ay, double bx, double by) => Math.Atan2(ax * by - ay * bx, ax * bx + ay * by);

        /// where the trail goes: S metres up it from the rider (along the heading off the trail / without a course)
        void _path(double dt, IGround g, Course c, BikeSim st, V3 f, double ys, double reach)
        {
            double k = 0.0, u = 0.0, turn = 0.0;
            int sgn = 1;
            if (c != null && c.n > 2)
            {
                double best = 1e18;
                if (_i < 0 || _i >= c.n)
                    for (int i = 0; i < c.n; i += 4)
                    {
                        double d2 = (c.X[i] - st.x) * (c.X[i] - st.x) + (c.Z[i] - st.z) * (c.Z[i] - st.z);
                        if (d2 < best) { best = d2; _i = i; }
                    }
                // (a short window first: the next leg of a hairpin can lie nearer than your own once you run wide)
                foreach (int win in new[] { 8, 30 })
                {
                    best = 1e18;
                    int at = _i;
                    for (int i = Math.Max(0, at - win); i <= Math.Min(c.n - 1, at + win); i++)
                    {
                        double d2 = (c.X[i] - st.x) * (c.X[i] - st.x) + (c.Z[i] - st.z) * (c.Z[i] - st.z);
                        if (d2 < best) { best = d2; _i = i; }
                    }
                    if (best < 64.0) break;
                }
                double off = Math.Sqrt(best);
                if (off < 14.0)
                {
                    double along = c.TX[_i] * f.x + c.TZ[_i] * f.z;
                    sgn = along >= 0.0 ? 1 : -1;
                    k = (1.0 - clamp((off - 4.0) / 8.0, 0.0, 1.0)) * sstep(0.05, 0.55, Math.Abs(along));
                    double pr = (st.x - c.X[_i]) * c.TX[_i] + (st.z - c.Z[_i]) * c.TZ[_i];
                    u = _i + clamp(pr / STEP, -0.5, 0.5);
                    int j_end = (int)clamp(_i + sgn * (int)(reach / STEP), 0, c.n - 1);
                    double px = c.TX[_i], pz = c.TZ[_i];
                    for (int j = _i; j != j_end; j += sgn)
                    {
                        turn += angle_to(px, pz, c.TX[j], c.TZ[j]);
                        px = c.TX[j]; pz = c.TZ[j];
                    }
                }
            }
            else _i = -1;
            _bend = k * sstep(0.7, 2.4, Math.Abs(turn));
            double scale_s = reach / S[S.Length - 1];
            bool fresh = _h_fresh;
            _h_fresh = false;
            for (int n = 0; n < S.Length; n++)
            {
                double s = S[n] * scale_s;
                double x = st.x + f.x * s, z = st.z + f.z * s;
                if (k > 0.0)
                {
                    double uu = clamp(u + sgn * s / STEP, 0.0, c.n - 1);
                    int i0 = Math.Min((int)uu, c.n - 2);
                    double t = uu - i0;
                    x = lerp(x, lerp(c.X[i0], c.X[i0 + 1], t), k);
                    z = lerp(z, lerp(c.Z[i0], c.Z[i0 + 1], t), k);
                }
                double gy = g.deck_height(x, z);
                _h[n] = fresh ? gy - ys : lerp(_h[n], gy - ys, 1.0 - Math.Exp(-dt * 5.0));
                _pts[n] = new V3(x, ys + _h[n] + 0.3, z);
            }
        }

        /// the spot this flight comes down on (only looks: the physics' own predictor sets ride state)
        void _landing(IGround g, BikeSim st, double dt)
        {
            double w = 0.0;
            if (st.air && !double.IsNaN(st.course))
            {
                double vx = Math.Cos(st.course) * st.v, vz = -Math.Sin(st.course) * st.v;
                double px = st.x, py = st.y, pz = st.z, vy = st.vy;
                const double H = 0.07;
                for (int i = 0; i < 60; i++)
                {
                    vy -= BikeSim.G * H;
                    px += vx * H; py += vy * H; pz += vz * H;
                    double gh = g.deck_height(px, pz);
                    if (py <= gh && vy < 0.0)
                    {
                        w = sstep(0.35, 0.75, st.air_time + (i + 1) * H);   // (little skips don't move the camera)
                        var p = new V3(px, gh + 0.2, pz);
                        if (_land_w < 0.05) _land = p;
                        else { double a = Math.Min(1.0, dt * 8.0); _land = new V3(lerp(_land.x, p.x, a), lerp(_land.y, p.y, a), lerp(_land.z, p.z, a)); }
                        break;
                    }
                }
            }
            _land_w += (w - _land_w) * Math.Min(1.0, dt * (w > _land_w ? 7.0 : 2.5));
        }

        /// the camera height needed to see p over the ground from straight back at eye (x, z)
        static readonly double[] NEED_T = { 0.12, 0.2, 0.3, 0.42, 0.55, 0.7, 0.85 };
        static double _need_height(IGround g, V3 p, double ex, double ez)
        {
            double need = -1e9;
            foreach (double t in NEED_T)
                need = Math.Max(need, p.y + (g.deck_height(lerp(p.x, ex, t), lerp(p.z, ez, t)) + 0.2 - p.y) / t);
            return need;
        }

        /// yaw, extra pitch and zoom for this frame. dist / pitch = the camera's own (before ours), orbit = the user's drag
        public void update(double dt, IGround g, Course c, BikeSim st, V3 f, V3 drawn, double ys, double dist, double pitch, double orbit, double ahead_k, double follow_k)
        {
            double reach = clamp(22.0 + Math.Abs(st.v) * 1.2, 24.0, 42.0) * clamp(ahead_k, 0.4, 2.0);
            _path(dt, g, c, st, f, ys, reach);
            _landing(g, st, dt);
            // --- yaw: the middle of what lies ahead ---
            double hd = Math.Atan2(-f.z, f.x);
            double sx = 0, sy = 0, tot = 0;
            for (int n = 0; n < S.Length; n++)
            {
                double dx = _pts[n].x - st.x, dy = _pts[n].z - st.z, l = Math.Sqrt(dx * dx + dy * dy);
                if (l < 0.5) continue;
                double w = W_YAW[n] * Math.Min(1.0, l / 8.0);
                sx += dx / l * w; sy += dy / l * w;
                tot += W_YAW[n];
            }
            if (_land_w > 0.01)
            {
                double dx = _land.x - st.x, dy = _land.z - st.z, l = Math.Sqrt(dx * dx + dy * dy);
                if (l > 1.0) { sx += dx / l * 3.0 * _land_w; sy += dy / l * 3.0 * _land_w; tot += 3.0 * _land_w; }
            }
            double want = hd, sl = Math.Sqrt(sx * sx + sy * sy);
            if (tot > 0.0 && sl > 0.05)
            {
                double a = Math.Atan2(-sy, sx);
                double sure = sstep(0.08, 0.35, sl / tot);   // (a trail that doubles right back cancels itself out)
                want = hd + clamp(BikeSim.ang_diff(a, hd), -YAW_MAX, YAW_MAX) * sure;
            }
            if (!_started)
            {
                yaw = double.IsNaN(from_yaw) ? want : from_yaw; _yv = 0; extra = 0; _ev = 0; zoom = 1; _zv = 0;
                _started = true;
            }
            else if (Math.Abs(st.v) > 0.5)
            {
                double w = YAW_W * clamp(follow_k, 0.4, 2.5) * clamp(0.35 + Math.Abs(st.v) / 7.0, 0.35, 1.0);
                double x = BikeSim.ang_diff(yaw, want), e = Math.Exp(-w * dt), b = _yv + w * x;
                double nx = (x + b * dt) * e;
                _yv = clamp((_yv - w * b * dt) * e, -YAW_RATE, YAW_RATE);
                yaw += clamp(nx - x, -YAW_RATE * dt, YAW_RATE * dt);
            }
            side += (NEAR_SIDE + AIR_SIDE * _land_w - side) * (1.0 - Math.Exp(-dt * 3.0));
            // --- height: enough to see over the ground (and over the rider) ---
            double ly = yaw + orbit + side;
            double bx = Math.Cos(ly), bz = -Math.Sin(ly);
            double d_eff = dist * zoom;
            double p_now = clamp(pitch + extra, 2.0, 75.0) * Math.PI / 180.0;
            var rider = new V3(drawn.x, ys + 1.0, drawn.z);
            double ex = rider.x - bx * d_eff * Math.Cos(p_now), ez = rider.z - bz * d_eff * Math.Cos(p_now);
            double need = 0.0;
            for (int n = 0; n <= S.Length; n++)
            {
                double w = n < S.Length ? W_SEE[n] : _land_w * 1.2;
                if (w <= 0.01) continue;
                V3 p = n < S.Length ? _pts[n] : _land;
                double tpx = p.x - ex, tpz = p.z - ez;
                if (tpx * bx + tpz * bz < 1.0) continue;   // (behind the camera: height won't bring it into view)
                double hy = _need_height(g, p, ex, ez);
                double pit = Math.Asin(clamp((hy - rider.y) / d_eff, -1.0, 1.0)) * 180.0 / Math.PI;
                need = Math.Max(need, Math.Min(pit - pitch, EXTRA_MAX) * Math.Min(w, 1.0));
                // hidden behind the rider: look over their head (only worth it a good way past them)
                double rpx = rider.x - ex, rpz = rider.z - ez;
                double rl = Math.Sqrt(rpx * rpx + rpz * rpz), tl = Math.Sqrt(tpx * tpx + tpz * tpz);
                double past = tl - rl;
                if (past > 2.0 && Math.Abs(angle_to(rpx, rpz, tpx, tpz)) * rl < 0.7)
                {
                    double t = past / tl;
                    double over = p.y + (drawn.y + HEAD - p.y) / Math.Max(t, 0.25);
                    double pit_r = Math.Asin(clamp((over - rider.y) / d_eff, -1.0, 1.0)) * 180.0 / Math.PI;
                    need = Math.Max(need, Math.Min(pit_r - pitch, n >= S.Length ? 22.0 : 15.0) * Math.Min(w, 1.0));
                }
            }
            need = clamp(Math.Max(need, BEND_PITCH * _bend), 0.0, EXTRA_MAX);
            // (up quickly, down gently: a crest coming and going mustn't pump the view)
            double we = need > extra ? 3.0 : 1.3, exx = extra - need, ee = Math.Exp(-we * dt), eb = _ev + we * exx;
            extra = need + (exx + eb * dt) * ee;
            _ev = (_ev - we * eb * dt) * ee;
            // --- distance ---
            _fit = clamp(_fit + (_over > 0.0 ? _over * 0.9 : -0.18) * dt, 0.0, 0.4);
            double air_h = _land_w * sstep(1.5, 7.0, drawn.y - _land.y);
            double z_t = Math.Min(ZOOM_MAX, 1.0 + BEND_ZOOM * _bend + AIR_ZOOM * air_h + _fit);
            double wz = z_t > zoom ? 2.4 : 1.3, zx = zoom - z_t, ze = Math.Exp(-wz * dt), zb = _zv + wz * zx;
            zoom = z_t + (zx + zb * dt) * ze;
            _zv = (_zv - wz * zb * dt) * ze;
        }

        /// where to look from cam: ly = the view's yaw incl. the drag, fov vertical (deg), centred 0..1 = how much the aim
        /// may turn sideways (less while the user has swung the camera round)
        public V3 aim(double dt, V3 cam, double ly, double fov, double aspect, V3 rider, double centred)
        {
            double hv = fov * Math.PI / 180.0 * 0.5;
            double hh = Math.Atan(Math.Tan(hv) * aspect);
            double rx = rider.x - cam.x, ry = rider.y - cam.y, rz = rider.z - cam.z;
            double el_r = Math.Atan2(ry, Math.Sqrt(rx * rx + rz * rz));
            double az_r = BikeSim.ang_diff(Math.Atan2(-rz, rx), ly);
            double lo = 1e9, hi = -1e9, az_lo = 0.0, az_hi = 0.0;
            for (int n = 0; n <= _pts.Length; n++)
            {
                double w = n < _pts.Length ? W_SEE[n] : _land_w;
                if (w < 0.5) continue;
                V3 q = n < _pts.Length ? _pts[n] : _land;
                double dx = q.x - cam.x, dy = q.y - cam.y, dz = q.z - cam.z;
                double az = BikeSim.ang_diff(Math.Atan2(-dz, dx), ly);
                if (Math.Abs(az) > 1.7) continue;
                double el = Math.Atan2(dy, Math.Sqrt(dx * dx + dz * dz));
                if (n >= _pts.Length) { el = lerp(el_r, el, _land_w); az *= _land_w; }   // (the landing's pull grows with its weight)
                lo = Math.Min(lo, el); hi = Math.Max(hi, el);
                az_lo = Math.Min(az_lo, az); az_hi = Math.Max(az_hi, az);
            }
            double el_c = el_r + hv * RIDER_LOW, az_c = 0.0;
            _over = 0.0;
            if (hi > -1e8)
            {
                el_c = Math.Min(el_c, lo + hv * 0.72);    // what lies below (a drop, a landing) comes into the frame ...
                el_c = Math.Max(el_c, el_r - hv * 0.3);   // ... but the rider never goes past the upper third
                az_c = clamp((az_lo + az_hi) * 0.5, -hh * 0.4, hh * 0.4) * centred;
                double spread_v = Math.Max(hi, el_r) - Math.Min(lo, el_r);
                double spread_h = Math.Max(az_hi - az_c, az_c - az_lo);
                _over = clamp(Math.Max(spread_v / (hv * 1.55), spread_h / (hh * 0.88)) - 1.0, 0.0, 0.5);
            }
            az_c = clamp(az_c, az_r - hh * 0.5, az_r + hh * 0.5);   // the rider stays in the frame sideways too
            if (!_aim_init) { _el = el_c - el_r; _az = az_c; _aim_init = true; }
            else
            {
                _el += (el_c - el_r - _el) * (1.0 - Math.Exp(-dt * 4.0));
                _az += (az_c - _az) * (1.0 - Math.Exp(-dt * 3.0));
            }
            double e2 = clamp(el_r + _el, -1.35, 0.8), a2 = ly + _az;
            double reach = Math.Max(4.0, Math.Sqrt(rx * rx + ry * ry + rz * rz));
            return new V3(cam.x + Math.Cos(a2) * Math.Cos(e2) * reach, cam.y + Math.Sin(e2) * reach, cam.z - Math.Sin(a2) * Math.Cos(e2) * reach);
        }
    }
}
