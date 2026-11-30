using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;

namespace Runout.Game
{
    /// The sun's lens flare, all HDRP's own tech (our code only builds and tunes it):
    ///  1. Lens Flare (SRP) on the sun light (LensFlareComponentSRP + a LensFlareDataSRP made here): a warm glow round the
    ///     sun, a soft 6-point starburst (a small procedural texture), and a chain of faint hexagonal aperture ghosts along
    ///     the sun -> screen-centre line; hidden by whatever stands in front of the sun (depth occlusion: trees, the rider,
    ///     hills), faded toward the screen edge.
    ///  2. Screen Space Lens Flare (a volume override, from bloom): faint ghosts + streaks off any very bright pixel
    ///     (chrome glints, water), so not only the sun flares.
    /// Kept subtle: a real lens on a trail camera, not a sci-fi streak. Every number is a field (Inspector, play mode live).
    public sealed class SunFlare : MonoBehaviour
    {
        [Tooltip("the whole sun flare (SRP lens flare) x")] [Range(0f, 3f)] public float intensity = 1f;
        [Tooltip("its size x")] [Range(0.2f, 3f)] public float scale = 1f;
        [Tooltip("glow round the sun")] [Range(0f, 2f)] public float glow = 0.5f;
        [Tooltip("starburst spikes")] [Range(0f, 2f)] public float starburst = 0.35f;
        [Tooltip("aperture ghosts along the axis")] [Range(0f, 2f)] public float ghosts = 0.12f;
        [Tooltip("halo ring round the sun")] [Range(0f, 2f)] public float halo = 0.05f;
        [Tooltip("screen-space flare off bright pixels (chrome, water); 0 = off")] [Range(0f, 2f)] public float screenSpace = 0.15f;
        [Tooltip("screen-space streaks")] [Range(0f, 2f)] public float streaks = 0.2f;

        Light _sun;
        LensFlareComponentSRP _comp;
        LensFlareDataSRP _data;
        Texture2D _burst;
        Volume _vol;
        VolumeProfile _prof;
        ScreenSpaceLensFlare _ss;
        Camera _cam;
        float _seen = -1f;
        string _sig;

        void Update()
        {
            if (_sun == null && (_seen < 0f || Time.time - _seen > 1f)) { _seen = Time.time; _sun = FindSun(); }
            if (_sun != null && _comp == null) Attach();
            if (_comp != null)
            {
                string sig = $"{glow}|{starburst}|{ghosts}|{halo}";
                if (sig != _sig) { _sig = sig; Elements(); }
                _comp.intensity = intensity;
                _comp.scale = scale;
            }
            if (_vol == null) MakeVolume();
            _ss.intensity.Override(screenSpace);
            _ss.streaksIntensity.Override(streaks);
            if (_cam == null || !_cam.isActiveAndEnabled) { _cam = Camera.main; FrameOn(_cam); }
        }

        static Light FindSun()
        {
            Light best = null;
            foreach (var l in FindObjectsByType<Light>(FindObjectsSortMode.None))
                if (l.type == LightType.Directional && l.isActiveAndEnabled && (best == null || l.intensity > best.intensity)) best = l;
            return best;
        }

        void Attach()
        {
            _comp = _sun.GetComponent<LensFlareComponentSRP>() ?? _sun.gameObject.AddComponent<LensFlareComponentSRP>();
            _data = ScriptableObject.CreateInstance<LensFlareDataSRP>();
            _data.name = "Sun flare (runtime)";
            _burst = Starburst(128, 6);
            _comp.useOcclusion = true;           // trees, the rider, hills in front of the sun hide it
            _comp.sampleCount = 24;
            _comp.occlusionRadius = 0.1f;
            _comp.environmentOcclusion = true;   // and the fog / clouds dim it
            _comp.allowOffScreen = false;
            _comp.attenuationByLightShape = true;
            // fade out toward the frame's edge (0 = sun in the middle, 1 = at the edge)
            _comp.radialScreenAttenuationCurve = new AnimationCurve(new Keyframe(0f, 1f), new Keyframe(0.7f, 0.85f), new Keyframe(1f, 0f));
            _sig = null;
        }

        void Elements()
        {
            var list = new System.Collections.Generic.List<LensFlareDataElementSRP>();
            // warm glow on the sun
            list.Add(Circle(0f, 0.32f, new Color(1f, 0.86f, 0.66f), glow, 0.25f));
            // starburst spikes (soft, slowly turning with the sun's place on screen)
            if (starburst > 0f)
            {
                var e = new LensFlareDataElementSRP
                {
                    flareType = SRPLensFlareType.Image, lensFlareTexture = _burst, position = 0f, uniformScale = 1f,
                    sizeXY = new Vector2(0.9f, 0.9f), tint = new Color(1f, 0.93f, 0.82f, 1f), localIntensity = starburst,
                    blendMode = SRPLensFlareBlendMode.Additive, modulateByLightColor = true, autoRotate = true, preserveAspectRatio = true
                };
                list.Add(e);
            }
            // faint wide halo ring
            if (halo > 0f)
                list.Add(new LensFlareDataElementSRP
                {
                    flareType = SRPLensFlareType.Ring, position = 0f, uniformScale = 1f, sizeXY = new Vector2(1.5f, 1.5f),
                    ringThickness = 0.08f, hoopFactor = 1f, tint = new Color(0.85f, 0.95f, 1f, 1f), localIntensity = halo,
                    fallOff = 0.6f, blendMode = SRPLensFlareBlendMode.Additive, modulateByLightColor = true
                });
            // aperture ghosts: hexagons of the iris, tinted by the coatings (amber, green, violet), along the axis
            if (ghosts > 0f)
            {
                float[] pos  = { 0.45f, 0.75f, 1.1f, 1.35f, 1.6f, 2.05f };
                float[] size = { 0.05f, 0.11f, 0.035f, 0.18f, 0.07f, 0.28f };
                Color[] col  = { new Color(1f, 0.7f, 0.35f), new Color(0.45f, 1f, 0.55f), new Color(0.75f, 0.55f, 1f),
                                 new Color(0.5f, 0.8f, 1f), new Color(1f, 0.55f, 0.45f), new Color(0.6f, 1f, 0.8f) };
                float[] k    = { 1f, 0.6f, 1.2f, 0.4f, 0.8f, 0.3f };
                for (int i = 0; i < pos.Length; i++)
                    list.Add(new LensFlareDataElementSRP
                    {
                        flareType = SRPLensFlareType.Polygon, sideCount = 6, sdfRoundness = 0.35f, edgeOffset = 0.25f,
                        position = pos[i], uniformScale = 1f, sizeXY = new Vector2(size[i], size[i]), rotation = 15f,
                        tint = col[i], localIntensity = ghosts * k[i], blendMode = SRPLensFlareBlendMode.Additive,
                        modulateByLightColor = true
                    });
            }
            _data.elements = list.ToArray();
            _comp.lensFlareData = null;   // the component reads its data on assignment: hand it the new array
            _comp.lensFlareData = _data;
        }

        static LensFlareDataElementSRP Circle(float pos, float size, Color c, float k, float falloff) => new LensFlareDataElementSRP
        {
            flareType = SRPLensFlareType.Circle, position = pos, uniformScale = 1f, sizeXY = new Vector2(size, size),
            tint = c, localIntensity = k, fallOff = falloff, edgeOffset = 0f, blendMode = SRPLensFlareBlendMode.Additive,
            modulateByLightColor = true
        };

        /// spikes of a diaphragm with n blades (2n spikes, every other one weaker), soft, in linear alpha-less white
        static Texture2D Starburst(int s, int n)
        {
            var t = new Texture2D(s, s, TextureFormat.RGBA32, true, true) { wrapMode = TextureWrapMode.Clamp, name = "SunStarburst" };
            var px = new Color32[s * s];
            for (int y = 0; y < s; y++)
                for (int x = 0; x < s; x++)
                {
                    float u = (x + 0.5f) / s * 2f - 1f, v = (y + 0.5f) / s * 2f - 1f;
                    float r = Mathf.Sqrt(u * u + v * v), a = Mathf.Atan2(v, u);
                    float spikes = 0f;
                    for (int i = 0; i < n * 2; i++)
                    {
                        float d = Mathf.DeltaAngle(a * Mathf.Rad2Deg, i * 180f / n) * Mathf.Deg2Rad;
                        float w = (i % 2 == 0 ? 1f : 0.45f) * Mathf.Exp(-(d * d) / (0.0009f + 0.004f * r));
                        spikes = Mathf.Max(spikes, w);
                    }
                    float fade = Mathf.Clamp01(1f - r);
                    float b = spikes * fade * fade * Mathf.Clamp01(r * 8f);   // no hard dot in the middle (the glow is there)
                    byte g = (byte)(Mathf.Clamp01(b) * 255f);
                    px[y * s + x] = new Color32(g, g, g, g);
                }
            t.SetPixels32(px);
            t.Apply(true, true);
            return t;
        }

        void MakeVolume()
        {
            var go = new GameObject("Sun flare (volume)");
            go.transform.SetParent(transform, false);
            _vol = go.AddComponent<Volume>();
            _vol.isGlobal = true;
            _vol.priority = 5f;
            _prof = ScriptableObject.CreateInstance<VolumeProfile>();
            _ss = _prof.Add<ScreenSpaceLensFlare>(true);
            _ss.tintColor.Override(new Color(1f, 0.92f, 0.82f));
            _ss.firstFlareIntensity.Override(0.6f);
            _ss.secondaryFlareIntensity.Override(0.4f);
            _ss.warpedFlareIntensity.Override(0.3f);
            _ss.streaksLength.Override(0.35f);
            _ss.streaksThreshold.Override(0.4f);
            _ss.chromaticAbberationIntensity.Override(0.4f);
            _ss.resolution.Override(ScreenSpaceLensFlareResolution.Quarter);
            _vol.sharedProfile = _prof;
        }

        /// the ride camera has custom frame settings: make sure both flare passes are on for it
        static void FrameOn(Camera cam)
        {
            if (cam == null) return;
            var hd = cam.GetComponent<HDAdditionalCameraData>();
            if (hd == null || !hd.customRenderingSettings) return;
            foreach (var f in new[] { FrameSettingsField.LensFlareDataDriven, FrameSettingsField.LensFlareScreenSpace, FrameSettingsField.Bloom })
            {
                hd.renderingPathCustomFrameSettingsOverrideMask.mask[(uint)f] = true;
                hd.renderingPathCustomFrameSettings.SetEnabled(f, true);
            }
        }

        void OnDestroy()
        {
            if (_comp != null) Destroy(_comp);
            if (_data != null) Destroy(_data);
            if (_burst != null) Destroy(_burst);
            if (_prof != null) Destroy(_prof);
        }
    }
}
