using System;
using System.Collections.Generic;
using Runout.Sim;
using Runout.World;
using UnityEngine;
using UnityEngine.Rendering;

namespace Runout.Game
{
    /// What riding into the trail's marking does (Godot: TapeSim, Terrain.break_collider / stake_yank, TerrainDebris), the
    /// same behaviour:
    ///   tape    the ride's swept tyre test (BikeSim, unchanged) hits a span -> it isn't torn at once: it becomes a
    ///           strip pinned at both stakes with its middle carried on the bike's front (the tyre, or the fork above the tyre),
    ///           pulls taut, stretches, and tears at SNAP_STRAIN past its length; the halves whip back towards their stakes
    ///           (RECOIL) and fly as light foil ribbons in the wind (Verlet: wind, drag, lift, the ground). Back off before that
    ///           and it springs back and is whole again. Straight into a stake: the stake takes the hit.
    ///   stakes  a snap yanks them towards the pull: < 0.2 nothing, then they lean (up to 43 deg), past 0.8 they snap at the
    ///           ground (a stub left), past ~1.25 they pull out whole; a torn half tied to a flying stake goes with it, the span
    ///           on its other side drops and hangs from it
    ///   fences  a panel smashed: its rails break in two at the hit and fly with the pickets, a post goes only when hit right at
    ///           it fast (Godot's older break; the rails nailed on and swinging are not ported yet)
    /// Sim (Godot) coordinates throughout; drawn through GodotSpace (the floating origin). Flying pieces are our own small
    /// rigid bodies on the field's ground (no PhysX: the world's tiles have no colliders).
    public sealed class MarkingPlay : MonoBehaviour
    {
        // Godot TapeSim
        const int SEG = MarkBake.TAPE_SEG, MAX_STRIPS = 40, SUB = 3, ITER = 6, SUBD = 4, LOD_EVERY = 3;
        const float WIDTH = 0.075f, SNAP_STRAIN = 0.07f, RECOIL = 3.5f, SAG_EASE = 22f, SETTLE = 1.3f, LOD_NEAR = 30f;
        const double STAKE_HIT = 0.3, STAKE_LEAN_MAX = 0.75, POST_HIT_R = 0.3, POST_HIT_V = 9.0;
        const int MAX_PIECES = 160;

        public WorldStreamer world;
        /// what holds a caught tape: the drawn bike's front axle, heading, steering axis (Godot, world), front wheel radius;
        /// null while crashed / not riding (set by RideBootstrap every frame)
        public Func<Front?> pushAt;
        public Action<string> flash;

        public struct Front { public Vector3 axle, fwd, axis; public float r; }

        MarkingView _view;
        MarkState S => world != null ? world.MarkState : null;
        TerrainField F => world != null ? world.Field : null;
        readonly System.Random _rnd = new System.Random(20261128);
        float R() => (float)_rnd.NextDouble();
        float Rs() => R() - 0.5f;
        float Rr(float a, float b) => a + (b - a) * R();

        /// a strip's end: tied to a fixed point, to a flying piece (at `off` in its frame) or loose
        sealed class Tie
        {
            public Vector3 p; public Piece body; public Vector3 off;
            public static Tie At(Vector3 p) => new Tie { p = p };
            public static Tie On(Piece b, Vector3 off) => new Tie { body = b, off = off, p = b.p + b.q * off };
        }

        sealed class Strip
        {
            public int id;
            public float tb;
            public Vector3[] P, Q;
            public float seg;
            public Vector3? pin, pin2;
            public Piece pb, pb2; public Vector3 pbOff, pb2Off;
            public float[][] cols;              // per segment
            public float age, last = 1f / 60f, acc;
            public float[] tw; public float tr, tk, ta, td, tp, twk = 1f, twCap = 1f;
            public string state = "free";
            public float[] segs, rest; public float restLen = -1f;
            public MarkState.Span sp;
            public Vector2 nrm;
            public int grab = -1; public Vector3 grabAt;
            public Vector3 vel; public float strain = -1f;
            public float? d0; public float sga = -1f, sgb;
            public float[] G; public Vector2[] GP;
            public Vector3 ax0;
            public bool hung;            // a whole span let go at a stake (Hang): hittable, back to hanging when let go
            public float hitCd;
        }

        sealed class Piece
        {
            public GameObject go;
            public Vector3 p, v, w;      // Godot: middle, velocity, angular velocity (world)
            public Quaternion q = Quaternion.identity;   // Godot frame
            public Vector3 half;
            public float life, still;
            public bool asleep;
            public Mesh mesh;
        }

        readonly List<Strip> _strips = new List<Strip>();
        readonly List<Piece> _pieces = new List<Piece>();
        int _nextId, _frame;
        float _t;
        Mesh _ribbon;
        GameObject _ribbonGo;

        void Awake()
        {
            if (world == null) world = GetComponent<WorldStreamer>();
            _view = GetComponent<MarkingView>();
        }

        // ======================================================================== the ride's hits (IRideHost.smash)
        /// the bike (velocity vel) hit collider c at `at` (Godot): tape caught / a stake knocked / a fence smashed. True = it broke
        public bool Smash(GdDict c, V3 vel, V3 at)
        {
            if (S == null) return false;
            var v = new Vector3((float)vel.x, (float)vel.y, (float)vel.z);
            if (c.TryGetValue("fence", out var fo) && fo is GdDict fr) return SmashFence(fr, c, v);
            if (c.TryGetValue("tape", out var to) && to is GdDict rec && rec.src is MarkState.Span sp)
            {
                if (Gd.to_b(rec.get_o("broken", null))) return false;
                var pts = sp.pts;
                var hit = new Vector2((float)at.x, (float)at.z);
                bool nearA = (hit - new Vector2((float)pts[0].x, (float)pts[0].z)).magnitude < STAKE_HIT;
                bool nearB = (hit - new Vector2((float)pts[SEG].x, (float)pts[SEG].z)).magnitude < STAKE_HIT;
                TapeOff(sp);
                if (nearA || nearB)
                {
                    // straight into a stake: it takes the whole hit, and the span is dragged down / along with it
                    var hv = new Vector3(v.x, 0, v.z);
                    float sev = hv.magnitude / 6f * Rr(0.8f, 1.3f);
                    if (StakeYank(nearA ? sp.ka : sp.kb, hv, sev, v, sp, out var tie))
                    {
                        var ta = nearA ? tie : Tie.At(G(pts[0]));
                        var tb = nearA ? Tie.At(G(pts[SEG])) : tie;
                        Hang(sp, ta, tb);
                        return true;
                    }
                }
                Grab(sp, new Vector2((float)c.f("x"), (float)c.f("z")), v);
                return true;
            }
            return false;
        }

        static Vector3 G(V3 p) => new Vector3((float)p.x, (float)p.y, (float)p.z);

        void TapeOff(MarkState.Span sp)
        {
            S.spanOff[sp.kb] = true;
            sp.rec.set("broken", true);
            S.Dirty(sp.pts[SEG].x, sp.pts[SEG].z);
        }

        /// a tape that was stretched but not torn springs back: whole again (hittable, drawn by its tile)
        void RestoreTape(MarkState.Span sp)
        {
            if (sp == null || !S.spanOff[sp.kb]) return;
            S.spanOff[sp.kb] = false;
            sp.rec.set("broken", false);
            S.Dirty(sp.pts[SEG].x, sp.pts[SEG].z);
        }

        /// the tape (or the bike) yanks stake k towards dir with severity sev (Godot Terrain.stake_yank). False = nothing
        /// happened; tie = where the tape ties on it now (fixed, on a flying piece, or loose: tie.body == null && loose)
        bool StakeYank(int k, Vector3 dir, float sev, Vector3 vel, MarkState.Span skip, out Tie tie)
        {
            tie = null;
            var foot = S.StakeFoot(k);
            if (foot == null) return false;
            if (S.gone[k] != 0) { tie = null; return true; }   // already gone: the tape is loose
            sev += (float)S.lean[k] * 0.8f;
            if (sev < 0.2f) return false;
            dir.y = 0f;
            dir = dir.sqrMagnitude > 1e-6f ? dir.normalized : Vector3.right;
            var oldTie = S.StakeTie(k);
            var fp = G(foot.Value);
            if (sev < 0.8f)
            {
                double l0 = S.lean[k], l1 = Math.Min(STAKE_LEAN_MAX, l0 + sev * 0.5 * Rr(0.7f, 1.2f));
                double tx = S.leanX[k] * Math.Sin(l0) + dir.x * (Math.Sin(l1) - Math.Sin(l0));
                double tz = S.leanZ[k] * Math.Sin(l0) + dir.z * (Math.Sin(l1) - Math.Sin(l0));
                double tl = Math.Sqrt(tx * tx + tz * tz);
                S.leanX[k] = tl > 1e-6 ? tx / tl : dir.x; S.leanZ[k] = tl > 1e-6 ? tz / tl : dir.z;
                S.lean[k] = l1;
                tie = Tie.At(G(S.StakeTie(k).Value));
            }
            else
            {
                bool whole = sev > 1.25f || R() < 0.25f;   // soft ground: out it comes, foot and all
                S.gone[k] = (byte)(whole ? 2 : 1);
                float mid = whole ? 0.375f : 0.495f;
                float spd = new Vector2(vel.x, vel.z).magnitude;
                var ax = Vector3.Cross(Vector3.up, dir);
                var pv = dir * (1.5f + spd * 0.4f) * Rr(0.7f, 1.2f) + new Vector3(vel.x, 0, vel.z) * 0.15f
                    + new Vector3(0, 1f + R() * 1.5f + (whole ? 1f : 0f), 0);
                var pw = ax * (4f + spd * 0.6f) * Rr(0.7f, 1.3f) + new Vector3(Rs(), Rs(), Rs()) * 6f;
                var mb = new MarkBake();
                mb.StakePiece(whole);
                var body = Spawn(mb, fp + new Vector3(0, mid, 0), Quaternion.identity, new Vector3(0.025f, whole ? 0.575f : 0.46f, 0.025f), pv, pw);
                tie = body != null ? Tie.On(body, new Vector3(0, (float)MarkBake.TAPE_H - mid, 0)) : null;
            }
            S.Dirty(fp.x, fp.z);
            if (oldTie != null) Retarget(G(oldTie.Value), tie);
            var spans = S.SpansAt(k);
            if (spans != null)
                foreach (var sp in spans.ToArray())
                {
                    if (sp == skip || S.spanOff[sp.kb]) continue;
                    TapeOff(sp);
                    Hang(sp, sp.ka == k ? tie : Tie.At(G(sp.pts[0])), sp.kb == k ? tie : Tie.At(G(sp.pts[SEG])));
                }
            return true;
        }

        bool SmashFence(GdDict rec, GdDict c, Vector3 vel)
        {
            if (!(rec.src is MarkState.Panel pa) || Gd.to_b(rec.get_o("broken", null))) return false;
            var M = S.M;
            var hit = new Vector2((float)c.f("x"), (float)c.f("z"));
            float spd = new Vector2(vel.x, vel.z).magnitude;
            var dir = spd > 0.1f ? new Vector3(vel.x, 0, vel.z) / spd : Vector3.zero;
            var parts = new List<MarkBake.FencePart>();
            MarkBake.FenceParts(F, M, pa.fi, pa.k, parts, S, post: false);
            if (parts.Count == 0) return false;
            S.panelOff[pa.fi][pa.k] = true;
            rec.set("broken", true);
            S.Dirty(pa.ax, pa.az);
            // a post you didn't hit stays standing (it's dug in); one hit right at it fast goes with the panel
            foreach (int pk in new[] { pa.k, pa.k + 1 })
            {
                var P = M.fences[pa.fi][pk];
                if ((new Vector2((float)P.x, (float)P.z) - hit).magnitude < POST_HIT_R && spd > POST_HIT_V && !S.postOff[pa.fi][pk])
                {
                    var pl = new List<MarkBake.FencePart>();
                    MarkBake.FenceParts(F, M, pa.fi, pk, pl, S, panel: false);
                    S.postOff[pa.fi][pk] = true;
                    S.Dirty(P.x, P.z);
                    parts.AddRange(pl);
                }
            }
            foreach (var pt in parts)
            {
                MarkBake.PartAxes(pt, out var X, out var Y, out var Z);
                var rot = Quaternion.LookRotation(new Vector3((float)Z[0], (float)Z[1], (float)Z[2]), new Vector3((float)Y[0], (float)Y[1], (float)Y[2]));
                var mp = new Vector3((float)pt.x, (float)pt.y, (float)pt.z);
                float near = 1f / (1f + new Vector2(mp.x - hit.x, mp.z - hit.y).magnitude * 0.8f);
                if (pt.kind == MarkBake.PartKind.Rail)
                {
                    // the rail breaks where the bike went through: two halves, the broken end pushed on with the bike
                    var ax = new Vector3((float)X[0], (float)X[1], (float)X[2]);
                    float L = (float)pt.sx, edge = Mathf.Min(0.25f, L * 0.3f);
                    float t = Mathf.Clamp((hit.x - mp.x) * ax.x + (hit.y - mp.z) * ax.z, -L / 2 + edge, L / 2 - edge);
                    for (int k = 0; k < 2; k++)
                    {
                        float a = k == 0 ? -L / 2 : t, b = k == 0 ? t : L / 2, len = Mathf.Max(0.05f, b - a - 0.03f);
                        var half = pt; half.sx = len;
                        var cp = mp + ax * ((a + b) / 2);
                        float side = k == 0 ? -1f : 1f;
                        var pv = dir * spd * (0.35f + R() * 0.2f) + new Vector3(Rs() * 0.6f, 0.6f + R() * (0.6f + spd * 0.08f), Rs() * 0.6f);
                        var swing = dir != Vector3.zero ? Vector3.Cross(ax, dir).normalized * side * (1.5f + spd * 0.35f) : Vector3.zero;
                        var pw = swing + new Vector3(Rs(), Rs(), Rs()) * (1f + spd * 0.2f);
                        var mb = new MarkBake();
                        mb.Part(half, local: true);
                        Spawn(mb, cp, rot, new Vector3(len / 2, (float)pt.sy / 2, (float)pt.sz / 2), pv, pw);
                    }
                    continue;
                }
                float fling = (0.45f + 0.6f * near) * (0.75f + R() * 0.35f);
                var v = new Vector3(vel.x * fling + Rs() * 1.2f, Mathf.Max(0, vel.y) * 0.4f + 0.8f + R() * (1f + spd * 0.18f) * near, vel.z * fling + Rs() * 1.2f);
                float spin = 2f + spd * 0.9f * near;
                var mbp = new MarkBake();
                mbp.Part(pt, local: true);
                Spawn(mbp, mp, rot, new Vector3((float)pt.sx / 2, (float)pt.sy / 2, (float)pt.sz / 2), v, new Vector3(Rs(), Rs(), Rs()) * spin);
            }
            flash?.Invoke(pa.picket ? "CRUNCH!" : "SMASH!");
            return true;
        }

        // ======================================================================== the tape strips (Godot TapeSim)
        Strip Add(Vector3[] P, Vector3[] Q, float[][] cols, float segLen, Vector3? pin)
        {
            while (_strips.Count >= MAX_STRIPS)
            {
                var old = _strips[0];
                _strips.RemoveAt(0);
                if (old.sp != null && old.state != "free" && !old.hung) RestoreTape(old.sp);
            }
            var tw = new float[P.Length];
            for (int i = 0; i < tw.Length; i++) tw[i] = R() * 6.28f;
            var s = new Strip
            {
                id = ++_nextId, tb = _t, P = P, Q = Q, seg = segLen, pin = pin, cols = cols, tw = tw,
                tr = 14f + R() * 22f,   // the foil flutters 2-6 times a second (1.5-6.5 rad/s read as slow motion)
                tk = 0.1f + R() * 0.6f, ta = 0.5f + R() * 1.4f, td = (R() - 0.5f) * 1.2f, tp = R() * 6.28f
            };
            _strips.Add(s);
            return s;
        }

        static Vector3[] Pts(List<V3> pts)
        {
            var a = new Vector3[pts.Count];
            for (int i = 0; i < a.Length; i++) a[i] = G(pts[i]);
            return a;
        }

        static float[][] SegCols(MarkState.Span sp, int n, bool reverse = false)
        {
            var c = MarkBake.TapeColours(sp.caution);
            var o = new float[n][];
            for (int i = 0; i < n; i++) o[i] = c[(reverse ? SEG - 1 - i : i) & 1];
            return o;
        }

        /// the bike (velocity vel) ran into span sp near `hit` (x, z): it becomes a strip pinned at both stakes, its hit point
        /// carried on the bike's front; it stretches and only tears SNAP_STRAIN past its length
        void Grab(MarkState.Span sp, Vector2 hit, Vector3 vel)
        {
            var pts = Pts(sp.pts);
            int n = pts.Length;
            var A = pts[0]; var B = pts[n - 1];
            var ab = new Vector2(B.x - A.x, B.z - A.z).normalized;
            var nrm = new Vector2(-ab.y, ab.x);
            var vv = new Vector2(vel.x, vel.z);
            float dn = Vector2.Dot(vv, nrm);
            float s0 = Mathf.Abs(dn) > 0.05f ? Mathf.Sign(dn) : -Mathf.Sign(Vector2.Dot(new Vector2(hit.x - A.x, hit.y - A.z), nrm) + 1e-6f);
            var segs = new float[n - 1];
            float rest = 0f;
            for (int i = 0; i < n - 1; i++) { segs[i] = Vector3.Distance(pts[i], pts[i + 1]); rest += segs[i]; }
            var s = Add(pts, (Vector3[])pts.Clone(), SegCols(sp, n - 1), (float)sp.L / SEG, A);
            s.state = "stretch"; s.pin2 = B; s.segs = segs; s.rest = (float[])segs.Clone(); s.restLen = rest;
            s.sp = sp; s.nrm = nrm * s0; s.grab = -1; s.twk = 0f; s.vel = vel; s.strain = -1f;
        }

        /// tear a stretched strip at its grab point: two pinned halves (or one blown free) that recoil
        void Snap(Strip s)
        {
            var P = s.P; var Q = s.Q;
            int n = P.Length, gi = s.grab;
            var vel = s.vel;
            float h = s.last;
            float over = Mathf.Clamp((s.strain + 0.05f) / (SNAP_STRAIN + 0.05f), 0.5f, 1.5f);
            float spd = new Vector2(vel.x, vel.z).magnitude;
            flash?.Invoke("SNAP!");
            for (int side = 0; side < 2; side++)
            {
                var ii = new List<int>();
                if (side == 0) for (int i = 0; i <= gi; i++) ii.Add(i);
                else for (int i = n - 1; i >= gi; i--) ii.Add(i);
                int m = ii.Count;
                if (m < 2) continue;
                var hp = new Vector3[m]; var hq = new Vector3[m];
                var stake = P[ii[0]];
                for (int j = 0; j < m; j++)
                {
                    float k = (float)j / (m - 1);
                    var p = P[ii[j]];
                    // the stored stretch springs back: the torn end whips back past its stake, faster the harder it was pulled
                    var back = stake - p; back.y = 0f;
                    var rv = back.sqrMagnitude > 1e-6f ? back.normalized * (RECOIL * over * k * k) : Vector3.zero;
                    rv += vel * 0.2f * k * k + new Vector3(0, 0.8f * k * k * R(), 0);
                    hp[j] = p;
                    hq[j] = p - (rv + (P[ii[j]] - Q[ii[j]]) / h * 0.3f) * (1f / 60f);
                }
                var cols = new float[m - 1][];
                var sc = MarkBake.TapeColours(s.sp.caution);
                for (int j = 0; j < m - 1; j++) cols[j] = sc[(side == 1 ? SEG - 1 - j : j) & 1];
                // the snap yanks the stake towards where the tape was pulled: the faster, the likelier it leans, snaps or comes out
                var pull = P[gi] - stake;
                bool yanked = StakeYank(side == 1 ? s.sp.kb : s.sp.ka, pull, spd / 11f * over * Rr(0.55f, 1.45f), vel, s.sp, out var tie);
                var t = Add(hp, hq, cols, s.seg, null);
                var hs = new float[m - 1];
                for (int j = 0; j < m - 1; j++) hs[j] = s.rest[side == 0 ? ii[j] : ii[j + 1]];
                t.segs = hs;
                SetEnd(t, 0, yanked ? tie : (R() < 0.15f ? null : Tie.At(stake)));
                t.last = 1f / 60f;
                t.twk = 0f;
            }
        }

        /// a whole span let go at one or both stakes: a strip from its stake A end to its B end, each end tied (or loose)
        void Hang(MarkState.Span sp, Tie ta, Tie tb)
        {
            var pts = Pts(sp.pts);
            var t = Add(pts, (Vector3[])pts.Clone(), SegCols(sp, pts.Length - 1), (float)sp.L / SEG, null);
            var segs = new float[pts.Length - 1];
            float rest = 0f;
            for (int i = 0; i < segs.Length; i++) { segs[i] = Vector3.Distance(pts[i], pts[i + 1]); rest += segs[i]; }
            t.segs = segs; t.rest = (float[])segs.Clone(); t.restLen = rest; t.twk = 0f; t.twCap = 0.45f;
            t.sp = sp; t.hung = true; t.state = "hang";
            SetEnd(t, 0, ta);
            SetEnd(t, 1, tb);
        }

        /// strips tied at `old` (a stake's tie point) are now tied to `to`
        void Retarget(Vector3 old, Tie to)
        {
            foreach (var s in _strips)
            {
                if (s.state == "stretch") continue;
                if (s.pin != null && s.pb == null && (s.pin.Value - old).sqrMagnitude < 0.0064f) SetEnd(s, 0, to);
                if (s.pin2 != null && s.pb2 == null && (s.pin2.Value - old).sqrMagnitude < 0.0064f) SetEnd(s, 1, to);
            }
        }

        static void SetEnd(Strip s, int e, Tie to)
        {
            Vector3? p = to == null ? (Vector3?)null : to.body != null ? to.body.p + to.body.q * to.off : to.p;
            if (e == 0) { s.pin = p; s.pb = to?.body; s.pbOff = to != null ? to.off : Vector3.zero; }
            else { s.pin2 = p; s.pb2 = to?.body; s.pb2Off = to != null ? to.off : Vector3.zero; }
            if (p != null) s.P[e == 0 ? 0 : s.P.Length - 1] = p.Value;
        }

        /// ends tied to a flying stake follow it; a tape tied at both ends that runs out of length pulls the stake back, and
        /// pulled much further the knot slips off
        void Follow(Strip s, float dt)
        {
            for (int e = 0; e < 2; e++)
            {
                var b = e == 0 ? s.pb : s.pb2;
                if (b == null) continue;
                if (b.go == null) { if (e == 0) s.pb = null; else s.pb2 = null; continue; }   // gone: tied where it lies
                var p = b.p + b.q * (e == 0 ? s.pbOff : s.pb2Off);
                if (e == 0) s.pin = p; else s.pin2 = p;
                var other = e == 0 ? s.pin2 : s.pin;
                if (other == null || s.restLen < 0) continue;
                var dv = other.Value - p;
                float L = dv.magnitude, Rl = s.restLen;
                if (L > Rl * 1.35f) { if (e == 0) { s.pb = null; s.pin = null; } else { s.pb2 = null; s.pin2 = null; } }
                else if (L > Rl) { b.v += dv / L * Mathf.Min((L - Rl) * 90f * dt, 1.5f); b.asleep = false; }
            }
        }

        /// where the bike holds tape at height y: the tyre's front below the tyre's top, above it the fork's front
        static Vector3 Contact(Front f, float y)
        {
            float h = y - f.axle.y;
            if (h < f.r * 0.9f)
            {
                float q = Mathf.Sqrt(Mathf.Max(f.r * f.r - h * h, 0f));
                return new Vector3(f.axle.x + f.fwd.x * q, y, f.axle.z + f.fwd.z * q);
            }
            var c = f.axle + f.axis * (h / Mathf.Max(f.axis.y, 0.3f)) + f.fwd * 0.05f;
            return new Vector3(c.x, y, c.z);
        }

        string Stretch(Strip s, float dt, Front? front)
        {
            var A = s.pin.Value; var B = s.pin2.Value;
            int n = s.P.Length;
            if (front == null) return "release";
            var fr = front.Value;
            var rp = s.sp.pts;
            var ab = new Vector2(B.x - A.x, B.z - A.z);
            float L2 = ab.sqrMagnitude;
            // the tape's height where the bike is: from the span as it hung
            float t0 = Mathf.Clamp01(Vector2.Dot(new Vector2(fr.axle.x - A.x, fr.axle.z - A.z), ab) / L2);
            float fi = t0 * (n - 1);
            int i0 = Mathf.Min((int)fi, n - 2);
            var pa = Contact(fr, Mathf.Lerp((float)rp[i0].y, (float)rp[i0 + 1].y, fi - i0));
            float t = Mathf.Clamp(Vector2.Dot(new Vector2(pa.x - A.x, pa.z - A.z), ab) / L2, -1f, 2f);
            float d = Vector2.Dot(new Vector2(pa.x - A.x, pa.z - A.z), s.nrm);
            // the tape stays as it hung till the fork reaches it; backing out from where it was caught lets it go
            if (s.d0 == null) s.d0 = Mathf.Min(d, 0f);
            if (d < s.d0.Value - 0.35f) return "release";
            var bs = Vector3.Lerp(A, B, t);
            var c = new Vector3(bs.x + s.nrm.x * Mathf.Max(d, 0f), pa.y, bs.z + s.nrm.y * Mathf.Max(d, 0f));
            float la = Mathf.Max(Vector3.Distance(A, c), 1e-3f), lb = Mathf.Max(Vector3.Distance(c, B), 1e-3f);
            // the tape slides over the fork / tyre: both sides stretch alike
            float ra = s.restLen * la / (la + lb), rb = s.restLen - ra;
            s.strain = (la + lb) / s.restLen - 1f;
            PoseHeld(s, A, c, B, ra, rb, la, lb, dt);
            // the point nearest the corner: where it tears
            float cum = 0f, best = float.MaxValue;
            int gi = 1;
            for (int i = 0; i < n; i++)
            {
                if (Mathf.Abs(cum - ra) < best) { best = Mathf.Abs(cum - ra); gi = i; }
                if (i < n - 1) cum += s.rest[i];
            }
            s.grab = Mathf.Clamp(gi, 1, n - 2);
            s.grabAt = c;
            return s.strain > SNAP_STRAIN ? "snap" : "";
        }

        /// a held span, posed exactly: each side straight from its stake to the corner c once taut, a parabola while slack
        void PoseHeld(Strip s, Vector3 A, Vector3 c, Vector3 B, float ra, float rb, float la, float lb, float dt)
        {
            var P = s.P; var Q = s.Q;
            int n = P.Length;
            var Gh = Ground(s, 0.0025f);
            float sa = ra > la ? Mathf.Sqrt(3f * la * (ra - la) / 8f) : 0f;
            float sb = rb > lb ? Mathf.Sqrt(3f * lb * (rb - lb) / 8f) : 0f;
            if (s.sga >= 0f)
            {
                float k = 1f - Mathf.Exp(-dt * SAG_EASE);
                sa = Mathf.Lerp(s.sga, sa, k);
                sb = Mathf.Lerp(s.sgb, sb, k);
            }
            s.sga = sa; s.sgb = sb;
            float cum = 0f;
            for (int i = 0; i < n; i++)
            {
                Vector3 p;
                if (cum <= ra) { float u = cum / ra; p = Vector3.Lerp(A, c, u) - new Vector3(0, sa * 4f * u * (1f - u), 0); }
                else { float u = (cum - ra) / rb; p = Vector3.Lerp(c, B, u) - new Vector3(0, sb * 4f * u * (1f - u), 0); }
                p.y = Mathf.Max(p.y, Gh[i] + 0.01f);
                Q[i] = P[i];
                P[i] = p;
                if (i < n - 1) cum += s.rest[i];
            }
            s.last = Mathf.Max(dt, 1e-4f);
        }

        /// the ground under each point, re-read only for points that moved sqrt(tol2) sideways
        float[] Ground(Strip s, float tol2 = 0.04f)
        {
            int n = s.P.Length;
            if (s.G == null || s.G.Length != n)
            {
                s.G = new float[n]; s.GP = new Vector2[n];
                for (int i = 0; i < n; i++) s.GP[i] = new Vector2(float.MaxValue, float.MaxValue);
            }
            for (int i = 0; i < n; i++)
            {
                var q = new Vector2(s.P[i].x, s.P[i].z);
                if ((q - s.GP[i]).sqrMagnitude > tol2) { s.GP[i] = q; s.G[i] = (float)F.height(q.x, q.y); }
            }
            return s.G;
        }

        /// one frame of a strip's foil sim (Godot TapeStripCs.Step): wind, drag, lift, gravity, the distance constraints with
        /// the pins held, the ground with friction
        void Step(Strip s, float h, float t, Vector3 wdir, float ws)
        {
            var P = s.P; var Q = s.Q;
            int n = P.Length;
            float ratio = h / s.last;
            s.last = h;
            var Gh = Ground(s);
            bool pinned = s.pin != null, pinned2 = s.pin2 != null;
            var pin = s.pin ?? Vector3.zero; var pin2 = s.pin2 ?? Vector3.zero;
            int gi = s.grab; var gat = s.grabAt;
            bool taut = pinned2;
            bool useSegs = s.segs != null && s.segs.Length == n - 1;
            const float drag = 3.2f;
            int passes = ITER + (taut ? 6 : 0);
            float tw0 = s.tw[0];
            for (int sb = 0; sb < SUB; sb++)
            {
                float r = sb == 0 ? ratio : 1f, ih = r / h, hh = h * h;
                for (int i = 0; i < n; i++)
                {
                    float tu = t * 7f + i * 0.55f + tw0;   // eddies a few times a second (t * 3 read as slow motion)
                    float wmag = ws * (0.8f + 0.35f * Mathf.Sin(tu * 1.7f));
                    float wx = wdir.x * wmag + Mathf.Sin(tu * 2.3f + i) * ws * 0.35f;
                    float wz = wdir.z * wmag + Mathf.Cos(tu * 2.9f - i) * ws * 0.35f;
                    float alt = Mathf.Clamp01(1f - (P[i].y - Gh[i]) / 9f);
                    float wy = ws * (0.05f * alt + 0.18f * Mathf.Sin(tu * 1.3f + i * 0.7f));   // little updraft: loose foil comes down
                    if (taut) { wx *= 0.6f; wy *= 0.4f; wz *= 0.6f; }   // tied at both ends: still a tape in the wind
                    var v = (P[i] - Q[i]) * ih;
                    var a = new Vector3((wx - v.x) * drag, (wy - v.y) * drag - 9.81f * 0.7f, (wz - v.z) * drag);
                    Q[i] = P[i];
                    P[i] += v * h + a * hh;
                }
                for (int it = 0; it < passes; it++)
                {
                    if (pinned) P[0] = pin;
                    if (pinned2) P[n - 1] = pin2;
                    if (gi > 0) P[gi] = gat;
                    for (int i = 0; i < n - 1; i++)
                    {
                        var dd = P[i + 1] - P[i];
                        float l = dd.magnitude;
                        if (l == 0f) l = 1e-6f;
                        float sl = useSegs ? s.segs[i] : s.seg;
                        float diff = (l - sl) / l;
                        bool fa = (pinned && i == 0) || gi == i, fb = (pinned2 && i + 1 == n - 1) || gi == i + 1;
                        float wa = fa ? 0f : (fb ? 1f : 0.5f), wb = fb ? 0f : (fa ? 1f : 0.5f);
                        P[i] += dd * (diff * wa);
                        P[i + 1] -= dd * (diff * wb);
                    }
                }
                if (pinned) P[0] = pin;
                if (pinned2) P[n - 1] = pin2;
                if (gi > 0) P[gi] = gat;
                for (int i = 0; i < n; i++)
                {
                    float g = Gh[i] + 0.01f;
                    if (P[i].y < g)
                    {
                        P[i].y = g;
                        Q[i].x += (P[i].x - Q[i].x) * 0.5f;
                        Q[i].z += (P[i].z - Q[i].z) * 0.5f;
                        Q[i].y = g;
                    }
                }
            }
        }

        // ======================================================================== flying pieces
        Piece Spawn(MarkBake mb, Vector3 p, Quaternion q, Vector3 half, Vector3 v, Vector3 w)
        {
            if (_view == null || _view.Material == null || mb.Vertices == 0) return null;
            while (_pieces.Count >= MAX_PIECES) Kill(_pieces[0]);
            var mesh = MarkingView.ToMesh(mb, "Marking piece");
            var go = new GameObject("Marking piece");
            go.transform.SetParent(transform, false);
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = _view.Material;
            mr.shadowCastingMode = ShadowCastingMode.On;
            var pc = new Piece { go = go, mesh = mesh, p = p, q = q, half = half, v = v, w = w };
            _pieces.Add(pc);
            Place(pc);
            return pc;
        }

        void Kill(Piece pc)
        {
            _pieces.Remove(pc);
            if (pc.go != null) Destroy(pc.go);
            if (pc.mesh != null) Destroy(pc.mesh);
            pc.go = null;
        }

        /// a piece drawn where it is: Godot -> Unity mirrors z, so its rotation mirrors too (x, y, -z, w -> -x, -y, z, w)
        static void Place(Piece pc)
        {
            pc.go.transform.SetPositionAndRotation(GodotSpace.P(pc.p), GodotSpace.WRot(pc.q));
        }

        static readonly Vector3[] CORNERS =
        {
            new Vector3(-1, -1, -1), new Vector3(1, -1, -1), new Vector3(-1, 1, -1), new Vector3(1, 1, -1),
            new Vector3(-1, -1, 1), new Vector3(1, -1, 1), new Vector3(-1, 1, 1), new Vector3(1, 1, 1),
        };

        /// one step of a flying piece: gravity, its corners kept out of the ground with a little bounce and friction, at rest
        /// it sleeps
        void StepPiece(Piece pc, float dt)
        {
            if (pc.asleep) return;
            pc.v += Vector3.down * 9.81f * dt;
            pc.v *= Mathf.Exp(-0.08f * dt);
            pc.p += pc.v * dt;
            float wl = pc.w.magnitude;
            if (wl > 1e-5f) pc.q = Quaternion.AngleAxis(wl * dt * Mathf.Rad2Deg, pc.w / wl) * pc.q;
            float deepest = 0f;
            Vector3 rc = Vector3.zero;
            int hits = 0;
            foreach (var c in CORNERS)
            {
                var r = pc.q * Vector3.Scale(c, pc.half);
                var wp = pc.p + r;
                float g = (float)F.height(wp.x, wp.z);
                if (wp.y < g)
                {
                    hits++;
                    if (g - wp.y > deepest) { deepest = g - wp.y; rc = r; }
                }
            }
            if (hits > 0)
            {
                pc.p.y += deepest;
                var vc = pc.v + Vector3.Cross(pc.w, rc);
                float inv = 3f / Mathf.Max(0.01f, pc.half.sqrMagnitude);   // ~ the box's inverse inertia per unit mass
                if (vc.y < 0f)
                {
                    float j = -vc.y * (1f + (vc.y < -3f ? 0.25f : 0.05f));
                    float kj = 1f / (1f + inv * Vector3.Cross(rc, Vector3.up).sqrMagnitude);
                    pc.v.y += j * kj;
                    pc.w += Vector3.Cross(rc, Vector3.up) * (j * kj * inv);
                    // friction against the slide, the same impulse budget
                    var vt = new Vector3(vc.x, 0f, vc.z);
                    float vtl = vt.magnitude;
                    if (vtl > 1e-4f)
                    {
                        float jt = Mathf.Min(vtl, 0.8f * j) * kj;
                        pc.v -= vt / vtl * jt;
                        pc.w -= Vector3.Cross(rc, vt / vtl) * (jt * inv);
                    }
                }
                pc.w *= Mathf.Exp(-3f * dt * hits);
                pc.v.x *= Mathf.Exp(-1.5f * dt * hits); pc.v.z *= Mathf.Exp(-1.5f * dt * hits);
                if (pc.v.sqrMagnitude < 0.01f && pc.w.sqrMagnitude < 0.05f && hits >= 3) pc.still += dt; else pc.still = 0f;
                if (pc.still > 0.6f) { pc.asleep = true; pc.v = pc.w = Vector3.zero; }
            }
        }

        // ======================================================================== each frame
        void Update()
        {
            if (S == null || F == null) return;
            float dt = Mathf.Min(Time.deltaTime, 1f / 20f);
            if (dt <= 0f) return;
            // pieces: fixed substeps
            int n = Mathf.CeilToInt(dt / (1f / 120f));
            float h = dt / n;
            for (int i = _pieces.Count - 1; i >= 0; i--)
            {
                var pc = _pieces[i];
                pc.life += dt;
                if (pc.life > 120f) { Kill(pc); continue; }
                for (int k = 0; k < n; k++) StepPiece(pc, h);
                Place(pc);
            }
            StepStrips(dt);
            DrawStrips();
        }

        void StepStrips(float dt)
        {
            if (_strips.Count == 0) { _prevFront = pushAt?.Invoke(); return; }
            _frame++;
            _t = _view != null ? _view.Clock : Time.time;
            var wd2 = _view != null ? _view.WindDir : Vector2.right;
            var wdir = new Vector3(wd2.x, 0f, -wd2.y);   // Unity xz -> Godot
            float ws = (_view != null ? _view.WindNow : 4f) * 1.5f;
            var front = pushAt?.Invoke();
            var cam = Camera.main;
            Vector3 eye = cam != null ? GodotSpace.PInv(cam.transform.position) : (front?.axle ?? Vector3.zero);
            var snapped = new List<Strip>();
            for (int si = _strips.Count - 1; si >= 0; si--)
            {
                var s = _strips[si];
                s.age += dt;
                float far = new Vector2(s.P[0].x - eye.x, s.P[0].z - eye.z).magnitude;
                if (far > 180f && s.state != "free" && !s.hung) { _strips.RemoveAt(si); RestoreTape(s.sp); continue; }
                if (far > 180f || (s.pin == null && s.pin2 == null && s.age > 40f)) { _strips.RemoveAt(si); continue; }
                if (s.state == "stretch")
                {
                    string r = Stretch(s, dt, front);
                    if (r == "snap") { _strips.RemoveAt(si); snapped.Add(s); continue; }
                    if (r == "release" && s.hung) { s.state = "hang"; s.grab = -1; s.segs = (float[])s.rest.Clone(); s.twk = 0f; s.hitCd = 0.4f; s.d0 = null; }
                    else if (r == "release") { s.state = "settle"; s.age = 0f; s.grab = -1; s.segs = (float[])s.rest.Clone(); }
                    else continue;   // held: posed exactly, nothing to simulate
                }
                else if (s.state == "settle" && s.age > SETTLE) { _strips.RemoveAt(si); RestoreTape(s.sp); continue; }
                else if (s.state == "hang" && front != null && HitHung(s, front.Value, dt)) continue;   // caught by the bike
                else if (far > 90f) continue;   // out of sight: freeze
                float acc = s.acc + dt;
                if (far > LOD_NEAR && (_frame + si) % LOD_EVERY != 0 && acc < 0.1f) { s.acc = acc; continue; }
                s.acc = 0f;
                if (s.state == "free" || s.state == "hang") s.twk = Mathf.Min(s.twCap, s.twk + acc * 1.5f);   // the foil starts twisting once torn
                if (s.pb != null || s.pb2 != null) Follow(s, acc);
                Step(s, acc / SUB, _t, wdir, ws);
            }
            foreach (var s in snapped) Snap(s);
            _prevFront = front;
        }

        Front? _prevFront;

        /// a hung span (let go at a leaning / flying / pulled-out stake) against the bike's front this frame: the front's
        /// leading edge swept from last frame against each piece of the strip, at the tape's height (tyre to fork top).
        /// Tied at two fixed points it is caught and stretched like a standing span (it can snap); otherwise the bike drags
        /// the pieces it went through along. True = it is held now (posed by Stretch from the next frame)
        bool HitHung(Strip s, Front fr, float dt)
        {
            if (s.hitCd > 0f) { s.hitCd -= dt; return false; }
            if (_prevFront == null) return false;
            var pf = _prevFront.Value;
            var a0 = new Vector2(pf.axle.x + pf.fwd.x * pf.r, pf.axle.z + pf.fwd.z * pf.r);
            var a1 = new Vector2(fr.axle.x + fr.fwd.x * fr.r, fr.axle.z + fr.fwd.z * fr.r);
            var mv = a1 - a0;
            if (mv.sqrMagnitude < 1e-8f) return false;
            var P = s.P;
            int n = P.Length, hit = -1;
            float lo = fr.axle.y - fr.r * 0.95f, hi = fr.axle.y + 1.05f;
            if ((new Vector2(P[0].x, P[0].z) - a1).sqrMagnitude > 400f && (new Vector2(P[n - 1].x, P[n - 1].z) - a1).sqrMagnitude > 400f) return false;
            for (int i = 0; i < n - 1 && hit < 0; i++)
            {
                float y = (P[i].y + P[i + 1].y) * 0.5f;
                if (y < lo || y > hi) continue;
                var b0 = new Vector2(P[i].x, P[i].z); var b1 = new Vector2(P[i + 1].x, P[i + 1].z);
                var e = b1 - b0;
                float den = mv.x * e.y - mv.y * e.x;
                if (Mathf.Abs(den) < 1e-9f) continue;
                var w = b0 - a0;
                float ta = (w.x * e.y - w.y * e.x) / den, tb = (w.x * mv.y - w.y * mv.x) / den;
                if (ta >= 0f && ta <= 1f && tb >= 0f && tb <= 1f) hit = i;
            }
            if (hit < 0) return false;
            var vel = new Vector3(mv.x, 0f, mv.y) / Mathf.Max(dt, 1e-4f);
            vel.y = (fr.axle.y - pf.axle.y) / Mathf.Max(dt, 1e-4f);
            if (s.pin != null && s.pin2 != null && s.pb == null && s.pb2 == null && s.rest != null)
            {
                var A = s.pin.Value; var B = s.pin2.Value;
                var ab = new Vector2(B.x - A.x, B.z - A.z).normalized;
                var nrm = new Vector2(-ab.y, ab.x);
                float dn = Vector2.Dot(mv, nrm);
                s.state = "stretch"; s.nrm = nrm * (dn >= 0f ? 1f : -1f); s.grab = -1; s.d0 = null; s.twk = 0f;
                s.vel = vel; s.strain = -1f; s.sga = -1f;
                return true;
            }
            // loose or tied to a flying stake: the bike shoves what it went through along with it
            float h = s.last;
            for (int j = Mathf.Max(0, hit - 4); j <= Mathf.Min(n - 1, hit + 5); j++)
            {
                float k = 1f - Mathf.Abs(j - hit - 0.5f) / 5.5f;
                s.Q[j] = s.P[j] - vel * (h * 0.8f * k);
            }
            s.hitCd = 0.3f;
            return false;
        }

        // the ribbons: through a Catmull-Rom spline, SUBD pieces a segment, the width twisting along them (Godot
        // TapeStripCs.Build: parallel transport of the width direction, no flips), in one mesh
        readonly List<Vector3> _rv = new List<Vector3>(), _rn = new List<Vector3>();
        readonly List<Color> _rc = new List<Color>();
        readonly List<Vector4> _ru = new List<Vector4>();
        readonly List<int> _ri = new List<int>();
        Vector3[] _cp = new Vector3[0];

        void DrawStrips()
        {
            if (_strips.Count == 0)
            {
                if (_ribbonGo != null && _ribbonGo.activeSelf) _ribbonGo.SetActive(false);
                return;
            }
            if (_ribbon == null)
            {
                _ribbon = new Mesh { name = "Tape strips", indexFormat = IndexFormat.UInt32 };
                _ribbon.MarkDynamic();
                _ribbonGo = new GameObject("Tape strips");
                _ribbonGo.transform.SetParent(transform, false);
                _ribbonGo.AddComponent<MeshFilter>().sharedMesh = _ribbon;
                var mr = _ribbonGo.AddComponent<MeshRenderer>();
                mr.sharedMaterial = _view != null ? _view.Material : null;
                mr.shadowCastingMode = ShadowCastingMode.Off;
            }
            if (!_ribbonGo.activeSelf) _ribbonGo.SetActive(true);
            _ribbonGo.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            _rv.Clear(); _rn.Clear(); _rc.Clear(); _ru.Clear(); _ri.Clear();
            float W = WIDTH / 2f, t = _t;
            foreach (var s in _strips)
            {
                var P0 = s.P;
                int n0 = P0.Length;
                if (n0 < 2) continue;
                int n = (n0 - 1) * SUBD + 1;
                if (_cp.Length < n) _cp = new Vector3[n];
                var P = _cp;
                for (int i = 0; i < n0 - 1; i++)
                {
                    Vector3 pa = P0[Math.Max(0, i - 1)], pb = P0[i], pc = P0[i + 1], pd = P0[Math.Min(n0 - 1, i + 2)];
                    for (int j = 0; j < SUBD; j++)
                    {
                        float u = (float)j / SUBD, u2 = u * u, u3 = u2 * u;
                        P[i * SUBD + j] = 0.5f * (2f * pb + (pc - pa) * u + (2f * pa - 5f * pb + 4f * pc - pd) * u2 + (3f * pb - pa - 3f * pc + pd) * u3);
                    }
                }
                P[n - 1] = P0[n0 - 1];
                Vector3 axPrev = Vector3.zero;
                int b0 = _rv.Count;
                for (int i = 0; i < n; i++)
                {
                    float fi = (float)i / SUBD;
                    var d = (P[Math.Min(n - 1, i + 1)] - P[Math.Max(0, i - 1)]).normalized;
                    Vector3 ax = i == 0 ? s.ax0 - d * Vector3.Dot(s.ax0, d) : axPrev - d * Vector3.Dot(axPrev, d);
                    if (ax.sqrMagnitude < 1e-6f) ax = Vector3.Cross(d, Vector3.up);
                    if (ax.sqrMagnitude < 1e-8f) ax = Vector3.right;
                    ax.Normalize();
                    if (i == 0) s.ax0 = ax;
                    axPrev = ax;
                    var bx = Vector3.Cross(ax, d);
                    float twa = (Mathf.Sin(s.tp + t * s.tr - fi * s.tk) * s.ta
                        + Mathf.Sin(t * s.tr * 0.37f + fi * s.tk * 2.3f + s.tw[Math.Min(n0 - 1, (int)fi)] * 0.15f) * s.ta * 0.5f
                        + fi * s.td * 0.2f + (t - s.tb) * s.td) * s.twk;
                    var e = bx * (Mathf.Cos(twa) * W) + ax * (Mathf.Sin(twa) * W);
                    var nn = Vector3.Cross(d, e).normalized;
                    int seg = Math.Min(n0 - 2, (int)fi);
                    var col = s.cols[Math.Min(s.cols.Length - 1, seg)];
                    var cc = new Color(col[0], col[1], col[2], 1f);
                    var un = GodotSpace.W(nn);
                    _rv.Add(GodotSpace.P(P[i] + e)); _rv.Add(GodotSpace.P(P[i] - e));
                    _rn.Add(un); _rn.Add(un);
                    _rc.Add(cc); _rc.Add(cc);
                    _ru.Add(Vector4.zero); _ru.Add(Vector4.zero);
                }
                for (int i = 0; i < n - 1; i++)
                {
                    int a = b0 + 2 * i;
                    _ri.Add(a); _ri.Add(a + 2); _ri.Add(a + 1);
                    _ri.Add(a + 2); _ri.Add(a + 3); _ri.Add(a + 1);
                }
            }
            _ribbon.Clear();
            _ribbon.SetVertices(_rv);
            _ribbon.SetNormals(_rn);
            _ribbon.SetColors(_rc);
            _ribbon.SetUVs(0, _ru); _ribbon.SetUVs(1, _ru); _ribbon.SetUVs(2, _ru); _ribbon.SetUVs(3, _ru);
            _ribbon.SetTriangles(_ri, 0);
            _ribbon.RecalculateBounds();
        }

        /// (tests) strips flying / held, pieces flying
        public int Strips => _strips.Count;
        public int Held { get { int k = 0; foreach (var s in _strips) if (s.state == "stretch") k++; return k; } }
        public int Pieces => _pieces.Count;
        public float MaxStrain { get { float m = -1f; foreach (var s in _strips) m = Mathf.Max(m, s.strain); return m; } }

        void OnDestroy()
        {
            foreach (var pc in _pieces.ToArray()) Kill(pc);
            if (_ribbon != null) Destroy(_ribbon);
        }
    }
}
