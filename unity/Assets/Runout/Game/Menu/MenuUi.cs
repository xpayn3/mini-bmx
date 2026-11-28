using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.UIElements;

namespace Runout.Game
{
    /// The menus' shared UI (UI Toolkit, built from code like the tuning panel): a page = a column of items, each a
    /// button or a stepper (◀ value ▶). Mouse, keyboard and pad: up / down picks, left / right steps, Enter / Space /
    /// A presses, Esc / B goes back. Flat, Godot's menu look: no outlines, the picked item lit yellow with a bar.
    public abstract class MenuUi : MonoBehaviour
    {
        protected static readonly Color BG = new Color(0.063f, 0.071f, 0.086f, 1f), INK = new Color(0.93f, 0.94f, 0.96f),
            DIM = new Color(0.52f, 0.55f, 0.6f), HOT = new Color(0.96f, 0.76f, 0.19f), WASH = new Color(0.96f, 0.76f, 0.19f, 0.12f);

        protected sealed class Item
        {
            public VisualElement el, bar;
            public Label name, value;
            public Action press;
            public Action<int> step;
            public Func<string> show;
        }

        protected UIDocument doc;
        protected VisualElement root, page;
        protected readonly List<Item> items = new List<Item>();
        protected int focus;
        protected Font display, bold, black;
        float _rep, _repDir;

        protected void MakeDocument(int order)
        {
            display = Resources.Load<Font>("UI/Fonts/BarlowCondensed-Black");
            bold = Resources.Load<Font>("UI/Fonts/Barlow-Bold");
            black = Resources.Load<Font>("UI/Fonts/Barlow-Black");
            var go = new GameObject(GetType().Name + " UI");
            go.SetActive(false);
            go.transform.SetParent(transform, false);
            var ps = ScriptableObject.CreateInstance<PanelSettings>();
            ps.themeStyleSheet = Resources.Load<ThemeStyleSheet>("UI/RuntimeTheme");
            ps.scaleMode = PanelScaleMode.ScaleWithScreenSize;
            ps.referenceResolution = new Vector2Int(1920, 1080);
            ps.match = 1f;
            ps.sortingOrder = order;
            doc = go.AddComponent<UIDocument>();
            doc.panelSettings = ps;
            go.SetActive(true);
            root = doc.rootVisualElement;
            root.style.flexGrow = 1;
        }

        protected static void Font(VisualElement e, Font f, int size, Color c)
        {
            if (f != null) e.style.unityFontDefinition = new StyleFontDefinition(FontDefinition.FromFont(f));
            e.style.fontSize = size;
            e.style.color = c;
        }

        protected Label Text(VisualElement parent, string s, Font f, int size, Color c)
        {
            var l = new Label(s);
            Font(l, f, size, c);
            l.style.marginLeft = l.style.marginRight = l.style.marginTop = l.style.marginBottom = 0;
            l.style.paddingLeft = l.style.paddingRight = l.style.paddingTop = l.style.paddingBottom = 0;
            parent.Add(l);
            return l;
        }

        /// a fresh page (the old one's items gone)
        protected VisualElement NewPage(VisualElement parent)
        {
            items.Clear();
            focus = 0;
            parent.Clear();
            page = new VisualElement();
            page.style.flexDirection = FlexDirection.Column;
            parent.Add(page);
            return page;
        }

        protected Item Button(string label, Action press) => Add(label, press, null, null);
        protected Item Stepper(string label, Func<string> show, Action<int> step, Action press = null) => Add(label, press, step, show);

        Item Add(string label, Action press, Action<int> step, Func<string> show)
        {
            var it = new Item { press = press, step = step, show = show };
            var row = new VisualElement();
            row.style.flexDirection = FlexDirection.Row;
            row.style.alignItems = Align.Center;
            row.style.height = 62;
            row.style.marginBottom = 4;
            row.style.paddingRight = 18;
            it.bar = new VisualElement();
            it.bar.style.width = 6; it.bar.style.height = 40; it.bar.style.marginRight = 16;
            row.Add(it.bar);
            it.name = Text(row, label, black, 34, INK);
            it.name.style.flexGrow = 1;
            if (step != null)
            {
                var l = Text(row, "◀", bold, 26, DIM);
                l.style.marginRight = 14;
                l.RegisterCallback<ClickEvent>(e => { it.step(-1); Refresh(); e.StopPropagation(); });
                it.value = Text(row, "", black, 32, INK);
                it.value.style.minWidth = 230;
                it.value.style.unityTextAlign = TextAnchor.MiddleCenter;
                var r = Text(row, "▶", bold, 26, DIM);
                r.style.marginLeft = 14;
                r.RegisterCallback<ClickEvent>(e => { it.step(+1); Refresh(); e.StopPropagation(); });
            }
            int idx = items.Count;
            row.RegisterCallback<PointerEnterEvent>(_ => { focus = idx; Refresh(); });
            row.RegisterCallback<ClickEvent>(_ => { focus = idx; Refresh(); it.press?.Invoke(); });
            it.el = row;
            page.Add(row);
            items.Add(it);
            return it;
        }

        protected void Refresh()
        {
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                bool on = i == focus;
                it.el.style.backgroundColor = on ? WASH : Color.clear;
                it.bar.style.backgroundColor = on ? HOT : Color.clear;
                it.name.style.color = on ? HOT : INK;
                if (it.value != null && it.show != null) it.value.text = it.show();
            }
        }

        /// keyboard / pad navigation; true = a page is open and took the input this frame
        protected void Navigate()
        {
            if (items.Count == 0) return;
            var kb = Keyboard.current;
            var pad = Gamepad.current;
            float dy = 0f, dx = 0f;
            if (kb != null)
            {
                if (kb.upArrowKey.isPressed) dy += 1f;
                if (kb.downArrowKey.isPressed) dy -= 1f;
                if (kb.leftArrowKey.isPressed) dx -= 1f;
                if (kb.rightArrowKey.isPressed) dx += 1f;
            }
            if (pad != null)
            {
                Vector2 s = pad.leftStick.ReadValue() + pad.dpad.ReadValue();
                if (Mathf.Abs(s.y) > 0.5f) dy += Mathf.Sign(s.y);
                if (Mathf.Abs(s.x) > 0.5f) dx += Mathf.Sign(s.x);
            }
            // a held direction repeats after 0.38 s every 0.075 s (Godot PadNav)
            float dir = dy != 0f ? 10f * Mathf.Sign(dy) : (dx != 0f ? Mathf.Sign(dx) : 0f);
            bool fire = false;
            if (dir != _repDir) { _repDir = dir; _rep = 0.38f; fire = dir != 0f; }
            else if (dir != 0f && (_rep -= Time.unscaledDeltaTime) <= 0f) { _rep = 0.075f; fire = true; }
            if (fire)
            {
                if (Mathf.Abs(dir) > 5f) { focus = (focus - (int)Mathf.Sign(dir) + items.Count) % items.Count; }
                else if (items[focus].step != null) items[focus].step((int)dir);
                Refresh();
            }
            bool ok = (kb != null && (kb.enterKey.wasPressedThisFrame || kb.numpadEnterKey.wasPressedThisFrame || kb.spaceKey.wasPressedThisFrame))
                      || (pad != null && pad.buttonSouth.wasPressedThisFrame);
            if (ok) { items[focus].press?.Invoke(); Refresh(); }
        }

        protected static bool BackPressed()
        {
            var kb = Keyboard.current;
            var pad = Gamepad.current;
            return (kb != null && kb.escapeKey.wasPressedThisFrame) || (pad != null && pad.buttonEast.wasPressedThisFrame);
        }

        protected static void ShowCursor()
        {
            UnityEngine.Cursor.visible = true;
            UnityEngine.Cursor.lockState = CursorLockMode.None;
        }

        protected static void Quit()
        {
#if UNITY_EDITOR
            UnityEditor.EditorApplication.isPlaying = false;
#else
            Application.Quit();
#endif
        }
    }
}
