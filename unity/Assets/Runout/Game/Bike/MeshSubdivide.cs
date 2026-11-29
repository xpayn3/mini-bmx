using System.Collections.Generic;
using UnityEngine;

namespace Runout.Game
{
    /// Splits a mesh's long edges until none is longer than maxEdge (Godot AoBake.Subdivide's job): masks stored per vertex
    /// (BikeGrimeBake) need vertices along a low-poly tube, or one triangle running the length of the top tube smears the
    /// welds' crevice at both ends over all of it. Red-green refinement: each round every edge longer than the limit is
    /// cut at its middle and each triangle is split by how many of its edges were cut (1 -> 2, 2 -> 3, 3 -> 4 triangles).
    /// The rule only looks at the edge's two end positions, so the triangles on either side always agree: no T-junctions,
    /// also across hard-edge seams (their split vertices share positions, so their middles land on the same point).
    /// Keeps the submeshes, positions, normals (renormalised), uv0 / uv1, tangents, colours.
    public static class MeshSubdivide
    {
        public static Mesh Split(Mesh src, float maxEdge, int maxRounds = 8)
        {
            var pos = new List<Vector3>(); src.GetVertices(pos);
            var nrm = new List<Vector3>(); src.GetNormals(nrm);
            var tan = new List<Vector4>(); src.GetTangents(tan);
            var col = new List<Color>(); src.GetColors(col);
            var uv0 = new List<Vector2>(); src.GetUVs(0, uv0);
            var uv1 = new List<Vector2>(); src.GetUVs(1, uv1);
            bool hn = nrm.Count == pos.Count, ht = tan.Count == pos.Count, hc = col.Count == pos.Count;
            bool h0 = uv0.Count == pos.Count, h1 = uv1.Count == pos.Count;
            var subs = new List<List<int>>();
            for (int s = 0; s < src.subMeshCount; s++) subs.Add(new List<int>(src.GetTriangles(s)));
            float lim2 = maxEdge * maxEdge;
            var mid = new Dictionary<long, int>();

            int Mid(int a, int b)
            {
                long key = a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
                if (mid.TryGetValue(key, out int m)) return m;
                m = pos.Count;
                pos.Add((pos[a] + pos[b]) * 0.5f);
                if (hn) nrm.Add((nrm[a] + nrm[b]).normalized);
                if (ht) { var t = (tan[a] + tan[b]) * 0.5f; Vector3 t3 = new Vector3(t.x, t.y, t.z).normalized; tan.Add(new Vector4(t3.x, t3.y, t3.z, tan[a].w)); }
                if (hc) col.Add((col[a] + col[b]) * 0.5f);
                if (h0) uv0.Add((uv0[a] + uv0[b]) * 0.5f);
                if (h1) uv1.Add((uv1[a] + uv1[b]) * 0.5f);
                mid[key] = m;
                return m;
            }

            bool Long(int a, int b) => (pos[a] - pos[b]).sqrMagnitude > lim2;

            for (int round = 0; round < maxRounds; round++)
            {
                bool any = false;
                mid.Clear();
                for (int s = 0; s < subs.Count; s++)
                {
                    var t = subs[s];
                    var o = new List<int>(t.Count * 2);
                    for (int q = 0; q + 2 < t.Count; q += 3)
                    {
                        int a = t[q], b = t[q + 1], c = t[q + 2];
                        bool ab = Long(a, b), bc = Long(b, c), ca = Long(c, a);
                        int nLong = (ab ? 1 : 0) + (bc ? 1 : 0) + (ca ? 1 : 0);
                        if (nLong == 0) { o.Add(a); o.Add(b); o.Add(c); continue; }
                        any = true;
                        if (nLong == 3)
                        {
                            int m0 = Mid(a, b), m1 = Mid(b, c), m2 = Mid(c, a);
                            o.AddRange(new[] { a, m0, m2, m0, b, m1, m2, m1, c, m0, m1, m2 });
                        }
                        else if (nLong == 1)
                        {
                            // rotate so the long edge is a-b
                            if (bc) { int x = a; a = b; b = c; c = x; } else if (ca) { int x = a; a = c; c = b; b = x; }
                            int m0 = Mid(a, b);
                            o.AddRange(new[] { a, m0, c, m0, b, c });
                        }
                        else
                        {
                            // rotate so the short edge is c-a (long: a-b and b-c)
                            if (!ab) { int x = a; a = b; b = c; c = x; } else if (!bc) { int x = a; a = c; c = b; b = x; }
                            int m0 = Mid(a, b), m1 = Mid(b, c);
                            o.AddRange(new[] { m0, b, m1 });
                            // the quad a, m0, m1, c: cut along its shorter diagonal
                            if ((pos[a] - pos[m1]).sqrMagnitude < (pos[m0] - pos[c]).sqrMagnitude) o.AddRange(new[] { a, m0, m1, a, m1, c });
                            else o.AddRange(new[] { a, m0, c, m0, m1, c });
                        }
                    }
                    subs[s] = o;
                }
                if (!any) break;
            }

            var m2s = new Mesh { name = src.name, indexFormat = pos.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16 };
            m2s.SetVertices(pos);
            if (hn) m2s.SetNormals(nrm);
            if (ht) m2s.SetTangents(tan);
            if (hc) m2s.SetColors(col);
            if (h0) m2s.SetUVs(0, uv0);
            if (h1) m2s.SetUVs(1, uv1);
            m2s.subMeshCount = subs.Count;
            for (int s = 0; s < subs.Count; s++) m2s.SetTriangles(subs[s], s, false);
            m2s.RecalculateBounds();
            return m2s;
        }
    }
}
