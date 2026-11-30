using Runout.Sim;
using UnityEngine;

namespace Runout.Game
{
    /// The manual / nose-manual balance bar (Godot hud.gd BalanceMeter, the slim bar the user liked): a capsule along the
    /// bottom while the front (or the rear) is up: front down on the left, looped out on the right (red end), the sweet
    /// spot round the balance point in green, a round knob where the bike is; caption + time held above. Pops in on the
    /// first pull, fades when it comes down. Drawn with OnGUI until the HUD is ported.
    public sealed class BalanceBar : MonoBehaviour
    {
        public BikeSim sim;
        [Tooltip("draw the bar")] public bool show = true;

        static readonly Color GOOD = new Color(0.365f, 1f, 0.541f);   // 5dff8a
        static readonly Color BAD = new Color(1f, 0.302f, 0.369f);    // ff4d5e
        float _a, _ang, _glow, _t;
        bool _nose;
        GUIStyle _cap, _val;

        void Update()
        {
            if (sim == null) return;
            float dt = Time.unscaledDeltaTime;
            bool nUp = (sim.nose_a > 0.04 || sim.nose_push > 0.0) && !sim.crash_on && !sim.air;
            bool up = ((sim.man_a > 0.04 || sim.man_pull > 0.0) && !sim.crash_on && !sim.air) || nUp;
            if (up) _nose = nUp;
            _a = Mathf.MoveTowards(_a, up ? 1f : 0f, dt * (up ? 16f : 4f));
            _ang = Mathf.Lerp(_ang, (float)(_nose ? sim.nose_a : sim.man_a), Mathf.Min(1f, dt * 40f));
            _glow = Mathf.MoveTowards(_glow, (_nose ? sim.nose_zone : sim.man_zone) ? 1f : 0f, dt * 10f);
            _t += dt;
        }

        static void Pill(Rect r, Color c) =>
            GUI.DrawTexture(r, Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, c, 0f, r.height * 0.5f);

        static void Disc(Vector2 c, float rad, Color col) =>
            GUI.DrawTexture(new Rect(c.x - rad, c.y - rad, rad * 2f, rad * 2f), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, col, 0f, rad);

        static Color A(Color c, float a) => new Color(c.r, c.g, c.b, c.a * a);

        void OnGUI()
        {
            if (!show || sim == null || ReplayMode.Active || _a < 0.01f || Event.current.type != EventType.Repaint) return;
            float k = Screen.height / 900f;   // (sized like the Godot HUD's 1600 x 900 canvas)
            float a = _a;
            var T = sim.T;
            float b = (float)(_nose ? T.get("noseBalance", 0.5) : T.get("manBalance", 0.55));
            float loopAt = b + (float)(_nose ? T.get("noseLoop", 0.4) : T.get("manLoop", 0.42));
            float zone = (float)T.get("manZone", 0.14);
            bool inZone = _nose ? sim.nose_zone : sim.man_zone;
            bool danger = _ang > b + zone;
            Color mc = inZone ? GOOD : (danger ? BAD : Color.white);

            float W = 300f * k, H = 12f * k, gap = 28f * k;
            float x0 = (Screen.width - W) * 0.5f;
            float cy = Screen.height - 96f * k + (1f - a) * 6f * k;   // (pops up into place)

            // badge: a round icon in the bar's colour (a wheel), pulsing when close to looping out
            var bc = new Vector2(x0 + 12f * k, cy);
            float pulse = danger ? 0.5f + 0.5f * Mathf.Sin(_t * 16f) : 0f;
            if (pulse > 0f) Disc(bc, (12f + 6f * pulse) * k, A(mc, 0.3f * (1f - pulse) * a));
            Disc(bc, 12f * k, new Color(0f, 0f, 0f, 0.45f * a));
            Disc(bc, 11f * k, A(Color.Lerp(mc, Color.black, 0.6f), a));
            Disc(bc, 6.5f * k, A(Color.Lerp(mc, Color.white, 0.3f), a));
            Disc(bc, 4.5f * k, A(Color.Lerp(mc, Color.black, 0.6f), a));
            Disc(bc, 1.6f * k, A(Color.Lerp(mc, Color.white, 0.3f), a));

            // caption + time
            if (_cap == null)
            {
                _cap = new GUIStyle(GUI.skin.label) { fontStyle = FontStyle.Bold, alignment = TextAnchor.LowerLeft };
                _val = new GUIStyle(_cap) { alignment = TextAnchor.LowerRight };
            }
            _cap.fontSize = _val.fontSize = Mathf.RoundToInt(13f * k);
            string cap = _nose ? (sim.nose_brake_t > sim.nose_time * 0.6 ? "STOPPIE" : "NOSE MANUAL") : (sim.wheelie_pedal ? "WHEELIE" : "MANUAL");
            _cap.normal.textColor = A(Color.white, a);
            _val.normal.textColor = A(Color.Lerp(Color.white, GOOD, _glow), a);
            GUI.Label(new Rect(x0 + gap, cy - 32f * k, W - gap, 22f * k), cap, _cap);
            GUI.Label(new Rect(x0 + gap, cy - 32f * k, W - gap, 22f * k), $"{(_nose ? sim.nose_time : sim.wheelie_time):0.0} s", _val);

            // track
            var tr = new Rect(Mathf.Round(x0 + gap), Mathf.Round(cy - H * 0.5f), Mathf.Round(W - gap), Mathf.Round(H));
            Pill(new Rect(tr.x - 1.5f * k, tr.y - 1.5f * k, tr.width + 3f * k, tr.height + 3f * k), new Color(0f, 0f, 0f, 0.5f * a));
            Pill(tr, new Color(0.05f, 0.07f, 0.09f, 0.62f * a));
            Pill(new Rect(tr.x, tr.y, tr.width, tr.height * 0.45f), new Color(1f, 1f, 1f, 0.06f * a));
            float At(float m) => tr.x + tr.width * Mathf.Clamp01(m / loopAt);
            // the sweet spot (glows while in it)
            var zr = new Rect(At(b - zone), tr.y, At(b + zone) - At(b - zone), tr.height);
            if (_glow > 0f) Pill(new Rect(zr.x - 3f * k, zr.y - 3f * k, zr.width + 6f * k, zr.height + 6f * k), A(GOOD, 0.3f * _glow * a));
            Pill(zr, A(GOOD, (0.55f + 0.45f * _glow) * a));
            Pill(new Rect(zr.x + 1f, zr.y + 1f, Mathf.Max(zr.width - 2f, 1f), zr.height * 0.4f), new Color(1f, 1f, 1f, 0.24f * a));
            // the loop-out end
            float lx = At(loopAt - 0.1f);
            Pill(new Rect(lx, tr.y, tr.xMax - lx, tr.height), A(BAD, 0.8f * a));
            // ticks
            for (int i = 1; i < 8; i++)
            {
                float px = Mathf.Round(tr.x + tr.width * i / 8f);
                GUI.DrawTexture(new Rect(px, tr.y + 2f * k, Mathf.Max(1f, k), tr.height - 4f * k), Texture2D.whiteTexture, ScaleMode.StretchToFill, true, 0f, new Color(0f, 0f, 0f, 0.35f * a), 0f, 0f);
            }
            // the bike's angle: a round knob with a halo
            var kc = new Vector2(At(_ang), tr.y + tr.height * 0.5f);
            Disc(kc, 9f * k, A(mc, 0.22f * a));
            Disc(kc, 6.5f * k, new Color(0f, 0f, 0f, 0.55f * a));
            Disc(kc, 5f * k, A(mc, a));
            Disc(kc + new Vector2(-1.2f * k, -1.4f * k), 1.8f * k, new Color(1f, 1f, 1f, 0.5f * a));
        }
    }
}
