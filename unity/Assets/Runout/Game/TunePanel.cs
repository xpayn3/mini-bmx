#if UNITY_EDITOR || DEVELOPMENT_BUILD
using System.Collections.Generic;
using Runout.Config;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace Runout.Game
{
    /// The ride-feel sliders while riding. P opens / closes it. Dev only: the release build has no tuning (RideBootstrap
    /// only adds it in the editor / development builds). Every slider of TuneDefs, by its group, with a search box; the
    /// number box takes any value, past the slider's ends too; moving one re-derives the values the ride reads
    /// (x the bike's multipliers x the Feel sliders) at once, and saves to TuneStore.SavePath half a second later.
    /// Orange label = changed from the default; "rides x" = what the physics gets after the multipliers.
    public sealed class TunePanel : MonoBehaviour
    {
        Tune _t;
        BikeExtras _ride;
        UIDocument _doc;
        VisualElement _box, _tabs, _list;
        ScrollView _scroll;
        TextField _search;
        Label _status;
        string _group = "Feel";
        float _saveIn = -1f;
        bool _refreshing;
        readonly List<Row> _rows = new List<Row>();
        readonly List<string> _groups = new List<string>();

        sealed class Row { public TuneRow def; public VisualElement root; public Label name, eff; public Slider slider; public FloatField field; public Button reset; }

        static readonly Color BG = new Color(0.07f, 0.08f, 0.1f, 0.93f), FG = new Color(0.9f, 0.92f, 0.95f),
            DIM = new Color(0.55f, 0.58f, 0.63f), CHANGED = new Color(1f, 0.62f, 0.2f), TAB = new Color(0.16f, 0.18f, 0.22f),
            TAB_ON = new Color(0.95f, 0.75f, 0.2f);

        static TunePanel _live;
        /// a text / number box of the panel has the keyboard: the game's own key shortcuts must leave it alone
        public static bool Typing
        {
            get
            {
                if (_live == null || _live._doc == null || _live._box == null || _live._box.style.display == DisplayStyle.None) return false;
                var f = _live._doc.rootVisualElement?.panel?.focusController?.focusedElement as VisualElement;
                if (f == null || !UiPointer.over) return false;
                return f is TextField || f is FloatField || f.GetFirstAncestorOfType<TextField>() != null || f.GetFirstAncestorOfType<FloatField>() != null;
            }
        }

        public void Init(Tune t, BikeExtras ride)
        {
            _live = this;
            _t = t; _ride = ride;
            foreach (var r in TuneDefs.Rows) if (!_groups.Contains(r.group)) _groups.Add(r.group);
            var go = new GameObject("TunePanel");
            go.SetActive(false);
            go.transform.SetParent(transform, false);
            var ps = ScriptableObject.CreateInstance<PanelSettings>();
            ps.themeStyleSheet = Resources.Load<ThemeStyleSheet>("UI/RuntimeTheme");
            ps.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            ps.referenceResolution = new Vector2Int(1920, 1080);
            ps.match = 1f;
            ps.sortingOrder = 100;
            _doc = go.AddComponent<UIDocument>();
            _doc.panelSettings = ps;
            go.SetActive(true);
            Build(_doc.rootVisualElement);
            _box.style.display = DisplayStyle.None;
        }

        void Update()
        {
            if (_t == null) return;
            var kb = Keyboard.current;
            bool typing = _search != null && _search.focusController?.focusedElement == _search;
            if (kb != null && kb.pKey.wasPressedThisFrame && !typing) Toggle();
            if (_saveIn >= 0f && (_saveIn -= Time.unscaledDeltaTime) < 0f) { TuneStore.Save(_t); SetStatus("saved"); }
        }

        void OnDisable() { UiPointer.over = false; if (_saveIn >= 0f && _t != null) TuneStore.Save(_t); }

        void Toggle()
        {
            bool on = _box.style.display == DisplayStyle.None;
            _box.style.display = on ? DisplayStyle.Flex : DisplayStyle.None;
            if (!on) UiPointer.over = false;
            else { UnityEngine.Cursor.visible = true; UnityEngine.Cursor.lockState = CursorLockMode.None; Refresh(); }
        }

        // ---- layout

        void Build(VisualElement root)
        {
            _box = new VisualElement();
            var s = _box.style;
            s.position = Position.Absolute; s.right = 16; s.top = 16; s.bottom = 16; s.width = 560;
            s.backgroundColor = BG; s.paddingLeft = 12; s.paddingRight = 12; s.paddingTop = 10; s.paddingBottom = 10;
            s.borderTopLeftRadius = s.borderTopRightRadius = s.borderBottomLeftRadius = s.borderBottomRightRadius = 4;
            _box.RegisterCallback<PointerEnterEvent>(_ => UiPointer.over = true);
            _box.RegisterCallback<PointerLeaveEvent>(_ =>
            {
                UiPointer.over = false;
                _box.focusController?.focusedElement?.Blur();   // nothing keeps focus while you ride: keys / pad go to the bike
            });
            root.Add(_box);
            // mouse + keyboard only: no controller input ever reaches the panel (sticks, D-pad, A / B: while riding they're the bike's)
            root.RegisterCallback<NavigationMoveEvent>(e => { if (!FromKeyboard() || !UiPointer.over) e.StopImmediatePropagation(); }, TrickleDown.TrickleDown);
            // (riding with the arrows / Tab moved the focus into the search box and the keys typed into it: nothing in the panel
            // takes the keyboard unless the mouse is over it)
            root.RegisterCallback<FocusInEvent>(e => { if (!UiPointer.over && e.target is Focusable fe) fe.Blur(); }, TrickleDown.TrickleDown);
            root.RegisterCallback<NavigationSubmitEvent>(e => { if (!FromKeyboard()) e.StopImmediatePropagation(); }, TrickleDown.TrickleDown);
            root.RegisterCallback<NavigationCancelEvent>(e => { if (!FromKeyboard()) e.StopImmediatePropagation(); }, TrickleDown.TrickleDown);

            var head = Hbox();
            var title = new Label("RIDE FEEL") { style = { color = FG, fontSize = 20, unityFontStyleAndWeight = FontStyle.Bold, flexGrow = 1 } };
            head.Add(title);
            head.Add(new Label("P closes") { style = { color = DIM, fontSize = 12, unityTextAlign = TextAnchor.MiddleRight } });
            head.style.flexShrink = 0;
            _box.Add(head);

            _search = new TextField { style = { marginTop = 6, marginBottom = 6, flexShrink = 0 } };
            _search.textEdition.placeholder = "search every slider...";
            _search.RegisterValueChangedCallback(_ => ShowRows());
            _box.Add(_search);

            _tabs = new VisualElement { style = { flexDirection = FlexDirection.Row, flexWrap = Wrap.Wrap, marginBottom = 6, flexShrink = 0 } };   // (no shrink: wrapped onto several rows it slid under the list)
            _box.Add(_tabs);
            BuildTabs();

            _scroll = new ScrollView(ScrollViewMode.Vertical) { style = { flexGrow = 1 } };
            _scroll.mouseWheelScrollSize = 60;
            _list = _scroll.contentContainer;
            _box.Add(_scroll);
            foreach (var d in TuneDefs.Rows) _rows.Add(MakeRow(d));

            var foot = Hbox();
            foot.style.marginTop = 8;
            foot.Add(Btn("Reset page", ResetPage));
            foot.Add(Btn("Reset all", () => { _t.reset_defaults(); Changed(); SetStatus("all sliders at their defaults"); }));
            foot.Add(Btn("Ride file", () =>
            {
                var b = new Dictionary<string, double>();
                foreach (var k in _ride.keys("base.")) b[k.Substring(5)] = _ride.f(k);
                _t.apply_values(b); Changed(); SetStatus("sliders as in the ride file");
            }));
            _box.Add(foot);
            _status = new Label(TuneStore.SavePath) { style = { color = DIM, fontSize = 11, marginTop = 4, whiteSpace = WhiteSpace.Normal } };
            _box.Add(_status);
            ShowRows();
        }

        void BuildTabs()
        {
            _tabs.Clear();
            foreach (var g in _groups)
            {
                string gg = g;
                var b = new Button(() => { _group = gg; _search.value = ""; BuildTabs(); ShowRows(); }) { text = g };
                bool on = g == _group && string.IsNullOrEmpty(_search?.value);
                b.style.backgroundColor = on ? TAB_ON : TAB;
                b.style.color = on ? new Color(0.08f, 0.08f, 0.08f) : FG;
                b.style.fontSize = 12; b.style.marginRight = 3; b.style.marginBottom = 3;
                b.style.borderLeftWidth = b.style.borderRightWidth = b.style.borderTopWidth = b.style.borderBottomWidth = 0;
                if (GroupChanged(g)) b.text = g + " •";
                _tabs.Add(b);
            }
        }

        Row MakeRow(TuneRow d)
        {
            var r = new Row { def = d };
            r.root = new VisualElement { style = { marginBottom = 4 } };
            var top = Hbox();
            r.name = new Label(d.label + (d.unit != "" ? "  (" + d.unit + ")" : "")) { style = { color = FG, fontSize = 13, flexGrow = 1, flexShrink = 1, whiteSpace = WhiteSpace.Normal } };
            r.eff = new Label("") { style = { color = DIM, fontSize = 11, unityTextAlign = TextAnchor.MiddleRight, marginRight = 6 } };
            r.reset = new Button(() => Set(r, d.def)) { text = "↺", tooltip = "back to " + d.def };
            r.reset.style.width = 24; r.reset.style.height = 20; r.reset.style.fontSize = 12;
            top.Add(r.name); top.Add(r.eff); top.Add(r.reset);
            r.root.Add(top);
            // (the key name too, small: notes / chats name sliders by it - type it in search to find one)
            r.root.Add(new Label(d.key) { style = { color = DIM, fontSize = 10, marginTop = -2, marginBottom = 1 } });
            var bottom = Hbox();
            r.slider = new Slider((float)d.min, (float)d.max) { style = { flexGrow = 1, marginLeft = 0 } };
            r.slider.RegisterValueChangedCallback(e => { if (!_refreshing) Set(r, Snap(d, e.newValue)); });
            r.field = new FloatField { style = { width = 74 } };
            r.field.isDelayed = true;
            r.field.tooltip = "type any number + Enter: not limited to the slider (" + d.min + " .. " + d.max + ")";
            r.field.RegisterValueChangedCallback(e => { if (!_refreshing) Set(r, e.newValue); });   // typed: any value, past the slider's ends too
            bottom.Add(r.slider); bottom.Add(r.field);
            r.root.Add(bottom);
            r.root.tooltip = d.key;
            Fill(r);
            return r;
        }

        static double Snap(TuneRow d, double x) => d.step > 0 ? System.Math.Round((x - d.min) / d.step) * d.step + d.min : x;

        void Set(Row r, double val)
        {
            _t.set_value(r.def.key, val);
            Changed();
            SetStatus(r.def.label + " = " + val.ToString("0.###"));
        }

        /// after any change: the ride already reads the new values (Tune.changed refills its RideParams); redraw + save
        void Changed()
        {
            _saveIn = 0.5f;
            Refresh();
        }

        void Refresh()
        {
            _refreshing = true;
            foreach (var r in _rows) Fill(r);
            _refreshing = false;
            BuildTabs();
        }

        void Fill(Row r)
        {
            var d = r.def;
            double b = _t.@base.TryGetValue(d.key, out var x) ? x : d.def;
            double eff = _t.get(d.key, b);
            r.slider.SetValueWithoutNotify((float)b);
            r.field.SetValueWithoutNotify((float)b);
            bool changed = System.Math.Abs(b - d.def) > 1e-9;
            r.name.style.color = changed ? CHANGED : FG;
            r.reset.SetEnabled(changed);
            bool past = b < d.min - 1e-9 || b > d.max + 1e-9;   // typed past the slider's ends: the slider sits pinned at its end
            r.field.style.color = past ? new StyleColor(new Color(1f, 0.55f, 0.2f)) : new StyleColor(StyleKeyword.Null);
            r.eff.text = System.Math.Abs(eff - b) > 1e-6 * System.Math.Max(1.0, System.Math.Abs(b)) ? "rides " + eff.ToString("0.###") : "";
        }

        void ShowRows()
        {
            _list.Clear();
            string q = _search.value?.Trim().ToLowerInvariant() ?? "";
            string lastGroup = null;
            foreach (var r in _rows)
            {
                bool show = q.Length > 0
                    ? r.def.label.ToLowerInvariant().Contains(q) || r.def.key.ToLowerInvariant().Contains(q.Replace(" ", "")) || r.def.group.ToLowerInvariant().Contains(q)
                    : r.def.group == _group;
                if (!show) continue;
                if (q.Length > 0 && r.def.group != lastGroup)
                {
                    _list.Add(new Label(r.def.group.ToUpperInvariant()) { style = { color = TAB_ON, fontSize = 11, marginTop = 6, marginBottom = 2 } });
                    lastGroup = r.def.group;
                }
                _list.Add(r.root);
            }
            BuildTabs();
        }

        void ResetPage()
        {
            foreach (var r in _rows) if (r.def.group == _group) _t.@base[r.def.key] = r.def.def;
            _t.rebuild(); Changed(); SetStatus(_group + " at its defaults");
        }

        bool GroupChanged(string g)
        {
            foreach (var r in _rows)
                if (r.def.group == g && _t.@base.TryGetValue(r.def.key, out var b) && System.Math.Abs(b - r.def.def) > 1e-9) return true;
            return false;
        }

        void SetStatus(string s) { if (_status != null) _status.text = s; }

        /// navigation events don't say which device sent them (internal in UI Toolkit): from the keyboard only while a key is held
        static bool FromKeyboard() => Keyboard.current != null && Keyboard.current.anyKey.isPressed;

        static VisualElement Hbox() => new VisualElement { style = { flexDirection = FlexDirection.Row, alignItems = Align.Center } };
        static Button Btn(string text, System.Action a)
        {
            var b = new Button(a) { text = text };
            b.style.flexGrow = 1; b.style.fontSize = 12; b.style.height = 26;
            return b;
        }
    }
}
#endif
