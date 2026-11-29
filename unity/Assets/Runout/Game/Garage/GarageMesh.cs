using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.Game
{
    /// The garage's small builders: boxes with UVs in metres (laid from WORLD position, so the wall pieces round the
    /// door line up like Godot's world-triplanar brick), cylinders / rings, and HDRP/Lit materials made in code.
    static class GarageMesh
    {
        /// an axis-aligned box (size, centre) as its own GameObject; UV = world position / tile on each face's plane
        public static GameObject Box(Transform parent, string name, Vector3 size, Vector3 centre, Material m, float tile = 1f,
            bool shadows = true)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            var mesh = new Mesh { name = name };
            var v = new List<Vector3>(24);
            var n = new List<Vector3>(24);
            var uv = new List<Vector2>(24);
            var t = new List<int>(36);
            Vector3 h = size * 0.5f;
            void Face(Vector3 nrm, Vector3 a, Vector3 b)   // a, b = the face's in-plane axes (half sizes), a x b = nrm
            {
                Vector3 c = centre + Vector3.Scale(nrm, h);
                int i0 = v.Count;
                Vector3[] q = { c - a - b, c + a - b, c + a + b, c - a + b };
                foreach (var p in q)
                {
                    v.Add(p); n.Add(nrm);
                    // planar UV from the world position: on the face's two in-plane world axes
                    Vector2 w = Mathf.Abs(nrm.y) > 0.5f ? new Vector2(p.x, p.z)
                        : Mathf.Abs(nrm.x) > 0.5f ? new Vector2(p.z * -Mathf.Sign(nrm.x), p.y) : new Vector2(p.x * Mathf.Sign(nrm.z), p.y);
                    uv.Add(w / tile);
                }
                t.AddRange(new[] { i0, i0 + 2, i0 + 1, i0, i0 + 3, i0 + 2 });
            }
            Face(Vector3.right, new Vector3(0, 0, h.z), new Vector3(0, h.y, 0));
            Face(Vector3.left, new Vector3(0, 0, -h.z), new Vector3(0, h.y, 0));
            Face(Vector3.up, new Vector3(h.x, 0, 0), new Vector3(0, 0, h.z));
            Face(Vector3.down, new Vector3(-h.x, 0, 0), new Vector3(0, 0, h.z));
            Face(Vector3.forward, new Vector3(-h.x, 0, 0), new Vector3(0, h.y, 0));
            Face(Vector3.back, new Vector3(h.x, 0, 0), new Vector3(0, h.y, 0));
            mesh.SetVertices(v); mesh.SetNormals(n); mesh.SetUVs(0, uv); mesh.SetTriangles(t, 0);
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = mesh;
            var r = go.AddComponent<MeshRenderer>();
            r.sharedMaterial = m;
            r.shadowCastingMode = shadows ? UnityEngine.Rendering.ShadowCastingMode.On : UnityEngine.Rendering.ShadowCastingMode.Off;
            return go;
        }

        /// a closed cylinder along its local up (radius, height), centred at pos
        public static GameObject Cylinder(Transform parent, string name, float radius, float height, Vector3 pos, Material m,
            Quaternion rot = default, int sides = 28)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            go.transform.localRotation = rot == default ? Quaternion.identity : rot;
            go.AddComponent<MeshFilter>().sharedMesh = Lathe(new[] { new Vector2(0f, -height / 2), new Vector2(radius, -height / 2),
                new Vector2(radius, height / 2), new Vector2(0f, height / 2) }, sides, name);
            go.AddComponent<MeshRenderer>().sharedMaterial = m;
            return go;
        }

        /// a tyre-like ring lying flat (inner / outer radius, height)
        public static GameObject Ring(Transform parent, string name, float rin, float rout, float height, Vector3 pos, Material m)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.localPosition = pos;
            var prof = new List<Vector2>();
            float rc = (rin + rout) / 2, rr = (rout - rin) / 2;
            for (int i = 0; i <= 16; i++)   // a rounded section (the casing), from the inside round the outside
            {
                float a = Mathf.PI * (0.5f + i / 16f * 2f);
                prof.Add(new Vector2(rc + Mathf.Cos(a) * rr, Mathf.Sin(a) * height / 2));
            }
            go.AddComponent<MeshFilter>().sharedMesh = Lathe(prof.ToArray(), 40, name);
            go.AddComponent<MeshRenderer>().sharedMaterial = m;
            return go;
        }

        /// a profile (x = radius, y = height) swept round the up axis
        static Mesh Lathe(Vector2[] prof, int sides, string name)
        {
            var v = new List<Vector3>();
            var uv = new List<Vector2>();
            var t = new List<int>();
            int rows = prof.Length;
            for (int s = 0; s <= sides; s++)
            {
                float a = s / (float)sides * Mathf.PI * 2f;
                float c = Mathf.Cos(a), sn = Mathf.Sin(a);
                for (int k = 0; k < rows; k++)
                {
                    v.Add(new Vector3(prof[k].x * c, prof[k].y, prof[k].x * sn));
                    uv.Add(new Vector2(s / (float)sides, k / (float)(rows - 1)));
                }
            }
            for (int s = 0; s < sides; s++)
                for (int k = 0; k < rows - 1; k++)
                {
                    int a = s * rows + k, b = (s + 1) * rows + k;
                    t.AddRange(new[] { a, a + 1, b, b, a + 1, b + 1 });
                }
            var mesh = new Mesh { name = name };
            mesh.SetVertices(v); mesh.SetUVs(0, uv); mesh.SetTriangles(t, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }

        /// HDRP/Lit, opaque. Colour maps sRGB, the normal map imported as a normal map (Art/Textures/*_nor_gl: OpenGL = Unity's)
        public static Material Lit(string name, Color c, float smooth, float metal = 0f, Texture baseMap = null, Texture normal = null,
            float normalScale = 1f)
        {
            var m = new Material(Shader.Find("HDRP/Lit")) { name = name, hideFlags = HideFlags.DontSave };
            m.SetColor("_BaseColor", c);
            m.SetFloat("_Smoothness", smooth);
            m.SetFloat("_Metallic", metal);
            if (baseMap != null) m.SetTexture("_BaseColorMap", baseMap);
            if (normal != null) { m.SetTexture("_NormalMap", normal); m.SetFloat("_NormalScale", normalScale); }
            HDMaterial.ValidateMaterial(m);
            return m;
        }

        /// a glowing surface (lamp lens, tube): its own light in nits (it isn't a light: real lights sit beside it)
        public static Material Glow(string name, Color c, float nits)
        {
            var m = Lit(name, Color.black, 0.5f);
            m.SetColor("_EmissiveColor", c.linear * nits);
            m.SetColor("_EmissiveColorLDR", c);
            m.SetFloat("_EmissiveIntensity", nits);
            HDMaterial.ValidateMaterial(m);
            return m;
        }

        /// an HDRP light with its intensity in lumens: point, spot, or a rectangle area light (size = its panel, w x h)
        public static Light Lamp(Transform parent, string name, LightType type, Vector3 pos, Color c, float lumens, float range,
            Vector3 aim = default, float angle = 60f, bool shadows = false, Vector2 size = default, float volumetric = 1f)
        {
            var go = new GameObject(name);
            go.transform.SetParent(parent, false);
            go.transform.position = pos;
            if (aim != default) go.transform.rotation = Quaternion.LookRotation(aim - pos, Mathf.Abs((aim - pos).normalized.y) > 0.95f ? Vector3.forward : Vector3.up);
            var l = go.AddComponent<Light>();
            var hd = go.GetComponent<HDAdditionalLightData>();
            if (hd == null) hd = go.AddComponent<HDAdditionalLightData>();
            l.type = type;
            l.color = c;
            l.range = range;
            if (type == LightType.Spot) { l.spotAngle = angle; l.innerSpotAngle = angle * 0.45f; }
            if (type == LightType.Rectangle) l.areaSize = size;
            l.lightUnit = LightUnit.Lumen;   // (shown in lumens; Light.intensity itself is in the native unit)
            l.intensity = LightUnitUtils.ConvertIntensity(l, lumens, LightUnit.Lumen, LightUnitUtils.GetNativeLightUnit(type));
            l.shadows = shadows ? LightShadows.Soft : LightShadows.None;
            hd.volumetricDimmer = volumetric;
            return l;
        }

        /// the luminance (nits) of a lambertian panel w x h giving off this many lumens: what its glow material shows
        public static float PanelNits(float lumens, Vector2 size) => lumens / (Mathf.PI * size.x * size.y);
    }
}
