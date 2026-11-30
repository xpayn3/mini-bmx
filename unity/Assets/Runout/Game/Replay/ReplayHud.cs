using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UIElements;

namespace Runout.Game
{
    /// The replay's screen (UI Toolkit, the menus' look): a REPLAY tag with the camera and the speed top left, the
    /// timeline along the bottom (airs gold, crashes red, landings white ticks, highlights blue, the playhead), times,
    /// the keys for the device in use; letterbox bars; a message in the middle. Click / drag the timeline to scrub.
    public sealed class ReplayHud : MenuUi
    {
        public Action<float> seek;          // 0..1 along the timeline
        public Action<bool> scrubbing;      // the timeline is held
        VisualElement _top, _bottom, _bar, _fill, _head, _marks, _lbTop, _lbBot, _dot;
        Label _cam, _speed, _time, _end, _hint, _msg, _state;
        float _msgT;
        bool _drag;
        public int uiLevel;                 // 0 all, 1 minimal (tag only), 2 none
        public bool letterbox;

        public void Build()
        {
            MakeDocument(300);
            root.pickingMode = PickingMode.Ignore;
            // letterbox
            _lbTop = Bar(true); _lbBot = Bar(false);
            // top left: ● REPLAY  CAMERA  SPEED
            _top = new VisualElement();
            var s = _top.style;
            s.position = Position.Absolute; s.left = 60; s.top = 46;
            s.flexDirection = FlexDirection.Row; s.alignItems = Align.Center;
            _top.pickingMode = PickingMode.Ignore;
            root.Add(_top);
            _dot = new VisualElement();
            _dot.style.width = 16; _dot.style.height = 16; _dot.style.marginRight = 12;
            _dot.style.borderTopLeftRadius = _dot.style.borderTopRightRadius = _dot.style.borderBottomLeftRadius = _dot.style.borderBottomRightRadius = 8;
            _dot.style.backgroundColor = new Color(0.9f, 0.15f, 0.12f);
            _top.Add(_dot);
            Text(_top, "REPLAY", display, 46, INK).style.marginRight = 26;
            _cam = Text(_top, "", black, 28, HOT); _cam.style.marginRight = 22;
            _speed = Text(_top, "", black, 28, INK); _speed.style.marginRight = 22;
            _state = Text(_top, "", bold, 22, DIM);
            // bottom: the timeline
            _bottom = new VisualElement();
            s = _bottom.style;
            s.position = Position.Absolute; s.left = 60; s.right = 60; s.bottom = 40;
            s.flexDirection = FlexDirection.Column;
            _bottom.pickingMode = PickingMode.Ignore;
            root.Add(_bottom);
            var times = new VisualElement();
            times.style.flexDirection = FlexDirection.Row;
            times.style.marginBottom = 8;
            times.pickingMode = PickingMode.Ignore;
            _bottom.Add(times);
            _time = Text(times, "0:00.0", black, 30, INK); _time.style.flexGrow = 1;
            _end = Text(times, "0:00.0", bold, 24, DIM);
            _bar = new VisualElement();
            s = _bar.style;
            s.height = 34; s.justifyContent = Justify.Center;
            _bar.pickingMode = PickingMode.Position;
            _bottom.Add(_bar);
            var track = new VisualElement();
            track.pickingMode = PickingMode.Ignore;
            track.style.height = 8; track.style.backgroundColor = new Color(1f, 1f, 1f, 0.16f);
            _bar.Add(track);
            _fill = new VisualElement();
            _fill.pickingMode = PickingMode.Ignore;
            _fill.style.position = Position.Absolute; _fill.style.left = 0; _fill.style.top = 0; _fill.style.bottom = 0;
            _fill.style.backgroundColor = new Color(1f, 1f, 1f, 0.42f);
            track.Add(_fill);
            _marks = new VisualElement();
            _marks.pickingMode = PickingMode.Ignore;
            _marks.style.position = Position.Absolute; _marks.style.left = 0; _marks.style.right = 0; _marks.style.top = 0; _marks.style.bottom = 0;
            _bar.Add(_marks);
            _head = new VisualElement();
            _head.pickingMode = PickingMode.Ignore;
            s = _head.style;
            s.position = Position.Absolute; s.top = 0; s.bottom = 0; s.width = 6; s.marginLeft = -3;
            s.backgroundColor = HOT;
            _bar.Add(_head);
            _bar.RegisterCallback<PointerDownEvent>(e => { _drag = true; _bar.CapturePointer(e.pointerId); scrubbing?.Invoke(true); Seek(e.localPosition.x); e.StopPropagation(); });
            _bar.RegisterCallback<PointerMoveEvent>(e => { if (_drag) Seek(e.localPosition.x); });
            _bar.RegisterCallback<PointerUpEvent>(e => { if (_drag) { _drag = false; _bar.ReleasePointer(e.pointerId); scrubbing?.Invoke(false); } });
            _bar.RegisterCallback<PointerCaptureOutEvent>(e => { if (_drag) { _drag = false; scrubbing?.Invoke(false); } });
            _hint = Text(_bottom, "", bold, 19, DIM);
            _hint.style.marginTop = 12;
            _hint.style.whiteSpace = WhiteSpace.Normal;
            // the message
            _msg = Text(root, "", black, 40, HOT);
            s = _msg.style;
            s.position = Position.Absolute; s.left = 0; s.right = 0; s.top = Length.Percent(22);
            s.unityTextAlign = TextAnchor.MiddleCenter;
            _msg.pickingMode = PickingMode.Ignore;
            Show(false);
        }

        VisualElement Bar(bool top)
        {
            var b = new VisualElement();
            b.pickingMode = PickingMode.Ignore;
            var s = b.style;
            s.position = Position.Absolute; s.left = 0; s.right = 0; s.height = Length.Percent(10.5f);
            if (top) s.top = 0; else s.bottom = 0;
            s.backgroundColor = Color.black;
            root.Add(b);
            return b;
        }

        void Seek(float x)
        {
            float w = _bar.resolvedStyle.width;
            if (w > 1f) seek?.Invoke(Mathf.Clamp01(x / w));
        }

        /// the replay's screen on / off (off: only a message, if one is up)
        public void Show(bool on) { live = on; Layout(); }
        bool live;

        void Layout()
        {
            if (root == null) return;
            bool lv = live;
            _lbTop.style.display = _lbBot.style.display = lv && letterbox ? DisplayStyle.Flex : DisplayStyle.None;
            _top.style.display = lv && uiLevel <= 1 ? DisplayStyle.Flex : DisplayStyle.None;
            _bottom.style.display = lv && uiLevel == 0 ? DisplayStyle.Flex : DisplayStyle.None;
            _speed.style.display = _state.style.display = _cam.style.display = uiLevel == 0 ? DisplayStyle.Flex : DisplayStyle.None;
        }

        void Update()
        {
            if (root == null) return;
            Layout();
            if (_msgT > 0f) { _msgT -= Time.unscaledDeltaTime; _msg.style.opacity = Mathf.Clamp01(_msgT * 2f); }
            else _msg.style.opacity = 0f;
        }

        /// the timeline's marks: (start, end) as 0..1, kind 0 air, 1 crash, 2 landing, 3 highlight
        public void Marks(List<(float a, float b, int kind)> m)
        {
            if (_marks == null) return;
            _marks.Clear();
            foreach (var (a, b, kind) in m)
            {
                var e = new VisualElement();
                e.pickingMode = PickingMode.Ignore;
                var s = e.style;
                s.position = Position.Absolute;
                s.left = Length.Percent(a * 100f);
                float w = Mathf.Max(0f, (b - a) * 100f);
                switch (kind)
                {
                    case 0: s.width = Length.Percent(w); s.minWidth = 3; s.top = 13; s.height = 8; s.backgroundColor = new Color(0.96f, 0.76f, 0.19f, 0.95f); break;
                    case 1: s.width = 5; s.marginLeft = -2; s.top = 2; s.bottom = 2; s.backgroundColor = new Color(0.92f, 0.18f, 0.14f); break;
                    case 2: s.width = 2; s.top = 7; s.height = 20; s.backgroundColor = new Color(1f, 1f, 1f, 0.8f); break;
                    default: s.width = Length.Percent(w); s.top = 27; s.height = 4; s.backgroundColor = new Color(0.3f, 0.62f, 1f, 0.9f); break;
                }
                _marks.Add(e);
            }
        }

        public void Message(string text, float secs = 2.2f) { if (_msg == null) return; _msg.text = text; _msgT = secs; }

        public void Tick(float k, float now, float length, string cam, float rate, bool playing, string state, string hint, float realDt)
        {
            if (root == null) return;
            _fill.style.width = Length.Percent(k * 100f);
            _head.style.left = Length.Percent(k * 100f);
            _time.text = Clock(now);
            _end.text = Clock(length);
            _cam.text = cam;
            _speed.text = !playing ? "II" : (Mathf.Approximately(rate, 1f) ? "▶" : (rate < 0f ? "◀◀ " : "▶ ") + Mathf.Abs(rate).ToString(Mathf.Abs(rate) < 0.1f ? "0.00" : "0.##") + "x");
            _state.text = state;
            _hint.text = hint;
            float blink = Mathf.Repeat(Time.unscaledTime, 1f) < 0.6f ? 1f : 0.25f;
            _dot.style.opacity = blink;
        }

        public static string Clock(float s)
        {
            if (s < 0f) s = 0f;
            int m = (int)(s / 60f);
            float r = s - m * 60f;
            return m + ":" + r.ToString("00.0", System.Globalization.CultureInfo.InvariantCulture);
        }
    }
}
