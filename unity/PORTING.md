# Runout: Godot -> Unity port

State as of **2026-11-28**. Unity project = `unity/` (this folder). Working checkout: **`D:\Runout`** (a git worktree of
this repo on branch `unity`; open `D:\Runout\unity` in Unity Hub). The main checkout on C: keeps the Godot work. The Godot game in `godot/` stays the reference and
keeps running; port from it. `godot/HANDOFF.md` describes how every system works.

## The rules (user, 2026-11-28)
- **The soul is ours.** Bike physics, rider body, pose solver, ragdoll, crashed bike, terrain field: our own C#. Not PhysX
  vehicles, WheelColliders, Unity ragdoll joints or a bought controller. Unity's suspension (WheelCollider) is a car
  spring + damper: ours (air / coil, progression, spacers, LS / HS damping, bump stop, tyre pressure, anti-squat, dive,
  bob) is better, and its rate is ours (120 Hz steps x `suspSubsteps`, 4 = 480 Hz; 4 / 8 / 16 ride the same in Godot).
- **The ride physics is Unity's own** (2026-11-28, user: "Unity is the game now; Godot only for testing that our driving
  matches"): `Assets/Runout/Sim/` (engine-free C#, `namespace Runout.Sim`, assembly `Runout.Sim`), copied from `godot/sim`,
  which is no longer loaded or kept in sync. Fix the physics here. Godot is only the reference: `SimTests` rides it against
  the Godot reference traces (`SimTests/ref`) to show the Unity riding still matches; after a deliberate physics change
  those traces stop matching (expected: note it). Nothing in `Sim/` references Unity (`noEngineReferences`); keep it C# 9.
- **Unity tech where it helps and is better**: skeletons (Humanoid avatar), animation, rendering, input, cameras,
  editor tooling. Our code drives them; they never decide how the bike rides. **Don't change the ride feel while
  porting**: port as it is, tune later.
- **The rider is a Unity Humanoid** (Mecanim avatar, standard bone map), so any Humanoid character model, Mixamo clip
  or Unity animation tool plugs in. Our rider code outputs targets / bone rotations for that skeleton.

## Layout
| Path | What |
|---|---|
| `Assets/Runout/Sim/` | **The ride physics** (`BikeSim`, contracts `IGround` / `IRideHost` / `RideInput` / `RideParams` / `SusSetup`, Godot-exact maths / RNG / noise). Unity's own (ported from `godot/sim`). |
| `Assets/Runout/Config/` | **Runout.Config** (engine-free): `Tune` (the 290 ride values from `TuneDefs.g.cs`, generated from `godot/scripts/core/tune.gd` by `Tools/gen_tune_defs.py`; player value x bike multiplier x Feel macros + followers -> `RideParams`), `SuspSetup` (fork / shock parts + clicks -> `SusSetup`), `FixedStepper` (120 Hz + interpolation). |
| `Assets/Runout/Game/` | **Runout.Game**: Unity adapters. `SimHost` (steps the ride on its own clock, draws interpolated), `BikeSimStep`, `RideHost` (IRideHost), `TerrainGround` (IGround over a Unity Terrain, test scenes only), `InputReader` (Input System -> RideInput), `BikeView` (axis bridge), `RideBootstrap` (builds the DH ride), `ChaseCamera` (the ride cameras: Trail, Chase, Close, Side, Drone, Helmet; C / pad Y cycles; mouse right drag / D-pad orbit + tilt, wheel zoom, each view keeps its angle (PlayerPrefs `runout.cam.*`), L3 / middle mouse / Home resets it, V = ease back after a drag). |
| `Assets/Runout/Editor/` | `ProjectBootstrap` (menu Runout > Bootstrap Project, re-runnable): HDRP, linear colour, Input System, 120 Hz fixed step, the Ride scene wired. |
| `Assets/Runout/Levels/` | **Runout.Levels** (engine-free): the test playground course + JumpDesign (ported from Godot, checked by SimTests), PlacedFeature (lane features placed anywhere). |
| `Assets/Runout/Game/Playground/` | PlaygroundWorld (course -> IGround + meshes, live in the editor), PlaygroundFeature (a placeable feature); Inspector: Ride from here. Scene `Scenes/Playground.unity`. |
| `Assets/Runout/Tests/PlayMode/` | play-mode tests (Unity Test Framework): the Ride scene rides under our physics. |
| `Assets/Runout/Art/` | assets copied from `godot/assets`. `Art/Plants` + beech leaf cards are licensed scans: gitignored, copied from the main checkout. |
| `SimTests/` | dotnet console project: builds `Assets/Runout/Sim` + Config with C# 9 and runs the checks, incl. **the Godot reference traces** (`SimTests/ref`, written by `godot/tools/port_trace.tscn`: 14 scripted runs; all match step for step). `dotnet run --project unity/SimTests`, exit code = failures. |

## Axis bridge
The sim keeps the Godot convention: right-handed, y up, forward = (cos h, 0, -sin h), + pitch nose up, + lean / steer
left. Unity: `BikeView.ToUnity(x, y, z) = (x, y, -z)`; yaw and steer change sign, pitch and lean don't. Only adapters
convert.

## Godot tools -> Unity editor
| Godot | Unity |
|---|---|
| Tuning card (P / K / L) | Ride tab done: **P** in a ride = `Game/TunePanel.cs` (UI Toolkit overlay, editor + development builds only): every `TuneDefs` slider by group + search, live (`Tune.changed` refills `Sim.T`), orange = changed, "rides x" = after the bike's multipliers. Sliders saved by `TuneStore` in `<persistentDataPath>/tune.txt` (beats the ride file's); buttons load Godot's `%APPDATA%\Mini BMX\tune.cfg` or the ride file's. The ride file now carries `base.*` (Godot's sliders) + `mult.*` (bike multipliers) beside `tune.*`; `SimTests` `TUNE_CHECK=1` = rebuilt from them they equal Godot's `tune.*` exactly. Test `TunePanelTests` (screenshot `Logs/tune_panel.png`). Group **Corners: rider** (2026-11-29): the drawn body in turns, live (`RiderPose.TUNED` -> style): stick-side hip / chest slide, hips' max side slide, hip / chest lean-follow springs, slow / fast corner speeds + turn pivots, slow stand-tall, deep-lean crouch, shoulder / hip turn + its cap, arm reach, outside elbow; the body's SHARE of the bike's lean is the sim's (group Lean: slowBody, bodyLean, cornerBody; Ground: bankBody). Rider / Look tabs not ported |
| Pose Lab, pose morph keys, Anim Studio | No custom app: additive clips on the Humanoid in Unity's **Animation window** / Animator / Timeline; our code sets each clip's time (the jump phase 0..1) and weight (its trigger) |
| Level builder plugin | Native scene editing: **Splines** for trails, our jump / drop / rock pieces as components with gizmos, bake / checks as menu items |
| Land Lab | Editor window with the land knobs + Scene-view preview |
| Controls / rebinding | Input System action asset + in-game rebinding |
| Ride diagnostics graphs, playground test rider, physics checks | Ours (they read the sim): editor window + dev-only overlay (`Runout.Dev`, out of release builds) |
| F10 frame profiler | Unity Profiler |

## Unity tech map
HDRP (physical sky + sun, volumetric fog, SSR, contact shadows, decals) · Humanoid + Mecanim + **Animation Rigging**
(IK fed our targets) · Input System · Cinemachine 3 (camera brain; our TrailView logic decides the framing) · Burst +
Jobs (chunk builds; the height field stays exact C#) · VFX Graph (particles; the smoke sim stays our compute) · Shader
Graph / HLSL · glTFast (`.glb`) · Splines · Timeline · Test Framework · Steamworks.NET.

## Port order
1. ~~Bike physics~~: **done** (`Assets/Runout/Sim`, Unity's own copy). Still to bring into Unity: the crashed-bike body (`CrashBikeCs`) and
   ragdoll (`RagdollRbCs`) behind `IRideHost.crash_body_step` (step 5), the drawn suspension (`ISusp`, step 3).
2. **Terrain field**: `TerrainFieldCs.cs` + trail course -> engine-free C# (like `Assets/Runout/Sim`), implementing
   `IGround`; chunk meshing as Burst jobs in Unity.
3. **Ride scene**: the bike model (dh.glb) + BikeRig (wheels, fork, linkage, fit to ground), `ISusp`, the trail camera, HUD.
4. **Rider**: Humanoid rig + Animation Rigging fed by the ported pose solver (`rider.gd`).
5. **Ragdoll + crash bike** (already C# in Godot: make them engine-free, like `Assets/Runout/Sim`). Hybrid (user,
   2026-11-28): our solver + behaviours (tuck, brace, pain, windmill, holds) and our crashed-bike body stay ours;
   Unity does the Humanoid skeleton (driven from the ragdoll like the riding pose), collision against the scene's
   colliders (physics queries), and getting up (Mecanim clips blended out of the ragdoll pose). Not PhysX joints.
   **Rider, Unity-style (2026-11-28)**: our solver gives points + frames only (pelvis, spine, head, grips, shoes, where
   elbows / knees point); each Humanoid bone is turned from the model's own rest axes, arms / legs are two-bone IK on its
   own bones, fingers are Humanoid muscles (ours decides grip / lever / squeeze), joints held in the human range. No
   Godot bone conversion (it twisted shoulders / hands on a different skeleton).
6. **Look**: ground / grass / trees / water, mud / dust / blood, smoke sim, ruts / prints.
7. **Game shell**: menus, garage, shop, replay, photo mode, ghost, sound (our C# synths via `OnAudioFilterRead`), Steam, saves.
8. **Dev tools** in `Runout.Dev`, excluded from release builds.

## Status
- [x] Unity 6000.3.10f1 (6.3 LTS) + HDRP, installed via Unity Hub 4 (C:\Program Files\Unity\Hub\Editor).
- [x] Project, assemblies, packages (pruned), bootstrap, Ride scene; assets copied.
- [x] Ride physics = `Assets/Runout/Sim` (Unity's own since 2026-11-28, was the `godot/sim` package); SimTests: all 14 Godot reference runs match.
- [x] Play mode: the Ride scene rides under our physics (test `RideTests.PedallingMovesTheBike`).
- [x] Test playground: `Scenes/Playground.unity` (reference lanes + bowls from Runout.Levels, exact vs Godot) and
      **PlaygroundFeature**: place any lane feature in the scene, set its numbers, press Play / Ride from here.
- [x] Gears, chain, effort (`Game/RideGears.cs`, `Game/Bike/BikeChain.cs`, `Game/Rider/RiderEffort.cs`): Q / E, LB / RB
      shift into `BikeSim.shift` (the sim's cassette, real drive ratio, spin-out, chain skip under load; shifter
      recordings play). **Drivetrain = the bike HDA's derailleur / chain solve, ported** (`Game/Bike/RearDerailleur.cs`,
      engine-free): the SRAM Force eTap AXS model from the HDA (`tools/export_rd_sram.py` -> `Art/Models/Bikes/rd_sram.glb`
      + `rd_sram.extras.txt`: 6 rigid parts + the kinematics the HDA measured), B-tension set once on the biggest cog,
      slant parallelogram to each cog plane, cage on the top pulley's axle solved to close a FIXED chain (big-big + 2
      links), sprung cage + clutch + the runs as strings (bow, chainstay slap), chain climbs onto a new cog only as it
      travels. Checked against a Houdini cook: B-tension 0.5749 rad, 108 links, cage 252.03 / 270.33 / 296.02 deg in
      gears 1 / 4 / 7 (C# 252.03 / 270.32 / 296.02). Any ring / cassette is solved (modular), but this mech can't
      reach big cogs (gap < 0 from ~32T, as the real road Force AXS): `BikeChain.Problem` says so. So the Unity DH rides
      the cassette drawn on its wheel (`dh.ride.txt` cogs 10-24 7-speed, was 9-50). dh.glb's frozen chain (swingarm)
      and frozen derailleur (seatstay) are cut out at load. F7 = close-up camera on the drivetrain. Robust: the
      dynamics' step follows the stiffest spring (cage vs chain, the runs at their highest tension, the chainstay),
      a frame over 1/30 s just loses the time, nothing non-finite is ever drawn (falls back to the last good pose);
      stress test 20k frames with 0.3 s hitches / 400 m/s2 hits / NaN inputs: 0 bad. Light: ~14 us a frame (solve
      3, dynamics 8, path 3), no dynamics at the far LOD (the swept band, as Godot), the mech decimated to 7k
      triangles (RD_REDUCE_PCT). Heart rate / power /
      cadence = hud.gd's model, fed to the pose (breathing, fatigue). Stand-in OnGUI readout until the HUD is ported.
      Not done: a long-cage (Eagle-class) mech for 10-52+ cassettes (the HDA's "built" rd_type 0 is the way), a
      procedural cassette per build (the wheel's is fixed), the ring mesh for other chainrings, the physics changing
      gear before the chain has climbed (it switches at once), shift clips + the mech load only in the editor.
- [x] **Air float** (2026-11-29, from Shuttle Bums' reels frame by frame: the bike swings 60-120 deg through a flight under a
      rider who stays upright and compact). Sim (`BikeSim`, air block): hands off the bike no longer holds its take-off attitude
      for `airAimDelay` and then snaps to the landing: it turns all through the flight by how far along the predicted flight it is
      (`airFloat` 1, 0 = old), the nose let up `AIR_FLOAT_PULL` off the lip first, the bike-vs-body spring stiffer
      (`AIR_FLOAT_K` 34) and a little underdamped (`AIR_FLOAT_ZETA` 0.6, dead-beat again for the landing); `airTilt` 0.45 -> 0.9
      rad (the old cap kept the bike from ever reaching the landing slope; TuneDefs.g.cs is hand-edited now). Pose (`RiderPose`):
      in the air the torso holds `FLOAT_TORSO` 0.42 rad forward of upright IN THE WORLD whatever the bike does (it folded ~65 deg
      over the bars once the pop's stand-tall wore off), the body levels 0.8 of the bike's pitch both ways, the tuck drops the hips
      0.24 m with the chest up, arms may reach 0.95 of their length. Matched to the slow-motion side view in
      `GameResearch/jump/...hLL72gTTkqI...` (13:52-14:05, neutral + pop): torso in the world = 30 deg - 0.7 x the bike's pitch
      (upright behind a +45 deg bike off the lip, ~30 deg at the peak, ~50 deg pushing it down for the landing), never hung back
      past -5 deg; the body levels about the feet (hips over the pedals); the tuck waits until the bike comes round from
      steep (0.25 .. 0.7 rad).
      **Hands roll on the grips** (same day): `RiderPose.orient_grip` held each hand at one angle to the bar (the wrist bent
      up to 51 deg first); now the hand rolls round the grip with the forearm (`GRIP_ROLL` 0.65 of its angle about the bar, the
      wrist the rest) and angles along it as the elbow goes in / out (`GRIP_DEV` 0.35, max 0.3 rad); the knuckles orbit the
      bar with it. `BMX_OLD_HANDROLL` = before. `AirTests` option `cam=hand`: a long-lens close-up of the left hand, no motion
      blur / depth of field on the test camera.
      **Bars out in front** (same day, user: "weird arm bends, handlebar between the hips"): with the bike steep (take-off, early
      air) under an upright body the bars swung back to the hips and the elbows folded to 45 deg. `RiderPose` now moves the
      whole body straight back in the world (keeps its height) until the arms are `FLOAT_ARM_MIN` 0.8 straight and the hips
      `FLOAT_HIP_BAR` 0.5 m clear of the bar; weight `_bar_lim` comes on fast at the lip / in the air (25 /s), off gently; the
      hips box grows with it (x to -0.95, y to 1.6: "back" is up the bike's frame when it points up). Pushing along the
      shoulder line was tried: it pushed him down under the bars. dj_video pop: elbow min 45 -> 75 deg, hands-hips min
      0.16 -> 0.26 m; dtable_43 0.40 m. AirTests prints `elbow min` / `hands-hips min`.
      **Sliders for all of it** (same day): P panel groups **Air float** (airFloat, airFloatPull, airFloatK, airFloatZeta,
      camAirLoose), **Air float: rider** (floatTorso, floatTorsoK, floatTorsoMin, floatLevel, floatTuckFrom / To, floatHipDown,
      floatHipBack, floatChest, floatReach, floatArmMin, floatHipBar), **Slow jumps** (slowJumpFrom / To, slowJumpPre / Sink /
      Tall), **Hands on bars** (gripRoll, gripDev, gripDevMax); defaults = the values above. The pose ones are `RiderPose.TUNED`
      (style keys), copied from the Tune into the pose's style every frame by RiderView, so they're live; the sim / camera ones
      are read with `T.get`. The panel's group tabs no longer shrink under the list (they overlapped once wrapped to 6 rows).
      Also: 8944e61 had re-exported dh.ride.txt from Godot with the 9-50T cassette (the SRAM mech can't run it: "MECH CAN'T RUN
      THIS CASSETTE"); back to 10-24.
      **Air acrobatics, two bodies** (2026-11-29, user: "ours is basic", "in-air lean back / forward super jerky and too
      fast"; research: Tan 2014 + Meijaard 2007 in GameResearch, game reviews; MX vs ATV's air was criticised as jerky).
      (1) The bike-vs-body springs (pitch `air_tilt`, roll `lean`, yaw whip `air_tw`) now have an acceleration and speed limit
      (the rider's muscles): `airTiltRate` 2.2 rad/s / `airTiltAccel` 25 rad/s2 (x1.6 / x2 for the landing), `airRollRate` 3.5 /
      `airRollAccel` 40, `airWhipRate` 6 / `airWhipAccel` 60: the bike ramps into a move, carries, eases out. dtable_66 stick
      back: 160 -> 80 deg/s peak. (2) Hands-off style: on real flights (> 0.45 s) the bike is laid over (`airStyleLay` 0.55 rad)
      and whipped (`airStyleWhip` 0.4 rad) x `airStyle` 0.7 toward the next turn (or alternating), peak mid-flight, straight for
      the landing; any stick / steer takes over. (3) The drawn torso's world angle follows its target on a 2nd-order spring
      (`floatBodyHz` 2.5, `floatBodyZeta` 0.6): it lags the bike and settles. (4) The air pose lets go over ~0.25 s after
      landing (it snapped off with air_st). (5) The rider's ~30 pose inputs read from the sim are blended between the last two
      physics steps like the bike (RiderView `_ip`, BikeDraw calls `SnapPrev` before each step): head shake vs the bike in the
      air median 17 -> 11, p90 59 -> 36 m/s2. `BMX_OLD_AIRMOMENTUM` / `BMX_OLD_AIRSTYLE` = before; AirTests `interp=0`.
      **Momentum air control** (2026-11-29, user: "stiff, locked, not like other games"). Found the lock: the right stick only set a
      TARGET angle of the bike against the body (clamped to airTilt + stickAirTilt, chased by a spring capped at airTiltRate 2.2 rad/s),
      the shared spin `air_w` was damped to 0 every step (airSpinStop 3 /s), spins / flips from the air were OFF (SPIN_AIR_ONLY /
      FLIP_AIR_ONLY 0) and the hands-off landing aim took over 0.4 s after the stick let go: full stick back for a whole flight turned
      the bike 36 deg. Now (`airRate` 1, `BMX_OLD_AIRRATE=1` = before) the stick is a torque on the rotation, like MX vs ATV /
      Descenders: held it spins up (`airPitchAccel` 8 rad/s2 to `airPitchRate` 4 rad/s, faster tucked; reversing x`airPitchBrake`),
      let go it carries on and slows by `airPitchCarry` /s; roll the same (`airRollSpin`, `airRollTorque`, `airRollCarry`, up to
      `airRollMax`). Once the stick was used in a flight the float / landing aim stay out except `airLandAssist` 0.5 in the last
      `airAssistTime` 0.4 s (stick let go); untouched flights float as before. `airSpinFromAir` 0.35 = flat spins from the air alone.
      All in the P panel, group **Air control**. SimTests `AIR_ONLY=1` (`AirCheck`): stick held back a whole flight 36 -> 113 deg,
      a 0.15 s tap 10 -> 31 deg and it keeps turning. User: "a lot better".
      **Yaw too** (same day): the right stick sideways turns rider + bike (`stick_yaw`) as momentum (`airYawRate` 3 rad/s, up to
      `stickYawRate` x a lip wind-up, `airYawAccel`, `airYawBrake`, `airYawCarry`); the hips no longer pull the bike back onto
      the travel line (`-sys_slip` out of `tw_t`) and the hands-off air style / next-bend aim stay out once the stick was used.
      Stick sideways 0.4 s: old 0 deg of turn, now ~60 deg and carrying. `airYawRate` 0 = a pure tabletop (lay-over, no turn).
      **Landing straighten** (same day): the automatic "straight for the landing" (`land_st` lay-over, `land_w` / whipReturn whip) no
      longer overrides the stick: once the player flew it, none while the stick is held sideways, `airLandStraight` 0.8 of it once
      let go (`_land_free`). Stick held to touch-down: lands laid over 75 deg (was forced to 3).
      **Berms** (same day): `bermAssist` now grows with the steer into the bank (`bermAssistFrom` 0.6), the bankLock pull's hold
      after letting go is `bankLockHold` 0.5 s (was 1 s fixed) and steering out of the berm lets go at once (`BMX_OLD_BERMFREE=1` =
      before). SimTests `BERM_ONLY=1`: at 8 m/s on an 18 deg bank the turn already followed the steer (the assist only matters
      very slow), steering out: 15 -> 9 deg/s of leftover turn, let go 33 -> 30 deg/s (bankLock is ~7 of that).
      **Momentum manual + balance bar** (same day, user's pick): `manMomentum` 1 (0 = the stick sets the height, `manDirect`): the stick
      at `manHold` 0.5 of its pull holds the front where it is, more lifts it, less lets it down, it drifts off the balance point by
      `manTip`, weight `manMomDamp`; pulled past the loop-out and kept there = off the back (no lock-out). Starts from the quick pull
      or any pull past `manPullDeep`. SimTests `MANUAL_ONLY=1`: a feathering test player sits 3.1 s in the sweet spot, full pull held
      loops out. Traces `manual` / `sprint` now differ from Godot (expected). `Game/BalanceBar.cs` = Godot's BalanceMeter (sweet spot,
      loop-out end, knob, time; OnGUI until the HUD is ported), added by RideBootstrap.
      **Slides you drive are yours** (same day): a slide (past the tyre's own slip angle by 0.1 rad) that the player keeps steering
      INTO counts as asked (`slideFree` 0.8 from `slideFreeFrom` 0.4 of the stick): no slideHold catch, no reflex fighting it, the
      tyre's own pull back x(1 - `slideFreeCatch` 0.7). Countersteer / letting go still catch it. SimTests `SLIDE_ONLY=1`: rear kicked
      out at 10 m/s then steered into + pedalling: out 0.58 -> 2.6 s (the steer read off the stick, `steer_input`; it first read the bar
      angle and counted ~a quarter), let go / countersteer unchanged. `BMX_OLD_SLIDEFREE=1` = before. **Reflexes** (`_own_trouble`,
      `reflexOwn` 1, `BMX_OLD_REFLEX=1`): the stand-up, brake let-off and weight-forward reflexes stay out of trouble the player made (a
      slide steered into, a whip, the bare rear lever, a sprint spin). Measured: in those slides `risk` already stayed ~0 (the locked
      rear counts as asked), the reflexes fire near a front wash-out / lowside / over the bars, so this is mostly a safeguard.
      **Whips land carved** (same day): once the right stick was used, a heading off the travel at touch-down up to `landCarveMax`
      0.7 rad becomes the new travel (`landCarveAny` 1 x landCarve), whatever made it (it carved only the left stick's air steer):
      a 26 deg whip landing took a 3.6 m/s sideways catch (SKETCHY + stun), now none. Past landCarveMax the sideways rule as before.
      `airAssist` is the hands-off landing help again (a fixed LAND_AIM_PRO 0.92 overrode it; default now 0.92 = no change).
      **Overcook** (same day, `overcook` 1, `BMX_OLD_OVERCOOK=1`): when the stick asks for more turn than the grip gives (> 1.05 x
      `_amax`), the bars follow the stick instead of the lean and the front tyre is asked what the bars ask (it was asked the turn
      already clamped to the grip): past its grip it plows (`overcookLoss` 0.35 less turn) and scrubs (`overcookScrub` 3 m/s2).
      SimTests `CORNER_ONLY=1` at 43 km/h: full lock asks the front 1.9x (was 1.0x) at turn-in; held, the rider's balance still
      settles on the grip (front 0.7x): the steady turn is the whole bike's grip. Trace `swaps` (full-lock flips) now differs.
      **Brake grab** (same day, `BMX_OLD_BRAKEGRAB=1`): the S brake on a pad's trigger past `brakeGrabFrom` 0.85 is a grab past
      what the rider feels: rear x(1 + `brakeGrabRear` 0.6), front x(1 + `brakeGrabFront` 0), the rear may swing `brakeGrabSlip`
      0.25 rad more before he eases off (`brakeRearEase` 0.04 = the by-feel ease); keys keep the by-feel brake. Meant to become the
      in-game brake tuning later (user). SimTests `BRAKE_ONLY=1`, 40 km/h straight: feel 13.9 m (0.45 g, rear locked 0.33 s),
      full squeeze 10.6 m (~0.6 g, rear skids 1.5 s, front not locked).
      **Progressive trigger**: on a pad the by-feel brake asks for (trigger / brakeGrabFrom)^`brakeCurve` 1.3 of the felt grip (half
      the trigger stopped as hard as a full key). 40 km/h: 0.25 -> 40 m, 0.5 -> 22 m, 0.75 -> 15 m, full -> 10.6 m (grab); keys 13.9 m.
      **Ride-feel to-do (from the 2026-11-29 lock / double-code review, not done yet)**: steering lag ~0.2 s, four stages in series
      (steerEase -> barSpeed -> turnWeight -> lean spring + leanRate; user: "a little floaty", tunes it on the sliders for now, later);
      right stick sideways barely visible on the ground (flickLean / flickSteer 0: the user's own MX vs ATV choice, kept); 3-4 smoothing
      stages between sim and drawn rider (lean, air pitch); BikeSim.Body.cs (857 lines, off: kept on purpose, user).
      **Rough ground** (done same day, `BMX_OLD_SKIPSTEER=1`): a front skip shorter than `frontSkipTime` 0.15 s keeps `frontSkipSteer`
      0.4 of the steering (it was cut to 0), light tyres let the lean answer at least `leanLightFloor` 0.3 (was 0.12). SimTests
      `ROUGH_ONLY=1`, 6 cm washboard at 12 m/s, half steer 1 s: turned 4 -> 23 deg, lean 23 -> 39 deg.
      **One job for the stick sideways in the air** (done same day): in momentum mode it lays the bike over and turns it (the whip,
      `airYawRate`, 0 = a pure tabletop); the canned 0.4 s tap whip pulse is off (`airTapWhip` 1 = back); the stick's edge no longer
      adds a flat spin (momentum yaw replaces it), spins still wind up at the lip.
      **Soft air limits** (done same day, `BMX_OLD_HARDSTOP=1`): the lay-over (airRollMax), hip twist (tw_lim) and bike-vs-body tilt
      ease off within `airLimitSoft` 0.35 rad of their limit (`airLimitEase` 14 /s) instead of zeroing the speed at the wall: held
      lay-over's stop 267 -> 132 rad/s2 (AirCheck leanhold), same 75 deg reached.
      **Drawn bike lean blended** (same day): BikeDraw drew `bike_lean` + `rock` as stepped by the 120 Hz physics (stair-steps above
      120 fps) while the rider's body read them blended between steps (RiderView `_ip`): now both blended (`RiderView.NoInterp` = off).
      The body's own springs (the float under a moving bike, user: "the bike leans, not his whole body") are untouched on purpose.
      **One landing-time prediction** (done same day, `BMX_OLD_LANDT=1`): `_landing_slope` runs every step (was every 3rd), refines the
      touch-down between its 0.04 s steps (5 halvings), counts the tyres `LAND_TD_MARGIN` 5 cm early; `_time_to_ground` and the flat
      formula (legs' landing prep, the air aim's rotation-to-go) read `_land_t`. SimTests `LAND_ONLY=1` (error vs the real touch-down,
      last 1.2 s): flat 34 -> 16 ms, step-up 48-74 -> 23 ms; the legs' timing on a drop was the flat formula's, up to 423 ms out.
      Trace `hop` now differs (6 cm), `rollers` got closer to Godot (1.09 -> 0.21 m).
      **Old switches cleaned** (same day, user: Godot-era ones only): 56 Godot-era `_OLD_` switches (+ BODYHIT / LOOPOUT / LANDUP inline
      checks, BRAKE_MU_OLD) and their old branches removed from BikeSim.cs (-227 lines); SimTests output byte-identical before / after
      (full run + every *_ONLY check). Kept: the Unity-era ones in this file (AIRFLOAT, AIRMOMENTUM, AIRRATE, AIRSTYLE, BERMFREE,
      BRAKEGRAB, FRAME, HARDSTOP, LANDT, OVERCOOK, REFLEX, SKIPSTEER, SLIDEFREE). godot/HANDOFF.md's BMX_OLD_ names no longer exist here.
      **Leaned body hits things** (same day, user: "hit a rock with the head coming in tilted on the edge of the road"): the
      obstacle step only tested the front wheel + the bike's middle (and the body only against fences, on the forward line), so a
      leaned head went through roadside rocks. `BikeSim._body_hits` (end of `_step_move`, engine-free, no allocations: fixed
      arrays, the `near` list the step already had, 1 deck_height + up to 2 top_height a step) puts three spheres where the
      leaned body is (head 13 cm, inside shoulder 12 cm, hips 16 cm; body lean = bike_lean - counter, about the contact line)
      and tests them against the rock domes (RockDomes' x z r top base sink), posts (upright cylinders) and, leaned past 0.5 rad,
      the drawn ground (a bank rising on the inside). Graded by the point's closing speed (lean swing included): under
      `bodyHitBrush` 2.5 m/s a brush (bike shoved off, stood up out of the lean, "CLOSE ONE!" / "SCRAPE!"), above it a knock
      (up to 25 % speed, "KNOCKED!"), past `bodyHitHead` 5 / `bodyHitBody` 7 m/s above 3 m/s = HEAD HIT / SHOULDER HIT / BODY
      HIT crash. P panel group **Body hits** (`bodyHit` 0 = off), `BMX_OLD_LEANHIT=1` = off. SimTests `LEANHIT_ONLY=1` (a 1.6 m
      boulder at the head's spot in a steady turn, moved out): 9 / 12 m/s dead-on = HEAD HIT, 0.35-0.45 m out = KNOCKED (-0.4..
      -2.8 m/s, lean -6..-12 deg), 0.55 m+ = nothing; full SimTests unchanged with / without. Not ridden in Unity yet; trees have
      no colliders in Unity yet (nothing to hit there); the drawn rider isn't read (the sim's own body points stand in for it).
      **Side camera**: C cycles Trail -> Chase -> Side (square to the travel, `sideDist` 7 m, `sideHeight`, `sideFov`).
      Not done: the research's full model (system angular momentum per axis, flips as momentum from the lip + tuck), the
      bike landing on a bump (user: "ignores it": not looked at yet). Slow jumps (below 7.5 .. 11.5 m/s): tall approach on
      straight legs, a light pump (preload pose x0.3, legs' sink x0.4), the deep load only for fast, long jumps. Camera: follow
      springs x `airLoose` 0.55 in the air. `BMX_OLD_AIRFLOAT` / `BMX_OLD_SLOWJUMP` = before. Test `AirTests.JumpSideView`
      (options in Temp/air_test.txt: id, v, mode none / pop / back / fwd / whip / circle): side-view contact sheet
      Logs/air_<id>_<mode>.png + AIRLOG lines. dtable_43 hands off: torso max 69 -> 40 deg; dj_video: bike 57 deg off the lip,
      turned 45 deg down against the body by touch-down. Not ridden by the user yet; roll (whip / tabletop) body steadiness not
      changed beyond what was there.
- [x] **Trail surface** (2026-11-28): Godot's ground.gdshader road on Unity's terrain. `RunoutTerrain.shadergraph` = HDRP's own
      terrain graph + one Custom Function node (`Shaders/Terrain/RunoutRoad.hlsl`), built by `Tools/build_terrain_graph.py`
      (re-run after an HDRP upgrade). Per near tile `World/Ground/RoadBake.cs` bakes the trail frame on the streaming workers
      (across / along / racing line / run-off skids, road, dry, jump, air, corner load, dirt colour, forest; ~110 ms a tile);
      the shader draws the ragged warped edge, the Poly Haven scans (Art/Resources/TrailScan, CC0) height-blended with
      parallax, nine ridden lines, prints, stray lines, playful marks, skids, damp soil + puddles (real SSR water), stony
      shoulder, forest litter, jump tracks, regional drift; the dirt's brightness follows Unity's land layers. Knobs + debug
      views on `RoadSurface` (auto-added to the WorldStreamer). Cost ~0.25 ms GPU with the trail filling the view. Test:
      `Tools/run_in_editor.ps1 -Filter RoadTests` (shots in Logs/road_*.png). Terrain decals are off: HDRP 17.3's terrain
      graph doesn't compile with decal surface gradients. Not done: Godot's swept edge profile (bank / verge / gutter) in the
      heights (needs 0.25 m near tiles), live tyre prints / ruts, snow and tundra ground, narrower trails.
      **Land + rocks (same day)**: Unity's land layers are hex-tiled (`RunoutLayerHex.shadersubgraph` = Shader Graph's terrain
      "Layer Standard" with its three samples as `RunoutHexTile.hlsl`: three offset reads on a triangle grid, Heitz / Mikkelsen),
      so the 2 m layer tiles no longer line up into a grid from afar; the trail scans are hex-tiled up close the same way (they
      drew diagonal stripes); slow land colour patches (Godot's ground_macro + a ~110 m warm / cool shift). Rocks along the
      trail = Godot's _roadside_rocks / _brink_rocks / _brink_stone (`World/Ground/RoadRocks.cs`, same rules, tries scaled to
      the 128 m tile, ~1-10 ms a tile on the workers), drawn by `Game/World/RoadRocksView.cs` with GPU instancing (32 m cells,
      full scan within 25 m, light mesh to 320 m, pebbles to 45 m, no pebble shadows), the Poly Haven rock scans prepared by
      `Tools/prep_rock_scans.py` (Godot's rock look baked into the textures, plain HDRP Lit). Not done: the rocks' colliders
      (visual only), a per-rock tint from the ground, Godot's "blocked" spots (no signs / fences in Unity yet).
      **Edge profile (same day)**: near tiles are 0.25 m (`resolution` 513) and carry Godot's drawn-only detail
      (`TerrainField.drawn_detail` = micro_detail: the trail's swept edge cross-section - shoulder, bank step, grass top,
      gutter - plus grain / potholes / rills); the bank step and gutter are widened to >= 0.5 m in the heights
      (`WorldStreamer.GRID_BANK`: a one-cell step caught the sun as rows of dots) and the shader draws the sharp profile per
      pixel from its numbers (RoadBake E / F textures): bare soil on the bank face, shade at its foot, rain water in the gutter,
      the sharp slope only up close; the 0.3 m grain is left out of the heights (aliased). Tyres ride what's drawn. Heights go
      up a band a frame (4 bands + the LOD sync: ~3 ms each, was 16 ms at once). The dirt / land edge blends through the land
      layers' own height maps (Unpack Material's Height). Brink stones come in clusters per side with bare stretches;
      boulders only in rocky stretches, >= 45 m apart, part-sunk and tilted; rocks under ~3 px aren't drawn.
- [x] **Race tape + checkpoint flags** (2026-11-28): Godot's plan_marking ported (`World/Ground/TrailMarking.cs`: tape where
      the trail needs marking - jump / rock / hairpin sections, the outside of road bends under 75 m, 22 m round section
      ends; caution yellow / black in rock gardens + hairpins; none on forest singletracks or where a fence line runs; the
      fence lines are planned but not drawn yet) + a pair of feather flags every 120 m (blue / red in turn, the user's
      designs, `Art/Resources/Flags`). `MarkBake.cs` bakes each near tile's stakes, sagging tape and flags into one mesh on
      the streaming workers (~1 ms); `MarkingView.cs` draws them with one material, `RunoutMarking.shadergraph` = HDRP Lit
      + Godot's tape / feather-flag wind on the GPU (`Shaders/Marking/RunoutMarking.hlsl`, built by
      `Tools/build_marking_graph.py`), wind from `_RunoutWind` (knobs on MarkingView).
      **Fences + riding into it (same day)**: the ranch / picket fence lines are drawn in the same tile mesh (`MarkBake.FenceParts`:
      Godot's _build_fence pieces, hashed per fence + post so any tile draws them the same; Godot's Wood049 scan in the shader,
      kind 3, `Art/Resources/Wood`, painted pickets flaking to grey wood). `World/Ground/MarkState.cs` = what the ride has broken
      (torn spans, stake lean / gone, smashed panels / posts) + the colliders the physics asks for (`WorldGround.colliders` ->
      `colliders_near`: tape every 0.4 m, fence panels every 0.45 m, Godot's dictionaries), so BikeSim's own swept tape test and
      fence smash run unchanged; `RideHost.smash` -> `Game/World/MarkingPlay.cs` = Godot's TapeSim (grab: the span pinned at both
      stakes, carried on the drawn front tyre / fork, stretches, snaps at 7 %, halves recoil and fly as foil ribbons in the wind;
      backing off = it springs back whole), stake_yank (lean / snap / pull out, a flying stake drags its tape, the span on its
      other side hangs from it) and the fence smash (rails broken in two at the hit, pickets fly, a post only when hit at it
      above 9 m/s). Flying pieces are our own small rigid bodies on the field (no PhysX). A change re-bakes that tile's marking
      (`WorldStreamer.RedoMarking`). Test `Tools/run_in_editor.ps1 -Filter MarkingTests` (mark_*.png). Not done: Godot's newer
      rail break (halves nailed on and swinging), splinters, the race number SNAP! pop on screen (logged), resetting it all on a
      respawn, the ragdoll / crashed bike against fences.
- [x] **Procedural ride sound** (2026-11-28): Unity's own copy of Godot's C# synths in `Assets/Runout/Audio` (assembly
      `Runout.Audio`, engine-free: Freewheel, Gravel, RideBed, Slam, PassBy, VastAir, AirDsp; float[] stereo buffers; Godot's
      old-model test switches left out; the wind bed made rate-independent). Godot is untouched (its synths stay its own).
      Played the Unity way: `Game/Audio/SynthSource.cs` = an AudioSource whose OnAudioFilterRead renders the synth on
      Unity's audio thread at the output rate (48 kHz), no read-ahead / resampling; one-shots are AudioClips.
      `Game/Audio/RideAudio.cs` = ride_audio.gd + the procedural parts of ride_layers.gd, same rules: wind / tyre-on-gravel /
      splash bed, the freewheel (clicks as fast as the hub overruns the cranks, knocks from rear-wheel hits, rough-ground
      wobble), the landing slam from the pre-rendered bank (+ the clatter on hard ones), crash thud / crunch, wooden planks
      breaking on a fence smash, the open-landscape air, the whoosh between checkpoint flags, close pass-bys of fence posts /
      roadside stones at the rider's head. Hooks: RideHost.on_landing / start_crash / smash. Test
      `Tools/run_in_editor.ps1 -Filter AudioTests` (reads Unity's mixed output). Not done: an AudioMixer asset (groups +
      snapshots; the mix is RideAudio's sliders for now), the player's freewheel presets (Stock hub), the recorded layers
      (chain rub, shifter clips, breathing), the Garmin beeps (no HUD yet), sounds in replays, trees / bushes as pass-bys.
- [x] **Dust / mud / water on the whole bike** (2026-11-29, Godot grime.gd + grime_mud.gdshader's rules, done the HDRP way):
      every part with an HDRP/Lit material (frame paint, fork, crown, bars, levers, shock, cranks, derailleur, wheels, tyres;
      not the chain or pulleys) gets `Shaders/Bike/Resources/RunoutBikeGrime.shadergraph` (HDRP Lit, clear coat, object-space
      normal, built by `Tools/build_bike_grime_graph.py`; logic in `Shaders/Bike/RunoutBikeGrime.hlsl`) with its own look copied
      over from its material as graph properties (`_GBase` colour + coat, `_GRemap` metal / smoothness, `_GTile`, colour / mask /
      normal maps triplanar in the part's space as RideLook sets them; `_GStick` = how readily dirt stays: chrome stanchions
      shed it, grips stay cleaner, tyres pack mud into the knob gaps while the knob tops roll clean). The
      grime is INSIDE the part's surface (Godot drew a see-through second pass over the lit paint): mud takes the clear coat
      off, dust mattes it, wet mud is glossy; one draw, lit / shadowed / reflected as one surface. Where dirt can gather is
      baked once into the vertex colours (`Game/Bike/BikeGrimeBake.cs`, ray casts in a private physics scene on the job
      threads, ~2.8 s for the whole bike's 230k vertices the first time, then cached in persistentDataPath/cache/grime, bump
      `VER` when it changes; the wheels' own parts spin, so theirs is radial: tyre and rim most, hub least): r = spray off
      the tyres (tread points from just behind the contact round the back, each throwing along its motion in a cone, shielded by whatever is in
      the way: the down tube shields the seat tube), g = crevice (short rays fanned both sides of the surface: ~6.5k of
      dh.glb's vertex normals point inward, from the model itself (welds / inner faces / seams), not glTFast's mirroring,
      so the side whose rays hit less is outside), b = low /
      underside / forward, a = sharp edge. The parts' long edges are split to <= 2.5 cm first (`Game/Bike/MeshSubdivide.cs`,
      conforming red-green split: one triangle the length of the top tube smeared the welds' crevice over all of it).
      `Game/Bike/BikeGrime.cs` (added by BikeView in play mode) = the rules: dust first (~30 s riding dry ground), mud only once dusty or wet (~4 min), water washes it, `mudOld` follows `mud` 90 s behind while dry = a pale
      cracked crust in the colour it was laid, what came since is fresh, dark and glossy; rattle knocks crust off; colours =
      the trail's dirt (`TerrainField.cl_d`, linear) followed while riding. Shader: Poly Haven mud scans
      (`Art/Resources/Mud`, CC0, from Godot) triplanar in the part's space, spray flecks, noise octaves fade under ~3 px.
      Inspector: every level / time / tile is a field, `view` 1 = the masks, 2 = edges. Test `GrimeTests` (shots
      Logs/grime_*.png at each level, options in Temp/grime_test.txt). Not done: the rider's kit, the chain (keeps its own
      oily look), mud thrown by real tyre hits (painting where it lands), sounds, the first bake's ~2.8 s hitch (move it to a
      worker / bake at build time), the derailleur when it loads after the bake.
- [x] **Lakes + the riding wake** (2026-11-29, `Game/World/WaterView.cs`, added to every scene with a world): the world's water
      (TerrainField.WATER) is HDRP's Water System (`supportWater` on in HDRP.asset): a 2 km calm-lake sheet (OceanSeaLake, Quad
      geometry, faint swell + wind ripples, refraction / absorption / caustics) centred on the rider in 128 m steps, switched on
      only while ground within 140 m lies under the water level (a 20 m grid, one row a frame). Not the infinite ocean: from water
      level it ran on past the streamed land as a sea. The wake = Godot's water_wake.glsl wave equation as a Custom Render Texture
      (`Resources/Water/WaterWake.shader`: 384 x 384 cells of 12.5 cm = 48 m torus in absolute world cells, floating-origin safe,
      60 steps / s, idle 9 s after the last push), handed to the water as a Water Decal (`Resources/Water/WaterWakeDecal.shader`,
      hand-written: passes Deformation + Foam; HDRP reads foam from the atlas's .yz): its height bends HDRP's own normals /
      refraction / reflections (x `height` 2.5, Godot drew its slope x3), its foam is surface foam. Tyres push it every physics
      step in the water (Godot game.gd's wpush), a landing in it throws a ring. Test `Tools/run_in_editor.ps1 -Filter WaterTests`
      (water_*.png, incl. HDRP's deformation / foam debug views). Cost ~0.7-1 ms GPU with a lake in view (noisy measure).
      Not done: Godot's shore foam lines, the ragdoll / crashed bike pushing the water, puddles' own small wake, lakes past 2 km.
      **Still lakes + finer wake + no on / off hitches** (same day, user: "insane fps drops near water", "no waves, still
      water, proper real", "wake more detailed"): the lake flipped on / off every 1-2 s riding a shore (66 times in one ride;
      each switch rebuilds HDRP's surface + decal atlases = a big hitch): now on within 140 m, off only after 8 s with no water
      within 230 m. Swell bands off (`largeBand0/1Multiplier` 0), ripples 1.2 m/s, no wind foam, near-mirror smoothness
      (0.985 / 0.96), dark tea-green body (absorption 2.2 m), no wave-tip scattering, caustics from the ripples only,
      tessellation only within ~60 m. Wake: 512 x 512 cells of 6.25 cm = 32 m (was 384 x 12.5 cm), the decal region = that
      window at 1024 (3 cm a texel; it was 64 m at 512 = 12.5 cm, which blurred it), tyre pushes 0.18-0.2 m x2. Not checked
      in the editor yet (WaterTests not re-run).
- [x] **Wallrides, one ride for every angle** (2026-11-29, user: "a smart transition based on angles, no matter what"; the
      user's photos: a curved plank wall berm with ramped ends, a big near-vertical plank wall on a timber frame).
      `Levels/WallRide.cs`: plan arc (`planRadius`), cross-section = a curved foot (`radius`) + a straight face (`faceDeg`),
      ends ramped (`rampLen`, `endDeg`, `endHeight`), planks + posts / braces as the mesh, the exact surface as a triangle grid
      for `IGround.cast`. Playground (z -160): `wallberm` (16 m, 2.6 m, 78 deg, curved round 9 m) and `wallride` (9 m, 3.4 m,
      84 deg, square ends). **No separate wall mode** (the old `BikeSim.WallMode.cs` glued the bike on, ignored the controls and
      launched it at the end: deleted): `Sim/BikeSim.Frame.cs` runs the normal ride in a frame tilted towards a surface steeper
      than 45 deg (by the rest, eased 5 rad/s, about the bike), ground read along the frame's up by casting into the world
      (walls via cast, land by marching land_height), gravity turned into the frame (`_fr_gy` for the springs; `_fr_df` /
      `_fr_dl` = the frame's tilt along / across the travel added wherever the ride weighs the ground against gravity: slope,
      bank, camber pull, lean need / fall, grip), the state turned in and back each step (the true velocity carried between
      steps: rebuilt from a steep world pitch it blew up). Under 45 deg nothing is turned: SimTests reference traces identical
      with `BMX_OLD_FRAME=1`. Air = the world's frame. Tests: `WallTests` (Temp/wall_test.txt "angle speed id": contact sheet
      Logs/wall_sheet.png), SimTests `BODY_ONLY=1 WALLOLD=1 [WALL_KIND=berm WALL_ANGS=.. WALL_STEER=.. WALL_DETAIL=1]`.
      **Wall = the extension of a berm** (same day, user photos: planks standing on a dirt berm, ragged tops): the bottom of the
      section up to `bermHeight` (<= `bermShare` of its height) is drawn as packed dirt with a back slope (`WallRide.DirtMesh`,
      the playground's dirt material), the planks start `PLANK_BURY` 12 cm into it and each runs `plankOverMin`..`plankOver` past
      the ridden top. Drawing only: the ride still reads the one smooth section (no step at the dirt / wood line).
      Not done: landing onto a steep face from the air (the flight is the world's: reads as a cliff), overhangs, posts /
      rocks on a face (none), not ridden by the user yet. The 3D rigid-body ride (`BikeSim.Body.cs`, `bodyPhysics` on the
      PlaygroundWorld) is kept, off.
- [x] **F8 ride log** (2026-11-29, Godot's F8): `Game/RideLog.cs` keeps the last 60 s of every physics step (state + every
      input) in memory; F8 / pad right stick click (`SimHost`) writes `Logs/ridelogs/ride_<date>.csv` + `_notes.txt` (the
      ride's log lines, crash reasons). Editor + development builds only.
      **Hitches** (same day, user: "fps drops near water / on some berms"): `Game/HitchLog.cs` (auto-added, editor + dev
      builds) writes `HITCH <ms> (median) | prev frame cpu / render / gpu | GC gen0/1/2 | stream <stage> ms | tiles |
      water | at x,z km/h` for any frame over 50 ms and 2.5x the median (console, no stack trace, + the F8 notes), and an
      `FPS avg / 1% low / worst / hitches` line every 30 s; the ride csv has `frame_ms`. Ride pop-ups (`RideHost.flash`:
      BERM, CARVE, WHIP... ~200 a session) went to the console with a stack trace each: now only the F8 notes
      (`RideHost.consoleFlashes` = back); the streamer's progress line is off (`log`).
      **Streaming hitches** (2026-11-30, user: drops near water were there before the water fix; F8 ride_2026-11-30_00-22-15:
      50-130 ms frames in runs, water on AND off, no main-thread stream stage in them, CPU climbing 15 -> 90 ms): tiles were
      built with `Task.Run`, so crossing a tile edge at speed started 7+ tile builds (road bake, rocks, grass, marking, ~0.2-0.5 s
      each) at once on the shared pool at normal priority. Now `workerThreads` 3 own threads at BelowNormal priority, nearest
      tile first, a tile already left behind before its turn is skipped. HITCH lines add `building n queued m`. Not measured
      in the editor yet.
- [x] **Verge grass + bushes** (2026-11-29): Megascans Wild Grass (Fab `wild_grass_vlkhcbxia`, the "High" FBX: 8 variants
      with LODs; Raw = 10-100k tris a tuft, Low starts at LOD2), Rough Meadow Grass (`skfjj`, tall with seed heads, rare:
      `tallGrass` 0.12 = its share next to a short tuft) and Blackberry bushes (`vkmofctha`, 8 shapes).
      **Where** = `World/Ground/GrassScatter.cs` (engine-free, the streamer's workers): per 0.5 m cell of each near tile a full
      verge along the trail (to `VERGE_OUT` 4.5 m, up to `MAX_PER_CELL` 4 tufts), thinning out gradually (`NEAR` 0.6 -> `OPEN`
      0.06 by `FADE_TO` 17 m out, meadow patches), bramble patches `BUSH_IN`..`BUSH_OUT` 1.2-6 m back from the dirt
      (`BUSH_CELL`), only where the ground is painted grass (dry country a little thinner), never on dirt, jumps, water, rock
      faces (user: "full on the road side, then slowly less and less"); each tuft jittered, standing on the drawn ground.
      **Drawn** by `Game/World/GrassView.cs` (ours: Unity's terrain details have no LODs in HDRP and drew 27 M triangles):
      16 m cells, per camera only those in range and in view, by distance the scan's LOD1 (< `nearTo` 12 m), LOD2 (to 70 m;
      the scans' billboard cards read as flat bright shapes: `billboards` off), plants under `minPixels` 2.5 px skipped, GPU
      instancing; tilt / turn / scale prepared on the workers (`Prepare`), the main thread only stores a tile; grass casts no
      shadow, bushes within 25 m. Measured (GrassPerf, Green Hills 20 s, nothing else on the GPU): 99 fps / 641 ms worst / 59
      spikes with Unity details -> 107 fps / 26 ms / 5 spikes (no grass: 134 fps / 25 ms / 4); grass ~9.7 M triangles, ~1.9 ms
      GPU (alpha-cut overdraw). The importer bakes each grass / shrub variant's LODs into one mesh each in metres
      (`<asset>_<V>_lod<n>.asset`) listed in `_Prefabs/Resources/ScanPlantSet.asset` (gitignored with the scans: no import = no
      plants) and only touches folders the packer made (the land layers live in Art/Megascans too). Downloads unzipped in
      `E:\Megascans\Unity\<asset>` (pack: `python Tools/pack_megascans.py E:/Megascans/Unity Assets/Runout/Art/Megascans`;
      more of the user's Megascans zips are in Downloads). Tests `GrassTests` (shots scene world + Green Hills) and
      `GrassPerf` (drawn / placed only / none: run in the editor, Tools/run_in_editor.ps1 -Filter GrassPerf, with no other
      Unity playing). Not done: wind (needs our grass shader), bush colliders.
      **Plants per biome** (2026-11-29, user: "use same logic just different biomes and different scatter if needed to
      communicate biome"): the same scatter + view, now 21 Megascans species. Each tuft carries its biome
      (`GrassScatter.BiomeOf`: Godot ScanPlants.families' thresholds on TerrainField.biome, edges dithered per cell):
      meadow / dry / desert / cold / wet / forest. `GrassScatter.Spread` changes how they grow so the country reads:
      dry = tussocks with bare ground between, scrub dotted evenly; desert = sparse tussocks, shrubs + cacti spaced over
      the land; cold = low tussock patches, dwarf-shrub mats (crowberry, lingonberry, bearberry) x3, the odd willow; wet =
      willow / elder thickets; forest = grass only along the trail's edge, bracken + bilberry undergrowth (was: no plants
      at all in forest, x0.1 in tundra). `GrassView` families (`GRASS_FAM` / `BUSH_FAM`: asset-name prefix + share,
      Godot's lists; a biome with nothing imported takes the meadow's), 32 weighted slots per biome; a 16 m cell grows only
      6 of them, turned by the cell (stands of a species, not an even mix). The new plants keep about their scanned size
      (x0.75-1.3; wild grass / blackberry / meadow grass keep their tuned sizes). Cacti are imported as bushes. Downloads:
      the user's Fab zips in Downloads (mid packs where there is one), unzipped into `E:\Megascans\Unity\<asset>`, packed
      with `Tools/pack_megascans.py`, imported by Runout > Vegetation > Import Megascans. Not imported: Godot's TONDACH
      grass clumps + ribbon grass (forest / wet grass is wild + tufted). `Tools/run_in_editor.ps1 -Filter "menu:<item>"`
      now runs an editor menu item. Test `GrassTests.GrassBiomes` (shots Logs/grass_bio_<biome>_*.png).
      **Ground per biome** (same day, user: "change ground textures for each biome, now all looks off"): 8 land layers
      (the terrain graph's maximum), + `Desert` (Poly Haven dry_ground_rocks, CC0: the packed trail scan rebuilt at the
      desert dirt colour sRGB 186 147 104 into `E:\Megascans\Downloaded\surface\Dry_Hardpack_polyhaven`) and `Tundra`
      (Megascans Icelandic Moss). `WorldStreamer.Splat` paints by the same biome weights as the plants: desert = hardpack
      with ~9 m gravel patches, tundra = moss with stony gravel patches, dry country = gravel x0.6, wetlands = mud in ~14 m
      boggy patches (up to 0.7 x b_wet), forest floor, grass elsewhere. A scene with the old 6 layers still paints (desert
      as gravel, tundra as grass). Runout > Build Terrain Layers now also writes the layers into World.unity (saved unless
      it had unsaved changes) and takes Megascans' newer `_BaseColor` name. Not done: the Godot-style tint of the land
      by biome colour (savanna, ash), trees (forest reads as bare ground + undergrowth until Unity has them).
- [x] **Dust, grit + clods off the tyres** (2026-11-29, Godot's smoke sim ported, same numbers / look): `Game/Fx/SmokeSim.cs` +
      `Resources/Smoke/SmokeSim.compute` = the 128 x 32 x 128 (0.2 m) ground-following air grid (advect, curl noise, vorticity
      confinement, red-black pressure, light volume, occupancy), box corner kept in absolute metres (floating-origin safe), heights
      from the ride's IGround. Drawn by `Game/Fx/SmokePass.cs`, an HDRP custom pass before post: eye depth copy, half-res raymarch +
      temporal (`SmokeMarch.compute`), depth-aware composite pre-exposed (`SmokeDraw.shader`); sun = HDRP lux / PI, sky = the
      ambient probe (else a share of the sun). Grit + Godot's dirt clods = one GPU particle buffer (`Grit.cs`, `Grit.compute`,
      `GritDraw.shader`) carried by the sim's air, flung by `GritSpray` (port of GritSprayCs). `RideDust.cs` = ride_dust.gd + the
      dust parts of game.gd (tyre patches, the bike / wheels as solids, landings, rock bursts, fence smashes, ragdoll / sliding
      bike in a crash), fed from `IRideHost.ride_fx` / `on_landing` / `burst` / `smash`; the Dust tab's `dust*` sliders drive it.
      HDRP's buffers: pixel row 0 = the BOTTOM of the screen (the ray in the march / composite). Test `Tools/run_in_editor.ps1
      -Filter DustTests` (dust_*.png, DUSTTEST lines; Temp/dust_test.txt "secs kmh"). Not done: puddles damping the dust (no CPU
      puddle_at yet), snow, the grains' motion vectors (TAA can smear fast grit), cloud shadows on the dust, GPU cost not measured.
- [x] **Water + dust on the lens** (2026-11-30, Godot fx/lens_fx.gd + LensDropsCs.cs, same numbers; shown on the Trail camera
      only, as Godot): `Game/Fx/LensDrops.cs` = the drop sim (plain C#: pinning, gravity, the air over the glass from the
      camera's own motion, a fresh drop clings ~0.5 s then runs, wander + stick-slip, merging, beads, rivulets).
      `Game/Fx/LensFx.cs` (added by RideBootstrap, `host.lens`) feeds it: riding through a lake sprays the lens, fast on dry
      dirt / sand dusts it (a wet bike none, a fast crash there throws a splat), water washes the dust, R / Backspace wipes it.
      The Unity way: the drops go to the GPU as one structured buffer and `Game/Fx/LensPass.cs` (an HDRP custom pass AFTER
      post-processing) draws them as one procedural instanced draw into a half-res lens normal map (Godot: two SubViewports +
      MultiMeshes), dries the rivulet map, copies the finished frame into a mip-mapped texture and refracts it through the drops
      (`Resources/Lens/LensDrop.shader`: flipped soft view inside, dark rim, glints, dispersion; the dust toward the corners from
      `Resources/Lens/lens_dirt.png`, moved there from Art/Textures/lens; Godot's sRGB-tuned maths runs on sRGB). Knobs on
      LensFx (`on`, `trailOnly`, `rain`, `windOverride`, `dust`, `rivuletLife`, `splashEvery` for watching). Test
      `Tools/run_in_editor.ps1 -Filter LensTests` (Logs/lens_*.png). Not done: not run in the editor yet (C# compile-checked
      only, the shader not compiled), no puddle spray (no CPU puddle_at), no rain (no weather), no P-panel sliders.
- [x] **Sun lens flare** (2026-11-30, `Game/Fx/SunFlare.cs`, added by RideBootstrap): HDRP's own lens effects, set up in code:
      **Lens Flare (SRP)** on the brightest directional light (LensFlareComponentSRP + a runtime LensFlareDataSRP): warm glow,
      a soft 6-blade starburst (128 px procedural texture, turns with the sun's place on screen), a faint halo ring, 6 hexagonal
      aperture ghosts (amber / green / violet coatings) along the sun -> centre line; depth occlusion (trees, rider, hills hide
      it) + environment occlusion (fog), fades off toward the frame's edge. **Screen Space Lens Flare** (a priority-5 global
      volume, quarter res): faint ghosts + streaks off any very bright pixel (chrome glints, water). Both passes forced on in the
      ride camera's custom frame settings. Knobs on SunFlare (intensity, scale, glow, starburst, ghosts, halo, screenSpace,
      streaks; live). Not seen in the editor yet (compile-checked against the HDRP assemblies only); amounts are first guesses.
- [x] **Narrower trails** (2026-11-29, user: "they are for a car, we have cycling off-road tracks"): `TrailCourse.WIDTH`
      half-widths start / road / jump / finish 3.0 / 2.7 / 2.5 / 3.0 -> 1.8 / 1.4 / 1.8 / 1.8 m (road 5.4 -> 2.8 m wide);
      switchbacks, esses, rocks and the forest singletrack unchanged. Berms, tape, flags, signs, rocks, grass, racing line
      follow `W`. Every world's trail differs from Godot's now (world_ref check, if re-dumped). `BMX_OLD_ROADWIDTH=1` =
      before. Not looked at in Unity yet; built jumps keep their own 1.9 m half-width.
- [x] **Helmet** (2026-11-29): the textured TLD SE5 (its own goggles, strap, logos; `Art/Models/Helmets/helmet_tld.glb`,
      `RideBootstrap.helmetModel`, the 6D ATR-2 black / silver glbs are the other picks) on the Humanoid's Head bone
      (`Game/Rider/RiderHelmet.cs`): fitted to the character's own head (the vertices the Head bone carries: DefaultMale.fbx
      is now Read/Write; centre just under and ahead of the head box's middle, chin covered), real size checked: rider 1.77 m,
      head 15 x 21 x 24 cm, shell 33 long x 24 wide x 24 cm (the TLD glb's shell is only 20 cm wide: widened x1.24 to a real
      width / length of 0.73, `RiderHelmet.realWidth`; the 6D is already right). glTFast's HDRP materials as imported. Test `HelmetTests` (Logs/helmet_fit.png: 4 sides of the head,
      helmet_rider.png). Not done: a helmet picker in-game, the goggle lens tint (the TLD's own lens texture reads pink).
- [x] **Landing smack** (2026-11-29, user: "when he lands he doesn't smack, it's always the same"). Measured (SimTests
      `LANDBODY_ONLY=1`: flat drops 0.2-4 m, hands off, the sim + the drawn pose fed like RiderView): the legs bottom at
      `legComp` 20 cm from a ~1.5 m drop and `land_fold` tops out by ~3 m, and the drawn hips went LESS deep on bigger
      drops (18 cm at 1.5 m, 11 cm at 4 m: the squat slid the hips back over the rear tyre and its clearance + the saddle
      floor held them up). Now RiderView hands the pose `landHit` = what got past the legs (the sim's land_jolt + 1.3 x
      _rim_hit, its own landing verdict numbers) and `RiderPose` SMACK_*: past the legs' travel (+15 cm), hips driven
      forward between the wheels instead of back, saddle / tyre floors give a little (he hits the saddle, buzzes the tyre),
      chest folds + closer to the bars, head nods, held ~0.12-0.22 s at the bottom, up over 0.45-1 s by how hard. Drawing
      only (style key `landSmack`, 0 = off; `BMX_OLD_SMACK=1` = before). Drawn hips at 2 / 3 / 4 m: 14 / 11 / 11 -> 16 /
      17 / 23 cm. **Bounce**: the way back up is an underdamped spring (SMACK_W0 / W1 9 -> 5 rad/s by how hard, SMACK_ZETA
      0.38): he comes up past standing (hips + `SMACK_LIFT` x the overshoot, ~6 cm after a 4 m drop, ~2 cm after 2 m, chest
      straighter), dips a little once more, settles in ~1 s. One landing fires the smack once (the sim's hit stays up until its
      verdict at ~0.4 s and re-fired it). Not seen in the editor yet (synthetic bike geometry in the check).
- [x] **Garage** (2026-11-29, title menu > GARAGE -> `Scenes/Garage.unity`, `Game/Garage/`): Godot's workshop space rebuilt in code
      for HDRP (`Garage.cs`): brick shed 14 x 12 m (Poly Haven brick + painted concrete, UVs in world metres), a roller door
      behind the bike that rolls up on the first visit (the door motor recording), bench / pegboard / red cabinet / tyres, the
      DH on show (BikeView dresses it), showroom camera (30 deg lens, drag / right stick orbit, wheel / triggers zoom, kept in
      the room), RIDE / BACK. Light is HDRP's own, not Godot's: area lights (ceiling diffuser panel, two strips, a softbox
      key, a warm rim), a low evening sun through the door with volumetric god rays (room dust = LocalVolumetricFog, fog
      High + both denoisers), narrow auto exposure, SSGI / SSR / SSAO, a realtime reflection probe the size of the room.
      Outside (`GarageOutside.cs`): a random 6 x 6 km Unity Terrain each visit (ridged noise mountains, the world's
      Megascans grass / gravel / rock layers + snow) under the Kloofendal HDRI. Test `GarageTests` (Logs/garage_*.png).
      Scene refs are loaded in the editor (OnValidate): move them to Resources / serialized refs before a build.
      Not done: the customizer (paint, logos, wheels, bars, shocks, gears), the frame strip, pegboard props.
- [x] **Shop** (2026-11-29, title menu > SHOP -> `Scenes/Shop.unity`, `Game/Garage/Shop.cs`): the bikes for sale in a high-key
      product studio, HDRP's way: a white paper sweep (cyclorama), rectangle area softboxes (key 2.4 x 1.4 m, two tall strips,
      a top scrim) + a backdrop glow + fill, fixed exposure (EV `fixedEv`), Neutral tonemapping, a realtime reflection probe; the
      bike stands on the floor (no pedestal). Camera matched to the user's reference product shot: 38 mm, 2.7 m, from a little
      below (pitch -4), the bike 41 deg off its drive-side profile (`bikeYaw` 221); every camera number is on the Shop
      component (header Camera) and live in play mode. Four bikes (BMX, Nexo Fizz, RUNOUT DH, Yonder Tusk), each in its own
      factory paint (a copy of BikePaint), prices as Godot's shop; the Fizz / Tusk glbs have no tyres (Godot's garage built
      them), so they wear the DH's wheels (`borrowWheels`). The Goat DH (dhframe.glb) is out of the Unity game (user,
      2026-11-29: its mesh shades badly). `ShopWallet` = money ($15,000 to start) + owned bikes in PlayerPrefs until saves are
      ported. BUY = a reveal (lamps out, back one by one with a flicker, the name stamps on). Test `ShopTests` (Logs/shop_*.png).
      Not done: parts for sale, owned bikes in the garage / ride, a purchase sound, the BMX's down tube logo lands half off.
- [x] **Logos on bikes** (2026-11-29, `Game/Bike/BikeLogos.cs`): HDRP Decal Projectors parented to the wheels / frame (they spin
      with the wheels, take the paint's and rubber's light): tyre walls (GRIPWELL in an arc top + bottom, the size between), a rim
      sticker, the down tube logo both sides (upright, along BB -> head tube, a few cm above that line). Lettering drawn in code
      (Barlow Condensed via GL into mipmapped render textures, cached). Shop + garage use it. Not done: a logo picker / import
      (Godot's Logos tab), stickers on other tubes / fork legs, the ride's bike.
- [x] **Road buzz** (2026-11-29, user: "the suspension takes all the shake out, what about bars / frame"; drawing only, the
      ride feel untouched). `BikeDraw.Buzz`: roughness per wheel = rms of the one-step change of `vw_f` / `vw_r` (eased 0.12 s,
      0.02 .. 0.3 m/s), x speed (1.5 .. 6 m/s), none in the air / crashed. After the rider is posed: the frame buzzes up / down
      at each axle (3 mm, = a little pitch) + roll (0.0035 rad), the bars a steering buzz from the front (0.009 rad), the
      suspension takes the frame's move (the wheels stay on the ground). `RiderView.FollowBuzz`: only the arms and legs follow
      the shaken grips / pedals (IK); hips, spine, head stay as posed (the body soaks it); the forearms get their own shake
      (elbow swung in / out 1.4 cm, forearm twist 2.2 deg). Camera: rotation-only buzz from the same roughness. P panel group
      **Vibration**: vibe (master), vibeFrame, vibeBars, vibeArms, camBuzz (0.3; 0 = off). `BikeDraw.NoBuzz` = off.
      Not seen in the editor yet; amounts are first guesses.
- [x] **Berm v3 + plank wallrides on the world trail** (2026-11-30).
      **Berms** (`TerrainField.berm_style` / `berm_shape2`, `BMX_OLD_BERM3=1` or `TerrainField.OLD_BERM3` = Godot's v2): v2's face
      was a flat plane at the bank angle steepening only in its last metre, the rim 2.0-2.8 m above the trail centre on a
      knife-edge crest (~50 deg to -10 deg within 1 m), the back at the angle smoothstep happened to give, and a lip roll left
      standing where the bank fades out. v3: always some curve in the face (`bs_c` 0.3..0.8), the face's top held to
      `BERM_HMIN`..`BERM_HMAX` 0.6..1.45 m by the bank (the rim moves in, never inside 1.4 m), a wider rounded crest, the back
      at the dirt's repose (`BERM_REPOSE`: smoothstep at most ~31 deg) and the lip only on real berms. The slope at the racing
      line is unchanged (same bank, same ride there). Rims now ~1.8-2.3 m above the centre. Steep backs that remain are the
      hillside under the berm (the land itself falls 2-3 m within 7 m on the outside of those bends), not the berm. Test
      `BermTests` (Logs/berm_<n>_<eye|inside|low|high>[_v2].png, both shapes from the same spots); SimTests `BERMSEC_ONLY=1`
      (`BERM_SEED`, `BERM_N`): the bank along each bend, cross-sections every 0.5 m with face angles and the land under them.
      **Plank wall berms** (user: "add wall ride components into our road builder, here or there"; "this is not smooth"; "u get
      ejected"; "the bike sees it as one smooth berm, only visually wooden planks"). `WorldSetup.BuildWalls` marks a bend
      (`WallDesc` in FieldTables.walls) every `WALL_EVERY` 450 m at most (chance `WALL_CHANCE`): road / switchback / esses,
      radius 7-32 m, turning >= 0.9 rad, ridden at 5.5-15 m/s (VA x 1.4), a berm already on its outside (|BT| >= 0.12), not
      within 40 m of a route feature or a drop, the land behind it neither a hill nor a drop. **The ride sees one smooth berm,
      like every other**: `TerrainField.berm_shape2` with `bs_wall` (0..1, eased in / out over the stretch's first / last
      `WALL_EASE` 4 m): the trail's own berm grown to the wall's height (2.2 m, 2.8 for the taller kind), its face curving up
      to `WALL_MAX_SLOPE` 60 deg at the top, a crisp edge, dirt banked behind. No WallRide / IGround.cast / tilted frame on the
      world (the frame wall ride lagged a 76 deg face and launched riders; a mid-air speed jump came out of its state turning,
      F8 log ride_2026-11-30_00-22-15: 46 -> 63 km/h in a step). `Game/World/WallView.cs` only DRAWS: planks laid on the drawn
      ground (field + drawn_detail, 5-8 cm proud) from ~0.45 m up to where the face rounds over, then 35 cm past it along the
      face's steepest line (each +-1 cm, user); every plank random (hash of the wall + plank): width 11-17 cm, gap 1-4 cm, a
      lean of +-4 cm, its own piece of the Wood049 scan at real scale along its length, one of 5 wood tones (fresh .. grey)
      or 5 % an odd one (new pale, red stain, dark); a post behind every 8th plank; the riders' tyre rub as see-through dark
      streaks along the face (3-6 lines, own height / length / one of 3 strengths). Nothing is placed on them:
      `TerrainField.keep_out` (= built jumps + `wall_mask`) in GrassScatter, RoadRocks, MarkBake (tape stakes, flags, fences;
      tape colliders follow MarkBake.Plant), RoadBake paints dirt there. Tests: `TrailWallTests` (Temp/trail_wall_test.txt
      "seed index angle speed [follow lineOut]", e.g. "4242 1 0 12 follow 2.0": a pilot riding round the bend high on the
      outside; shots Logs/trailwall_<n>_*.png + the ride sheet): onto the wall berm ~1-1.5 m up at 43 km/h, no crash.
      SimTests `WALLS_ONLY=1` (`WALL_SEEDS`, `WALL_BIOME`, `WALL_LAND`, `WALL_AT=x,z`), `WALLREPLAY_ONLY=1`: `WALL_LOG=<F8 csv>
      WALL_T0 WALL_T1` replays a ride log's inputs on the real world headless; `WALL_SWEEP=1` rides every wall at 8 / 12 / 16
      m/s, 0-30 deg into it, low / high line (`WALL_NOWALL=1` = the same bends as plain berms): no crashes; at 16 m/s riding
      high both walls and plain berms throw the bike off the crest (~1 s air), at 8-12 m/s neither. The user's F8 run replayed:
      carves round, lean up to ~66 deg, no air. Not done: at 58 km/h steep berms (wall or not) launch you off the top (a berm
      question, not the wall's); berm faces over 45 deg still switch on the frame ride a little (tilt up to ~9 deg: if that
      ever throws a rider, cap the wall face at 45 deg or keep the frame for cast surfaces only); the frame ride's mid-air
      speed jump itself (BikeSim.Frame.cs `_to_frame` back to the world) is not fixed (playground walls); the playground's
      walls still use Levels/WallRide.
- [x] **Bars flop down tilted ground + narrow berms lock in harder** (2026-11-30, user: "shouldn't our bike steer a little by
      the lean of the terrain like in real life", "narrow parts' narrow berms should lock us in more"). (1) `BikeSim.self_steer`
      (in `_step_steer`, added to the steer target): the tilt the bike is NOT leaned into (bank - lean: upright across a side
      slope = all of it, leaned with a berm's face = none) turns the bars down it by `selfSteer` 0.15 rad x sin(tilt) x the
      front's load, full slow, x `selfSteerFast` 0 from ~36 km/h (at speed the lean carries it), eased 8 /s: the rider holds
      against it. 10 deg side slope hands off for 2 s: bars 1.1 deg, turned 14 -> 19 deg at 10 km/h, 6 -> 12 at 25, none at 40.
      `BMX_OLD_SELFSTEER=1` = off. (2) `narrow_k`: the trail's half-width under the bike (new optional contract `ITrailWidth`,
      answered by `WorldGround` from `TerrainField.q_w`; other grounds ride as wide) from 1.35 m down to 0.45 m makes bankLock
      x (1 + `narrowLock` 2) and its hold x (1 + `narrowLockHold` 1). 18 deg bank at 8 m/s, steer in then let go: 30 deg/s of
      turn after (wide) -> 37 (0.9 m) -> 43 (singletrack); steering out still lets go at once. `BMX_OLD_NARROWLOCK=1` = off.
      P panel group Ground. SimTests: `BERM_ONLY=1` prints `SELFSTEER` / `NARROW` lines; `Program.Main` now hands the BMX_*
      env switches to the ride (`Env.lookup`: nothing set it, so BMX_OLD_* never worked in SimTests); `WALL_TUNE=k=v,...` sets
      ride values for the wall sweep. Wall sweep (`WALLREPLAY_ONLY=1 WALL_SWEEP=1`): 0 crashes. Found doing it: the 16 m/s
      high line on wall berm s3725 (seed 4242) is a knife edge: bankLock 0.60 -> 0.62 alone crashes it (a flop of 0.05 at
      speed did too). Not ridden by the user yet; the Godot traces are unchanged by this (they ride no tilted ground).
- [x] **Corner press, pad X** (2026-11-30, user: "hold X, he extends the legs in corners, resists the centrifugal force, pump a
      little like a real rider"; "X on pads only, so we don't trigger a hop by accident"). On a pad X is no longer hop: it is the
      `press` input (`InputReader`); the hop / pop on a pad is the right stick (pull back = load, snap forward = pop), keys keep Space.
      `BikeSim.press_k` (eased over PUMP_STROKE_T) pushes the legs' stroke toward straight (`pleg` target max(stick forward, press))
      and holds them against the turn's load (leg rest + `cornerPressExt` 0.08 m, stiffness x(1 + `cornerPressStiff` 2)); the legs'
      pump now counts the turn's extra load (sqrt(g^2 + lat_a^2) - g, x `cornerPump` 1) on top of the ground's curve, so pushing as a
      turn loads and letting go as it eases gains, a press held through a steady turn gains nothing (honest work, not a bonus). It
      works anywhere on the ground (rollers / dips pay by the same rule), puts the cranks level while held (attack stance, not
      the outside pedal down), feeds `bermPump`, tucks in the air (no hop buffered) and gets up after a crash. Never starts a hop. P panel group Balance &
      pump (`cornerPress` 0 = off), `BMX_OLD_CORNERPRESS=1` = off. SimTests `PRESS_ONLY=1` (flat slalom, 6 turns at ~1 g from
      36 km/h): legs mid-turn -3 cm hands off -> +7 cm pressed; end speed 16.43 hands off, 16.29 held, 16.68 km/h pumped; no air.
      Full SimTests output identical with / without. Not ridden yet; Unity compile of InputReader not checked (dotnet builds Sim
      only); drawn: the ready stance trail riders cruise / descend in (RiderPose pose input `press`: hips up `pressTall` 0.08 m and back
      `pressBack` 0.03 m, chest up with them so the torso stays tipped forward, the corner crouch x0.2; P panel Corners: rider); keyboard has no press key.
- [x] **Springs: bumps eject you, hops and landings spring** (2026-11-30, user: "drive into a bump leaning back, it shoots you up
      like a spring, so satisfying, we don't have this at all", "from flat the rider depresses the bike, the springs shoot him up",
      "landing on the back tyre no springy", "all is stiff"; MX vs ATV preload, Trials' soft bike). `BikeSim` SPRINGS block
      (`_spring_step` after the suspension substeps, `_spring_throw`): the rider presses the bike down into its suspension
      (`spring_push` = weight back on the ground (right stick / arrows back) or a crouch, x `springPush` 0.9 g on the frame); what the
      GROUND then presses the rear in past its rest while the rear wheel is being pushed up (a bump's face) or just after a landing is
      stored; as the rear springs back out over the crest (or after the landing's squash) it comes back as one throw up for rider +
      bike (`springKick` 3.5 m/s x how hard x how far back, max `springMax` 2.6), lifting the nose with the weight back
      (`springNose`; not in a manual, the front is up already); off the ground before it sprang back = thrown at take-off; landings
      give `springLand` 0.35 of it (the rear-wheel bounce). A hop from flat: the squat let go adds the springs' share to the legs'
      push (`_sp_hop`). The throw adds lift without turning the speed upward; off a spotted built lip it goes along the take-off line;
      built jumps taller than 0.6 m get no push (sized for the designed pop: dj_video at its 9.3 m/s design speed flies as before).
      Weight back keeps the hands-off absorb of small lips out. Livelier suspension everywhere: rebound damping x `springRebound` 0.8,
      x `springRebLand` 0.6 just after a landing. Drawn: the push as the squat (`preload`), the throw as the stretch / stand-tall
      (`extend`, `popFx`). P panel group **Springs**; `BMX_OLD_SPRING=1` = none; `BMX_SPRING_PROBE=1` = `SPRING` lines. SimTests
      `SPRING_ONLY=1` (`SpringCheck`; `SPRING_TUNE=k=v`): one roller, stick back vs hands off: 25 cm @25 km/h 0.32 -> 1.05 m high,
      35 cm @32 0.71 -> 1.35, 50 cm @40 1.34 -> 2.3 (half back 3.2), 15 cm @43 0.17 -> 0.55; hop from flat 0.37 -> 0.52 m (rear squats
      15 % of its travel first); 1 m ledge weight back: up speed after touch-down 1.3 -> 1.8 m/s, no crash. Every Godot reference trace
      now differs a little (the rebound: 2-7 mm on flat runs), `washboard` too. Not ridden yet; Unity compile of RiderView not checked.
      **Leaning back is a lean, not a jump** (same day, user: "why does he do the jump anim when I hold the right stick back over
      rollers"): the stick held back was a crouch for its first 0.9 s, so riding into a roller with it back armed the lip pop (and its
      jump poses). Now it is a crouch only for `SPRING_LEAN_T` 0.3 s (a quick pull = the stick hop's load, as before); held longer it is
      `spring_lean`: no wind-up (`prep`), no rider's own pop, drawn in the weight-back pose with no squat / stretch, the springs throw.
      The throw also fires once the shock gave back 40 % of the charge (slow rollers sprang back before the crest). SpringCheck holds
      0.7 / 0.5 of the stick (past 0.75 the slow manual starts and loops out, as before): 25 cm @25 km/h 0.30 -> 0.78 m, crouch 0 / no pop.
      **You fire it** (same day, user: "he should only jump when I push the stick back up out of the hold, that's how others do it"):
      no automatic throw any more. Held back, the springs load (the bump's face / the squat) and he rides over; letting the stick come
      forward out of the lean (`_sp_bk_hi` - stick > 0.45) throws it: what the ground pressed in, best let go on the crest (x down to 0.4
      by `SPRING_HOLD_T` 0.6 s after it), up to 0.15 s after the wheels left still counts; on flat ground the squat let go is a hop
      (`_hop_begin` + the springs' share). Landings still bounce by themselves. SpringCheck: 35 cm roller @32 km/h hands off 0.70 m, held
      through 0.73, let go on the crest 1.70, late 1.59; lean 1 s on flat + let go 0.59 m (nothing before). Holding back right through
      the flight still noses up into the landing and loops out (air control, unchanged).
      **Push up, not let go** (same day, user: "it still jumps when I release the pull back", "and when I'm wheelieing and releasing"):
      the throw needs the stick PUSHED forward past `SPRING_FWD` 0.65 within `SPRING_FWD_T` 0.3 s of the lean (a let-go springs back to
      ~+0.35: nothing), and never in a wheelie (`man_a` >= 0.08: pushing forward sets the front down). SpringCheck: let go 0 throws on
      every bump / flat / wheelie, pushed up on the crest 35 cm @32 km/h 1.67 m, flat lean + push up 0.36 m.
      **On every jump, like MX vs ATV / Descenders** (same day, user: "is this how other games do it?"): the 0.6 m built-jump cut-off
      (left from the automatic throw) is gone. At a spotted lip (or the front just over its edge, or 0.15 s after take-off) the push-up
      gives `springLip` 0.6 of the throw, full within `SPRING_LIP_ON` 0.08 s of the edge, x0.3 pushed `SPRING_LIP_EARLY` 0.3 s earlier,
      along the take-off line, nose lift x0.3. A wheelie over a bump / lip may pop (the block is only without a ground charge). JUMP_ONLY
      `JUMP_MODE=spring JUMP_PUSH=<m before the lip>`: dtable_36 @10 m/s pop 7.1 m -> pushed at the edge 8.2 m, early 4.1; dtable_43 @12
      7.6 -> 9.3 (still on the landing); dj_video @8 hands off / pop case the landing's face, pushed on time 6.0 m (past the landing),
      just after the lip 4.4 m on it. No crashes.
      **Fitting it in** (same day, user: "do 1-6"): (1) a quick pull back with a bump / roller / lip just ahead (`_bump_ahead`: the
      ground 0.6-1.2 m + 0.15-0.6 s ahead rises past 6-14 cm, or a lip within 0.8 s) loads the springs instead of arming the manual
      (quick pull 0.8 s before a 30 cm roller: manual 11 deg -> 0). (2) HUD `Game/SpringBar.cs` (OnGUI, above the balance bar):
      SPRINGS, fill = what a push-up throws now (`spring_ready`, from `_spring_est`), green + "PUSH" when it's the moment
      (`spring_cue`: the crest / within ~0.1 s of a built lip's edge), "SPRUNG" on a throw. (3) One move: the push-up = the springs'
      throw + the legs' pop (`springLegs` 0.5 via `_pop_now`, once, unless the stick hop already popped that step); a throw counts as
      the hop gesture (`gest_hop`: no flip throw from the push). (4) A lean held from the ground doesn't tip the nose up in the air
      until the stick moves (`_lean_lock`), and a held lean throws no back flip on lips under `FLIP_LIP_MIN` 0.6 m (rollers / bumps:
      it's the preload; built jumps still flip): held back through a 35 / 50 cm roller flight was LOOPED OUT / HEAD HIT, now rides
      out. The built-lip share (`springLip`) only on lips >= 0.6 m. (5) Feel macros: Air x springKick^0.6 / springLip^0.5, Flow x
      springKick^0.4, Plush x springRebound / springRebLand^-0.4. (6) No test rider in Unity yet: `SpringCheck` now runs in the full
      SimTests (`SPRING PASS`). Not ridden yet; SpringBar not compiled / seen in Unity yet.
      **Wheelies saved, not looped** (same day, F8 ride_2026-11-30_03-36-48: 4 x LOOPED OUT!, full stick back 0.6-1 s from a stop on a
      15 deg descent, the front still rising after letting go; old code the same): the momentum manual past the balance point fades the
      stick's lift toward the loop-out (`manEdgeFade` 0.5), eased off / let go the rider catches it (`manCatch` 9), held full back at the
      edge he hangs it there `manEdgeHold` 1.5 s first. Full back 0.7 / 1 / 2.5 s: was LOOPED OUT, now held at ~50 deg; 3.5 s loops.
      MANUAL_ONLY: feather / tap unchanged, slowback no longer crashes. `BMX_OLD_MANCATCH=1` = before.
      **Bumps spring by themselves too** (same day, user F8 ride_2026-11-30_10-58-57: keyboard, W / A D / Shift only, never the
      body keys, "still stiff"; research: a lively rear rebound kicks a real bike up off bumps and lips (Fox / EMTB: "pogo
      stick", "bucking"), and MX vs ATV / Trials give a small pop by themselves with the preload as the big one): hands off a
      bump's face charges the springs at `springAuto` 0.25 of the push's weight and the rear springing back out past the crest
      throws it (`_sp_auto`, no nose lift, no HUD cue). Not on built lips >= `FLIP_LIP_MIN` (they fly exactly as before), not
      with the weight forward (soaks it), not in a wheelie; any lean while it loads makes it the player's move. SpringCheck
      hands off: 25 cm @25 km/h 0.30 -> 0.36 m, 35 cm @32 0.70 -> 0.89, 50 cm @40 1.30 -> 1.64, 15 cm @43 0.17 -> 0.22; pushed
      on the crest unchanged (0.90 / 1.67 / 1.59 / 1.19: on the 50 cm roller at 40 km/h hands off and pushed are now about the
      same, the push there was always weak). `BMX_OLD_SPRINGAUTO=1` = none. Full SimTests: same failures as before.
      **No tuck on bump hops** (same day, user: "he pulls the bike frame up at the highest point" riding bumps hands off): the
      hands-off throw no longer plays the pop's stand-tall (`spring_fx` 0 for "auto", no hop gesture), and the automatic air
      tuck (`autoTuck`) comes in with the whole predicted flight (air_time + _land_t): none under 0.6 x `tuckFlight` 0.75 s,
      full from it (bump hops skimmed on straight-ish legs, real jumps tucked as before). dtable_36 0.72 -> 0.71 s air.
      Then (user: "he still does some tuck"): a 35 cm roller flies 0.74 s, so flight length alone still tucked it (air_pull 0.49).
      Now off a built jump's lip (lip_h >= FLIP_LIP_MIN at take-off, `_tk_built`) the tuck is as it always was; off natural bumps /
      rollers none unless the flight is longer than `tuckFlight` 1.0 s (full 0.3 s later). SpringCheck hands off: tuck 0 on every
      roller; dtable_36 / dtable_43 / dj_video fly exactly as before this work.
      Then (user: "he must tuck only when preloading, why allowed on built jumps?"; MX vs ATV / Descenders / Riders Republic
      hold a neutral stance in the air, the pull-up is the player's move): the automatic tuck (`autoTuck`) only on a flight the
      player loaded - his own pop / pump at the lip (`pro_flight`) or his spring push-up (`_sp_player_t` < 0.4 s at take-off);
      hands off nowhere, built jumps too (`tuckFlight` removed). The stick back / hop still tuck any flight. Hands off dtable_36
      0.72 -> 0.68 s air, lands 4.9 m out (on its landing); popped 1.08 s, tucked as before.
- [x] **Rocks: the middle tier, like games** (2026-11-30, user F8 ride_2026-11-30_11-22-13: "why did it glitch over the rock so
      much?"). Found (SimTests `WALLREPLAY_ONLY=1 WALL_ROCKS=simX,simZ` now bakes the game's RoadRocks domes into the replay,
      `WALL_DBG=t0,t1` prints every step): a ~20 cm brink stone at 44 km/h pushed the front wheel up at 11 m/s, the fork went
      17 -> 95 % of its travel in 1/60 s and threw the frame up, then the rear hit the same stone and the shock (91 %) threw the bike
      up at 4.3 m/s, 0.76 s in the air (before the springs' livelier rebound: ~3 m/s, 0.62 s). Not the rim-strike rule, not the
      springs. Games split rocks in tiers: pebbles nothing, stones you roll over a jolt, boulders real obstacles. Now stones under
      `RockDomes.SOAK_MAX` 0.45 m (= BikeSim CLIMB x RWF, what the obstacle step already rolls over) are felt by the ride at
      `RockDomes.Soak` 0.3 of their height (WorldGround.height / land_height; the drawn tyres / feet read `FullHeight`, the whole
      stone), and `BikeSim._rock_jolts` gives each wheel crossing one the jolt: speed x(1 - `rockLoss` 0.03 x h/0.3, rear 0.6 of it),
      a kick up that wheel `rockKick` 1 m/s x h/0.3 (the fork / shock soak it), shake + rock chips (`rock_jolt` for drawing).
      Boulders unchanged (walls / BONK). P panel group **Rocks** (`rockJolt` 0 = no jolt). `BMX_OLD_ROCKSOAK=1` = before. The F8 hit
      replayed: peak up 4.3 -> 0.5 m/s, no air, 44 -> 37 km/h over two stones in 0.5 s. Full SimTests: same failures as before. Not
      ridden yet; the drawn tyre lift over the full stone (fit_wheels) not checked in the editor.
- [x] **Landings: angled, nose-high, soft** (2026-11-30, user: "landings still so stiff", "at an angle they look weird, impossible";
      F8 ride_2026-11-30_11-22-13; research: games grade by angle and let a crossed-up landing sort itself out over 0.15-0.3 s with
      tyre scrub - Supercross was panned for snapping it -, ease a predictive landing help on that backs off for the player, and
      get the softness from the rider's legs). Found: touch-downs 35-61 deg nose up on the rear wheel only (the help let go the
      moment the stick was touched, even pushed forward), a 21 deg crossed-up landing turned the travel in ONE step (landCarve /
      the sideways catch), the legs braced x5 for 0.35 s after every touch-down and ran out at 20 cm from 1.5 m drops.
      (1) `_land_ease`: the carve / catch hand their turn to `_lc_left`, the travel follows over `landEase` 0.22 s (exponential),
      speed and grading as before (`BMX_OLD_LANDEASE=1`). (2) The landing help (rate_on block) only switches off with the stick held
      AGAINST the landing; past ~20 deg off the slope the rider levels it harder (`airLandHigh` 0.9) and from earlier (window x1.75)
      (`BMX_OLD_LANDLEVEL=1`). AirCheck back0.5 (stick back 0.5 s, let go): LOOPED OUT -> lands, 11.3 -> 9.8 m/s; backhold (held)
      still loops out. (3) Legs: progressive (x(1 + 3 bend^2)), the brace `landBrace` 1.5 (was 4), rising out of a landing damped
      x`landRise` 2.5, `landLegs` 0.08 m more bend while soaking a landing (RiderView draws it); `springRebLand` 0.6 -> 1.0 (the
      livelier post-landing rebound of the springs work is off) (`BMX_OLD_LANDSOFT=1`). LANDBODY_ONLY: legs no longer run out on
      2-4 m drops (legs-ran-out 1.9 / 3.2 / 4.3 -> 0 m/s), 4 m heavy 0.37 -> 0.10. NOT fixed: the bike still rebounds up at
      ~1.5-1.9 m/s into the rider ~0.07 s after touch-down (light frame between the suspension and the legs; neither rebound nor
      high-speed compression damping changes it much: springRebLand 2.0 / damperBlow 1.0 only to ~1.5). P panel group **Landing**.
      SimTests: same failures, one more Godot trace drifts (10). Not ridden yet.
- [ ] **Lock audit** (2026-11-30, user: "anything left locking us, no smooth fluid air motion?"; research: MX vs ATV All Out / Trials:
      the stick is a torque that carries, nothing snaps or overrides held input, assists only near the landing, the rider loose;
      MXGP 26 / Supercross 25 reviewed as stiff, snapping out of scrubs / whips). Found 15, fixed one at a time (user tests each):
      **1 whip let go** (done): letting go dropped `tw_lim` with `whip_t` in one step and the clamp cut the twist to it with its speed
      zeroed; the limit now never sits inside the twist (`BMX_OLD_WHIPSNAP=1`). AirCheck new mode `whiplip` (+ `twistStep` = largest
      one-step twist change): 6.9 -> 1.5 deg. **2 one air-control mode switch** (done): the assists let go at 0.15 of the stick
      but the momentum control latched on at 0.25 and its tilt / roll / yaw laws switched in one step; now one threshold (0.15) and
      `_air_touch_k` blends it in over `AIR_TOUCH_BLEND` 0.15 s (`_touch_ar()`; `BMX_OLD_AIRMODE=1`). AirCheck: held lay-over at the
      limit rollStop 132 -> 14 rad/s2, whiplip landing 9.2 -> 10.3 m/s, yawhold lands forward (6.3 m/s, was -6.9); short inputs turn
      ~10-15 % less (back0.5 max 76 -> 67 deg, yaw0.4 46 -> 38). **3 hands-off spin** (done): flights without the right stick stopped
      the lip's spin at airSpinStop 3 /s; now it carries at airPitchCarry like the stick's (`airHandsCarry` 1, `BMX_OLD_HANDSSPIN=1`).
      Measured: almost no change (JumpCheck hands off: the spin left at touch-down <= 0.2 rad/s either way, same landings) - the
      hands-off "rails" are the float spring (item 11: airFloatK x1.8 hands off), not the spin. **4 landing upright** (done): in
      momentum mode standing the bike up for the landing ran at up to 90 rad/s2 with no speed cap and took 0.8 of a let-go lay-over;
      now it rolls back no faster than `airRollRate` and `airLandStraight` 0.8 -> 0.6 (`BMX_OLD_LANDUPRIGHT=1`). AirCheck: lean0.4
      rollStop 65 -> 46 rad/s2, lean at touch-down 26 -> 44 deg; whiplip 65 -> 44, 20 -> 39 deg; no crashes. (0.8 + the cap alone: the
      jolt stayed 65.) **5 landing help vs carried spin** (done): it stopped all of air_w in its window; now only the spin turning
      the bike away from the landing slope, or past it by touch-down (`BMX_OLD_LANDSPINSTOP=1`). AirCheck unchanged (no case there
      carries a spin onto the landing). **6 air pose at touch-down** (done): RiderView zeroed the drawn tuck (`airPull`), the body's
      tilt / whip counter-twist (`_atilt_s`, `_awhip_s`) and the air lean (`_blat_s`) targets on the frame `st.air` cleared (the whip
      twist unwound in ~60 ms while the travel eases over landEase 0.22 s); they now fade with the air blend `ak` (air_k, ~0.25 s)
      (`BMX_OLD_AIRPOSESNAP=1`). Drawing only; compile-checked in the editor only. **7 held steer** (done): A / D or the left
      stick held from the ground faded out after 0.3-0.6 s of air; now it keeps working (`airSteerHeld` 1, 0 = the fade;
      `BMX_OLD_STEERLOCK=1`). **8 popped lip's nose-up spin**: left as it is on purpose (matched to the video: a popped lip goes
      nose-down from the moment the rear leaves). **9 carry** (done): airPitchCarry / airRollCarry / airYawCarry 1 -> 0.5 /s (a let-go
      spin keeps ~61 % after 1 s, was ~37 %). **10 ground** (done, defaults only): barSpeed 28 -> 45 (Tune.FOLLOW, follows steerEase),
      turnWeight 0.09 -> 0.05, narrowLock 2 -> 1. CORNER_ONLY / AirCheck: no crashes, same turn rates; full SimTests unchanged. Left:
      the camera's touch-down heading snap past 1.6 rad (ChaseCamera), BikeDraw _piv_c / _lift_s big-jump snaps, the hands-off float
      spring (airFloatK x1.8 hands off: item 11). **11 hands-off float** (done): the float spring was x1.8 stiffer hands off (on
      rails); now x`airFloatHands` 1 (`BMX_OLD_FLOATSTIFF=1`). JumpCheck hands off: same landings (+-1-2 deg), mid-flight the bike lags
      / swings more (50 %: dtable_36 3 -> 8 deg, dtable_43 12 -> 15, dtable_66 7 -> 12).
- [x] **Overcook on keys** (2026-11-30, user F8 ride_2026-11-30_12-50-48: two FRONT WASHED OUT at 58 / 39 km/h, leaned 50-60 deg on
      20-30 deg berms, both ~0.3 s after flipping the steer to come out). Keyboard A / D is always full lock, so with overcook (the bars
      follow the stick past the grip) every fast turn asked the front ~2-3.8x its grip and filled the wash-out meter; a pad feathers.
      Now `_overcook_k()`: a pad gets `overcook`, keys `overcookKeys` 0 of it (the turn held to the grip as before overcook;
      `BMX_OLD_OVERCOOKKEYS=1` = keys like a pad). The F8 replayed (WALLREPLAY, 17 s): steps past the wash line (front_use > 1.7)
      308 -> 32, max 3.8 -> 3.0 (one spike at 173.07). Today's steering defaults were checked: barSpeed / turnWeight / narrowLock back
      to the old values give the same front_use (not the cause). WallReplayCheck WALL_DBG lines print `fuse` (front_use).
 hands-off / keys flights
      keep the lip's spin (airSpinStop), 4 the landing upright (land_st) not overriding a lay-over / rate-capped, 5 the landing help
      stopping only spin away from the landing, 6 RiderView air pose (airPull, _awhip_s, _atilt_s) easing off at touch-down; then
      7 held steer from the ground, 8 popped lip's nose-up spin, 9 carry drag 1 /s, 10 ground steering lag / narrowLock / camera.
- [x] **Video reference skeleton + dj_video re-measured** (2026-11-30). `tools/video_pose.py` (MediaPipe Pose, Apache 2.0;
      venv + `pose_landmarker_heavy.task` under `%LOCALAPPDATA%\RunoutTools`): video stretch or a contact sheet (`--grid c,r`)
      -> joints.csv, angles.csv (torso from upright, hip / knee / elbow, leg extension, head, feet->hands line), sheet.png,
      overlay.mp4; restarts tracking at camera cuts, flags frames whose body proportions jump (`ok`). Our grey mannequin
      only tracks in tight crops (no face). Pop jump of hLL72gTTkqI (13:59) vs AirTests dj_video pop (sheet of 2026-11-29
      00:36): take-off matches (upright behind the steep bike), but the real rider folds forward + tucks (knees ~90-100)
      and levels the bike from ~30 % of the flight, ours stays tall on a 55-67 deg bike until ~60 % and does it all in the
      last third; landing torso real ~80 deg, ours ~68. Not retuned yet. The jump itself, measured off a fixed side
      camera (wheel 0.73 m = 211 px): face curved all the way from ~20 deg at its foot to 42 at a short plank lip 1.3 m up,
      2.1 m long; lip -> knuckle 2.1 m; landing mound 1.6 m, face ~28 deg; run-out at run-in level. `JumpDesign` gained
      `face = "arc"` + `base_deg` (a kink at the foot, then one radius to the lip; default "clothoid" = every other jump
      unchanged) and dj_video uses it (was: clothoid from flat, R 1.5 m, then 1.4 m dead straight, 1.45 m lip, 35 deg
      landing). SimTests: only the PLAYGROUND reference check now flags dj_video (Godot has the old shape, expected).
      **Flight matched + three fixes (same day).** Video time scale from the hips' parabola: shot ~127 fps, played x4.2
      slower; the real take-off (rear wheel off the lip) is ~1.3 s of video after the front leaves (the first pitch numbers
      mixed the wheels up): real flight 0.78 s, 4.2 m/s across, hips leave at 35 deg; the bike turns nose-down at once
      (39 -> 13 deg in 0.23 s) to the 28 deg landing slope. The sim loses more on that face than JumpDesign assumes: the DH
      matches the real flight at run-in 9.3 m/s (AirTests `v=9.3`; default rider 9.4 in SimTests `JUMP_ONLY=1`, `JumpCheck.cs`:
      a playground jump ridden headless on the course ground, pitch through the flight + PULLP). Fixed: (1) `air_tilt_v`'s
      speed cap was `rate x tanh(v / rate)` every 480 Hz substep: it acted as drag, the bike never turned against the body
      faster than ~0.9 of `airTiltRate` 2.2 rad/s; now the push fades as it nears the cap (`BMX_OLD_TILTCAP=1`). The air roll /
      whip-yaw caps have the same pattern at 120 Hz (top out ~2/3 of their sliders): left as tuned. (2) A popped lip
      (`pro_flight`) kept the face's nose-up spin and soaked the nose-down; now the other way round (`BMX_OLD_PROSPIN=1`).
      (3) BikeDraw's air offset kept following the rider's body after touch-down: soaking the landing pushed the drawn bike
      up, both tyres 10-30 cm over the ground; now it only eases out on the ground (`BikeDraw.OldAirOffset`). AirTests LANDLOG
      prints `gapF` / `gapR` (each drawn tyre's least clearance to the course, m), `lift`, `airDy`, `piv`. dj_video at 9.3:
      rear first ~4 deg off the slope, tyres 0-3 mm from the ground, rolls out, no bounce (was 38 deg nose-high, a bounce off
      the knuckle, tyres floating). SimTests: same failures; traces `crest_jump` 0.93 -> 0.09 m, `rollers` 0.21 -> 0.31,
      `drop` 1.90 -> 1.86. Not done: the rider pose (torso still upright where the real one folds ~80 deg over the bars).
- [x] **Instant replay** (2026-11-29, user: "all that the big boys have", "bulletproof"; `Game/Replay/`). Always recording
      WHAT IS DRAWN (`ReplayTrack`): the bike's and the rider's whole hierarchies at 60 Hz, the last 5 minutes (~8 MB a minute):
      roots in absolute sim coordinates (floating-origin safe), the rest as locals, per segment only the nodes that moved off
      their base (append-only), scale for the few that scale, on / off masks on change, a new segment whenever the hierarchy
      changes (never a part on another's track); per sample a sound row (what RideAudio reads off the sim) + RideAudio's
      one-shots as events (`RideAudio.Rec`); the physics' whole state 4 times a second (`SimState`: every BikeSim field by
      reflection, containers copied INTO the sim's own objects). **I / pause menu > REPLAY** opens it on the last 10 s: the
      ride holds (`SimHost.hold`, Time.timeScale 0: dust / grass / water freeze), the recording is drawn on the real bike +
      rider, `ReplayCam` looks at it: DIRECTOR (cuts by itself), TV (trackside cameras placed where the rider WILL be, zoomed
      on him, cut when he has gone by or the view is blocked), CHASE, SIDE, ORBIT, DRONE, HELMET, FORK CAM, FREE (editor-style
      fly, 600 m leash); HDRP depth of field on the rider (F). Space play / pause, ← → tap = a frame (paused) / 5 s, held =
      rewind / forward 3x..32x, ↑ ↓ slow motion 0.05..2x, Home / End, timeline click / drag (airs gold, crashes red, hard
      landings white, highlights blue), G highlights (airs + crashes, slowed through the air / into a crash, DIRECTOR cams),
      L letterbox, H UI full / minimal / none, Z X field of view, mouse right drag / wheel turn + zoom, R reset the view,
      **Enter = ride from here** (the nearest physics state at or before the playhead put back, what came after dropped),
      K save (`<persistentDataPath>/replays/*.replay`: gzip, versioned, end marker, every count range-checked; parts found
      again by path), F12 photo (2x), I / Esc back. Pad: A, D-pad, LB RB, Y, right stick, triggers, R3, X, L3, View, B.
      Main menu > REPLAYS lists the saved ones (newest 8): picking one builds its world (seed / biome / route style from the
      file) and plays it; back = the menu. Sound: forwards at 0.6..1.6x RideAudio runs on the recorded state
      (`RideAudio.replayDt`) + its one-shots again; otherwise quiet. Closing puts back exactly what was there (the live pose
      = the last sample, the physics' state restored: the replay wrote the sound state into it); an exception anywhere in
      the replay closes it cleanly. Busy guard: the key that closes it doesn't also pause / reset the ride. Test
      `ReplayTests` (Logs/replay_cams.png: every camera). Not done: video export, world state in a replay (torn tape,
      ruts, dust stay as now), the crashed bike + ragdoll from "ride from here" inside a crash (it rides on from the last
      moment before), replays of other bikes (paths must match the scene's bike).
- [x] **Shorts, belt, bike pass** (2026-11-30, stand-ins until the user's Marvelous Designer cloth: the T-pose body for it is
      exported to `marvelous/rider_tpose.fbx` / `.obj`). `Game/Rider/RiderPants.cs`: a second skinned mesh grown out of the
      body's own lower half (same bones + weights: bends exactly with the legs, no sim), cut at the waist (hip joints + 0.12 m)
      and just below the knee (`shorts`, `belowKnee`; off = trousers to the ankle), subdivided to ~1.5 cm, eased out along
      the normals (baggy, flaring to the hem), drape-smoothed, irregular hanging folds; UVs per leg panel in metres; the
      denim scan (Art/Textures, its normal maps now import as normal maps). `Game/Rider/RiderBelt.cs`: webbing belt fitted to
      the waist's cross-section, skinned to the hips + spine only (the thighs' weights pulled a flap out when sitting),
      buckle at the front (front from the feet), a carabiner on the right hip, a ball chain and a "RUNOUT BIKE PARK" season
      pass (printed in code, Barlow): 7 Verlet points pinned to the belt each substep (240 Hz), quadratic drag through still
      air + turbulence, kept out of the thigh / shorts, the card twists on a damped spring. At ~40 km/h the card streams
      85-105 deg back and flaps. The belt is fitted snug to the torso's own shape at its top and bottom edges (on the skin, 2.5 mm; over shorts if worn). The shorts are OFF (user, same day: `RideBootstrap.pants` false, waiting for the Marvelous Designer cloth). RideBootstrap `pants` / `belt` toggles, `pantsFabric`, `pantsColour`. Tests `PantsTests`,
      `BeltTests` (Logs/pants_*.png, belt_*.png). Not done: the denim reads darker where the two leg panels meet on the bum,
      no collision with the bike / saddle, ragdoll not checked, not ridden by the user yet.
- Note: keep the project on a short path (D:\Runout): deep paths hit Windows' 260-character limit in HDRP's import.

## Commands
```powershell
# open the project
& "C:\Program Files\Unity\Hub\Editor\6000.3.10f1\Editor\Unity.exe" -projectPath D:\Runout\unity
# bootstrap / compile check, headless
& "C:\Program Files\Unity\Hub\Editor\6000.3.10f1\Editor\Unity.exe" -batchmode -projectPath unity -executeMethod Runout.EditorTools.ProjectBootstrap.Run -quit -logFile unity/Logs/bootstrap.log
# play-mode tests, headless
& "C:\Program Files\Unity\Hub\Editor\6000.3.10f1\Editor\Unity.exe" -batchmode -projectPath unity -runTests -testPlatform PlayMode -testResults unity/Logs/playmode.xml -logFile unity/Logs/playmode.log
# physics checks (no Unity needed): C# 9 build of Assets/Runout/Sim + the Godot reference traces
dotnet run --project unity/SimTests
# new reference traces from Godot (after a physics change on purpose)
& "C:\Users\Luka\Godot\Godot_v4.7.2-stable_mono_win64\Godot_v4.7.2-stable_mono_win64_console.exe" --headless --path godot res://tools/port_trace.tscn -- out=<repo>/unity/SimTests/ref
```
      **Steep-slope hitches** (same day, user: "on slopes or curves that are steep angle something is calculating"; F8 logs:
      every 92-181 ms frame on a step with `frame_tilt` > 0): past 45 deg the ride reads the ground through `BikeSim.Frame`'s
      FrameGround, and each of its ~92 reads a step walked 9 m down its tilted ray in 12 cm samples from 4 m up + 10 bisections
      (~4,200 land samples a step, 32x a level step; Unity then ran extra steps to catch up). Now the walk starts just above
      where the step's last read met the land (same sample grid) and the 12 cm bracket is closed by Illinois regula falsi to the
      same 0.12 mm. SimTests `WALLREPLAY_ONLY=1 WALL_SWEEP=1` prints `STEPTIME`: tilted step 2.86 -> 0.52 ms (level 0.09), all
      72 sweep runs identical; full SimTests identical except trace `drop` 0.02 mm. `WALL_TIME=1` = per-step ms of a log replay.
