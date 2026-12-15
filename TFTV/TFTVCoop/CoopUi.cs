using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// Building blocks of the coop screens on the main menu (COOP SETTINGS, CHARACTER POOL): plain uGUI drawn over the menu,
    /// in the menu's own font.
    /// </summary>
    internal class CoopUi
    {
        internal static readonly Color Panel = new Color(0.05f, 0.08f, 0.11f, 0.98f);
        internal static readonly Color Field = new Color(0.12f, 0.17f, 0.22f, 1f);
        internal static readonly Color ButtonColor = new Color(0.16f, 0.23f, 0.29f, 1f);
        internal static readonly Color Accent = new Color32(210, 138, 48, 255);
        internal static readonly Color Muted = new Color(1f, 1f, 1f, 0.6f);
        internal static readonly Color Good = new Color(0.45f, 0.85f, 0.5f, 1f);
        internal static readonly Color Bad = new Color(1f, 0.45f, 0.4f, 1f);

        internal readonly Font Font;

        internal CoopUi(Font font)
        {
            Font = font;
        }

        /// <summary>The font of the canvas anchor is on (a main-menu button).</summary>
        internal static Font FontOf(Component anchor) =>
            anchor.GetComponentsInChildren<Text>(true).Select(t => t.font).FirstOrDefault(f => f != null)
            ?? Resources.GetBuiltinResource<Font>("Arial.ttf");

        /// <summary>
        /// Makes root a full-screen shade over the menu that takes the clicks, with the menu's hotkeys off (typing would trigger them);
        /// returns the hotkeys to turn back on when the screen closes.
        /// </summary>
        internal static List<Behaviour> Overlay(RectTransform root, Canvas rootCanvas)
        {
            Stretch(root);
            Canvas canvas = root.gameObject.AddComponent<Canvas>();
            canvas.overrideSorting = true;
            canvas.sortingOrder = 30000;
            root.gameObject.AddComponent<GraphicRaycaster>();
            Image shade = root.gameObject.AddComponent<Image>();
            shade.color = new Color(0f, 0f, 0f, 0.75f);
            List<Behaviour> disabled = new List<Behaviour>();
            foreach (Behaviour hotkey in rootCanvas.GetComponentsInChildren<Behaviour>(true).Where(b => b is PhoenixPoint.Common.View.ViewControllers.HotkeyController && b.enabled))
            {
                hotkey.enabled = false;
                disabled.Add(hotkey);
            }
            return disabled;
        }

        internal static void Restore(List<Behaviour> hotkeys)
        {
            foreach (Behaviour hotkey in hotkeys)
            {
                if (hotkey != null)
                {
                    hotkey.enabled = true;
                }
            }
        }

        /// <summary>The centred, outlined panel of a screen, laying its children out in a column.</summary>
        internal static RectTransform MainPanel(Transform root, Vector2 size)
        {
            RectTransform panel = Box("Panel", root, Panel);
            panel.anchorMin = panel.anchorMax = panel.pivot = new Vector2(0.5f, 0.5f);
            panel.sizeDelta = size;
            Outline outline = panel.gameObject.AddComponent<Outline>();
            outline.effectColor = new Color(Accent.r, Accent.g, Accent.b, 0.6f);
            outline.effectDistance = new Vector2(2f, -2f);
            Column(panel.gameObject, new RectOffset(56, 56, 40, 40), 12f);
            return panel;
        }

        internal static VerticalLayoutGroup Column(GameObject target, RectOffset padding, float spacing)
        {
            VerticalLayoutGroup column = target.AddComponent<VerticalLayoutGroup>();
            column.padding = padding;
            column.spacing = spacing;
            column.childControlHeight = true;
            column.childControlWidth = true;
            column.childForceExpandHeight = false;
            column.childForceExpandWidth = true;
            return column;
        }

        internal static void Stretch(RectTransform rect, float inset = 0f)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.offsetMin = new Vector2(inset, 0f);
            rect.offsetMax = new Vector2(-inset, 0f);
        }

        internal static RectTransform Box(string name, Transform parent, Color color)
        {
            GameObject box = new GameObject(name, typeof(RectTransform), typeof(Image));
            box.transform.SetParent(parent, false);
            box.GetComponent<Image>().color = color;
            return (RectTransform)box.transform;
        }

        /// <summary>A flexible space in a layout.</summary>
        internal static void Gap(Transform parent, bool horizontal = false)
        {
            LayoutElement gap = new GameObject("Gap", typeof(RectTransform)).AddComponent<LayoutElement>();
            gap.transform.SetParent(parent, false);
            if (horizontal)
            {
                gap.flexibleWidth = 1f;
            }
            else
            {
                gap.flexibleHeight = 1f;
            }
        }

        internal Text Label(Transform parent, string text, int size, Color color, FontStyle style, float height)
        {
            GameObject go = new GameObject("Label", typeof(RectTransform), typeof(Text), typeof(LayoutElement));
            go.transform.SetParent(parent, false);
            go.GetComponent<LayoutElement>().minHeight = height;
            Text label = go.GetComponent<Text>();
            label.font = Font;
            label.fontSize = size;
            label.fontStyle = style;
            label.color = color;
            label.text = text;
            label.supportRichText = false;
            label.horizontalOverflow = HorizontalWrapMode.Wrap;
            label.verticalOverflow = VerticalWrapMode.Overflow;
            label.alignment = TextAnchor.MiddleLeft;
            label.raycastTarget = false;
            return label;
        }

        internal InputField Input(Transform parent, string value, string placeholder, int characterLimit = 0)
        {
            RectTransform box = Box("Input", parent, Field);
            box.gameObject.AddComponent<LayoutElement>().minHeight = 64f;
            Text text = Label(box, "", 30, Color.white, FontStyle.Normal, 0f);
            Text hint = Label(box, placeholder, 28, new Color(1f, 1f, 1f, 0.3f), FontStyle.Italic, 0f);
            foreach (Text t in new[] { text, hint })
            {
                RectTransform rect = (RectTransform)t.transform;
                Stretch(rect);
                rect.offsetMin = new Vector2(18f, 4f);
                rect.offsetMax = new Vector2(-18f, -4f);
                t.horizontalOverflow = HorizontalWrapMode.Overflow;
                UnityEngine.Object.Destroy(t.GetComponent<LayoutElement>());
            }
            InputField input = box.gameObject.AddComponent<InputField>();
            input.textComponent = text;
            input.placeholder = hint;
            input.targetGraphic = box.GetComponent<Image>();
            input.lineType = InputField.LineType.SingleLine;
            input.characterLimit = characterLimit;
            input.caretColor = Accent;
            input.customCaretColor = true;
            input.selectionColor = new Color(Accent.r, Accent.g, Accent.b, 0.4f);
            input.text = value;
            return input;
        }

        internal RectTransform Row(Transform parent, float height = 70f)
        {
            GameObject row = new GameObject("Row", typeof(RectTransform), typeof(HorizontalLayoutGroup), typeof(LayoutElement));
            row.transform.SetParent(parent, false);
            row.GetComponent<LayoutElement>().minHeight = height;
            HorizontalLayoutGroup layout = row.GetComponent<HorizontalLayoutGroup>();
            layout.spacing = 14f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = true;
            return (RectTransform)row.transform;
        }

        internal Button Button(Transform parent, string text, Action onClick, bool primary = false, float width = 0f, int fontSize = 30)
        {
            RectTransform box = Box(text, parent, Color.white);
            LayoutElement element = box.gameObject.AddComponent<LayoutElement>();
            element.minHeight = 70f;
            if (width > 0f)
            {
                element.minWidth = width;
                element.preferredWidth = width;
                element.flexibleWidth = 0f;
            }
            Button button = box.gameObject.AddComponent<Button>();
            button.targetGraphic = box.GetComponent<Image>();
            Recolor(button, primary ? Accent : ButtonColor);
            button.onClick.AddListener(() =>
            {
                try
                {
                    onClick();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            });
            Text label = Label(box, text, fontSize, primary ? Color.black : Color.white, FontStyle.Bold, 0f);
            label.alignment = TextAnchor.MiddleCenter;
            Stretch((RectTransform)label.transform);
            UnityEngine.Object.Destroy(label.GetComponent<LayoutElement>());
            return button;
        }

        internal static void Recolor(Button button, Color normal)
        {
            ColorBlock colors = button.colors;
            colors.normalColor = normal;
            colors.highlightedColor = Color.Lerp(normal, Color.white, 0.25f);
            colors.pressedColor = Color.Lerp(normal, Color.black, 0.25f);
            colors.selectedColor = normal;
            colors.disabledColor = new Color(normal.r, normal.g, normal.b, 0.35f);
            colors.colorMultiplier = 1f;
            button.colors = colors;
        }

        /// <summary>A vertical list that scrolls (mouse wheel, drag, or the thin bar on the right that shows when the list is
        /// longer than its space); its children go in the returned content. padding is around the rows; the bar sits in the right one.</summary>
        internal static RectTransform ScrollList(Transform parent, float spacing, int padding = 8)
        {
            RectTransform view = Box("List", parent, Field);
            view.gameObject.AddComponent<LayoutElement>().flexibleHeight = 1f;
            view.gameObject.AddComponent<RectMask2D>();
            ScrollRect scroll = view.gameObject.AddComponent<ScrollRect>();
            scroll.horizontal = false;
            scroll.movementType = ScrollRect.MovementType.Clamped;
            scroll.scrollSensitivity = 40f;
            GameObject content = new GameObject("Content", typeof(RectTransform));
            RectTransform rect = (RectTransform)content.transform;
            rect.SetParent(view, false);
            rect.anchorMin = new Vector2(0f, 1f);
            rect.anchorMax = new Vector2(1f, 1f);
            rect.pivot = new Vector2(0.5f, 1f);
            rect.offsetMin = rect.offsetMax = Vector2.zero;
            Column(content, new RectOffset(padding, padding, padding, padding), spacing);
            content.AddComponent<ContentSizeFitter>().verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            scroll.viewport = view;
            scroll.content = rect;

            float barWidth = Mathf.Max(3f, padding * 0.6f);
            RectTransform track = Box("Scrollbar", view, new Color(1f, 1f, 1f, 0.08f));
            track.anchorMin = new Vector2(1f, 0f);
            track.anchorMax = Vector2.one;
            track.pivot = new Vector2(1f, 0.5f);
            track.sizeDelta = new Vector2(barWidth, -2f * padding);
            track.anchoredPosition = new Vector2(-(padding - barWidth) / 2f, 0f);
            RectTransform area = (RectTransform)new GameObject("Sliding Area", typeof(RectTransform)).transform;
            area.SetParent(track, false);
            Stretch(area);
            RectTransform handle = Box("Handle", area, new Color(1f, 1f, 1f, 0.45f));
            Stretch(handle);
            Scrollbar bar = track.gameObject.AddComponent<Scrollbar>();
            bar.handleRect = handle;
            bar.targetGraphic = handle.GetComponent<Image>();
            bar.direction = Scrollbar.Direction.BottomToTop;
            scroll.verticalScrollbar = bar;
            scroll.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            return rect;
        }
    }
    /// <summary>
    /// The main menu's buttons (one row along the bottom, which the coop options made too long) on two rows: the buttons keep
    /// their order, the second half (Mods to Quit Game, with the coop options in) drops to a row underneath, centred under the first.
    /// Only the buttons' parent changes; the game's handlers stay on them. The second row isn't in the menu's layout: it
    /// follows the first every frame (position, shown or hidden, faded), and the halves are redone when a button comes or goes
    /// (e.g. Continue). If the second row wouldn't fit on screen, the first row moves up.
    /// </summary>
    internal static class CoopMenuRows
    {
        internal static void Build(Component loadGame)
        {
            RectTransform list = (RectTransform)loadGame.transform.parent;
            HorizontalLayoutGroup like = list.GetComponent<HorizontalLayoutGroup>();
            if (like == null)
            {
                TFTVLogger.Always($"[Coop] main menu: the buttons' list ({list.name}) has {(list.GetComponent<LayoutGroup>()?.GetType().Name ?? "no layout group")}, not a row: left on one line");
                return;
            }
            GameObject row = new GameObject("CoopMenuSecondRow", typeof(RectTransform), typeof(CanvasGroup), typeof(LayoutElement));
            RectTransform rect = (RectTransform)row.transform;
            rect.SetParent(list.parent, false);
            rect.SetSiblingIndex(list.GetSiblingIndex() + 1);
            row.GetComponent<LayoutElement>().ignoreLayout = true;
            rect.anchorMin = rect.anchorMax = new Vector2(0.5f, 0.5f);
            rect.pivot = new Vector2(0.5f, 1f);
            HorizontalLayoutGroup layout = row.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = like.spacing;
            layout.childAlignment = TextAnchor.UpperCenter;
            layout.childControlWidth = like.childControlWidth;
            layout.childControlHeight = like.childControlHeight;
            layout.childForceExpandWidth = false;
            layout.childForceExpandHeight = like.childForceExpandHeight;
            List<RectTransform> order = list.Cast<RectTransform>().Where(c => c.GetComponent<Selectable>() != null || c.GetComponent<PhoenixPoint.Common.View.ViewControllers.PhoenixGeneralButton>() != null).ToList();
            list.parent.gameObject.AddComponent<Follower>().Init(list, rect, order);
            TFTVLogger.Always($"[Coop] main menu: {order.Count} buttons over two rows ({string.Join(", ", order.Select(o => o.name))})");
        }

        private class Follower : MonoBehaviour
        {
            private RectTransform _list;
            private RectTransform _row;
            private CanvasGroup _fade;
            private List<RectTransform> _order;
            private string _signature;
            private float _lifted;
            private readonly Vector3[] _corners = new Vector3[4];

            internal void Init(RectTransform list, RectTransform row, List<RectTransform> order)
            {
                _list = list;
                _row = row;
                _order = order;
                _fade = row.GetComponent<CanvasGroup>();
            }

            private void LateUpdate()
            {
                try
                {
                    if (_row == null || _list == null)
                    {
                        Destroy(this);
                        return;
                    }
                    bool shown = _list.gameObject.activeInHierarchy;
                    if (_row.gameObject.activeSelf != shown)
                    {
                        _row.gameObject.SetActive(shown);
                    }
                    if (!shown)
                    {
                        return;
                    }
                    Split();
                    float alpha = 1f;
                    bool interactable = true;
                    for (Transform t = _list; t != null && t != _row.parent; t = t.parent)
                    {
                        CanvasGroup group = t.GetComponent<CanvasGroup>();
                        if (group != null)
                        {
                            alpha *= group.alpha;
                            interactable &= group.interactable && group.blocksRaycasts;
                        }
                    }
                    _fade.alpha = alpha;
                    _fade.interactable = _fade.blocksRaycasts = interactable;
                    Place();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    Destroy(this);
                }
            }

            /// <summary>First half of the shown buttons in the menu's row, the rest in the second; redone when one is shown or hidden.</summary>
            private void Split()
            {
                _order.RemoveAll(b => b == null);
                string signature = string.Join("|", _order.Select(b => b.name + (b.gameObject.activeSelf ? "+" : "-")));
                if (signature == _signature)
                {
                    return;
                }
                _signature = signature;
                int shown = _order.Count(b => b.gameObject.activeSelf);
                int firstRow = (shown + 1) / 2;
                int seen = 0;
                RectTransform previousInList = null;
                foreach (RectTransform button in _order)
                {
                    bool second = button.gameObject.activeSelf ? seen++ >= firstRow : seen >= firstRow; // hidden ones stay beside their neighbours
                    if (second)
                    {
                        button.SetParent(_row, false);
                        button.SetAsLastSibling();
                    }
                    else
                    {
                        if (button.parent != _list)
                        {
                            button.SetParent(_list, false);
                            button.SetSiblingIndex(previousInList != null ? previousInList.GetSiblingIndex() + 1 : 0);
                        }
                        previousInList = button;
                    }
                }
            }

            /// <summary>Under the first row, centred on it; the first row moves up if the second would be off screen.</summary>
            private void Place()
            {
                RectTransform space = (RectTransform)_row.parent;
                float left = float.MaxValue, right = float.MinValue, bottom = float.MaxValue, top = float.MinValue;
                foreach (RectTransform child in _list)
                {
                    if (!child.gameObject.activeInHierarchy || !_order.Contains(child))
                    {
                        continue;
                    }
                    child.GetWorldCorners(_corners);
                    foreach (Vector3 corner in _corners)
                    {
                        Vector3 local = space.InverseTransformPoint(corner);
                        left = Mathf.Min(left, local.x);
                        right = Mathf.Max(right, local.x);
                        bottom = Mathf.Min(bottom, local.y);
                        top = Mathf.Max(top, local.y);
                    }
                }
                if (left > right)
                {
                    return;
                }
                HorizontalLayoutGroup layout = _row.GetComponent<HorizontalLayoutGroup>();
                float width = 0f, height = 0f;
                int count = 0;
                foreach (RectTransform child in _row)
                {
                    if (child.gameObject.activeSelf)
                    {
                        width += Mathf.Max(LayoutUtility.GetPreferredWidth(child), child.rect.width);
                        height = Mathf.Max(height, LayoutUtility.GetPreferredHeight(child), child.rect.height);
                        count++;
                    }
                }
                width += Mathf.Max(0, count - 1) * layout.spacing;
                float rowHeight = top - bottom;
                height = Mathf.Max(height, rowHeight);
                float gap = rowHeight * 0.35f;
                _row.sizeDelta = new Vector2(width, height);

                // room below? measured against the whole screen (the root canvas)
                Canvas root = _row.GetComponentInParent<Canvas>()?.rootCanvas;
                if (root != null)
                {
                    RectTransform screen = (RectTransform)root.transform;
                    screen.GetWorldCorners(_corners);
                    float screenBottom = space.InverseTransformPoint(_corners[0]).y;
                    // free: room left under the second row (negative: it would be off screen)
                    float free = (bottom - gap - height) - (screenBottom + gap);
                    float change = free < 0f ? -free : -Mathf.Min(_lifted, free); // move up, or back down as far as moved
                    change = Mathf.Min(change, 3f * rowHeight - _lifted); // never far (and never again and again, if a layout puts it back)
                    bool placedByLayout = _list.parent.GetComponent<LayoutGroup>() != null && _list.GetComponent<LayoutElement>()?.ignoreLayout != true;
                    if (!placedByLayout && Mathf.Abs(change) > 0.5f)
                    {
                        _list.anchoredPosition += new Vector2(0f, change);
                        _lifted += change;
                        bottom += change;
                    }
                }
                Vector2 anchor = new Vector2((_row.anchorMin.x - space.pivot.x) * space.rect.width, (_row.anchorMin.y - space.pivot.y) * space.rect.height);
                _row.anchoredPosition = new Vector2((left + right) / 2f, bottom - gap) - anchor;
            }
        }
    }
}
