using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;
using UnityEngine;

namespace Runout.Game
{
    /// What the instant replay recorded: what was DRAWN (not the inputs), so it replays exactly what was seen whatever the
    /// physics, the rider's pose solver or the crash did, and nothing in a replay can change the ride.
    ///   - roots = the bike and the rider; every transform under them is a node. A root is kept in absolute (sim / Godot)
    ///     coordinates (the floating origin moves Unity's world under a long ride), the rest as local transforms
    ///   - a segment = one fixed list of nodes; its base = every node's transform at its start. Per sample only the nodes
    ///     that have moved off their base since are stored (`moving`, append-only), + scale for the few whose scale moves
    ///   - active on / off: a full mask kept whenever one changes (a wheel knocked off, the drivetrain hidden)
    ///   - per sample a sound row (the state the ride's sound reads), and the sound's one-shots as events
    ///   - the hierarchy changed (a part added / removed / re-parented) = a new segment: never a part on another's track
    /// 60 samples a second (slow motion stays smooth), the last MAX_SECS kept (~8 MB a minute).
    public sealed class ReplayTrack
    {
        public const float RATE = 60f;
        public const float MAX_SECS = 300f;
        public const int AUD = 18;   // the sound row (see ReplayMode.AudioRow)
        const int PAGE = 1 << 16;

        public sealed class Segment
        {
            public Transform[] nodes;
            public string[] paths;
            public int roots;
            public Vector3[] bPos, bScl;
            public Quaternion[] bRot;
            public bool[] bAct, isMoving, isScaled;
            public readonly List<int> moving = new List<int>(), scaled = new List<int>();
            public readonly List<int> actAt = new List<int>();      // sample index (absolute) of each mask
            public readonly List<bool[]> actMask = new List<bool[]>();
            public bool[] lastAct;
            public int lastSample = -1;
        }

        public struct Sample { public float t; public int seg, nMove, nScale; public long off; }
        public struct Event { public float t; public int kind; public double a, b; }

        public readonly List<Segment> segs = new List<Segment>();
        readonly List<Sample> _s = new List<Sample>();
        int _head;                                          // first live sample (older ones trimmed)
        long _sAbs;                                         // absolute index of _s[0]
        readonly List<float[]> _pages = new List<float[]>();
        long _pageBase;                                     // float index of _pages[0][0]
        long _end;                                          // next free float index
        public readonly List<Event> events = new List<Event>();
        public readonly List<SimState> snaps = new List<SimState>();
        public ReplayInfo info = new ReplayInfo();

        public int Count => _s.Count - _head;
        public float T0 => Count > 0 ? _s[_head].t : 0f;
        public float T1 => Count > 0 ? _s[_s.Count - 1].t : 0f;
        public float Length => T1 - T0;
        public Sample S(int i) => _s[_head + i];
        public long MemoryBytes => (_pages.Count * (long)PAGE) * 4 + _s.Count * 24L;

        // ------------------------------------------------------------------------------------------- float store
        void Put(float v)
        {
            long rel = _end - _pageBase;
            int p = (int)(rel / PAGE);
            while (p >= _pages.Count) _pages.Add(new float[PAGE]);
            _pages[p][rel % PAGE] = v;
            _end++;
        }
        public float F(long i)
        {
            long rel = i - _pageBase;
            if (rel < 0) return 0f;
            int p = (int)(rel / PAGE);
            if (p >= _pages.Count) return 0f;
            return _pages[p][rel % PAGE];
        }

        // ------------------------------------------------------------------------------------------- recording
        static readonly List<Transform> _tmp = new List<Transform>(512);

        static void Gather(Transform[] roots, List<Transform> into)
        {
            into.Clear();
            foreach (var r in roots) into.Add(r);
            foreach (var r in roots)
            {
                if (r == null) continue;
                r.GetComponentsInChildren(true, _gather);
                foreach (var t in _gather) if (t != r) into.Add(t);
            }
        }
        static readonly List<Transform> _gather = new List<Transform>(512);

        Segment NewSegment(Transform[] roots, List<Transform> nodes)
        {
            var sg = new Segment { roots = roots.Length, nodes = nodes.ToArray() };
            int n = sg.nodes.Length;
            sg.bPos = new Vector3[n]; sg.bScl = new Vector3[n]; sg.bRot = new Quaternion[n]; sg.bAct = new bool[n];
            sg.isMoving = new bool[n]; sg.isScaled = new bool[n]; sg.lastAct = new bool[n];
            sg.paths = new string[n];
            for (int i = 0; i < n; i++)
            {
                var t = sg.nodes[i];
                if (t == null) continue;
                Read(sg, i, t, out sg.bPos[i], out sg.bRot[i]);
                sg.bScl[i] = t.localScale;
                sg.bAct[i] = sg.lastAct[i] = t.gameObject.activeSelf;
                sg.paths[i] = PathOf(roots, t);
                if (i < sg.roots) { sg.isMoving[i] = true; sg.moving.Add(i); }
            }
            segs.Add(sg);
            return sg;
        }

        static void Read(Segment sg, int i, Transform t, out Vector3 pos, out Quaternion rot)
        {
            if (i < sg.roots) { pos = GodotSpace.PInv(t.position); rot = t.rotation; }
            else { pos = t.localPosition; rot = t.localRotation; }
        }

        static bool Same(Segment sg, List<Transform> nodes)
        {
            if (sg == null || sg.nodes.Length != nodes.Count) return false;
            for (int i = 0; i < nodes.Count; i++)
            {
                if (!ReferenceEquals(sg.nodes[i], nodes[i])) return false;
                if (sg.nodes[i] == null) return false;   // (destroyed since)
            }
            return true;
        }

        /// one sample: t = the ride's clock (s), roots = bike, rider; aud = the sound row (AUD floats)
        public void Capture(float t, Transform[] roots, float[] aud)
        {
            if (Count > 0 && t <= T1) return;   // (time must go forward)
            Gather(roots, _tmp);
            Segment sg = segs.Count > 0 ? segs[segs.Count - 1] : null;
            if (!Same(sg, _tmp)) sg = NewSegment(roots, _tmp);
            int segIdx = segs.Count - 1;
            long sampleAbs = _sAbs + _s.Count;
            int n = sg.nodes.Length;
            for (int i = 0; i < n; i++)
            {
                var tr = sg.nodes[i];
                if (tr == null) continue;
                if (!sg.isMoving[i])
                {
                    Read(sg, i, tr, out var p, out var r);
                    if ((p - sg.bPos[i]).sqrMagnitude > 1e-12f || Mathf.Abs(Quaternion.Dot(r, sg.bRot[i])) < 0.9999999f)
                    { sg.isMoving[i] = true; sg.moving.Add(i); }
                }
                if (!sg.isScaled[i] && (tr.localScale - sg.bScl[i]).sqrMagnitude > 1e-12f) { sg.isScaled[i] = true; sg.scaled.Add(i); }
                bool act = tr.gameObject.activeSelf;
                if (act != sg.lastAct[i])
                {
                    var mask = new bool[n];
                    for (int k = 0; k < n; k++) mask[k] = sg.nodes[k] != null && sg.nodes[k].gameObject.activeSelf;
                    sg.actAt.Add((int)sampleAbs); sg.actMask.Add(mask);
                    Array.Copy(mask, sg.lastAct, n);
                }
            }
            var s = new Sample { t = t, seg = segIdx, nMove = sg.moving.Count, nScale = sg.scaled.Count, off = _end };
            for (int k = 0; k < AUD; k++) Put(aud != null && k < aud.Length ? aud[k] : 0f);
            foreach (int i in sg.moving)
            {
                var tr = sg.nodes[i];
                Vector3 p; Quaternion r;
                if (tr != null) Read(sg, i, tr, out p, out r); else { p = sg.bPos[i]; r = sg.bRot[i]; }
                Put(p.x); Put(p.y); Put(p.z); Put(r.x); Put(r.y); Put(r.z); Put(r.w);
            }
            foreach (int i in sg.scaled)
            {
                var tr = sg.nodes[i];
                Vector3 c = tr != null ? tr.localScale : sg.bScl[i];
                Put(c.x); Put(c.y); Put(c.z);
            }
            sg.lastSample = (int)sampleAbs;
            _s.Add(s);
            Trim();
        }

        public void AddEvent(float t, int kind, double a, double b) => events.Add(new Event { t = t, kind = kind, a = a, b = b });

        void Trim()
        {
            if (Count < 2) return;
            float keep = T1 - MAX_SECS;
            while (Count > 2 && _s[_head].t < keep) _head++;
            float t0 = T0;
            int e = 0; while (e < events.Count && events[e].t < t0) e++;
            if (e > 0) events.RemoveRange(0, e);
            int sn = 0; while (sn < snaps.Count && snaps[sn].time < t0) sn++;
            if (sn > 0) snaps.RemoveRange(0, sn);
            // pages wholly before the first live sample
            long first = _s[_head].off;
            while (_pages.Count > 1 && first - _pageBase >= PAGE) { _pages.RemoveAt(0); _pageBase += PAGE; }
            if (_head > 8192) { _s.RemoveRange(0, _head); _sAbs += _head; _head = 0; }
        }

        /// drop everything after t (ride from here: the ride goes on from there)
        public void CutAfter(float t)
        {
            while (_s.Count - _head > 1 && _s[_s.Count - 1].t > t) _s.RemoveAt(_s.Count - 1);
            if (_s.Count > _head) _end = _s[_s.Count - 1].off + SampleFloats(_s[_s.Count - 1]);
            events.RemoveAll(ev => ev.t > t);
            snaps.RemoveAll(sn => sn.time > t);
            long lastAbs = _sAbs + _s.Count - 1;
            foreach (var sg in segs)
                for (int k = sg.actAt.Count - 1; k >= 0; k--)
                    if (sg.actAt[k] > lastAbs) { sg.actAt.RemoveAt(k); sg.actMask.RemoveAt(k); }
            // (segments past the last sample: the live hierarchy starts a fresh one on its next sample)
            int lastSeg = _s.Count > _head ? _s[_s.Count - 1].seg : -1;
            if (segs.Count - 1 > lastSeg) segs.RemoveRange(lastSeg + 1, segs.Count - 1 - lastSeg);
            if (lastSeg >= 0)
            {
                var sg = segs[lastSeg];
                for (int i = 0; i < sg.lastAct.Length; i++) sg.lastAct[i] = ActAt(sg, (int)lastAbs, i);
                // (the moving lists keep their nodes: an extra moving node only costs its bytes)
            }
        }

        static int SampleFloats(Sample s) => AUD + s.nMove * 7 + s.nScale * 3;

        public void Clear()
        {
            segs.Clear(); _s.Clear(); _head = 0; _sAbs = 0; _pages.Clear(); _pageBase = 0; _end = 0;
            events.Clear(); snaps.Clear(); _applied = null;
        }

        // ------------------------------------------------------------------------------------------- playback
        /// the sample at or before t (index into the live samples)
        public int Find(float t)
        {
            int lo = _head, hi = _s.Count - 1;
            if (hi < lo) return -1;
            if (t <= _s[lo].t) return 0;
            if (t >= _s[hi].t) return hi - _head;
            while (hi - lo > 1)
            {
                int m = (lo + hi) >> 1;
                if (_s[m].t <= t) lo = m; else hi = m;
            }
            return lo - _head;
        }

        public float Aud(int i, int k) => F(S(i).off + k);

        /// the sound row at t (interpolated; flags from the nearer sample)
        public void AudAt(float t, float[] into)
        {
            int i = Find(t);
            if (i < 0) return;
            int j = Mathf.Min(i + 1, Count - 1);
            var a = S(i); var b = S(j);
            float k = b.t > a.t ? Mathf.Clamp01((t - a.t) / (b.t - a.t)) : 0f;
            for (int c = 0; c < AUD && c < into.Length; c++) into[c] = Mathf.Lerp(F(a.off + c), F(b.off + c), k);
        }

        Segment _applied;

        static bool ActAt(Segment sg, int sampleAbs, int node)
        {
            int lo = 0, hi = sg.actAt.Count - 1, best = -1;
            while (lo <= hi) { int m = (lo + hi) >> 1; if (sg.actAt[m] <= sampleAbs) { best = m; lo = m + 1; } else hi = m - 1; }
            return best >= 0 ? sg.actMask[best][node] : sg.bAct[node];
        }

        /// draw the recording at time t
        public void Apply(float t)
        {
            int i = Find(t);
            if (i < 0) return;
            int j = Mathf.Min(i + 1, Count - 1);
            Sample a = S(i), b = S(j);
            if (b.seg != a.seg) b = a;
            var sg = segs[a.seg];
            float k = b.t > a.t ? Mathf.Clamp01((t - a.t) / (b.t - a.t)) : 0f;
            // a jump (a reset, a respawn): no blend across it
            if (a.off != b.off)
            {
                float dx = F(b.off) - F(a.off), dz = F(b.off + 2) - F(a.off + 2);
                if (dx * dx + dz * dz > 25f) { if (k >= 0.5f) a = b; k = 0f; }
            }
            if (!ReferenceEquals(_applied, sg))
            {
                // a fresh segment: everything on its base first
                for (int n = 0; n < sg.nodes.Length; n++)
                {
                    var tr = sg.nodes[n];
                    if (tr == null) continue;
                    if (n < sg.roots) tr.SetPositionAndRotation(GodotSpace.P(sg.bPos[n]), sg.bRot[n]);
                    else tr.SetLocalPositionAndRotation(sg.bPos[n], sg.bRot[n]);
                    tr.localScale = sg.bScl[n];
                }
                _applied = sg;
            }
            int sAbs = (int)(_sAbs + _head + i);
            for (int n = 0; n < sg.nodes.Length; n++)
            {
                var tr = sg.nodes[n];
                if (tr == null) continue;
                bool on = ActAt(sg, k >= 0.5f ? sAbs + 1 : sAbs, n);
                if (tr.gameObject.activeSelf != on) tr.gameObject.SetActive(on);
            }
            for (int m = 0; m < sg.moving.Count; m++)
            {
                int n = sg.moving[m];
                var tr = sg.nodes[n];
                if (tr == null) continue;
                Vector3 p0 = Pos(a, m, sg), p1 = Pos(b, m, sg);
                Quaternion r0 = Rot(a, m, sg), r1 = Rot(b, m, sg);
                Vector3 p = Vector3.LerpUnclamped(p0, p1, k);
                Quaternion r = Quaternion.SlerpUnclamped(r0, r1, k);
                if (!IsFinite(p) || !IsFinite(r)) continue;
                if (n < sg.roots) tr.SetPositionAndRotation(GodotSpace.P(p), r);
                else tr.SetLocalPositionAndRotation(p, r);
            }
            for (int m = 0; m < sg.scaled.Count; m++)
            {
                int n = sg.scaled[m];
                var tr = sg.nodes[n];
                if (tr == null) continue;
                Vector3 c = Vector3.Lerp(Scl(a, m, sg), Scl(b, m, sg), k);
                if (IsFinite(c)) tr.localScale = c;
            }
        }

        /// forget which segment is on the nodes (they were moved by someone else: the live ride)
        public void Invalidate() => _applied = null;

        Vector3 Pos(Sample s, int m, Segment sg)
        {
            if (m >= s.nMove) return sg.bPos[sg.moving[m]];
            long o = s.off + AUD + m * 7;
            return new Vector3(F(o), F(o + 1), F(o + 2));
        }
        Quaternion Rot(Sample s, int m, Segment sg)
        {
            if (m >= s.nMove) return sg.bRot[sg.moving[m]];
            long o = s.off + AUD + m * 7 + 3;
            var q = new Quaternion(F(o), F(o + 1), F(o + 2), F(o + 3));
            float l = Mathf.Sqrt(q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w);
            return l > 1e-6f ? new Quaternion(q.x / l, q.y / l, q.z / l, q.w / l) : Quaternion.identity;
        }
        Vector3 Scl(Sample s, int m, Segment sg)
        {
            if (m >= s.nScale) return sg.bScl[sg.scaled[m]];
            long o = s.off + AUD + s.nMove * 7 + m * 3;
            return new Vector3(F(o), F(o + 1), F(o + 2));
        }

        /// the ride's (sim) position at t: the sound row's x y z (the physics' bike, also the crashed bike's)
        public Vector3 PathAt(float t)
        {
            int i = Find(t);
            if (i < 0) return Vector3.zero;
            int j = Mathf.Min(i + 1, Count - 1);
            Sample a = S(i), b = S(j);
            float k = b.t > a.t ? Mathf.Clamp01((t - a.t) / (b.t - a.t)) : 0f;
            var pa = new Vector3(F(a.off), F(a.off + 1), F(a.off + 2));
            var pb = new Vector3(F(b.off), F(b.off + 1), F(b.off + 2));
            if ((pa - pb).sqrMagnitude > 25f) return k < 0.5f ? pa : pb;
            return Vector3.Lerp(pa, pb, k);
        }

        static bool IsFinite(Vector3 v) => !(float.IsNaN(v.x) || float.IsNaN(v.y) || float.IsNaN(v.z) || float.IsInfinity(v.x) || float.IsInfinity(v.y) || float.IsInfinity(v.z));
        static bool IsFinite(Quaternion q) => !(float.IsNaN(q.x) || float.IsNaN(q.y) || float.IsNaN(q.z) || float.IsNaN(q.w));

        // ------------------------------------------------------------------------------------------- paths
        /// "<root>/name~k/name~k": k = which of the siblings with that name (generated names are fine as long as the
        /// hierarchy is built the same way)
        static string PathOf(Transform[] roots, Transform t)
        {
            var parts = new List<string>();
            Transform c = t;
            int root = -1;
            while (c != null)
            {
                root = Array.IndexOf(roots, c);
                if (root >= 0) break;
                var p = c.parent;
                int k = 0;
                if (p != null)
                    for (int i = 0; i < c.GetSiblingIndex(); i++) if (p.GetChild(i).name == c.name) k++;
                parts.Add(c.name + "~" + k);
                c = p;
            }
            parts.Reverse();
            return root + (parts.Count > 0 ? "/" + string.Join("/", parts) : "");
        }

        static Transform Resolve(Transform[] roots, string path)
        {
            if (string.IsNullOrEmpty(path)) return null;
            string[] parts = path.Split('/');
            if (!int.TryParse(parts[0], out int r) || r < 0 || r >= roots.Length) return null;
            Transform c = roots[r];
            for (int i = 1; i < parts.Length && c != null; i++)
            {
                int cut = parts[i].LastIndexOf('~');
                if (cut < 0) return null;
                string name = parts[i].Substring(0, cut);
                if (!int.TryParse(parts[i].Substring(cut + 1), out int k)) return null;
                Transform hit = null;
                for (int ch = 0, seen = 0; ch < c.childCount; ch++)
                {
                    var x = c.GetChild(ch);
                    if (x.name != name) continue;
                    if (seen++ == k) { hit = x; break; }
                }
                c = hit;
            }
            return c;
        }

        // ------------------------------------------------------------------------------------------- files
        const uint MAGIC = 0x50524E52;   // "RNRP"
        const int VERSION = 1;

        public void Save(string path)
        {
            if (Count < 2) throw new InvalidOperationException("nothing recorded");
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string tmp = path + ".part";
            using (var fs = File.Create(tmp))
            using (var gz = new GZipStream(fs, System.IO.Compression.CompressionLevel.Fastest))
            using (var w = new BinaryWriter(gz, Encoding.UTF8))
            {
                w.Write(MAGIC); w.Write(VERSION);
                info.length = Length;
                info.Write(w);
                // only the segments the live samples use, renumbered
                int s0 = S(0).seg, s1 = S(Count - 1).seg;
                long firstAbs = _sAbs + _head;
                w.Write(s1 - s0 + 1);
                for (int g = s0; g <= s1; g++)
                {
                    var sg = segs[g];
                    w.Write(sg.roots); w.Write(sg.nodes.Length);
                    for (int i = 0; i < sg.nodes.Length; i++)
                    {
                        w.Write(sg.paths[i] ?? "");
                        W(w, sg.bPos[i]); W(w, sg.bRot[i]); W(w, sg.bScl[i]); w.Write(sg.bAct[i]);
                    }
                    w.Write(sg.moving.Count); foreach (int m in sg.moving) w.Write(m);
                    w.Write(sg.scaled.Count); foreach (int m in sg.scaled) w.Write(m);
                    int na = 0;
                    for (int k = 0; k < sg.actAt.Count; k++) if (sg.actAt[k] >= firstAbs) na++;
                    // (the mask in force at the first sample, as the base of a saved segment)
                    bool[] start = new bool[sg.nodes.Length];
                    for (int i = 0; i < start.Length; i++) start[i] = ActAt(sg, (int)firstAbs, i);
                    for (int i = 0; i < start.Length; i++) w.Write(start[i]);
                    w.Write(na);
                    for (int k = 0; k < sg.actAt.Count; k++)
                        if (sg.actAt[k] >= firstAbs)
                        {
                            w.Write((int)(sg.actAt[k] - firstAbs));
                            foreach (bool b in sg.actMask[k]) w.Write(b);
                        }
                }
                w.Write(Count);
                for (int i = 0; i < Count; i++)
                {
                    var s = S(i);
                    w.Write(s.t); w.Write(s.seg - s0); w.Write(s.nMove); w.Write(s.nScale);
                    int nf = SampleFloats(s);
                    for (int k = 0; k < nf; k++) w.Write(F(s.off + k));
                }
                w.Write(events.Count);
                foreach (var e in events) { w.Write(e.t); w.Write(e.kind); w.Write(e.a); w.Write(e.b); }
                w.Write(MAGIC);   // (a cut-off file is caught on loading)
            }
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        public static ReplayInfo ReadInfo(string path)
        {
            using (var fs = File.OpenRead(path))
            using (var gz = new GZipStream(fs, CompressionMode.Decompress))
            using (var r = new BinaryReader(gz, Encoding.UTF8))
            {
                if (r.ReadUInt32() != MAGIC) throw new InvalidDataException("not a replay");
                if (r.ReadInt32() != VERSION) throw new InvalidDataException("a replay of another version");
                return ReplayInfo.Read(r);
            }
        }

        /// loads a file onto this scene's roots (bike, rider); throws on a bad / cut-off file
        public static ReplayTrack Load(string path, Transform[] roots, out int unresolved)
        {
            unresolved = 0;
            var tr = new ReplayTrack();
            using (var fs = File.OpenRead(path))
            using (var gz = new GZipStream(fs, CompressionMode.Decompress))
            using (var r = new BinaryReader(gz, Encoding.UTF8))
            {
                if (r.ReadUInt32() != MAGIC) throw new InvalidDataException("not a replay");
                if (r.ReadInt32() != VERSION) throw new InvalidDataException("a replay of another version");
                tr.info = ReplayInfo.Read(r);
                int ns = Check(r.ReadInt32(), 1, 100000);
                for (int g = 0; g < ns; g++)
                {
                    var sg = new Segment { roots = Check(r.ReadInt32(), 0, 8) };
                    int n = Check(r.ReadInt32(), 0, 100000);
                    sg.nodes = new Transform[n]; sg.paths = new string[n];
                    sg.bPos = new Vector3[n]; sg.bScl = new Vector3[n]; sg.bRot = new Quaternion[n]; sg.bAct = new bool[n];
                    sg.isMoving = new bool[n]; sg.isScaled = new bool[n]; sg.lastAct = new bool[n];
                    for (int i = 0; i < n; i++)
                    {
                        sg.paths[i] = r.ReadString();
                        sg.bPos[i] = RV(r); sg.bRot[i] = RQ(r); sg.bScl[i] = RV(r); sg.bAct[i] = r.ReadBoolean();
                        sg.nodes[i] = Resolve(roots, sg.paths[i]);
                        if (sg.nodes[i] == null) unresolved++;
                    }
                    int nm = Check(r.ReadInt32(), 0, n);
                    for (int k = 0; k < nm; k++) { int m = Check(r.ReadInt32(), 0, n - 1); sg.moving.Add(m); sg.isMoving[m] = true; }
                    int nsc = Check(r.ReadInt32(), 0, n);
                    for (int k = 0; k < nsc; k++) { int m = Check(r.ReadInt32(), 0, n - 1); sg.scaled.Add(m); sg.isScaled[m] = true; }
                    for (int i = 0; i < n; i++) sg.bAct[i] = r.ReadBoolean();
                    int na = Check(r.ReadInt32(), 0, 10000000);
                    for (int k = 0; k < na; k++)
                    {
                        sg.actAt.Add(r.ReadInt32());
                        var mask = new bool[n];
                        for (int i = 0; i < n; i++) mask[i] = r.ReadBoolean();
                        sg.actMask.Add(mask);
                    }
                    tr.segs.Add(sg);
                }
                int cnt = Check(r.ReadInt32(), 2, 100000000);
                float last = float.NegativeInfinity;
                for (int i = 0; i < cnt; i++)
                {
                    var s = new Sample { t = r.ReadSingle(), seg = Check(r.ReadInt32(), 0, ns - 1), nMove = r.ReadInt32(), nScale = r.ReadInt32(), off = tr._end };
                    var sg = tr.segs[s.seg];
                    if (s.nMove < 0 || s.nMove > sg.moving.Count || s.nScale < 0 || s.nScale > sg.scaled.Count) throw new InvalidDataException("bad sample");
                    if (!(s.t > last)) throw new InvalidDataException("time out of order");
                    last = s.t;
                    int nf = SampleFloats(s);
                    for (int k = 0; k < nf; k++) tr.Put(r.ReadSingle());
                    tr._s.Add(s);
                }
                int ne = Check(r.ReadInt32(), 0, 10000000);
                for (int i = 0; i < ne; i++) tr.events.Add(new Event { t = r.ReadSingle(), kind = r.ReadInt32(), a = r.ReadDouble(), b = r.ReadDouble() });
                if (r.ReadUInt32() != MAGIC) throw new InvalidDataException("the file is cut off");
            }
            return tr;
        }

        static int Check(int v, int lo, int hi)
        {
            if (v < lo || v > hi) throw new InvalidDataException("bad replay data");
            return v;
        }
        static void W(BinaryWriter w, Vector3 v) { w.Write(v.x); w.Write(v.y); w.Write(v.z); }
        static void W(BinaryWriter w, Quaternion q) { w.Write(q.x); w.Write(q.y); w.Write(q.z); w.Write(q.w); }
        static Vector3 RV(BinaryReader r) => new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
        static Quaternion RQ(BinaryReader r) => new Quaternion(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    }

    /// what a saved replay needs to build its world again + what the list shows
    public sealed class ReplayInfo
    {
        public string scene = "", date = "";
        public long seed;
        public int biome;
        public float jumps = 1f, twist = 1f, rolling = 1f, grade = 1f, length, topSpeed, airTime;
        public int crashes;

        public void Write(BinaryWriter w)
        {
            w.Write(scene); w.Write(date); w.Write(seed); w.Write(biome);
            w.Write(jumps); w.Write(twist); w.Write(rolling); w.Write(grade);
            w.Write(length); w.Write(topSpeed); w.Write(airTime); w.Write(crashes);
        }
        public static ReplayInfo Read(BinaryReader r) => new ReplayInfo
        {
            scene = r.ReadString(), date = r.ReadString(), seed = r.ReadInt64(), biome = r.ReadInt32(),
            jumps = r.ReadSingle(), twist = r.ReadSingle(), rolling = r.ReadSingle(), grade = r.ReadSingle(),
            length = r.ReadSingle(), topSpeed = r.ReadSingle(), airTime = r.ReadSingle(), crashes = r.ReadInt32(),
        };
    }
}
