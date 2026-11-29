using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.HighDefinition;
using UnityEngine.SceneManagement;
using UnityEngine.UIElements;

namespace Runout.Game
{
    /// The garage (Scenes/Garage.unity, title menu > GARAGE): Godot's workshop (scripts/garage/garage.gd) rebuilt for
    /// HDRP. A brick shed 14 x 12 m, painted-concrete floor, an open roller door straight behind the bike (it rolls up on
    /// the first visit of a session, with the door motor recording) and a random mountain range out of it
    /// (GarageOutside), a warm enamel lamp over the bike, ceiling tubes, a key and a rim light, a bench with a pegboard,
    /// a red tool cabinet, a stack of tyres, a little dust in the air so the sun's shaft through the doorway shows.
    /// It opens as the showroom: the bike on show, a still 3/4 camera (a long lens) with a faint handheld drift; drag
    /// (mouse / right stick) turns round it, the wheel / triggers zoom, never out of the room. RIDE / BACK.
    /// Everything is built in code from this one component, like the menus. Not done yet: the customizer (Godot's EDIT:
    /// paint, logos, wheels, bars, shocks, gears), the frame strip, props on the pegboard, rollers + rider.
    public sealed class Garage : MenuUi
    {
        [Tooltip("the bike on show (Art/Models/Bikes/dh.glb)")] public GameObject bikeModel;
        public Texture2D brickColor, brickNormal, floorColor, floorNormal;
        [Tooltip("the land out of the door: the ride world's Megascans layers (Art/Megascans, local only; none = plain colours)")]
        public TerrainLayer groundGrass, groundGravel, groundRock;
        [Tooltip("the sky out of the door: a real HDRI photo (Art/HDRI, imported as a cubemap)")] public Cubemap sky;
        [Tooltip("the door motor: the user's recording, ~12 s of motor then the stop clunk")] public AudioClip doorSound;
        public string rideScene = "World", menuScene = "Menu";

        [Header("Light (HDRP, physical units)")]
        [Tooltip("lux: a low evening sun behind the door (its rays through the doorway)")] public float sunLux = 16000f;
        [Tooltip("lux: the sky's own light on a level surface (the HDRI scaled to it)")] public float skyLux = 9000f;
        [Range(0f, 360f)] public float skyRotation = 0f;
        [Tooltip("lm: the big soft ceiling panel over the bike")] public float panelLumens = 30000f;
        [Tooltip("lm: each long ceiling strip")] public float stripLumens = 9000f;
        [Tooltip("lm: the front-right softbox (the paint's true colour)")] public float keyLumens = 14000f;
        [Tooltip("lm: the warm rim from behind (lifts the bike off the back wall)")] public float rimLumens = 9000f;
        [Tooltip("EV100 limits of the auto exposure: narrow, so the bright doorway can't darken the room")]
        public Vector2 exposureLimits = new Vector2(8.6f, 10.2f);
        public float exposureCompensation = 0f;
        [Tooltip("m: the dust in the room (smaller = thicker god rays)")] public float roomDust = 55f;

        // the room, in Godot's numbers (garage.gd): back wall inside face, door, room box the camera stays in
        const float WALL_Z = -4.2f, WALL_IN = -4.075f, DOOR_W = 3.6f, DOOR_H = 3.2f, ROOM_H = 5f;
        static readonly Vector3 ROOM_MIN = new Vector3(-6.9f, 0.15f, -4.0f), ROOM_MAX = new Vector3(6.9f, 4.9f, 7.7f);
        // towards the sun: low (~20 deg) behind the door, a little to the left -> long rays slanting in across the floor
        static readonly Vector3 SUN = new Vector3(-0.38f, 0.36f, -0.85f);
        const float DOOR_DELAY = 1f, DOOR_TIME = 8f, DOOR_CLUNK_AT = 12.3f, SLAT = 0.1f;
        // the showroom view (Godot VIEWS.show): orbit 0.5 rad, pitch 6 deg, 6.4 m, a 30 deg lens
        const float SHOW_ORBIT = 0.5f, SHOW_PITCH = 6f, SHOW_DIST = 6.4f, SHOW_FOV = 30f;
        static readonly Vector3 SHOW_FOCUS = new Vector3(0f, 0.55f, 0f);

        static bool _doorOpenedOnce;   // the door rolls up on the first visit of a session; open after that
        Camera _cam;
        Transform _world, _slats, _doorBar;
        Transform[] _slat;
        AudioSource _doorAudio;
        float _doorOpen, _doorT;
        bool _doorClunk;
        float _orbit = SHOW_ORBIT, _orbitT = SHOW_ORBIT, _pitch = SHOW_PITCH, _pitchT = SHOW_PITCH, _dist = SHOW_DIST, _distT = SHOW_DIST;
        float _hand, _idle;
        bool _drag;
        Label _hint;
        HDAdditionalReflectionData _probe;
        float _probeT;
        bool _probeAgain;

        void Awake()
        {
#if UNITY_EDITOR
            OnValidate();
#endif
            Time.timeScale = 1f;
            AudioListener.pause = false;
            _world = new GameObject("Garage World").transform;
            _world.SetParent(transform, false);
            BuildLook();
            BuildRoom();
            BuildDoor();
            GarageOutside.Build(_world, new Vector3(0f, 0f, WALL_Z - 0.15f), Random.Range(1, 1 << 30), groundGrass, groundGravel, groundRock);
            BuildBike();
            BuildCamera();
            MakeDocument(10);
            BuildUi();
            ShowCursor();
            _doorOpen = _doorOpenedOnce ? 1f : 0f;
            PlaceSlats();
        }

        // ---------------------------------------------------------------------------------------------- the look
        void BuildLook()
        {
            var sunGo = new GameObject("Sun");
            sunGo.transform.SetParent(_world, false);
            sunGo.transform.rotation = Quaternion.LookRotation(-SUN.normalized);
            var sun = sunGo.AddComponent<Light>();
            if (sunGo.GetComponent<HDAdditionalLightData>() == null) sunGo.AddComponent<HDAdditionalLightData>();
            sun.type = LightType.Directional;
            sun.color = new Color(1f, 0.8f, 0.6f);   // evening gold
            sun.intensity = sunLux;   // (directional: lux, its native unit)
            sun.shadows = LightShadows.Soft;
            var sunHd = sunGo.GetComponent<HDAdditionalLightData>();
            sunHd.angularDiameter = 0.8f;     // soft-edged shadows of the door frame on the floor
            sunHd.volumetricDimmer = 1f;

            var p = ScriptableObject.CreateInstance<VolumeProfile>();
            p.name = "Garage Volume";
            var env = p.Add<VisualEnvironment>(true);
            env.skyAmbientMode.Override(SkyAmbientMode.Dynamic);
            if (sky != null)
            {
                // a photographed sky (Poly Haven, CC0): its light set to a clear evening's sky (lux on a level surface)
                env.skyType.Override((int)SkyType.HDRI);
                var hs = p.Add<HDRISky>(true);
                hs.hdriSky.Override(sky);
                hs.skyIntensityMode.Override(SkyIntensityMode.Lux);
                hs.desiredLuxValue.Override(skyLux);
                hs.rotation.Override(skyRotation);
            }
            else
            {
                env.skyType.Override((int)SkyType.PhysicallyBased);
                p.Add<PhysicallyBasedSky>(true).groundTint.Override(new Color(0.3f, 0.32f, 0.2f));
            }
            // volumetric fog at its best quality: many slices, both denoisers (no blotches), forward scattering so the
            // rays glow when you look towards the door; the room's own dust (below) is what makes them
            var fog = p.Add<Fog>(true);
            fog.enabled.Override(true);
            fog.enableVolumetricFog.Override(true);
            fog.quality.Override((int)ScalableSettingLevelParameter.Level.High);
            fog.denoisingMode.Override(FogDenoisingMode.Both);
            fog.anisotropy.Override(0.55f);
            fog.depthExtent.Override(40f);
            fog.meanFreePath.Override(2600f);   // the far range hazes away blue-grey, the near one stays clear
            fog.maximumHeight.Override(1500f);
            fog.albedo.Override(new Color(0.95f, 0.9f, 0.82f));
            var exp = p.Add<Exposure>(true);
            exp.mode.Override(ExposureMode.AutomaticHistogram);
            exp.meteringMode.Override(MeteringMode.CenterWeighted);
            exp.limitMin.Override(exposureLimits.x);
            exp.limitMax.Override(exposureLimits.y);
            exp.compensation.Override(exposureCompensation);
            exp.histogramPercentages.Override(new Vector2(30f, 85f));   // ignore the blown doorway / sun patch
            p.Add<Tonemapping>(true).mode.Override(TonemappingMode.ACES);
            var ca = p.Add<ColorAdjustments>(true);
            ca.contrast.Override(8f);
            ca.saturation.Override(6f);
            var gi = p.Add<GlobalIllumination>(true);   // the sun patch and the lights bounce off floor and walls
            gi.enable.Override(true);
            gi.quality.Override((int)ScalableSettingLevelParameter.Level.High);
            var ao = p.Add<ScreenSpaceAmbientOcclusion>(true);
            ao.intensity.Override(1f);
            ao.radius.Override(0.8f);
            ao.quality.Override((int)ScalableSettingLevelParameter.Level.High);
            var ssr = p.Add<ScreenSpaceReflection>(true);
            ssr.enabled.Override(true);
            ssr.quality.Override((int)ScalableSettingLevelParameter.Level.High);
            var cs = p.Add<ContactShadows>(true);
            cs.enable.Override(true);
            cs.length.Override(0.2f);
            p.Add<MicroShadowing>(true).enable.Override(true);
            var bloom = p.Add<Bloom>(true);
            bloom.intensity.Override(0.15f);
            bloom.scatter.Override(0.7f);
            bloom.quality.Override((int)ScalableSettingLevelParameter.Level.High);
            p.Add<Vignette>(true).intensity.Override(0.22f);
            var sh = p.Add<HDShadowSettings>(true);
            sh.maxShadowDistance.Override(160f);
            var volGo = new GameObject("Garage Volume");
            volGo.transform.SetParent(_world, false);
            var vol = volGo.AddComponent<Volume>();
            vol.isGlobal = true;
            vol.sharedProfile = p;

            // a little dust in the shed's air: the sun's shaft and the lamp's cone show, the room stays clear
            var dust = new GameObject("Room Dust").AddComponent<LocalVolumetricFog>();
            dust.transform.SetParent(_world, false);
            dust.transform.position = new Vector3(0f, ROOM_H / 2f, 1.8f);
            var dp = dust.parameters;
            dp.size = new Vector3(14f, ROOM_H, 12f);
            dp.meanFreePath = roomDust;
            dp.albedo = new Color(0.95f, 0.9f, 0.82f);
            dp.anisotropy = 0.55f;
            dust.parameters = dp;
        }

        // ---------------------------------------------------------------------------------------------- the shed
        void BuildRoom()
        {
            var room = new GameObject("Room").transform;
            room.SetParent(_world, false);
            // floor: Poly Haven "Painted Concrete 02" (CC0), ~3 m a tile as Godot; it stops at the back wall
            var floor = GarageMesh.Lit("Concrete", Color.white, 0.5f, 0f, floorColor, floorNormal);   // sealed: soft reflections
            GarageMesh.Box(room, "Floor", new Vector3(14f, 0.2f, 12.2f), new Vector3(0f, -0.1f, 1.8f), floor, 3f);
            // back wall: Poly Haven "Broken Brick Wall" (CC0) round a doorway centred behind the bike, one tile = 1.8 m
            var brick = GarageMesh.Lit("Brick", Color.white, 0.12f, 0f, brickColor, brickNormal);
            float dl = -DOOR_W / 2f, dr = DOOR_W / 2f;
            GarageMesh.Box(room, "Wall Left Of Door", new Vector3(dl + 7.2f, ROOM_H, 0.25f), new Vector3((dl - 7.2f) / 2f, ROOM_H / 2f, WALL_Z), brick, 1.8f);
            GarageMesh.Box(room, "Wall Right Of Door", new Vector3(7.2f - dr, ROOM_H, 0.25f), new Vector3((7.2f + dr) / 2f, ROOM_H / 2f, WALL_Z), brick, 1.8f);
            GarageMesh.Box(room, "Door Header", new Vector3(DOOR_W, ROOM_H - DOOR_H, 0.25f), new Vector3(0f, (ROOM_H + DOOR_H) / 2f, WALL_Z), brick, 1.8f);
            var wall = GarageMesh.Lit("Wall", new Color(0.46f, 0.45f, 0.43f), 0.25f);   // painted block: a warm light grey
            GarageMesh.Box(room, "Wall Front", new Vector3(14.4f, ROOM_H, 0.2f), new Vector3(0f, ROOM_H / 2f, 7.8f), wall);
            GarageMesh.Box(room, "Wall Left", new Vector3(0.2f, ROOM_H, 12.2f), new Vector3(-7.1f, ROOM_H / 2f, 1.8f), wall);
            GarageMesh.Box(room, "Wall Right", new Vector3(0.2f, ROOM_H, 12.2f), new Vector3(7.1f, ROOM_H / 2f, 1.8f), wall);
            GarageMesh.Box(room, "Ceiling", new Vector3(14.4f, 0.2f, 12.4f), new Vector3(0f, ROOM_H + 0.1f, 1.8f), GarageMesh.Lit("Ceiling", new Color(0.22f, 0.22f, 0.23f), 0.15f));
            var alu = GarageMesh.Lit("Brushed Aluminium", new Color(0.62f, 0.63f, 0.65f), 0.6f, 1f);
            GarageMesh.Box(room, "Threshold", new Vector3(DOOR_W - 0.02f, 0.03f, 0.24f), new Vector3(0f, 0.015f, WALL_Z), alu);

            // workbench + pegboard on the left of the back wall
            var wood = GarageMesh.Lit("Bench Wood", new Color(0.42f, 0.29f, 0.17f), 0.3f);
            var steel = GarageMesh.Lit("Steel", new Color(0.25f, 0.27f, 0.3f), 0.6f, 0.8f);
            GarageMesh.Box(room, "Bench Top", new Vector3(2.6f, 0.08f, 0.8f), new Vector3(-5f, 0.92f, -3.6f), wood);
            foreach (float x in new[] { -6.2f, -3.8f })
                GarageMesh.Box(room, "Bench Leg", new Vector3(0.06f, 0.88f, 0.7f), new Vector3(x, 0.44f, -3.6f), steel);
            GarageMesh.Box(room, "Bench Shelf", new Vector3(2.4f, 0.03f, 0.6f), new Vector3(-5f, 0.22f, -3.6f), wood);
            GarageMesh.Box(room, "Pegboard", new Vector3(2.6f, 1.3f, 0.04f), new Vector3(-5f, 1.8f, WALL_IN + 0.02f), GarageMesh.Lit("Pegboard", new Color(0.65f, 0.49f, 0.32f), 0.1f));
            var chrome = GarageMesh.Lit("Chrome", new Color(0.8f, 0.82f, 0.85f), 0.92f, 1f);
            // red tool cabinet with drawer handles, a stack of tyres, a floor pump
            var red = GarageMesh.Lit("Cabinet Red", new Color(0.7f, 0.15f, 0.12f), 0.65f, 0.3f);
            GarageMesh.Box(room, "Tool Cabinet", new Vector3(1f, 1.1f, 0.55f), new Vector3(3.4f, 0.55f, -3.75f), red);
            for (int i = 0; i < 5; i++)
                GarageMesh.Box(room, "Drawer Handle", new Vector3(0.92f, 0.012f, 0.02f), new Vector3(3.4f, 0.2f + i * 0.2f, -3.47f), chrome);
            var rubber = GarageMesh.Lit("Tyre Rubber", new Color(0.05f, 0.05f, 0.05f), 0.15f);
            for (int i = 0; i < 4; i++)
                GarageMesh.Ring(room, "Tyre", 0.25f, 0.37f, 0.11f, new Vector3(5.6f + (i % 2) * 0.03f, 0.06f + i * 0.115f, -2.6f), rubber)
                    .transform.localRotation = Quaternion.Euler(0f, i * 23f, 0f);
            GarageMesh.Cylinder(room, "Floor Pump", 0.03f, 0.6f, new Vector3(1.9f, 0.3f, -1.9f), GarageMesh.Lit("Pump Blue", new Color(0.18f, 0.45f, 0.85f), 0.6f, 0.3f));
            GarageMesh.Cylinder(room, "Work Stand", 0.02f, 1.4f, new Vector3(-6.5f, 0.7f, -2.2f), steel, Quaternion.Euler(0f, 0f, 7f));

            // the light: HDRP area lights (soft, they show as real shapes in the paint and chrome), not lamps + fill
            var frame = GarageMesh.Lit("Light Frame", new Color(0.06f, 0.06f, 0.065f), 0.5f, 0.8f);
            // a big diffuser panel right over the bike
            var panel = new Vector2(2.8f, 1.2f);
            GarageMesh.Box(room, "Ceiling Panel Frame", new Vector3(panel.x + 0.08f, 0.06f, panel.y + 0.08f), new Vector3(0f, 3.43f, 0f), frame);
            GarageMesh.Box(room, "Ceiling Panel", new Vector3(panel.x, 0.01f, panel.y), new Vector3(0f, 3.395f, 0f),
                GarageMesh.Glow("Panel Glow", new Color(1f, 0.95f, 0.88f), GarageMesh.PanelNits(panelLumens, panel)), 1f, false);
            for (int sgn = -1; sgn <= 1; sgn += 2)
                GarageMesh.Cylinder(room, "Panel Wire", 0.004f, 1.6f, new Vector3(sgn * 1.2f, 4.2f, 0f), frame);
            GarageMesh.Lamp(room, "Ceiling Panel Light", LightType.Rectangle, new Vector3(0f, 3.38f, 0f), new Color(1f, 0.95f, 0.88f),
                panelLumens, 14f, new Vector3(0f, 0f, 0.0001f), 0f, true, panel, 0.15f);
            // two long strips along the ceiling, a touch cooler
            var strip = new Vector2(0.16f, 3.2f);
            foreach (float tx in new[] { -2.8f, 2.8f })
            {
                GarageMesh.Box(room, "Strip Housing", new Vector3(0.24f, 0.06f, 3.3f), new Vector3(tx, 4.86f, 1.2f), frame);
                GarageMesh.Box(room, "Strip", new Vector3(strip.x, 0.01f, strip.y), new Vector3(tx, 4.825f, 1.2f),
                    GarageMesh.Glow("Strip Glow", new Color(0.95f, 0.97f, 1f), GarageMesh.PanelNits(stripLumens, strip)), 1f, false);
                GarageMesh.Lamp(room, "Strip Light", LightType.Rectangle, new Vector3(tx, 4.81f, 1.2f), new Color(0.95f, 0.97f, 1f),
                    stripLumens, 14f, new Vector3(tx, 0f, 1.2001f), 0f, false, strip, 0.05f);
            }
            // a softbox on a stand front right (the paint's true colour) and a warm rim from behind right
            var box = new Vector2(1.1f, 1.1f);
            Vector3 keyAt = new Vector3(2.7f, 2.1f, 3.1f), keyAim = new Vector3(0f, 0.75f, 0f);
            var key = GarageMesh.Lamp(room, "Softbox Key", LightType.Rectangle, keyAt, new Color(1f, 0.96f, 0.9f), keyLumens, 12f,
                keyAim, 0f, true, box, 0.05f);
            var sb = GarageMesh.Box(key.transform, "Softbox", new Vector3(box.x + 0.06f, box.y + 0.06f, 0.35f), Vector3.zero, frame);
            sb.transform.localPosition = new Vector3(0f, 0f, -0.19f);
            var face = GarageMesh.Box(key.transform, "Softbox Face", new Vector3(box.x, box.y, 0.01f), Vector3.zero,
                GarageMesh.Glow("Softbox Glow", new Color(1f, 0.96f, 0.9f), GarageMesh.PanelNits(keyLumens, box)), 1f, false);
            face.transform.localPosition = new Vector3(0f, 0f, -0.015f);
            GarageMesh.Cylinder(room, "Softbox Stand", 0.018f, keyAt.y - 0.4f, new Vector3(keyAt.x + 0.15f, (keyAt.y - 0.4f) / 2f, keyAt.z + 0.15f), steel);
            GarageMesh.Lamp(room, "Rim", LightType.Rectangle, new Vector3(2.4f, 2.8f, -3.3f), new Color(1f, 0.82f, 0.62f), rimLumens, 10f,
                new Vector3(0f, 0.9f, 0f), 0f, false, new Vector2(0.9f, 0.4f), 0.05f);
            // the bench gets its own little strip
            GarageMesh.Box(room, "Bench Strip", new Vector3(1.6f, 0.04f, 0.08f), new Vector3(-5f, 2.6f, -3.7f), GarageMesh.Glow("Bench Strip Glow", new Color(1f, 0.9f, 0.75f), 1500f), 1f, false);
            GarageMesh.Lamp(room, "Bench Light", LightType.Rectangle, new Vector3(-5f, 2.57f, -3.7f), new Color(1f, 0.9f, 0.75f), 2500f, 5f,
                new Vector3(-5f, 0f, -3.6999f), 0f, false, new Vector2(1.6f, 0.08f), 0.05f);

            // the room's reflections (paint, chrome, the floor): one realtime probe the size of the room, drawn once
            var probeGo = new GameObject("Room Reflections");
            probeGo.transform.SetParent(room, false);
            probeGo.transform.position = new Vector3(0f, 1.2f, 1.8f);
            probeGo.AddComponent<ReflectionProbe>();
            _probe = probeGo.GetComponent<HDAdditionalReflectionData>();
            if (_probe == null) _probe = probeGo.AddComponent<HDAdditionalReflectionData>();
            _probe.mode = ProbeSettings.Mode.Realtime;
            _probe.realtimeMode = ProbeSettings.RealtimeMode.OnDemand;
            var iv = _probe.influenceVolume;
            iv.shape = InfluenceShape.Box;
            iv.boxSize = new Vector3(14f, ROOM_H, 12.2f);
            iv.boxBlendDistancePositive = iv.boxBlendDistanceNegative = new Vector3(0.5f, 0.5f, 0.5f);
        }

        // ---------------------------------------------------------------------------------------------- the roller door
        /// white powder-coated slats on the wall's inside face, rolling up into a box hood; guide channels each side,
        /// an aluminium bottom bar with a rubber seal, the key switch on the wall
        void BuildDoor()
        {
            var door = new GameObject("Roller Door").transform;
            door.SetParent(_world, false);
            var white = GarageMesh.Lit("Door Powder Coat", new Color(0.9f, 0.9f, 0.88f), 0.55f);
            var alu = GarageMesh.Lit("Door Aluminium", new Color(0.64f, 0.65f, 0.67f), 0.65f, 1f);
            var black = GarageMesh.Lit("Door Seal", new Color(0.03f, 0.03f, 0.03f), 0.2f);
            float z = WALL_IN + 0.04f;
            _slats = new GameObject("Slats").transform;
            _slats.SetParent(door, false);
            int n = Mathf.CeilToInt(DOOR_H / SLAT);
            _slat = new Transform[n];
            for (int i = 0; i < n; i++)
            {
                _slat[i] = GarageMesh.Box(_slats, "Slat", new Vector3(DOOR_W + 0.08f, SLAT - 0.008f, 0.035f), Vector3.zero, white).transform;
                // a little domed face: a darker groove at each joint
                GarageMesh.Box(_slat[i], "Groove", new Vector3(DOOR_W + 0.08f, 0.008f, 0.03f), new Vector3(0f, -SLAT / 2f, 0f), black, 1f, false);
            }
            _doorBar = GarageMesh.Box(door, "Bottom Bar", new Vector3(DOOR_W + 0.08f, 0.05f, 0.05f), Vector3.zero, alu).transform;
            GarageMesh.Box(_doorBar, "Rubber Seal", new Vector3(DOOR_W + 0.06f, 0.02f, 0.04f), new Vector3(0f, -0.035f, 0f), black);
            GarageMesh.Box(door, "Hood", new Vector3(DOOR_W + 0.4f, 0.42f, 0.44f), new Vector3(0f, DOOR_H + 0.25f, WALL_IN + 0.22f), white);
            foreach (float s in new[] { -1f, 1f })
            {
                GarageMesh.Box(door, "Guide", new Vector3(0.07f, DOOR_H, 0.09f), new Vector3(s * (DOOR_W / 2f + 0.02f), DOOR_H / 2f, z), alu);
                GarageMesh.Box(door, "Hood End", new Vector3(0.02f, 0.46f, 0.46f), new Vector3(s * (DOOR_W / 2f + 0.21f), DOOR_H + 0.25f, WALL_IN + 0.22f), alu);
            }
            GarageMesh.Box(door, "Key Switch", new Vector3(0.09f, 0.14f, 0.05f), new Vector3(DOOR_W / 2f + 0.35f, 1.3f, WALL_IN + 0.025f), GarageMesh.Lit("Switch", new Color(0.85f, 0.85f, 0.82f), 0.4f));
            GarageMesh.Box(door, "Switch LED", new Vector3(0.012f, 0.012f, 0.01f), new Vector3(DOOR_W / 2f + 0.35f, 1.34f, WALL_IN + 0.052f), GarageMesh.Glow("LED", new Color(0.2f, 1f, 0.3f), 3000f), 1f, false);
            if (doorSound != null)
            {
                _doorAudio = new GameObject("Door Motor").AddComponent<AudioSource>();
                _doorAudio.transform.SetParent(door, false);
                _doorAudio.transform.position = new Vector3(0f, DOOR_H + 0.25f, WALL_IN + 0.22f);
                _doorAudio.clip = doorSound;
                _doorAudio.spatialBlend = 1f;
                _doorAudio.minDistance = 3f;
                _doorAudio.playOnAwake = false;
            }
        }

        /// the curtain rides up by how far it's open; slats above the door's top are in the hood (hidden)
        void PlaceSlats()
        {
            float bottom = _doorOpen * DOOR_H;
            float z = WALL_IN + 0.04f;
            for (int i = 0; i < _slat.Length; i++)
            {
                float y = bottom + (i + 0.5f) * SLAT;
                _slat[i].gameObject.SetActive(y - SLAT / 2f < DOOR_H - 0.005f);
                _slat[i].localPosition = new Vector3(0f, y, z);
            }
            _doorBar.localPosition = new Vector3(0f, Mathf.Min(bottom + 0.025f, DOOR_H + 0.02f), z);
        }

        void StepDoor(float dt)
        {
            if (_doorOpen >= 1f) return;
            _doorT += dt;
            if (_doorT < DOOR_DELAY) return;
            if (_doorAudio != null && !_doorAudio.isPlaying && !_doorClunk) _doorAudio.Play();
            float t = Mathf.Clamp01((_doorT - DOOR_DELAY) / DOOR_TIME);
            _doorOpen = t * t * (3f - 2f * t) * 0.15f + t * 0.85f;   // the motor's start-up, then steady
            if (t >= 1f)
            {
                _doorOpen = 1f;
                _doorOpenedOnce = true;
                _probeAgain = true;
                if (_doorAudio != null && doorSound.length > DOOR_CLUNK_AT) { _doorAudio.time = DOOR_CLUNK_AT; _doorClunk = true; }
            }
            PlaceSlats();
        }

        // ---------------------------------------------------------------------------------------------- the bike
        void BuildBike()
        {
            if (bikeModel == null) return;
            var bike = new GameObject("Bike");
            bike.transform.SetParent(_world, false);
            Instantiate(bikeModel, bike.transform).name = bikeModel.name;
            bike.AddComponent<BikeView>();   // (turns the Godot model round and dresses it in our HDRP materials)
            BikeLogos.Apply(bike.transform, BikeLogos.Default("RUNOUT", Color.white));   // tyre walls, rims, down tube
            // stand it on the floor: the lowest tyre point on y = 0, the bike's middle over the floor's origin
            var rs = bike.GetComponentsInChildren<Renderer>();
            if (rs.Length == 0) return;
            var b = rs[0].bounds;
            foreach (var r in rs) b.Encapsulate(r.bounds);
            bike.transform.position = new Vector3(-b.center.x, -b.min.y, -b.center.z);
        }

        // ---------------------------------------------------------------------------------------------- the camera
        void BuildCamera()
        {
            var go = new GameObject("Garage Camera");
            go.tag = "MainCamera";
            go.transform.SetParent(transform, false);
            _cam = go.AddComponent<Camera>();
            _cam.fieldOfView = SHOW_FOV;
            _cam.nearClipPlane = 0.05f;
            _cam.farClipPlane = 6000f;
            var hd = go.AddComponent<HDAdditionalCameraData>();
            hd.antialiasing = HDAdditionalCameraData.AntialiasingMode.TemporalAntialiasing;
            go.AddComponent<AudioListener>();
            PlaceCamera(0f);
        }

        void PlaceCamera(float dt)
        {
            float k = 1f - Mathf.Exp(-dt * 7f);
            if (dt <= 0f) k = 1f;
            _orbit = Mathf.Lerp(_orbit, _orbitT, k);
            _pitch = Mathf.Lerp(_pitch, _pitchT, k);
            _dist = Mathf.Lerp(_dist, _distT, k);
            float pr = _pitch * Mathf.Deg2Rad;
            Vector3 dir = new Vector3(Mathf.Sin(_orbit) * Mathf.Cos(pr), Mathf.Sin(pr), Mathf.Cos(_orbit) * Mathf.Cos(pr));
            // never out of the room: shorten the arm until the camera is inside the walls
            float d = _dist;
            for (int i = 0; i < 40; i++)
            {
                Vector3 p = SHOW_FOCUS + dir * d;
                if (p.x > ROOM_MIN.x && p.x < ROOM_MAX.x && p.y > ROOM_MIN.y && p.y < ROOM_MAX.y && p.z > ROOM_MIN.z && p.z < ROOM_MAX.z) break;
                d *= 0.95f;
            }
            Vector3 pos = SHOW_FOCUS + dir * d;
            // a faint handheld drift (Godot HANDHELD 0.2), still once left alone a moment
            _hand += dt * 0.6f;
            float hk = 0.2f * Mathf.Clamp01(1f - (_idle - 1f));
            Vector3 sway = new Vector3(Mathf.PerlinNoise(_hand, 0.3f) - 0.5f, Mathf.PerlinNoise(0.7f, _hand) - 0.5f, 0f) * 0.06f * hk;
            _cam.transform.position = pos + sway;
            _cam.transform.rotation = Quaternion.LookRotation(SHOW_FOCUS - pos, Vector3.up)
                * Quaternion.Euler((Mathf.PerlinNoise(_hand * 0.8f, 5f) - 0.5f) * 0.6f * hk, (Mathf.PerlinNoise(9f, _hand * 0.8f) - 0.5f) * 0.6f * hk, 0f);
        }

        void CameraInput(float dt)
        {
            var mouse = Mouse.current;
            var pad = Gamepad.current;
            bool moved = false;
            if (mouse != null)
            {
                Vector2 mp = mouse.position.ReadValue();
                if (mouse.leftButton.wasPressedThisFrame || mouse.rightButton.wasPressedThisFrame) _drag = !OverUi(mp);
                if (!mouse.leftButton.isPressed && !mouse.rightButton.isPressed) _drag = false;
                if (_drag)
                {
                    Vector2 d = mouse.delta.ReadValue();
                    _orbitT -= d.x * 0.006f;
                    _pitchT = Mathf.Clamp(_pitchT - d.y * 0.15f, -4f, 70f);
                    moved |= d.sqrMagnitude > 0f;
                }
                float w = mouse.scroll.ReadValue().y;
                if (Mathf.Abs(w) > 0.01f && !OverUi(mp)) { _distT = Mathf.Clamp(_distT * Mathf.Pow(0.9f, Mathf.Sign(w)), 1.4f, 9f); moved = true; }
            }
            if (pad != null)
            {
                Vector2 rs = pad.rightStick.ReadValue();
                if (rs.sqrMagnitude > 0.04f)
                {
                    _orbitT -= rs.x * dt * 1.6f;
                    _pitchT = Mathf.Clamp(_pitchT - rs.y * dt * 40f, -4f, 70f);
                    moved = true;
                }
                float z = pad.rightTrigger.ReadValue() - pad.leftTrigger.ReadValue();
                if (Mathf.Abs(z) > 0.1f) { _distT = Mathf.Clamp(_distT * Mathf.Exp(-z * dt * 1.2f), 1.4f, 9f); moved = true; }
                if (pad.rightStickButton.wasPressedThisFrame) ResetView();
            }
            var kb = Keyboard.current;
            if (kb != null && kb.homeKey.wasPressedThisFrame) ResetView();
            _idle = moved ? 0f : _idle + dt;
        }

        void ResetView() { _orbitT = SHOW_ORBIT; _pitchT = SHOW_PITCH; _distT = SHOW_DIST; }

        bool OverUi(Vector2 screen)
        {
            if (root?.panel == null) return false;
            Vector2 p = RuntimePanelUtils.ScreenToPanel(root.panel, new Vector2(screen.x, Screen.height - screen.y));
            var e = root.panel.Pick(p);
            return e != null && e != root;
        }

        // ---------------------------------------------------------------------------------------------- the showroom UI
        void BuildUi()
        {
            root.pickingMode = PickingMode.Ignore;
            var top = new VisualElement();
            top.pickingMode = PickingMode.Ignore;
            top.style.position = Position.Absolute;
            top.style.left = 90; top.style.top = 70;
            root.Add(top);
            var t = Text(top, "GARAGE", display, 120, INK);
            t.style.letterSpacing = 4;
            t.style.marginBottom = -10;
            Text(top, "RUNOUT DH", black, 34, HOT).style.letterSpacing = 6;
            Text(top, "★★★☆☆   ALL-ROUND   ·   DOWNHILL", bold, 22, DIM).style.marginTop = 6;
            foreach (var l in top.Query<Label>().ToList()) l.pickingMode = PickingMode.Ignore;

            var col = new VisualElement();
            col.style.position = Position.Absolute;
            col.style.left = 90; col.style.bottom = 120;
            col.style.width = 420;
            col.style.backgroundColor = new Color(0.063f, 0.071f, 0.086f, 0.72f);
            col.style.paddingTop = col.style.paddingBottom = 10;
            root.Add(col);
            NewPage(col);
            Button("RIDE", Ride);
            Button("BACK", Back);
            Refresh();
            _hint = Text(root, "↑ ↓  CHOOSE     ENTER / A  SELECT     DRAG / RIGHT STICK  LOOK ROUND     WHEEL / TRIGGERS  ZOOM     ESC / B  BACK", bold, 18, INK);
            _hint.style.position = Position.Absolute;
            _hint.style.left = 90; _hint.style.bottom = 60;
            _hint.style.unityTextOutlineWidth = 0f;
            _hint.style.opacity = 0.8f;
            _hint.pickingMode = PickingMode.Ignore;
        }

        void Ride()
        {
            RideSetup.has = true;
            SceneManager.LoadScene(rideScene);
        }

        void Back() => SceneManager.LoadScene(menuScene);

        void Update()
        {
            float dt = Mathf.Min(Time.unscaledDeltaTime, 0.1f);
            StepDoor(dt);
            // the room's reflections: drawn a moment in, and again once the door is open (the daylight in them)
            _probeT += dt;
            if (_probe != null && (_probeT >= 0.5f && _probeT - dt < 0.5f || _probeAgain)) { _probe.RequestRenderNextUpdate(); _probeAgain = false; }
            CameraInput(dt);
            PlaceCamera(dt);
            if (doc == null) return;
            if (BackPressed()) { Back(); return; }
            Navigate();
        }

#if UNITY_EDITOR
        void OnValidate()
        {
            T Load<T>(T cur, string path) where T : Object => cur != null ? cur : UnityEditor.AssetDatabase.LoadAssetAtPath<T>(path);
            bikeModel = Load(bikeModel, "Assets/Runout/Art/Models/Bikes/dh.glb");
            brickColor = Load(brickColor, "Assets/Runout/Art/Textures/broken_brick_wall/broken_brick_wall_diff_2k.jpg");
            brickNormal = Load(brickNormal, "Assets/Runout/Art/Textures/broken_brick_wall/broken_brick_wall_nor_gl_2k.jpg");
            floorColor = Load(floorColor, "Assets/Runout/Art/Textures/painted_concrete_02/painted_concrete_02_diff_2k.jpg");
            floorNormal = Load(floorNormal, "Assets/Runout/Art/Textures/painted_concrete_02/painted_concrete_02_nor_gl_2k.jpg");
            groundGrass = Load(groundGrass, "Assets/Runout/Art/Megascans/Grass/Grass.terrainlayer");
            groundGravel = Load(groundGravel, "Assets/Runout/Art/Megascans/Gravel/Gravel.terrainlayer");
            groundRock = Load(groundRock, "Assets/Runout/Art/Megascans/Rock/Rock.terrainlayer");
            sky = Load(sky, "Assets/Runout/Art/HDRI/kloofendal_43d_clear_puresky_4k.hdr");
            doorSound = Load(doorSound, "Assets/Runout/Art/Audio/garage_door_open.mp3");
        }
#endif
    }
}
