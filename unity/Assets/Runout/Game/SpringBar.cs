using Runout.Sim;
using UnityEngine;

namespace Runout.Game
{
    /// The springs' charge + timing cue (BikeSim spring_ready / spring_cue): a slim bar like the balance bar, above it, while the
    /// rider leans back and the springs are loaded. Fill = what a push-up throws now; it turns green with "PUSH" when now is the
    /// moment (the crest of the bump, the lip's edge). Drawn with OnGUI until the HUD is ported.
    public sealed class SpringBar : MonoBehaviour
    {
        public BikeSim sim;
        [Tooltip("draw the bar")] public bool show = true;

        static readonly Color GOOD = new Color(0.365f, 1f, 0.541f);   // 5dff8a (the balance bar's)
        static readonly Color LOAD = new Color(1f, 0.82f, 0.25f);
        float _a, _fill, _cue, _flash, _t;
        GUIStyle _cap, _val;

        void Update()
        {
            if (sim == null) return;
            float dt = Time.unscaledDeltaTime;
            bool on = !sim.crash_on && (sim.spring_ready > 0.03 || (sim.spring_lean > 0.3 && !sim.air));
            _a = Mathf.MoveTowards(_a, on ? 1f : 0f, dt * (on ? 12f : 3f));
            _fill = Mathf.Lerp(_fill, (float)sim.spring_ready, Mathf.Min(1f, dt * 30f));
            _cue = Mathf.MoveTowards(_cue, (float)sim.spring_cue, dt * 12f);
            _flash = Mathf.Max(0f, _flash - dt * 2.5f);
            if (sim.spring_fx > 0.9) _flash = 1f;   // (a throw)
            _t += dt;
        }

        static void Pill(Rect r, Color c) =>
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, c, 0f, r.height * 0.5f);

        static Color A(Color c, float a) => new Color(c.r, c.g, c.b, c.a * a);

        void OnGUI()
        {
            float a = Mathf.Max(_a, _flash);
            if (!show || sim == null || ReplayMode.Active || a < 0.01f || Event.current.type != EventType.Repaint) return;
            float k = Screen.height / 900f;
            float W = 220f * k, H = 10f * k;
            float x0 = (Screen.width - W) * 0.5f;
            float cy = Screen.height - 140f * k + (1f - a) * 6f * k;
            bool now = _cue > 0.75f && _fill > 0.05f;
            Color c = _flash > 0.05f ? Color.white : (now ? GOOD : LOAD);
            if (_cap == null)
            {
                _cap = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.LowerLeft };
                _val = new GUIStyle(_cap) { alignment = TextAnchor.LowerRight };
            }
            _cap.fontSize = _val.fontSize = Mathf.RoundToInt(13f * k);
            _cap.normal.textColor = A(Color.white, a);
            _val.normal.textColor = A(now ? GOOD : Color.white, a);
            GUI.Label(new Rect(x0, cy - 30f * k, W, 22f * k), "SPRINGS", _cap);
            string right = _flash > 0.05f ? "SPRUNG" : (now ? "PUSH  ▲" : (_fill > 0.05f ? "LOADED" : "LEAN"));
            GUI.Label(new Rect(x0, cy - 30f * k, W, 22f * k), right, _val);
            var tr = new Rect(Mathf.Round(x0), Mathf.Round(cy - H * 0.5f), Mathf.Round(W), Mathf.Round(H));
            Pill(new Rect(tr.x - 1.5f * k, tr.y - 1.5f * k, tr.width + 3f * k, tr.height + 3f * k), new Color(0f, 0f, 0f, 0.5f * a));
            Pill(tr, new Color(0.05f, 0.07f, 0.09f, 0.62f * a));
            float f = _flash > 0.05f ? 1f : Mathf.Clamp01(_fill);
            if (f > 0.01f)
            {
                var fr = new Rect(tr.x, tr.y, Mathf.Max(tr.height, tr.width * f), tr.height);
                if (now) Pill(new Rect(fr.x - 3f * k, fr.y - 3f * k, fr.width + 6f * k, fr.height + 6f * k), A(GOOD, (0.25f + 0.2f * Mathf.Sin(_t * 18f)) * a));
                Pill(fr, A(c, 0.9f * a));
                Pill(new Rect(fr.x + 1f, fr.y + 1f, Mathf.Max(fr.width - 2f, 1f), fr.height * 0.4f), new Color(1f, 1f, 1f, 0.25f * a));
            }
        }
    }
}
