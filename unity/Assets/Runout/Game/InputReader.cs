using Runout.Sim;
using UnityEngine;
using UnityEngine.InputSystem;

namespace Runout.Game
{
    /// Input System -> RideInput. Default layout = the Godot game's (MX vs ATV on PC): WASD the bike,
    /// arrows the rider's body (= the pad's right stick). Rebinding: InputActionRebindingExtensions later.
    public sealed class InputReader : MonoBehaviour
    {
        InputAction _pedal, _brake, _brakeF, _brakeR, _steer, _hop, _press, _sprint, _body, _gearEasier, _gearHarder;
        bool _pad;
        /// the ride (its state shapes the controls as Godot's Game._read_input does: in the air, at a lip)
        [System.NonSerialized] public BikeSim sim;
        [Tooltip("pad steering curve (Godot Settings pad_expo): the first stick travel tips the bike in gently")]
        public float padExpo = 1.8f;
        [Tooltip("steering response (Godot Settings steer_sens)")]
        public float steerSens = 1.0f;
        const float KB_SIDE = 0.75f;   // the arrow keys' side lean: short of the stick's spin edge (BikeSim SPIN_EDGE 0.85)

        void Awake()
        {
            _pedal = Axis("pedal", "<Keyboard>/w", "<Gamepad>/rightTrigger");
            _brake = Axis("brake", "<Keyboard>/s", "<Gamepad>/leftTrigger");
            _brakeF = Axis("brakeFront", "<Keyboard>/ctrl", null);
            _brakeR = Axis("brakeRear", "<Keyboard>/alt", null);
            // pad X = press (BikeSim press_k: legs pushed straight against a turn's load), never a hop: on a pad the hop / pop is the
            // right stick (pull back = load, snap forward = pop), so leaning on the corner can't hop you by accident. Keys: Space = hop.
            _hop = Axis("hop", "<Keyboard>/space", null);
            _press = new InputAction("press", InputActionType.Value, "<Gamepad>/buttonWest");
            _sprint = Axis("sprint", "<Keyboard>/shift", "<Gamepad>/buttonSouth");
            // gears (Godot gear_easier / gear_harder): Q / LB = a bigger cog, E / RB = a smaller one
            _gearEasier = new InputAction("gear_easier", InputActionType.Button, "<Keyboard>/q");
            _gearEasier.AddBinding("<Gamepad>/leftShoulder");
            _gearHarder = new InputAction("gear_harder", InputActionType.Button, "<Keyboard>/e");
            _gearHarder.AddBinding("<Gamepad>/rightShoulder");

            _steer = new InputAction("steer", InputActionType.Value);
            _steer.AddCompositeBinding("1DAxis").With("Negative", "<Keyboard>/d").With("Positive", "<Keyboard>/a");
            _steer.AddBinding("<Gamepad>/leftStick/x").WithProcessor("invert");

            _body = new InputAction("body", InputActionType.Value);
            _body.AddCompositeBinding("2DVector")
                .With("Up", "<Keyboard>/upArrow").With("Down", "<Keyboard>/downArrow")
                .With("Left", "<Keyboard>/leftArrow").With("Right", "<Keyboard>/rightArrow");
            _body.AddBinding("<Gamepad>/rightStick");

            foreach (var a in new[] { _pedal, _brake, _brakeF, _brakeR, _steer, _hop, _press, _sprint, _body, _gearEasier, _gearHarder }) a.Enable();
            InputSystem.onActionChange += (o, c) =>
            {
                if (c == InputActionChange.ActionPerformed && o is InputAction act && act.activeControl != null)
                    _pad = act.activeControl.device is Gamepad;
            };
        }

        static InputAction Axis(string name, string key, string pad)
        {
            var a = new InputAction(name, InputActionType.Value);
            a.AddBinding(key);
            if (pad != null) a.AddBinding(pad);
            return a;
        }

        readonly RideInput _inp = new RideInput();

        /// this frame's controls as the ride reads them (the Godot input dictionary's keys)
        public RideInput Read()
        {
            Vector2 body = _body.ReadValue<Vector2>();
            var g = Gamepad.current;
            // Godot Game._read_input, step for step
            float steer = Mathf.Clamp(_steer.ReadValue<float>(), -1f, 1f);
            float expo = _pad ? padExpo : 1f;
            steer = Mathf.Sign(steer) * Mathf.Pow(Mathf.Abs(steer), expo / Mathf.Max(0.3f, steerSens));
            float bf = body.y, bl = -body.x;
            bool inAir = sim != null && sim.air;
            float mag = new Vector2(bf, bl).magnitude;
            if (mag < 0.1f) { bf = 0f; bl = 0f; }
            else
            {
                // near an axis the other one is faded out (a side lean can't pull a manual / tuck by accident); not in the air
                float ang = Mathf.Atan2(Mathf.Abs(bf), Mathf.Abs(bl));
                float k = (mag - 0.1f) / 0.9f / mag;
                float fade = inAir ? 0f : 1f;
                bf *= k * Mathf.Lerp(1f, Smooth01((ang - 15f * Mathf.Deg2Rad) / (20f * Mathf.Deg2Rad)), fade);
                bl *= k * Mathf.Lerp(1f, Smooth01((Mathf.PI / 2 - ang - 15f * Mathf.Deg2Rad) / (20f * Mathf.Deg2Rad)), fade);
            }
            float bm = Mathf.Max(Mathf.Abs(bf), Mathf.Abs(bl));
            if (bm > 0.01f)
            {
                // round stick gate -> square, so diagonals reach full
                float sq = Mathf.Min(new Vector2(bf, bl).magnitude / bm, 1.4142f);
                bf = Mathf.Clamp(bf * sq, -1f, 1f); bl = Mathf.Clamp(bl * sq, -1f, 1f);
            }
            if (!_pad && sim != null)
            {
                // keys are all or nothing: held back rolling sits on the manual's balance point (full only at a lip / in
                // the air), side lean short of the spin edge
                if (bf < 0f && !sim.air && sim.lip_state != 2) bf = Mathf.Max(bf, -(float)BikeSim.kb_back_cap());
                bl = Mathf.Clamp(bl, -KB_SIDE, KB_SIDE);
            }
            _inp.set("throttle", _pedal.ReadValue<float>());
            _inp.set("brake", _brake.ReadValue<float>());
            _inp.set("brake_front", _brakeF.ReadValue<float>());
            _inp.set("brake_rear", _brakeR.ReadValue<float>());
            _inp.set("steer", Mathf.Clamp(steer, -1f, 1f));
            _inp.set("hop", _hop.ReadValue<float>() > 0.5f);
            _inp.set("press", _press.ReadValue<float>() > 0.5f ? 1.0 : 0.0);
            _inp.set("sprint", _sprint.ReadValue<float>() > 0.5f);
            _inp.set("body_fwd", bf);
            _inp.set("body_lean", bl);
            _inp.set("left_back", g != null ? Mathf.Max(0f, -g.leftStick.ReadValue().y) : 0f);
            _inp.set("pad", _pad);
            if (UiPointer.typing)
            {
                // (typing in the tuning panel's search / a number box: the letters are not riding keys)
                foreach (var k in new[] { "throttle", "brake", "brake_front", "brake_rear", "steer", "press", "body_fwd", "body_lean", "left_back" }) _inp.set(k, 0.0);
                _inp.set("hop", false); _inp.set("sprint", false);
            }
            return _inp;
        }

        /// GDScript BikePhysics.smooth01
        static float Smooth01(float x) { x = Mathf.Clamp01(x); return x * x * (3f - 2f * x); }

        /// +1 = shift easier, -1 = harder, 0 = none, pressed this frame (no key repeat)
        public int ShiftPressed()
        {
            int d = 0;
            if (UiPointer.typing) return 0;
            if (_gearEasier != null && _gearEasier.WasPressedThisFrame()) d += 1;
            if (_gearHarder != null && _gearHarder.WasPressedThisFrame()) d -= 1;
            return d;
        }

        void OnDestroy()
        {
            foreach (var a in new[] { _pedal, _brake, _brakeF, _brakeR, _steer, _hop, _press, _sprint, _body, _gearEasier, _gearHarder }) a?.Dispose();
        }
    }
}
