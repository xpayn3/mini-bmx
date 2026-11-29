using System;
using System.Collections.Generic;

namespace Runout.World
{
    /// Ruts + tyre prints (Godot world/RutFieldCs.cs, ported engine-free): the ground dug in where tyres roll, deeper with
    /// every pass (MX vs ATV-style), and the tread pressed into it. A sparse set of TILE x TILE-cell tiles (CELL m each,
    /// made only where something rolled, oldest dropped past MAX_TILES), each cell a depth in m (+ = dug in, - = the lip of
    /// dirt pushed up beside a groove). Stamp() per tyre per physics step, Depth() for every ground height the physics
    /// reads near the bike, TileHalves() for the ground shader's window. Sim (Godot) coordinates. Main thread only.
    /// Every point is dug once per pass: a stamp covers only the cells whose nearest point on the tyre's path is on this
    /// step's stretch (prev -> now, the start excluded), so standing still digs nothing and steps don't double up.
    public sealed class RutField
    {
        public const int TILE = 160;          // cells per tile side
        public const float CELL = 0.05f;      // m: a tile is 8 m
        public const int MAX_TILES = 256;     // a ride keeps its ruts ~2 km back
        public const float NO_E = 9f;         // "no print near this cell"

        readonly Dictionary<long, float[]> _tiles = new Dictionary<long, float[]>();
        readonly Dictionary<long, TrackTile> _tracks = new Dictionary<long, TrackTile>();
        readonly LinkedList<long> _age = new LinkedList<long>();   // most recently dug last
        readonly Dictionary<long, LinkedListNode<long>> _ageNode = new Dictionary<long, LinkedListNode<long>>();
        readonly HashSet<long> _dirty = new HashSet<long>();
        readonly Dictionary<int, (float x, float z)> _last = new Dictionary<int, (float, float)>();
        readonly Dictionary<int, (float x, float z)> _lastT = new Dictionary<int, (float, float)>();
        float _minX = float.PositiveInfinity, _minZ = float.PositiveInfinity, _maxX = float.NegativeInfinity, _maxZ = float.NegativeInfinity;

        /// Tyre prints per cell: E = signed distance (m) to the edge of the prints (< 0 inside), kept as the UNION of every
        /// print (min) so it interpolates cleanly between 5 cm cells where prints overlap (a signed distance field); then
        /// strength, skid smear 0..1, blood, and the direction as a doubled angle (cos 2a, sin 2a: continuous whichever way it
        /// ran). Half floats (ushort bits), ~300 KB a tile.
        sealed class TrackTile
        {
            public readonly ushort[] E = new ushort[TILE * TILE], S = new ushort[TILE * TILE], M = new ushort[TILE * TILE],
                B = new ushort[TILE * TILE], C2 = new ushort[TILE * TILE], S2 = new ushort[TILE * TILE];
            public TrackTile() { ushort e = HalfBits.To(NO_E); for (int i = 0; i < E.Length; i++) E[i] = e; }
        }

        static long Key(int tx, int tz) => ((long)tx << 32) ^ (uint)tz;
        public int TileCount => _tiles.Count;

        public void Clear()
        {
            _tiles.Clear(); _tracks.Clear(); _age.Clear(); _ageNode.Clear(); _dirty.Clear(); _last.Clear(); _lastT.Clear();
            _minX = _minZ = float.PositiveInfinity; _maxX = _maxZ = float.NegativeInfinity;
        }

        float[] TileFor(int tx, int tz, bool make)
        {
            long k = Key(tx, tz);
            if (_tiles.TryGetValue(k, out var t))
            {
                if (make) { _age.Remove(_ageNode[k]); _ageNode[k] = _age.AddLast(k); }
                return t;
            }
            if (!make) return null;
            t = new float[TILE * TILE];
            _tiles[k] = t;
            _ageNode[k] = _age.AddLast(k);
            if (_tiles.Count > MAX_TILES)
            {
                long old = _age.First.Value;
                _age.RemoveFirst(); _ageNode.Remove(old); _tiles.Remove(old); _tracks.Remove(old); _dirty.Add(old);
            }
            float x0 = tx * TILE * CELL, z0 = tz * TILE * CELL, x1 = x0 + TILE * CELL, z1 = z0 + TILE * CELL;
            _minX = Math.Min(_minX, x0); _minZ = Math.Min(_minZ, z0); _maxX = Math.Max(_maxX, x1); _maxZ = Math.Max(_maxZ, z1);
            return t;
        }

        float Cell(int ix, int iz)
        {
            int tx = (int)Math.Floor((double)ix / TILE), tz = (int)Math.Floor((double)iz / TILE);
            var t = TileFor(tx, tz, false);
            if (t == null) return 0f;
            return t[(iz - tz * TILE) * TILE + (ix - tx * TILE)];
        }

        /// how far the ground is dug in here (m, bilinear; - = a lip)
        public float Depth(double xd, double zd)
        {
            float x = (float)xd, z = (float)zd;
            if (x < _minX || x > _maxX || z < _minZ || z > _maxZ) return 0f;
            float fx = x / CELL - 0.5f, fz = z / CELL - 0.5f;
            int ix = (int)Math.Floor(fx), iz = (int)Math.Floor(fz);
            float u = fx - ix, v = fz - iz;
            float a = Cell(ix, iz), b = Cell(ix + 1, iz), c = Cell(ix, iz + 1), d = Cell(ix + 1, iz + 1);
            return (a + (b - a) * u) + ((c + (d - c) * u) - (a + (b - a) * u)) * v;
        }

        /// a tyre (id) rolled to (x, z): dig its stretch since the last call. halfW = the groove's half width (m), add = depth
        /// this pass adds in its middle (m), maxD = how deep it can get here, lip = share of add pushed up beside it.
        /// A jump > 1 m since the last call (respawn, reset) = a new start, nothing dug.
        public void Stamp(int id, float x, float z, float halfW, float add, float maxD, float lip)
        {
            if (!_last.TryGetValue(id, out var a) || Dist(a.x, a.z, x, z) > 1.0f) { _last[id] = (x, z); return; }
            float sx = x - a.x, sz = z - a.z, len = (float)Math.Sqrt(sx * sx + sz * sz);
            if (len < 0.01f) return;   // (not moved: no digging, the start stays where it was)
            _last[id] = (x, z);
            float dx = sx / len, dz = sz / len;
            float lipW = halfW * 0.7f, reach = halfW + lipW;
            int ix0 = (int)Math.Floor((Math.Min(a.x, x) - reach) / CELL), ix1 = (int)Math.Floor((Math.Max(a.x, x) + reach) / CELL);
            int iz0 = (int)Math.Floor((Math.Min(a.z, z) - reach) / CELL), iz1 = (int)Math.Floor((Math.Max(a.z, z) + reach) / CELL);
            for (int iz = iz0; iz <= iz1; iz++)
                for (int ix = ix0; ix <= ix1; ix++)
                {
                    float cx = (ix + 0.5f) * CELL - a.x, cz = (iz + 0.5f) * CELL - a.z;
                    float t = cx * dx + cz * dz;
                    if (t <= 0f || t > len) continue;   // this cell belongs to another step's stretch
                    float off = Math.Abs(cx * -dz + cz * dx);
                    if (off > reach) continue;
                    int tx = (int)Math.Floor((double)ix / TILE), tz = (int)Math.Floor((double)iz / TILE);
                    var tile = TileFor(tx, tz, true);
                    int i = (iz - tz * TILE) * TILE + (ix - tx * TILE);
                    float cur = tile[i];
                    if (off <= halfW)
                    {
                        // a rounded groove: deepest in the middle, the dig slowing as it nears its limit here
                        float prof = 1f - (off / halfW) * (off / halfW);
                        float room = Math.Max(0f, maxD - cur) / Math.Max(maxD, 1e-4f);
                        tile[i] = Math.Min(maxD, cur + add * prof * (0.25f + 0.75f * room));
                    }
                    else
                    {
                        // the lip: dirt pushed out to the side (only up to a third of the groove's depth limit)
                        float k = 1f - (off - halfW) / lipW;
                        tile[i] = Math.Max(-maxD * 0.33f, cur - add * lip * k);
                    }
                    _dirty.Add(Key(tx, tz));
                }
        }

        /// a tyre (id) printed its tread to (x, z): its stretch since the last call. halfW = half the print's width (m),
        /// strength 0..1, smear = a skid (no tread), blood 0..1. strength 0 = lifted (the next call starts afresh);
        /// a jump > 1.5 m = a new start.
        public void StampTrack(int id, float x, float z, float halfW, float strength, bool smear, float blood)
        {
            if (strength <= 0f) { _lastT.Remove(id); return; }
            if (!_lastT.TryGetValue(id, out var a) || Dist(a.x, a.z, x, z) > 1.5f) { _lastT[id] = (x, z); return; }
            float sx = x - a.x, sz = z - a.z, len = (float)Math.Sqrt(sx * sx + sz * sz);
            if (len < 0.02f) return;
            _lastT[id] = (x, z);
            float dx = sx / len, dz = sz / len;
            ushort c2 = HalfBits.To(dx * dx - dz * dz), s2 = HalfBits.To(2f * dx * dz), sv = HalfBits.To(strength),
                mv = HalfBits.To(smear ? 1f : 0f), bv = HalfBits.To(blood);
            float reach = halfW + 2.2f * CELL;   // + two cells beside it: the edge interpolates crisply
            int ix0 = (int)Math.Floor((Math.Min(a.x, x) - reach) / CELL), ix1 = (int)Math.Floor((Math.Max(a.x, x) + reach) / CELL);
            int iz0 = (int)Math.Floor((Math.Min(a.z, z) - reach) / CELL), iz1 = (int)Math.Floor((Math.Max(a.z, z) + reach) / CELL);
            for (int iz = iz0; iz <= iz1; iz++)
                for (int ix = ix0; ix <= ix1; ix++)
                {
                    float cx = (ix + 0.5f) * CELL - a.x, cz = (iz + 0.5f) * CELL - a.z;
                    float t = cx * dx + cz * dz;
                    if (t <= 0f || t > len) continue;
                    float off = cx * -dz + cz * dx;
                    if (Math.Abs(off) > reach) continue;
                    int tx = (int)Math.Floor((double)ix / TILE), tz = (int)Math.Floor((double)iz / TILE);
                    TileFor(tx, tz, true);
                    long k = Key(tx, tz);
                    if (!_tracks.TryGetValue(k, out var tt)) { tt = new TrackTile(); _tracks[k] = tt; }
                    int i = (iz - tz * TILE) * TILE + (ix - tx * TILE);
                    float e = Math.Abs(off) - halfW;   // this print's edge distance (< 0 inside)
                    float eo = HalfBits.From(tt.E[i]);
                    // the union keeps the smallest edge distance; the print's own data goes where it is inside its band
                    // (the newest wins there) or, beside it, where no print reaches nearer
                    if (e < 0f || e < eo) { tt.S[i] = sv; tt.M[i] = mv; tt.B[i] = bv; tt.C2[i] = c2; tt.S2[i] = s2; }
                    if (e < eo) tt.E[i] = HalfBits.To(e);
                    _dirty.Add(k);
                }
        }

        static float Dist(float ax, float az, float bx, float bz) => (float)Math.Sqrt((ax - bx) * (ax - bx) + (az - bz) * (az - bz));

        /// a tile for the ground shader's window as half-float bits, TILE x TILE texels row by row (z rows, x across):
        /// a = (depth, prints' edge distance, strength, blood), b = (skid smear, cos 2a * 0.5 + 0.5, sin 2a * 0.5 + 0.5, 0).
        /// false = the tile doesn't exist (the window holds an empty tile there)
        public bool TileHalves(int tx, int tz, ushort[] a, ushort[] b)
        {
            var d = TileFor(tx, tz, false);
            if (d == null) return false;
            _tracks.TryGetValue(Key(tx, tz), out var tt);
            ushort noE = HalfBits.To(NO_E), zero = 0, half = HalfBits.To(0.5f);
            for (int i = 0; i < d.Length; i++)
            {
                int o = 4 * i;
                a[o] = HalfBits.To(d[i]);
                a[o + 1] = tt != null ? tt.E[i] : noE;
                a[o + 2] = tt != null ? tt.S[i] : zero;
                a[o + 3] = tt != null ? tt.B[i] : zero;
                b[o] = tt != null ? tt.M[i] : zero;
                b[o + 1] = tt != null ? HalfBits.To(HalfBits.From(tt.C2[i]) * 0.5f + 0.5f) : half;
                b[o + 2] = tt != null ? HalfBits.To(HalfBits.From(tt.S2[i]) * 0.5f + 0.5f) : half;
                b[o + 3] = zero;
            }
            return true;
        }

        /// the tiles dug / printed (or dropped) since the last call
        public void TakeDirty(List<(int tx, int tz)> into)
        {
            into.Clear();
            foreach (long k in _dirty) into.Add(((int)(k >> 32), (int)(k & 0xffffffffL)));
            _dirty.Clear();
        }
    }

    /// IEEE 754 half floats as ushort bits (System.Half isn't in Unity's .NET Standard 2.1); round to nearest
    public static class HalfBits
    {
        public static ushort To(float f)
        {
            uint x = unchecked((uint)BitConverter.SingleToInt32Bits(f));
            uint sign = (x >> 16) & 0x8000u;
            int exp = (int)((x >> 23) & 0xff) - 127 + 15;
            uint mant = x & 0x7fffffu;
            if (exp >= 31) return (ushort)(sign | 0x7c00u);                // overflow -> inf
            if (exp <= 0)
            {
                if (exp < -10) return (ushort)sign;                         // too small -> 0
                mant |= 0x800000u;
                int shift = 14 - exp;
                uint hm = mant >> shift;
                if (((mant >> (shift - 1)) & 1u) != 0) hm++;
                return (ushort)(sign | hm);
            }
            uint h = sign | ((uint)exp << 10) | (mant >> 13);
            if ((mant & 0x1000u) != 0) h++;                                 // round
            return (ushort)h;
        }

        public static float From(ushort h)
        {
            uint sign = (uint)(h & 0x8000) << 16;
            int exp = (h >> 10) & 0x1f;
            uint mant = (uint)(h & 0x3ff);
            uint x;
            if (exp == 0)
            {
                if (mant == 0) x = sign;
                else
                {
                    exp = 1;
                    while ((mant & 0x400) == 0) { mant <<= 1; exp--; }
                    mant &= 0x3ff;
                    x = sign | ((uint)(exp - 15 + 127) << 23) | (mant << 13);
                }
            }
            else if (exp == 31) x = sign | 0x7f800000u | (mant << 13);
            else x = sign | ((uint)(exp - 15 + 127) << 23) | (mant << 13);
            return BitConverter.Int32BitsToSingle(unchecked((int)x));
        }
    }
}
