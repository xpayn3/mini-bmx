using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.Game
{
    /// Lettering on a bike, the HDRP way: Decal Projectors (real projected decals: they take the paint's / rubber's
    /// light, sit in the surface, and as children of the wheels and frame they move and spin with them).
    ///   tyres : the brand in an arc round each sidewall (twice, opposite, as real tyres are printed) + the size between
    ///   rims  : a sticker round each rim's side
    ///   frame : the logo along the down tube, both sides, upright
    /// The textures are lettering drawn in code (our display font) into render textures, so any made-up text works
    /// (no real brands: Godot's names, GRIPWELL tyres etc.). One ring texture per wheel size serves tyre + rim.
    public static class BikeLogos
    {
        public struct Spec
        {
            public string frame;          // down tube text ("RUNOUT")
            public Color frameColor;
            public string tyre, tyreSize; // "GRIPWELL", "DH CASING  27.5 x 2.50"
            public string rim;            // "RUNOUT  ROCKLINE 30"
        }

        public static Spec Default(string frame, Color frameColor) => new Spec
        {
            frame = frame, frameColor = frameColor, tyre = "GRIPWELL", tyreSize = "DH CASING  ·  27.5 x 2.50  ·  60 TPI",
            rim = "RUNOUT  ROCKLINE 30",
        };

        /// the rendering layer only the bike's own parts carry: its lettering paints only them (a projector's box is a few
        /// cm deep, and the rider's shin passing the down tube took the logo; HDRP.asset supportDecalLayers on)
        public const uint BIKE_LAYER = 1u << 1;

        const int RING = 1024;            // ring texture size (px) over the wheel's diameter
        static Font _font;
        static readonly Dictionary<string, Texture> _cache = new Dictionary<string, Texture>();

        /// adds the decals under bike (a BikeView with its model): call after the model + wheels are in place
        public static void Apply(Transform bike, Spec s)
        {
            var view = bike.GetComponent<BikeView>();
            Vector3 lateral = bike.forward;   // the sim's z: across the bike (BikeView: forward = its +x)
            Transform crank = BikeRig.Find(bike, "crank"), steer = BikeRig.Find(bike, "steer");
            Vector3 plane = crank != null ? crank.position : bike.position;   // the bike's middle plane passes the BB
            foreach (var w in new[] { "wheel_front", "wheel_rear" })
            {
                var node = BikeRig.Find(bike, w);
                if (node == null) continue;
                if (!Bounds(node, out var b)) continue;
                float R = b.extents.y;   // the tyre's outer radius
                Vector3 c = b.center;
                c -= lateral * Vector3.Dot(c - plane, lateral);   // on the middle plane
                var tex = Ring(R, s);
                for (int side = -1; side <= 1; side += 2)
                {
                    // the box: from the wheel's middle plane out past the sidewall (not as far as the stays / rotor)
                    var p = Projector(node, "Lettering " + w + (side > 0 ? " L" : " R"), tex, Color.white,
                        c + lateral * side * 0.03f, -lateral * side, Vector3.up, new Vector3(2f * R, 2f * R, 0.06f));
                    p.drawDistance = 60f;
                }
            }
            // the down tube: from the bottom bracket to the bottom of the head tube (the steering pivot down its axis,
            // towards the front axle)
            var front = BikeRig.Find(bike, "wheel_front");
            if (crank != null && steer != null && front != null && Bounds(front, out var fb) && !string.IsNullOrEmpty(s.frame))
            {
                Vector3 bb = crank.position, top = steer.position;
                Vector3 axleF = fb.center - lateral * Vector3.Dot(fb.center - plane, lateral);
                Vector3 headLow = top + (axleF - top).normalized * 0.15f;
                bb -= lateral * Vector3.Dot(bb - plane, lateral);
                headLow -= lateral * Vector3.Dot(headLow - plane, lateral);
                Vector3 along = headLow - bb;
                float len = along.magnitude;
                Vector3 mid = bb + along * 0.55f;
                var tex = Strip(s.frame);
                for (int side = -1; side <= 1; side += 2)
                {
                    Vector3 f = -lateral * side;
                    Vector3 up = Vector3.Cross(f, along.normalized);   // in the side plane, square to the tube
                    if (up.y < 0f) up = -up;                         // letters upright on both sides
                    // (the tube meets the BB shell above its centre: its centre line runs a few cm above BB -> head)
                    Projector(BikeRig.Find(bike, "frame") ?? bike, "Logo down tube" + (side > 0 ? " L" : " R"), tex, s.frameColor,
                        mid + up * 0.045f + lateral * side * 0.06f, f, up, new Vector3(len * 0.62f, len * 0.62f * 320f / 1024f, 0.12f));
                }
            }
            // the bike's parts take its lettering; anything else in a box (the rider's legs and shoes, the ground) doesn't
            foreach (var r in bike.GetComponentsInChildren<Renderer>(true))
                if (r.GetComponentInParent<Animator>() == null) r.renderingLayerMask |= BIKE_LAYER;
        }

        static bool Bounds(Transform t, out Bounds b)
        {
            b = default;
            bool any = false;
            foreach (var r in t.GetComponentsInChildren<Renderer>())
            {
                if (!r.enabled || r is not MeshRenderer) continue;
                if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds);
            }
            return any;
        }

        static DecalProjector Projector(Transform parent, string name, Texture tex, Color c, Vector3 at, Vector3 forward, Vector3 up, Vector3 size)
        {
            var go = new GameObject(name);
            go.transform.SetPositionAndRotation(at, Quaternion.LookRotation(forward, up));
            go.transform.SetParent(parent, true);
            go.transform.localScale = Vector3.one;
            var p = go.AddComponent<DecalProjector>();
            p.material = Material(tex, c);
            p.pivot = Vector3.zero;   // the box centred on the projector
            p.size = size;
            p.fadeFactor = 1f;
            p.scaleMode = DecalScaleMode.InheritFromHierarchy;
            p.decalLayerMask = (UnityEngine.Rendering.HighDefinition.RenderingLayerMask)BIKE_LAYER;
            return p;
        }

        static readonly Dictionary<(Texture, Color), Material> _mats = new Dictionary<(Texture, Color), Material>();
        static Material Material(Texture tex, Color c)
        {
            if (_mats.TryGetValue((tex, c), out var m) && m != null) return m;
            m = new Material(Shader.Find("HDRP/Decal")) { name = "Decal " + tex.name, hideFlags = HideFlags.DontSave };
            m.SetTexture("_BaseColorMap", tex);
            m.SetColor("_BaseColor", c);
            m.SetFloat("_AffectAlbedo", 1f);
            m.SetFloat("_AffectNormal", 0f);
            m.SetFloat("_AffectAO", 0f);
            m.SetFloat("_AffectMetal", 0f);
            m.SetFloat("_AffectSmoothness", 0f);
            m.SetFloat("_DecalBlend", 1f);
            m.enableInstancing = true;
            HDMaterial.ValidateMaterial(m);
            _mats[(tex, c)] = m;
            return m;
        }

        // ------------------------------------------------------------------------------------- lettering textures

        /// the ring for one wheel size: tyre brand top + bottom, its size on the sides, the rim sticker inside
        static Texture Ring(float R, Spec s)
        {
            string key = "ring " + Mathf.RoundToInt(R * 1000f) + s.tyre + s.tyreSize + s.rim;
            if (_cache.TryGetValue(key, out var t) && t != null) return t;
            var rt = Begin(RING, RING, key, s.tyre, s.tyreSize, s.rim);
            float px = RING / (2f * R);   // pixels a metre
            var c = new Vector2(RING / 2f, RING / 2f);
            // tyre sidewall: the knobs end ~1.5 cm in from the outer radius, the bead ~6 cm in
            float rTyre = (R - 0.046f) * px, hTyre = 0.021f * px;
            Arc(s.tyre, c, rTyre, hTyre, 90f, 0.16f, new Color(0.93f, 0.93f, 0.9f));
            Arc(s.tyre, c, rTyre, hTyre, 270f, 0.16f, new Color(0.93f, 0.93f, 0.9f));
            Arc(s.tyreSize, c, rTyre + 0.003f * px, 0.0085f * px, 0f, 0.1f, new Color(0.8f, 0.8f, 0.78f));
            Arc(s.tyreSize, c, rTyre + 0.003f * px, 0.0085f * px, 180f, 0.1f, new Color(0.8f, 0.8f, 0.78f));
            // the rim's side, just inside the bead
            float rRim = (R - 0.086f) * px;
            Arc(s.rim, c, rRim, 0.0145f * px, 90f, 0.12f, Color.white);
            Arc(s.rim, c, rRim, 0.0145f * px, 270f, 0.12f, Color.white);
            return End(rt, key);
        }

        /// straight lettering across the middle of a 1024 x 320 strip (the frame's logo)
        static Texture Strip(string text)
        {
            string key = "strip " + text;
            if (_cache.TryGetValue(key, out var t) && t != null) return t;
            var rt = Begin(1024, 320, key, text);
            Line(text, new Vector2(512f, 160f), 118f, 960f, Color.white);   // (clear room above / below: the box is tall)
            return End(rt, key);
        }

        static RenderTexture _prev;

        /// a render texture to draw lettering into (glyphs for every text it will hold requested first: the font's atlas
        /// may be rebuilt by a request, so none happens between the draws)
        static RenderTexture Begin(int w, int h, string name, params string[] texts)
        {
            if (_font == null) _font = Resources.Load<Font>("UI/Fonts/BarlowCondensed-Black");
            _font.RequestCharactersInTexture(string.Concat(texts) + "H", SIZE);
            var rt = new RenderTexture(w, h, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB)
            { name = name, useMipMap = true, autoGenerateMips = false, wrapMode = TextureWrapMode.Clamp, anisoLevel = 8 };
            rt.Create();
            _prev = RenderTexture.active;
            RenderTexture.active = rt;
            GL.Clear(true, true, new Color(1f, 1f, 1f, 0f));   // (white, clear: the letters' edges blend to white, not grey)
            GL.PushMatrix();
            GL.LoadPixelMatrix(0, w, 0, h);
            _font.material.SetPass(0);
            return rt;
        }

        static Texture End(RenderTexture rt, string key)
        {
            GL.PopMatrix();
            RenderTexture.active = _prev;
            rt.GenerateMips();
            _cache[key] = rt;
            return rt;
        }

        const int SIZE = 128;   // the size the font draws its glyphs at

        static float Measure(string s, float k, float track, out float capH)
        {
            _font.GetCharacterInfo('H', out var h, SIZE);
            capH = h.maxY;
            float w = 0f;
            foreach (char ch in s) if (_font.GetCharacterInfo(ch, out var ci, SIZE)) w += ci.advance * k + track;
            return w - track;
        }

        /// one glyph: its quad in the glyph's own frame (origin on the baseline at the pen), mapped by o + x * u + y * v
        static void Glyph(CharacterInfo ci, float k, Vector2 o, Vector2 u, Vector2 v, Color c)
        {
            GL.Begin(GL.QUADS);
            GL.Color(c);
            Vector2 P(float x, float y) => o + u * (x * k) + v * (y * k);
            Vector2 a = P(ci.minX, ci.minY), b = P(ci.maxX, ci.minY), d = P(ci.maxX, ci.maxY), e = P(ci.minX, ci.maxY);
            GL.TexCoord(ci.uvBottomLeft); GL.Vertex3(a.x, a.y, 0f);
            GL.TexCoord(ci.uvBottomRight); GL.Vertex3(b.x, b.y, 0f);
            GL.TexCoord(ci.uvTopRight); GL.Vertex3(d.x, d.y, 0f);
            GL.TexCoord(ci.uvTopLeft); GL.Vertex3(e.x, e.y, 0f);
            GL.End();
        }

        /// text along the top of a circle (centre c, baseline radius r, cap height h px) centred at angle deg, letters
        /// upright = pointing out; track = letter spacing as a share of the cap height
        static void Arc(string s, Vector2 c, float r, float h, float deg, float track, Color col)
        {
            if (string.IsNullOrEmpty(s)) return;
            Measure(s, 1f, 0f, out float capH);
            float k = h / capH;
            float tr = track * h;
            float w = Measure(s, k, tr, out _);
            float pen = -w / 2f;
            float th0 = deg * Mathf.Deg2Rad;
            foreach (char ch in s)
            {
                if (!_font.GetCharacterInfo(ch, out var ci, SIZE)) continue;
                float mid = pen + ci.advance * k / 2f;
                float th = th0 - mid / r;   // left to right = clockwise over the top
                var up = new Vector2(Mathf.Cos(th), Mathf.Sin(th));
                var x = new Vector2(Mathf.Sin(th), -Mathf.Cos(th));
                Vector2 o = c + up * r - x * (ci.advance * k / 2f);   // the pen at this glyph's left
                Glyph(ci, k, o, x, up, col);
                pen += ci.advance * k + tr;
            }
        }

        static void Line(string s, Vector2 centre, float h, float maxW, Color col)
        {
            Measure(s, 1f, 0f, out float capH);
            float k = h / capH;
            float tr = 0.06f * h;
            float w = Measure(s, k, tr, out _);
            if (w > maxW) { k *= maxW / w; tr *= maxW / w; w = maxW; }
            var o = new Vector2(centre.x - w / 2f, centre.y - capH * k / 2f);
            foreach (char ch in s)
            {
                if (!_font.GetCharacterInfo(ch, out var ci, SIZE)) continue;
                Glyph(ci, k, o, Vector2.right, Vector2.up, col);
                o.x += ci.advance * k + tr;
            }
        }
    }
}
