using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Runout.Game
{
    /// The shop (Scenes/Shop.unity, title menu > SHOP): the bikes for sale in a product-photo studio (Godot's StudioSet
    /// idea: user 2026-11-24, "the shop shows bikes for sale in this showroom look"; 2026-11-29 "a showcase, our model must
    /// be photoreal"), lit the HDRP way: a seamless grey cyclorama (the floor sweeps up into the back wall, no corner line),
    /// big rectangle area lights (a key softbox, two tall strip boxes, a top scrim) whose shapes show as long clean
    /// highlights along the tubes, a soft glow up the cove behind the bike, a realtime reflection probe; the bike stands
    /// on the seamless floor. Fixed-ish exposure (a studio's light doesn't change).
    /// Money + what you own: ShopWallet (PlayerPrefs). Buying = a reveal: the studio goes dark, the lamps come back one by
    /// one, the name stamps on. Parts (forks, wheels, tyres...) come with the customizer.
    public sealed class Shop : MenuUi
    {
        [System.Serializable]
        public struct Product
        {
            public string id, name, cls, blurb, credit;
            public int stars, price;
            public GameObject model;
            [Tooltip("its factory paint (sRGB; alpha 0 = the model's own)")] public Color paint;
            [Tooltip("the down tube logo and its colour")] public string logo;
            public Color logoColor;
            [Tooltip("the model has no tyres (Godot built them in the garage): it wears wheelDonor's wheels")] public bool borrowWheels;
        }

        public List<Product> bikes = new List<Product>();
        [Tooltip("the wheels + tyres for frames that come without (the RUNOUT DH's, until the wheel builder is ported)")]
        public GameObject wheelDonor;
        [Tooltip("reflections + a little ambient: a real HDRI, very low (the studio is the light)")] public Cubemap sky;
        public string menuScene = "Menu";

        [Header("Studio light (lumens)")]
        public float keyLumens = 90000f, stripLumens = 20000f, topLumens = 60000f, backdropLumens = 60000f, fillLumens = 40000f;
        [Header("Camera (live in play mode: frame the shot here, copy the numbers into the defaults)")]
        [Tooltip("mm on a full-frame sensor (36 x 24): 44 = ~31 deg vertical, the reference shot")] [Range(12f, 200f)] public float focalLength = 38f;
        [Tooltip("f-number: higher = more of the bike sharp")] [Range(1.4f, 22f)] public float aperture = 8f;
        [Tooltip("m from the point it looks at")] [Range(1f, 12f)] public float distance = 2.7f;
        [Tooltip("deg above the point it looks at (+ = looking down, - = from below)")] [Range(-15f, 70f)] public float pitch = -4f;
        [Tooltip("deg round the bike (0 = square to the backdrop)")] [Range(-180f, 180f)] public float orbit = 0f;
        [Tooltip("m: the height it looks at")] public float focusHeight = 0.62f;
        [Tooltip("framing shift (a shift lens: moves the picture without tilting it)")] public Vector2 lensShift = Vector2.zero;
        [Tooltip("deg: how the bike stands (180 = drive-side profile, front to the right; 221 = the reference three-quarter)")]
        [Range(0f, 360f)] public float bikeYaw = 221f;
        [Tooltip("EV100 of the studio camera (higher = darker)")] public float fixedEv = 10.1f;
        [Tooltip("deg / s the turntable turns (0 = the still promo profile)")] public float spin = 0f;

        const float COVE_Z = -2.6f, COVE_R = 2.4f, CYC_W = 26f;
        Vector3 FOCUS => new Vector3(0f, focusHeight, 0f);
        float _aFocal, _aAperture, _aDist, _aPitch, _aOrbit, _aYaw;   // the inspector values last applied
        Vector2 _aShift;

        Transform _set, _table, _bike;
        Camera _cam;
        readonly List<(Light light, float lm, Material glow, float nits)> _lamps = new List<(Light, float, Material, float)>();
        HDAdditionalReflectionData _probe;
        int _pick;
        float _orbit, _orbitT, _pitch, _pitchT, _dist, _distT, _probeT;   // (from the Camera fields)
        bool _drag;
        Label _cls, _name, _blurb, _price, _wallet, _credit, _stamp;
        float _reveal = -1f;   // s into a purchase reveal (< 0 = none)

        void Awake()
        {
#if UNITY_EDITOR
            OnValidate();
#endif
            Time.timeScale = 1f;
            AudioListener.pause = false;
            _set = new GameObject("Studio").transform;
            _set.SetParent(transform, false);
            BuildLook();
            BuildSet();
            BuildCamera();
            MakeDocument(10);
            BuildUi();
            ShowCursor();
            Show(0);
        }

        // ---------------------------------------------------------------------------------------------- the look
        void BuildLook()
        {
            var p = ScriptableObject.CreateInstance<VolumeProfile>();
            p.name = "Studio Volume";
            var env = p.Add<VisualEnvironment>(true);
            env.skyAmbientMode.Override(SkyAmbientMode.Dynamic);
            if (sky != null)
            {
                env.skyType.Override((int)SkyType.HDRI);
                var hs = p.Add<HDRISky>(true);
                hs.hdriSky.Override(sky);
                hs.skyIntensityMode.Override(SkyIntensityMode.Lux);
                hs.desiredLuxValue.Override(60f);   // a dim room round the set: the lamps are the light
            }
            var exp = p.Add<Exposure>(true);
            // fixed, like a studio camera: a white sweep must stay white (auto exposure would grey it down)
            exp.mode.Override(ExposureMode.Fixed);
            exp.fixedExposure.Override(fixedEv);
            exp.compensation.Override(0.6f);
            exp.adaptationSpeedDarkToLight.Override(1.5f);
            exp.adaptationSpeedLightToDark.Override(1.5f);
            p.Add<Tonemapping>(true).mode.Override(TonemappingMode.Neutral);   // whites stay neutral white (ACES tints them)
            var ca = p.Add<ColorAdjustments>(true);   // a clean product photo: no extra punch
            ca.contrast.Override(0f);
            ca.saturation.Override(0f);
            var gi = p.Add<GlobalIllumination>(true);
            gi.enable.Override(true);
            gi.quality.Override((int)ScalableSettingLevelParameter.Level.High);
            var ao = p.Add<ScreenSpaceAmbientOcclusion>(true);
            ao.intensity.Override(1f);
            ao.radius.Override(0.5f);
            ao.quality.Override((int)ScalableSettingLevelParameter.Level.High);
            var ssr = p.Add<ScreenSpaceReflection>(true);
            ssr.enabled.Override(true);
            ssr.quality.Override((int)ScalableSettingLevelParameter.Level.High);
            var cs = p.Add<ContactShadows>(true);
            cs.enable.Override(true);
            cs.length.Override(0.15f);
            p.Add<MicroShadowing>(true).enable.Override(true);
            var fog = p.Add<Fog>(true);
            fog.enabled.Override(false);
            var bloom = p.Add<Bloom>(true);
            bloom.intensity.Override(0.08f);
            bloom.quality.Override((int)ScalableSettingLevelParameter.Level.High);
            p.Add<Vignette>(true).intensity.Override(0f);
            // a real lens: shallow focus on the bike, the cove behind it soft
            var dof = p.Add<DepthOfField>(true);
            dof.focusMode.Override(DepthOfFieldMode.UsePhysicalCamera);
            dof.quality.Override((int)ScalableSettingLevelParameter.Level.High);
            var go = new GameObject("Studio Volume");
            go.transform.SetParent(_set, false);
            var vol = go.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.sharedProfile = p;
        }

        // ---------------------------------------------------------------------------------------------- the set
        void BuildSet()
        {
            // the cyclorama: floor (from the camera side) -> a quarter circle -> the back wall, one smooth surface
            var cyc = GarageMesh.Lit("Cyclorama", new Color(0.86f, 0.86f, 0.87f), 0.1f);   // white paper sweep (high-key)
            var go = new GameObject("Cyclorama");
            go.transform.SetParent(_set, false);
            go.AddComponent<MeshFilter>().sharedMesh = Cyclorama();
            go.AddComponent<MeshRenderer>().sharedMaterial = cyc;
            // the bike stands straight on the seamless floor (no pedestal); this only holds it (and turns it, spin > 0)
            _table = new GameObject("Stand").transform;
            _table.SetParent(_set, false);

            var frame = GarageMesh.Lit("Softbox Body", new Color(0.03f, 0.03f, 0.03f), 0.3f);
            Lamp("Key Softbox", new Vector3(-2.6f, 3f, 2.6f), FOCUS, new Vector2(2.4f, 1.4f), keyLumens, true, frame, new Color(1f, 0.97f, 0.93f));
            Lamp("Strip Left", new Vector3(-4.2f, 1.5f, -2.0f), new Vector3(0f, 0.8f, 0f), new Vector2(0.35f, 2.4f), stripLumens, false, frame, new Color(0.95f, 0.97f, 1f));
            Lamp("Strip Right", new Vector3(4.2f, 1.5f, -2.0f), new Vector3(0f, 0.8f, 0f), new Vector2(0.35f, 2.4f), stripLumens, false, frame, new Color(0.95f, 0.97f, 1f));
            Lamp("Top Scrim", new Vector3(0f, 4.2f, 0.2f), new Vector3(0f, 0f, 0.2001f), new Vector2(3f, 2f), topLumens, false, frame, new Color(1f, 0.98f, 0.95f));
            // a glow up the cove from low behind the bike (it stands out of it), no highlight in the paint
            var bg = GarageMesh.Lamp(_set, "Backdrop", LightType.Spot, new Vector3(0f, 0.15f, -1.4f), new Color(0.9f, 0.94f, 1f),
                backdropLumens, 12f, new Vector3(0f, 2.4f, COVE_Z - COVE_R), 70f, false);
            bg.GetComponent<HDAdditionalLightData>().affectSpecular = false;
            _lamps.Add((bg, backdropLumens, null, 0f));
            var fill = GarageMesh.Lamp(_set, "Fill", LightType.Point, new Vector3(3f, 1.4f, 3.2f), new Color(0.94f, 0.96f, 1f), fillLumens, 12f);
            _lamps.Add((fill, fillLumens, null, 0f));

            var pg = new GameObject("Studio Reflections");
            pg.transform.SetParent(_set, false);
            pg.transform.position = new Vector3(0f, 1.2f, 0f);
            pg.AddComponent<ReflectionProbe>();
            _probe = pg.GetComponent<HDAdditionalReflectionData>();
            if (_probe == null) _probe = pg.AddComponent<HDAdditionalReflectionData>();
            _probe.mode = ProbeSettings.Mode.Realtime;
            _probe.realtimeMode = ProbeSettings.RealtimeMode.OnDemand;
            var iv = _probe.influenceVolume;
            iv.shape = InfluenceShape.Box;
            iv.boxSize = new Vector3(14f, 9f, 14f);
        }

        /// a softbox: a rectangle area light + its body and glowing face (the face is what the probe / SSR reflect)
        void Lamp(string name, Vector3 at, Vector3 aim, Vector2 size, float lumens, bool shadows, Material body, Color c)
        {
            var l = GarageMesh.Lamp(_set, name, LightType.Rectangle, at, c, lumens, 14f, aim, 0f, shadows, size, 0f);
            float nits = GarageMesh.PanelNits(lumens, size);
            var glow = GarageMesh.Glow(name + " Glow", c, nits);
            var b = GarageMesh.Box(l.transform, "Body", new Vector3(size.x + 0.08f, size.y + 0.08f, 0.4f), Vector3.zero, body, 1f, false);
            b.transform.localPosition = new Vector3(0f, 0f, -0.21f);
            var f = GarageMesh.Box(l.transform, "Diffuser", new Vector3(size.x, size.y, 0.01f), Vector3.zero, glow, 1f, false);
            f.transform.localPosition = new Vector3(0f, 0f, -0.006f);
            _lamps.Add((l, lumens, glow, nits));
        }

        static Mesh Cyclorama()
        {
            var v = new List<Vector3>();
            var n = new List<Vector3>();
            var t = new List<int>();
            // the profile in (z, y): floor from z = +9 to the cove, the quarter circle, the wall to 9 m up
            var prof = new List<(Vector2 p, Vector2 nrm)>();
            for (int i = 0; i <= 12; i++) prof.Add((new Vector2(Mathf.Lerp(9f, COVE_Z, i / 12f), 0f), Vector2.up));
            for (int i = 1; i <= 24; i++)
            {
                float a = i / 24f * Mathf.PI / 2f;
                prof.Add((new Vector2(COVE_Z - Mathf.Sin(a) * COVE_R, COVE_R - Mathf.Cos(a) * COVE_R), new Vector2(Mathf.Sin(a), Mathf.Cos(a))));
            }
            for (int i = 1; i <= 8; i++) prof.Add((new Vector2(COVE_Z - COVE_R, COVE_R + i / 8f * (9f - COVE_R)), new Vector2(1f, 0f)));
            int cols = 16;
            for (int k = 0; k < prof.Count; k++)
                for (int c = 0; c <= cols; c++)
                {
                    float x = -CYC_W / 2f + CYC_W * c / cols;
                    v.Add(new Vector3(x, prof[k].p.y, prof[k].p.x));
                    n.Add(new Vector3(0f, prof[k].nrm.y, prof[k].nrm.x));
                }
            for (int k = 0; k < prof.Count - 1; k++)
                for (int c = 0; c < cols; c++)
                {
                    int a = k * (cols + 1) + c, b = a + 1, d = a + cols + 1, e = d + 1;
                    t.AddRange(new[] { a, b, d, b, e, d });   // (+x is to the left seen from above)
                }
            var m = new Mesh { name = "Cyclorama" };
            m.SetVertices(v); m.SetNormals(n); m.SetTriangles(t, 0);
            m.RecalculateBounds();
            return m;
        }

        // ---------------------------------------------------------------------------------------------- the camera
        void BuildCamera()
        {
            var go = new GameObject("Studio Camera");
            go.tag = "MainCamera";
            go.transform.SetParent(transform, false);
            _cam = go.AddComponent<Camera>();
            // a physical camera matched to the user's reference product shot (2026-11-29): 44 mm on full frame (~31 deg vertical)
            // 2.7 m from the bike's middle, 6 deg down, the bike 41 deg off its profile; f/8: the whole bike sharp
            _cam.usePhysicalProperties = true;
            _cam.sensorSize = new Vector2(36f, 24f);
            _cam.focalLength = focalLength;
            _cam.aperture = aperture;
            // the bike in the open space right of the card, a touch low in frame: shifted the way a shift lens does it
            // (verticals stay straight, no tilt)
            _cam.lensShift = lensShift;
            _cam.nearClipPlane = 0.05f;
            _cam.farClipPlane = 200f;
            var hd = go.AddComponent<HDAdditionalCameraData>();
            hd.antialiasing = HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing;
            hd.TAAQuality = HDAdditionalCameraData.TAAQualityLevel.High;
            go.AddComponent<AudioListener>();
            ApplyCamera(true);
            PlaceCamera(0f);
        }

        /// the inspector's camera numbers -> the camera (any that changed; the mouse / stick orbit starts from them)
        void ApplyCamera(bool all)
        {
            if (all || focalLength != _aFocal) _cam.focalLength = _aFocal = focalLength;
            if (all || aperture != _aAperture) _cam.aperture = _aAperture = aperture;
            if (all || lensShift != _aShift) _cam.lensShift = _aShift = lensShift;
            if (all || distance != _aDist) { _distT = _aDist = distance; if (all) _dist = distance; }
            if (all || pitch != _aPitch) { _pitchT = _aPitch = pitch; if (all) _pitch = pitch; }
            if (all || orbit != _aOrbit) { _orbitT = (_aOrbit = orbit) * Mathf.Deg2Rad; if (all) _orbit = _orbitT; }
            if (_table != null && (all || bikeYaw != _aYaw)) _table.localRotation = Quaternion.Euler(0f, _aYaw = bikeYaw, 0f);
        }

        void PlaceCamera(float dt)
        {
            float k = dt <= 0f ? 1f : 1f - Mathf.Exp(-dt * 6f);
            _orbit = Mathf.Lerp(_orbit, _orbitT, k);
            _pitch = Mathf.Lerp(_pitch, _pitchT, k);
            _dist = Mathf.Lerp(_dist, _distT, k);
            float pr = _pitch * Mathf.Deg2Rad;
            Vector3 pos = FOCUS + new Vector3(Mathf.Sin(_orbit) * Mathf.Cos(pr), Mathf.Sin(pr), Mathf.Cos(_orbit) * Mathf.Cos(pr)) * _dist;
            _cam.transform.SetPositionAndRotation(pos, Quaternion.LookRotation(FOCUS - pos));
            _cam.focusDistance = _dist;
        }

        void CameraInput(float dt)
        {
            var mouse = Mouse.current;
            var pad = Gamepad.current;
            if (mouse != null)
            {
                Vector2 mp = mouse.position.ReadValue();
                if (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame) _drag = !OverUi(mp);
                if (!mouse.leftButton.isPressed && !mouse.rightButton.isPressed) _drag = false;
                if (_drag)
                {
                    Vector2 d = mouse.delta.ReadValue();
                    _orbitT -= d.x * 0.006f;
                    _pitchT = Mathf.Clamp(_pitchT - d.y * 0.15f, -15f, 60f);
                }
                float w = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(w) > 0.01f && !OverUi(mp)) _distT = Mathf.Clamp(_distT * Mathf.Pow(0.9f, Mathf.Sign(w)), 1.8f, 7f);
            }
            if (pad != null)
            {
                Vector2 rs = pad.rightStick.ReadValue();
                if (rs.sqrMagnitude > 0.04f) { _orbitT -= rs.x * dt * 1.6f; _pitchT = Mathf.Clamp(_pitchT - rs.y * dt * 40f, -15f, 60f); _drag = true; }
                float z = pad.rightTrigger.ReadValue() - pad.leftTrigger.ReadValue();
                if (Mathf.Abs(z) > 0.1f) _distT = Mathf.Clamp(_distT * Mathf.Exp(-z * dt * 1.2f), 1.8f, 7f);
            }
        }

        bool OverUi(Vector2 screen)
        {
            if (root?.panel == null) return false;
            var e = root.panel.Pick(RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(screen.x, Screen.height - screen.y)));
            return e != null && e != root;
        }

        // ---------------------------------------------------------------------------------------------- the bikes
        void Show(int i)
        {
            if (bikes.Count == 0) return;
            _pick = (i % bikes.Count + bikes.Count) % bikes.Count;
            if (_bike != null) Destroy(_bike.gameObject);
            _table.localRotation = Quaternion.Euler(0f, bikeYaw, 0f);   // (221: the reference shot, drive side, front three-quarter)
            var it = bikes[_pick];
            if (it.model != null)
            {
                var b = new GameObject("Bike");
                b.transform.SetParent(_table, false);
                var inst = Instantiate(it.model, b.transform);
                inst.name = it.model.name;
                if (it.borrowWheels && wheelDonor != null) BorrowWheels(inst.transform);
                b.AddComponent<BikeView>();   // (turns the Godot model round, dresses it in our HDRP materials)
                if (it.paint.a > 0f) Repaint(b.transform, it.paint);
                BikeLogos.Apply(b.transform, BikeLogos.Default(it.logo, it.logoColor.a > 0f ? it.logoColor : Color.white));
                var rs = b.GetComponentsInChildren<Renderer>();
                if (rs.Length > 0)
                {
                    var bb = rs[0].bounds;
                    foreach (var r in rs) bb.Encapsulate(r.bounds);
                    b.transform.position = new Vector3(-bb.center.x, -bb.min.y, -bb.center.z);   // on the floor
                }
                _bike = b.transform;
            }
            Refresh();
            _probeT = 0f;   // the reflections again with this bike's light round it
            RefreshCard();
        }

        /// the donor's wheel_front / wheel_rear (tyre, rim, spokes, hub, rotor) on this model's axles, its own hidden
        void BorrowWheels(Transform model)
        {
            var donor = Instantiate(wheelDonor);
            foreach (var w in new[] { "wheel_front", "wheel_rear" })
            {
                var mine = BikeRig.Find(model, w);
                var theirs = BikeRig.Find(donor.transform, w);
                if (mine == null || theirs == null) continue;
                foreach (var r in mine.GetComponentsInChildren<Renderer>()) r.enabled = false;
                theirs.SetParent(mine, false);
                theirs.localPosition = Vector3.zero;
                theirs.localRotation = Quaternion.identity;
                theirs.localScale = Vector3.one;
            }
            Destroy(donor);
        }

        /// this bike's own copy of the frame paint in its factory colour (the shared BikePaint stays as it is)
        static void Repaint(Transform bike, Color c)
        {
            var set = BikeMaterialSet.Main;
            var paint = set != null ? set.Find("paint") : null;
            if (paint == null) return;
            var mine = new Material(paint) { name = paint.name + " (" + bike.name + ")" };
            mine.SetColor("_BaseColor", new Color(c.r, c.g, c.b, 1f));
            foreach (var r in bike.GetComponentsInChildren<Renderer>())
            {
                var mats = r.sharedMaterials;
                bool hit = false;
                for (int i = 0; i < mats.Length; i++) if (mats[i] == paint) { mats[i] = mine; hit = true; }
                if (hit) r.sharedMaterials = mats;
            }
        }

        void RefreshCard()
        {
            if (bikes.Count == 0 || _name == null) return;
            var it = bikes[_pick];
            bool owned = ShopWallet.Owns(it.id);
            _cls.text = new string('★', it.stars) + new string('☆', 5 - it.stars) + "   " + it.cls;
            _name.text = it.name;
            _blurb.text = it.blurb;
            _price.text = owned ? "OWNED" : ShopWallet.Fmt(it.price);
            _price.style.color = owned ? new Color(0.35f, 0.85f, 0.45f) : INK;
            int left = ShopWallet.Money - it.price;
            _wallet.text = "WALLET  " + ShopWallet.Fmt(ShopWallet.Money) + (owned ? "" : "   →   " + (left >= 0 ? ShopWallet.Fmt(left) : "NEED " + ShopWallet.Fmt(-left) + " MORE"));
            _credit.text = it.credit ?? "";
            if (items.Count > 1) items[1].name.text = owned ? "OWNED" : left >= 0 ? "BUY" : "CAN'T AFFORD";
        }

        void Buy()
        {
            var it = bikes[_pick];
            if (ShopWallet.Owns(it.id) || !ShopWallet.Spend(it.price)) return;
            ShopWallet.Own(it.id);
            _reveal = 0f;
            _stamp.text = it.name;
            RefreshCard();
        }

        /// the purchase reveal: lamps out, back one by one with a flicker, the camera pushes in, the name stamps on
        void StepReveal(float dt)
        {
            if (_reveal < 0f) return;
            _reveal += dt;
            for (int i = 0; i < _lamps.Count; i++)
            {
                float on = 0.6f + i * 0.35f;
                float k = Mathf.Clamp01((_reveal - on) / 0.12f);
                if (_reveal > on && _reveal < on + 0.25f) k *= Mathf.PerlinNoise(_reveal * 40f, i) > 0.45f ? 1f : 0.15f;   // the tube flicker
                if (_reveal < 0.35f) k = 1f - _reveal / 0.35f;
                else if (_reveal < on) k = 0f;
                SetLamp(i, k);
            }
            float s = Mathf.Clamp01((_reveal - 2.8f) / 0.25f);
            _stamp.style.opacity = s * Mathf.Clamp01((6f - _reveal) / 0.5f);
            _stamp.style.scale = new Scale(Vector3.one * Mathf.Lerp(1.8f, 1f, s));
            _distT = _reveal < 5.5f ? distance * 0.85f : distance;
            if (_reveal > 6f) { _reveal = -1f; for (int i = 0; i < _lamps.Count; i++) SetLamp(i, 1f); _probeT = 0f; }
        }

        void SetLamp(int i, float k)
        {
            var L = _lamps[i];
            L.light.intensity = LightUnitUtils.ConvertIntensity(L.light, L.lm * k, LightUnit.Lumen, LightUnitUtils.GetNativeLightUnit(L.light.type));
            if (L.glow != null) L.glow.SetColor("_EmissiveColor", L.light.color.linear * L.nits * k);
        }

        // ---------------------------------------------------------------------------------------------- UI
        void BuildUi()
        {
            root.pickingMode = PickingMode.Ignore;
            var card = new VisualElement();
            card.style.position = Position.Absolute;
            card.style.left = 64; card.style.top = 60; card.style.width = 560;
            card.pickingMode = PickingMode.Ignore;
            card.style.backgroundColor = new Color(0.063f, 0.071f, 0.086f, 0.72f);   // dark glass: readable on the white sweep
            card.style.paddingLeft = card.style.paddingRight = 26;
            card.style.paddingTop = card.style.paddingBottom = 18;
            root.Add(card);
            var t = Text(card, "SHOP", display, 120, INK);
            t.style.letterSpacing = 4; t.style.marginBottom = -6;
            _cls = Text(card, "", bold, 22, HOT);
            _cls.style.letterSpacing = 3;
            _name = Text(card, "", black, 46, INK);
            _name.style.marginTop = 4;
            _blurb = Text(card, "", bold, 21, DIM);
            _blurb.style.whiteSpace = WhiteSpace.Normal;
            _blurb.style.marginTop = 8;
            _price = Text(card, "", display, 64, INK);
            _price.style.marginTop = 18;
            _wallet = Text(card, "", bold, 20, DIM);
            _credit = Text(card, "", bold, 15, DIM);
            _credit.style.marginTop = 10;
            _credit.style.whiteSpace = WhiteSpace.Normal;
            foreach (var l in card.Query<Label>().ToList()) l.pickingMode = PickingMode.Ignore;

            var col = new VisualElement();
            col.style.position = Position.Absolute;
            col.style.left = 64; col.style.bottom = 120; col.style.width = 560;
            col.style.backgroundColor = new Color(0.063f, 0.071f, 0.086f, 0.72f);
            col.style.paddingTop = col.style.paddingBottom = 10;
            root.Add(col);
            NewPage(col);
            Stepper("BIKE", () => (_pick + 1) + " / " + bikes.Count, d => Show(_pick + d));
            Button("BUY", Buy);
            Button("BACK", Back);
            Refresh();

            var hint = Text(root, "← →  NEXT BIKE     ENTER / A  BUY     DRAG / RIGHT STICK  LOOK ROUND     WHEEL / TRIGGERS  ZOOM     ESC / B  BACK", bold, 18, INK);
            hint.style.position = Position.Absolute;
            hint.style.left = 90; hint.style.bottom = 60;
            hint.style.opacity = 0.8f;
            hint.pickingMode = PickingMode.Ignore;

            _stamp = Text(root, "", display, 150, HOT);
            _stamp.style.position = Position.Absolute;
            _stamp.style.left = 0; _stamp.style.right = 0; _stamp.style.top = 120;
            _stamp.style.unityTextAlign = TextAnchor.MiddleCenter;
            _stamp.style.letterSpacing = 6;
            _stamp.style.opacity = 0f;
            _stamp.pickingMode = PickingMode.Ignore;
        }

        void Back() => SceneManager.LoadScene(menuScene);

        void Update()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            ApplyCamera(false);
            CameraInput(dt);
            if (_table != null && !_drag && _reveal < 0f) _table.Rotate(0f, spin * dt, 0f);
            StepReveal(dt);
            PlaceCamera(dt);
            _probeT += dt;
            if (_probe != null && _probeT >= 0.4f && _probeT - dt < 0.4f) _probe.RequestRenderNextUpdate();
            if (doc == null || _reveal >= 0f) return;
            if (BackPressed()) { Back(); return; }
            Navigate();
            if (items.Count > 0) RefreshCard();
        }

#if UNITY_EDITOR
        void OnValidate()
        {
            if (wheelDonor == null) wheelDonor = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Runout/Art/Models/Bikes/dh.glb");
            if (sky == null) sky = UnityEditor.AssetDatabase.LoadAssetAtPath<Cubemap>("Assets/Runout/Art/HDRI/kloofendal_43d_clear_puresky_4k.hdr");
            // the bikes: every bike model we have, made-up names (no real brands), prices as Godot's shop (frame class +
            // the kit for its class: core/shop.gd)
            if (bikes.Count == 0)
            {
                GameObject M(string f) => UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Runout/Art/Models/Bikes/" + f + ".glb");
                bikes.Add(new Product { id = "bmx", name = "STREET BMX", cls = "PARK", stars = 1, price = 900, model = M("bmx"), logo = "STREET", logoColor = new Color(0.06f, 0.06f, 0.07f, 1f), paint = new Color(1.000f, 0.761f, 0.122f, 1f), 
                    blurb = "20 inch, rigid, one gear. Pumps a roller, spins a flat 360, does not like rock gardens." });
                bikes.Add(new Product { id = "fuzz", name = "NEXO FIZZ", cls = "FREERIDE", stars = 2, price = 3100, model = M("fuzz"), logo = "NEXO", paint = new Color(0.000f, 0.655f, 0.678f, 1f),  borrowWheels = true,
                    blurb = "Short, playful, coil shock. Pops off every lip, whips easy, a handful at full speed." });
                bikes.Add(new Product { id = "dh", name = "RUNOUT DH", cls = "ALL-ROUND", stars = 3, price = 5500, model = M("dh"), logo = "RUNOUT",
                    blurb = "The house downhill bike. Stable at speed, still turns, soaks the big hits." });
                bikes.Add(new Product { id = "tues", name = "YONDER TUSK", cls = "RACE", stars = 4, price = 8600, model = M("tues"), logo = "YONDER", paint = new Color(0.149f, 0.404f, 0.847f, 1f),  borrowWheels = true,
                    blurb = "Long and low race geometry. Holds a line through the rough, wants to go faster." });
            }
        }
#endif
    }

    /// Money and what you own (Godot's GameState.money / owned): PlayerPrefs until the save system is ported.
    /// A new player has $15,000 and the RUNOUT DH.
    public static class ShopWallet
    {
        const string MONEY = "runout.money", OWN = "runout.owned.";
        public static int Money
        {
            get => PlayerPrefs.GetInt(MONEY, 15000);
            set { PlayerPrefs.SetInt(MONEY, value); PlayerPrefs.Save(); }
        }
        public static bool Owns(string id) => id == "dh" || PlayerPrefs.GetInt(OWN + id, 0) != 0;
        public static void Own(string id) { PlayerPrefs.SetInt(OWN + id, 1); PlayerPrefs.Save(); }
        public static bool Spend(int amount) { if (Money < amount) return false; Money -= amount; return true; }
        public static string Fmt(int v) => "$" + v.ToString("N0", System.Globalization.CultureInfo.InvariantCulture);
    }
}
