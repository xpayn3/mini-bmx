using Runout.Config;
using Runout.Sim;
using UnityEngine;

namespace Runout.Game
{
    /// The plug: owns one ISimStep (the ride: Assets/Runout/Sim), steps it at a fixed 120 Hz on its own accumulator (not
    /// Unity's FixedUpdate / PhysX: the ride feel is our code) and hands the interpolated pose to the views every frame.
    [DefaultExecutionOrder(-100)]
    public sealed class SimHost : MonoBehaviour
    {
        public InputReader input;
        public BikeView bikeView;
        /// the full drawing (BikeRig + suspension + Godot's draw pipeline); when set it draws instead of bikeView
        [System.NonSerialized] public BikeDraw drawer;

        FixedStepper _stepper;
        public FixedStepper Stepper => _stepper;
        public ISimStep Sim { get; private set; }
        public SimPose Pose { get; private set; }
        /// tests / replays / the demo rider: when set, used instead of the player's controls
        public RideInput overrideInput;
        /// the instant replay: the ride stands still (no steps, no drawing) while the replay draws the recording
        [System.NonSerialized] public bool hold;
        readonly RideInput _none = new RideInput();

        /// Called by whoever builds the ride (the sim objects are plain C#, made from code, not components).
        public void Attach(ISimStep sim)
        {
            Sim = sim;
            _stepper = new FixedStepper(sim);
            Pose = _stepper.Drawn;
        }

        string _logMsg; float _logMsgT;

        void Update()
        {
            if (_stepper == null || hold) return;
#if UNITY_EDITOR || DEVELOPMENT_BUILD
            // F8 / pad right stick click: save the ride log (the last 60 s, every physics step) to Logs/ridelogs
            bool save = (!UiPointer.typing && UnityEngine.InputSystem.Keyboard.current != null && UnityEngine.InputSystem.Keyboard.current.f8Key.wasPressedThisFrame)
                     || (UnityEngine.InputSystem.Gamepad.current != null && UnityEngine.InputSystem.Gamepad.current.rightStickButton.wasPressedThisFrame);
            if (save)
            {
                try { string f = RideLog.Save("F8"); _logMsg = "LOG SAVED  Logs/ridelogs/" + System.IO.Path.GetFileName(f); }
                catch (System.Exception e) { _logMsg = "LOG NOT SAVED: " + e.Message; Debug.LogException(e); }
                _logMsgT = 3f;
            }
            if (_logMsgT > 0f) _logMsgT -= Time.unscaledDeltaTime;
#endif
            long a = AllocProbe.Mark();
            RideInput inp = overrideInput ?? (input != null ? input.Read() : _none);
            AllocProbe.Add("input", a); a = AllocProbe.Mark();
            _stepper.Advance(Time.unscaledDeltaTime * Time.timeScale, inp);
            AllocProbe.Add("physics steps", a); a = AllocProbe.Mark();
            Pose = _stepper.Drawn;
            if (drawer != null) drawer.Draw(_stepper.Alpha, Time.deltaTime);
            else if (bikeView != null) bikeView.Apply(Pose);
            AllocProbe.Add("bike + rider drawing", a);
        }

        void OnGUI()
        {
            if (_logMsgT <= 0f || string.IsNullOrEmpty(_logMsg)) return;
            var st = new GUIStyle(GUI.skin.label) { fontSize = 22, fontStyle = FontStyle.Bold, alignment = TextAnchor.MiddleCenter };
            st.normal.textColor = new Color(1f, 0.85f, 0.2f, Mathf.Clamp01(_logMsgT));
            GUI.Label(new Rect(0, Screen.height * 0.18f, Screen.width, 40), _logMsg, st);
        }
    }
}
