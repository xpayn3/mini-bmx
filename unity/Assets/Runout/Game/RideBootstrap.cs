using System.Collections.Generic;
using Runout.Config;
using Runout.Sim;
using UnityEngine;

namespace Runout.Game
{
    /// Builds a ride in a scene: BikeSim (Assets/Runout/Sim, the ride physics as Godot rode it) on this scene's
    /// ground, plugged into the SimHost. The DH's numbers until bikes / the garage are ported: geometry = dh.glb's
    /// extras (as godot/tools/slope_stress.gd uses them), the stock cassette, the stock suspension setup.
    [RequireComponent(typeof(SimHost))]
    public sealed class RideBootstrap : MonoBehaviour
    {
        public Terrain ground;
        [Tooltip("the bike model's extras (Art/Models/Bikes/<bike>.extras.txt, from unity/Tools/glb_extras.py)")]
        public TextAsset bikeExtras;
        [Tooltip("the ride setup as Godot rides it (Config/Rides/<bike>.ride.txt, from godot/tools/port_trace.tscn ride_out=)")]
        public TextAsset rideConfig;
        [Tooltip("the rider: any Humanoid model (Art/Characters, imported as Humanoid by CharacterImport)")]
        public GameObject riderModel;
        [Tooltip("its colour texture, for HDRP materials when the model's own are for another pipeline")]
        public Texture2D riderAlbedo;
        [Tooltip("the rider's style as Godot rides this bike (Config/Rides/<bike>.pose.txt, from rider.cfg [pose_dh])")]
        public TextAsset riderStyle;
        [Tooltip("the rider's helmet (Art/Models/Helmets: helmet_tld, helmet_6d_black, helmet_6d_silver), on the Head bone")]
        public GameObject helmetModel;
        [Tooltip("RUNOUT / GRIPWELL lettering on the ride bike (as the garage's): tyre walls, rims, down tube")]
        public bool logos = true;
        [Tooltip("the rider's trousers (RiderPants): fabric scan + its normal map, dyed")] public Texture pantsFabric;
        public Texture pantsNormal;
        public Color pantsColour = new Color(0.17f, 0.18f, 0.2f);
        public bool pants = false;   // (the generated shorts: off, waiting for the Marvelous Designer cloth)
        public bool belt = true;
        public Vector3 spawn = new Vector3(0f, 0f, 0f);
        [Tooltip("degrees: 0 = along +x (the sim's heading)")] public float heading = 0f;

        public BikeSim Sim { get; private set; }
        public Tune Tune { get; private set; }

        void Start()
        {
#if UNITY_EDITOR
            OnValidate();   // (the extras / ride files, if the scene was saved before they existed)
#endif
            // the test playground when the scene has one (its course is the ground), else the scene's terrain
            var playground = FindFirstObjectByType<PlaygroundWorld>();
            _pg = playground;
            if (playground != null && playground.Course == null) playground.Rebuild();
            // the procedural world (our field, Unity Terrain tiles) when the scene has a streamer
            var world = FindFirstObjectByType<WorldStreamer>();
            if (world != null) world.Load();
            IGround g = world != null ? world.Ground
                : playground != null ? playground.Ground : new TerrainGround(ground != null ? ground : Terrain.activeTerrain);
            var host = new RideHost(g);
            _host = host;
            _world = world;
            // the ride as Godot rides the DH (Config/Rides/dh.ride.txt, from godot/tools/port_trace.tscn ride_out=): the
            // effective Tune values (the player's sliders x the bike's multipliers) and the bike config. None: Tune defaults
            var ride = BikeExtras.Parse(rideConfig != null ? rideConfig.text : "");
            Tune = new Tune();
            if (!TuneStore.Load(Tune, ride))
            {
                // an older ride file (effective values only): ride exactly those, no live tuning of the parts
                var tv = new Dictionary<string, double>();
                foreach (var row in TuneDefs.Rows) if (ride.has("tune." + row.key)) tv[row.key] = ride.f("tune." + row.key);
                foreach (var k in Tune.FOLLOW.Keys) if (ride.has("tune." + k)) tv[k] = ride.f("tune." + k);
                if (tv.Count > 0) Tune.set_effective(tv);
            }
            Sim = new BikeSim(host);
            host.sim = Sim;
            Sim.T = Tune.fill(new RideParams());
            Tune.changed += () => Tune.fill(Sim.T);   // a slider moved: the ride reads the new values from the next tick
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            gameObject.AddComponent<TunePanel>().Init(Tune, ride);   // P: the ride-feel sliders (dev only)
#endif

            // the bike model + its numbers (the glb's extras) -> the drawn rig, and the same geometry for the physics
            var sh = GetComponent<SimHost>();
            if (sh.input != null) sh.input.sim = Sim;   // the controls are shaped by the ride's state (in the air, at a lip)
            BikeExtras bx = BikeExtras.Parse(bikeExtras != null ? bikeExtras.text : "");
            BikeRig rig = null;
            Transform bikeObj = sh.bikeView != null ? sh.bikeView.transform : null;
            Transform model = bikeObj != null ? BikeRig.Find(bikeObj, bx.root) : null;
            if (model != null && bikeExtras != null)
            {
                rig = new BikeRig(model, bx);
                if (rig.susp != null) host.drawnSusp = new SuspAdapter(rig.susp);
            }
            // the same lettering as the garage's bike (tyre walls, rims, down tube), put on while the bike is still in
            // its rest pose: the projectors are children of the wheels / frame, so they ride along from here
            if (bikeObj != null && logos) BikeLogos.Apply(bikeObj, BikeLogos.Default("RUNOUT", Color.white), bake: true);
            var extras = new GdDict();
            extras["wheelbase"] = bx.f("wheelbase", 1.2557); extras["wheelRadius"] = bx.f("wheelRadius", 0.374);
            extras["wheelRadiusRear"] = bx.f("wheelRadiusRear", 0.355); extras["bbToRearAxle"] = bx.f("bbToRearAxle", 0.4423);
            var mods = new GdDict();
            var cogs = new List<double>();
            if (ride.has("cogs")) foreach (var c in ride.list("cogs")) cogs.Add(c);
            else cogs.AddRange(new double[] { 11, 12, 14, 16, 18, 21, 24 });
            mods.set("cogs", cogs);
            mods["ring_k"] = ride.f("ring_k", 1.0); mods["land"] = ride.f("mods_land", 1.0);
            if (ride.has("susp.f.travel"))
            {
                var su = new SusSetup { empty = false };
                int i = 0;
                foreach (var e in new[] { "f", "r" })
                    foreach (var k in new[] { "travel", "sag", "prog", "zc", "zr", "hs", "fric", "bump" }) su.u[i++] = ride.f("susp." + e + "." + k);
                su.u[16] = ride.f("susp.psi_f", 23.0); su.u[17] = ride.f("susp.psi_r", 26.0);
                mods.set("susp", su);
            }
            else mods.set("susp", SuspSetup.resolve(null, SuspSetup.DEFAULT_SHOCK, "air", null).to_sim());
            var cfg = new GdDict();
            cfg["land"] = ride.f("land", 1.0); cfg.set("geared", ride.f("geared", 1.0) != 0.0); cfg.set("mods", mods);
            Sim.setup(extras, cfg);
            if (world != null)
            {
                var s = world.Spawn();   // on the trail, facing down it (sim coordinates)
                Sim.reset_at(s.x, s.z, s.heading);
            }
            else if (playground != null)
            {
                V3 s = playground.Spawn();   // (x, heading, z) in sim coordinates
                Sim.reset_at(s.x, s.z, s.y);
                Sim.body_mode = playground.bodyPhysics;   // the 3D rigid-body ride (BikeSim.Body.cs)
            }
            else Sim.reset_at(spawn.x, -spawn.z, heading * Mathf.Deg2Rad);
            sh.Attach(new BikeSimStep(Sim, host));
            if (rig != null)
            {
                var draw = bikeObj.gameObject.AddComponent<BikeDraw>();
                draw.Init(Sim, g, rig, sh.Stepper);
                sh.drawer = draw;
                // the crash: our crashed-bike body (and the ragdoll, hooked by the rider below)
                var crashView = new CrashView(Sim, rig, g);
                host.crash = crashView;
                draw.crash = crashView;
                // the rider: a Humanoid model posed by our solver (RiderView)
                if (riderModel != null)
                {
                    var go = Instantiate(riderModel);
                    go.name = "Rider";
                    RiderView.HdrpMaterials(go, riderAlbedo);
                    var anim = go.GetComponentInChildren<Animator>();
                    if (anim == null) anim = go.AddComponent<Animator>();
                    anim.runtimeAnimatorController = null;   // (no clips: our pose drives the bones)
                    anim.applyRootMotion = false;
                    if (helmetModel != null)   // (before RiderView: mounted on the rest pose)
                    {
                        var hm = go.AddComponent<RiderHelmet>();
                        hm.model = helmetModel;
                        hm.Mount(anim);
                    }
                    if (pants)   // (on the rest pose too: grown out of the body's own lower half)
                    {
                        var pt = go.AddComponent<RiderPants>();
                        pt.fabric = pantsFabric; pt.normal = pantsNormal; pt.colour = pantsColour;
                        pt.Build(anim);   // (shorts by default: RiderPants.shorts)
                    }
                    if (belt)   // belt + carabiner + a bike pass on a ball chain that flaps in the air
                        go.AddComponent<RiderBelt>().Build(anim);
                    var rv = bikeObj.gameObject.AddComponent<RiderView>();
                    rv.styleText = riderStyle != null ? riderStyle.text : null;
                    rv.Init(Sim, rig, anim);
                    draw.rider = rv;
                    rv.HookCrash(host, crashView);
                }
            }
            else Debug.LogWarning("RideBootstrap: no bike extras / model found: the bike is drawn as one rigid piece");
            // the trail's marking: riding into the tape catches it (it stretches over the front and snaps), stakes get knocked
            // over, fences smashed (MarkingPlay; the hits come from the physics' own collider tests through IRideHost.smash)
            if (world != null)
            {
                var mp = world.GetComponent<MarkingPlay>() ?? world.gameObject.AddComponent<MarkingPlay>();
                mp.world = world;
                mp.flash = host.flash;
                host.onSmash = mp.Smash;
                var sim = Sim;
                var rg = rig;
                mp.pushAt = () =>
                {
                    if (sim.crash_on || rg == null || rg.wheel_f == null) return null;
                    float hd = (float)sim.heading;
                    var axisU = rg.steer_n != null && rg.steer_n.parent != null ? rg.steer_n.parent.TransformDirection(GodotSpace.M(rg.steer_axis)) : Vector3.up;
                    return new MarkingPlay.Front
                    {
                        axle = GodotSpace.PInv(rg.wheel_f.position), fwd = new Vector3(Mathf.Cos(hd), 0f, -Mathf.Sin(hd)),
                        axis = GodotSpace.W(axisU).normalized, r = rg.wheel_rf
                    };
                };
            }
            // dust (a real 3D smoke sim on the GPU), grit + clods off the tyres (Game/Fx/RideDust)
            var rd = gameObject.GetComponent<RideDust>() ?? gameObject.AddComponent<RideDust>();
            rd.Init(Sim, g, world, sh.drawer, Tune);
            host.dust = rd;
            // water + dust on the camera lens (Game/Fx/LensFx, an HDRP custom pass after post-processing; the Trail view only)
            host.lens = gameObject.GetComponent<LensFx>() ?? gameObject.AddComponent<LensFx>();
            // the sun's lens flare: HDRP Lens Flare (SRP) on the sun + Screen Space Lens Flare (Game/Fx/SunFlare)
            if (gameObject.GetComponent<SunFlare>() == null) gameObject.AddComponent<SunFlare>();
            // the ride's procedural sound (Runout.Audio's synths)
            var ra = gameObject.GetComponent<RideAudio>() ?? gameObject.AddComponent<RideAudio>();
            ra.sim = Sim;
            ra.world = world;
            host.audio = ra;
            // gears (Q / E, LB / RB), the drawn chain, the rider's heart rate + a stand-in readout
            gameObject.AddComponent<RideGears>().Init(Sim, rig, sh.drawer != null ? sh.drawer.rider : null, sh.input);
            // the manual / nose-manual balance bar (Godot's BalanceMeter)
            gameObject.AddComponent<BalanceBar>().sim = Sim;
            // the springs' charge + when to push up (BikeSim spring_ready / spring_cue)
            gameObject.AddComponent<SpringBar>().sim = Sim;
        }

        /// bail (Godot: the bail key held BAIL_HOLD_MS = a crash on purpose): hold F / pad B
        float _bailHeld;
        const float BAIL_HOLD = 0.35f;
        RideHost _host;
        PlaygroundWorld _pg;
        WorldStreamer _world;
        // where the bike last was while riding (sim x, z): after a crash the reset goes back to the trail from where
        // the rider FELL, not from where the tumbling bike / ragdoll ended up
        double _rideX, _rideZ;
        bool _bHeld;   // pad B went down this hold (a tap = reset, held past BAIL_HOLD = bail)
        bool _wasPaused;
        void Update()
        {
            if (Sim == null) return;
            if (ReplayMode.Busy) { _bHeld = false; _bailHeld = -999f; return; }   // (the replay has the keys)
            var kb = UnityEngine.InputSystem.Keyboard.current;
            if (UiPointer.typing) kb = null;   // (typing in the tuning panel)
            var gp = UnityEngine.InputSystem.Gamepad.current;
            if (!Sim.crash_on) { _rideX = Sim.x; _rideZ = Sim.z; }
            // pad B: a tap = reset, held = bail. Keys: R = reset, F held = bail.
            bool bDown = gp != null && gp.buttonEast.isPressed;
            bool bTap = false;
            // (a press while paused is the pause menu's "back", never a reset / bail when it's let go)
            // (last frame's state: the pause menu may already have closed itself this frame)
            bool paused = _wasPaused || Time.timeScale <= 0f;
            _wasPaused = Time.timeScale <= 0f;
            if (gp != null && gp.buttonEast.wasPressedThisFrame) { _bHeld = !paused; if (paused) _bailHeld = -999f; }
            if (gp != null && gp.buttonEast.wasReleasedThisFrame)
            {
                if (_bHeld && _bailHeld >= 0f && _bailHeld < BAIL_HOLD) bTap = true;
                _bHeld = false;
            }
            // reset: R / pad B tap / pad View = back on the bike on the trail, at the point nearest where we fell (or
            // where we are, riding); Backspace = back to the start
            bool here = (kb != null && kb.rKey.wasPressedThisFrame) || bTap || (gp != null && gp.selectButton.wasPressedThisFrame);
            bool start = kb != null && kb.backspaceKey.wasPressedThisFrame;
            if (here || start)
            {
                if (Sim.crash_on && _host != null) _host.begin_getup();   // (ends the crashed bike + ragdoll first)
                if (start && _pg != null) { V3 s = _pg.Spawn(); Sim.reset_at(s.x, s.z, s.y); }
                else if (start && _world != null) { var s = _world.Spawn(); Sim.reset_at(s.x, s.z, s.heading); }
                else if (_world != null) { var s = _world.TrailNear(_rideX, _rideZ); Sim.reset_at(s.x, s.z, s.heading); }
                else Sim.reset_at(_rideX, _rideZ, Sim.heading);   // (playground: no trail, back where we fell)
                _rideX = Sim.x; _rideZ = Sim.z;
                _host?.lens?.Wipe();
                _bailHeld = 0f;
                return;
            }
            bool down = (kb != null && kb.fKey.isPressed) || bDown;
            _bailHeld = down ? (_bailHeld < 0f ? _bailHeld : _bailHeld + Time.unscaledDeltaTime) : 0f;
            if (_bailHeld >= BAIL_HOLD && !Sim.crash_on && Sim.crash_pending == "")
            {
                Sim.crash_pending = "BAIL!";
                _bailHeld = -999f;   // (once per hold)
            }
        }

#if UNITY_EDITOR
        void OnValidate()
        {
            if (bikeExtras == null)
                bikeExtras = UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/Runout/Art/Models/Bikes/dh.extras.txt");
            if (rideConfig == null)
                rideConfig = UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/Runout/Config/Rides/dh.ride.txt");
            if (riderModel == null)
                riderModel = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Runout/Art/Characters/UnityDefaultMale/DefaultMale.fbx");
            if (riderAlbedo == null || riderAlbedo.name == "DefaultMale_Albedo")   // (the lighter kit replaces the near-black one)
                riderAlbedo = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>("Assets/Runout/Art/Characters/UnityDefaultMale/DefaultMale_Albedo_Light.png");
            if (helmetModel == null)
                helmetModel = UnityEditor.AssetDatabase.LoadAssetAtPath<GameObject>("Assets/Runout/Art/Models/Helmets/helmet_tld.glb");
            if (pantsFabric == null)
                pantsFabric = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture>("Assets/Runout/Art/Textures/denim_fabric_06/denim_fabric_06_grey_2k.jpg");
            if (pantsNormal == null)
                pantsNormal = UnityEditor.AssetDatabase.LoadAssetAtPath<Texture>("Assets/Runout/Art/Textures/denim_fabric_06/denim_fabric_06_nor_gl_2k.jpg");
            if (riderStyle == null)
                riderStyle = UnityEditor.AssetDatabase.LoadAssetAtPath<TextAsset>("Assets/Runout/Config/Rides/dh.pose.txt");
        }
#endif
    }
}
