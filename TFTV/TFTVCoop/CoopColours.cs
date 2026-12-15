using Base.Core;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Entities.Addons;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Entities.GameTagsTypes;
using PhoenixPoint.Common.View.ViewControllers;
using PhoenixPoint.Geoscape.View.ViewModules;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// Free colours: hair, eyes, armour primary and secondary can be any colour, not only the game's presets. Picked in a popup
    /// palette opened from the soldier editor's colour rows (their arrows are gone: the popup has the presets too).
    ///
    /// Kept in the soldier's looks string (ArmourLooks: "HairColor=#RRGGBB;Primary=#..."), so it is saved, carried into battle,
    /// kept for pool soldiers and given to their recruits like armour looks. The soldier keeps their preset as well: what shows
    /// where a free colour isn't applied. Applied where the game hands a colour to the model's shader
    /// (<c>HighlightControllerComponent.CustomizeColor</c>), for the soldier the model belongs to (ArmourLooks.LooksFor).
    /// </summary>
    internal static class CoopColours
    {
        internal static readonly string[] Keys = { "HairColor", "EyeColor", "Primary", "Secondary" };
        private static readonly string[] Titles = { "HAIR COLOR", "EYE COLOR", "PRIMARY COLOR", "SECONDARY COLOR" };

        /// <summary>While dragging in the palette: the colour shown on the soldier in the squad bay before it is kept.</summary>
        internal static string PreviewKey;
        internal static Color PreviewColor;

        private static Dictionary<string, string> _keyOfParam;

        private static HumanCustomizationDef Customization => GameUtl.GameComponent<SharedData>().SharedGameTags.HumanCustomization;

        /// <summary>Hair / eye / primary / secondary for a shader parameter, from the presets' own parameter names.</summary>
        internal static string KeyFor(string param)
        {
            if (_keyOfParam == null)
            {
                _keyOfParam = new Dictionary<string, string>();
                CustomizationColorPaletteDef palette = Customization.CustomizationPaletteDef;
                void Add(IEnumerable<CustomizationColorTagDef> tags, string which)
                {
                    foreach (string name in tags.Where(t => t != null && !string.IsNullOrEmpty(t.ShaderParamName)).Select(t => t.ShaderParamName).Distinct())
                    {
                        if (!_keyOfParam.ContainsKey(name))
                        {
                            _keyOfParam[name] = which;
                        }
                    }
                }
                Add(palette.GetHairColorTags(), "HairColor");
                Add(palette.GetEyeColorTags(), "EyeColor");
                Add(palette.GetPrimaryColorTags(), "Primary");
                Add(palette.GetSecondaryColorTags(), "Secondary");
                TFTVLogger.Always($"[Coop] colours: shader parameters {string.Join(", ", _keyOfParam.Select(p => p.Key + "=" + p.Value))}");
            }
            return param != null && _keyOfParam.TryGetValue(param, out string key) ? key : null;
        }

        internal static bool TryGet(string looks, string key, out Color color)
        {
            color = Color.white;
            string hex = ArmourLooks.Slot(looks, key);
            return hex != null && ColorUtility.TryParseHtmlString(hex, out color);
        }

        internal static string Hex(Color color) => "#" + ColorUtility.ToHtmlStringRGB(color);

        /// <summary>Redraws the squad bay's soldier (colours are applied as each part refreshes).</summary>
        internal static void RefreshBay()
        {
            AddonsManager manager = ArmourLooks.Owners.Bay()?.AddonsManager;
            if (manager != null)
            {
                ArmourLooks.Refresh(manager);
            }
        }

        // ------------------------------------------------------------ the editor's colour rows

        private static GameObject _rows;

        internal static void Build(UIModuleSoldierCustomization module, Canvas canvas)
        {
            Remove();
            if (module == null || canvas == null)
            {
                return;
            }
            _rows = new GameObject("CoopColourRows");
            _rows.transform.SetParent(canvas.transform, false);
            Rows rows = _rows.AddComponent<Rows>();
            rows.Module = module;
            rows.Canvas = canvas;
            rows.Sections = new[] { module.HairColorCustomization, module.EyeColorCustomization, module.ArmorColorCustomization, module.ArmorColorCustomizationSecondary };
        }

        internal static void Remove()
        {
            Picker.Close();
            if (_rows != null)
            {
                _rows.GetComponent<Rows>()?.Restore();
                UnityEngine.Object.Destroy(_rows);
            }
            _rows = null;
            PreviewKey = null;
        }

        private class Rows : MonoBehaviour
        {
            internal UIModuleSoldierCustomization Module;
            internal Canvas Canvas;
            internal UIModuleCustomizationSection[] Sections;
            private readonly bool[] _custom = new bool[4];
            private readonly PhoenixGeneralButton.ClickedEventHandler[] _clicks = new PhoenixGeneralButton.ClickedEventHandler[4];

            private void Update()
            {
                try
                {
                    bool editing = ArmourLooksEditor.Edited(out string looks);
                    for (int i = 0; i < Sections.Length; i++)
                    {
                        UIModuleCustomizationSection section = Sections[i];
                        if (section == null)
                        {
                            continue;
                        }
                        // no arrows: the popup has the presets
                        if (section.LeftArrow != null && section.LeftArrow.gameObject.activeSelf)
                        {
                            section.LeftArrow.gameObject.SetActive(false);
                        }
                        if (section.RightArrow != null && section.RightArrow.gameObject.activeSelf)
                        {
                            section.RightArrow.gameObject.SetActive(false);
                        }
                        if (_clicks[i] == null)
                        {
                            int at = i;
                            _clicks[i] = () => Open(at);
                        }
                        if (section.CentralButton.PointerClicked != _clicks[i])
                        {
                            section.CentralButton.PointerClicked = _clicks[i]; // the swatch opens the palette (instead of the next preset)
                        }

                        Color color = PreviewColor;
                        bool custom = editing && (PreviewKey == Keys[i] || TryGet(looks, Keys[i], out color));
                        if (custom)
                        {
                            if (section.ImageBox != null)
                            {
                                section.ImageBox.color = color;
                            }
                        }
                        else if (_custom[i])
                        {
                            section.ForceRefresh(); // back to the preset's swatch and number
                        }
                        _custom[i] = custom;

                        // no preset number: the swatch says it (a unique soldier's row keeps its "Unique")
                        Text number = section.CurrentItem?.GetComponent<Text>();
                        if (number != null && number.text.Length > 0 && Traverse.Create(section).Field("_enabled").GetValue<bool>())
                        {
                            number.text = "";
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    enabled = false;
                }
            }

            private void Open(int index)
            {
                try
                {
                    UIModuleCustomizationSection section = Sections[index];
                    if (!Traverse.Create(section).Field("_enabled").GetValue<bool>() || !ArmourLooksEditor.Edited(out string looks))
                    {
                        return; // a unique soldier's colour, or nobody to colour
                    }
                    Color start = TryGet(looks, Keys[index], out Color custom) ? custom : section.ImageBox != null ? section.ImageBox.color : Color.white;
                    Picker.Open(Canvas, CoopUi.FontOf(Module), section, Keys[index], Titles[index], start);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            internal void Restore()
            {
                foreach (UIModuleCustomizationSection section in Sections ?? new UIModuleCustomizationSection[0])
                {
                    if (section == null)
                    {
                        continue;
                    }
                    try
                    {
                        section.LeftArrow?.gameObject.SetActive(true);
                        section.RightArrow?.gameObject.SetActive(true);
                        section.CentralButton.PointerClicked = (PhoenixGeneralButton.ClickedEventHandler)Delegate.CreateDelegate(
                            typeof(PhoenixGeneralButton.ClickedEventHandler), section, "NextOption");
                        section.ForceRefresh();
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }
        }

        // ------------------------------------------------------------ the popup palette

        private class Picker : MonoBehaviour
        {
            private static Picker _open;

            private UIModuleCustomizationSection _section;
            private string _key;
            private float _h, _s, _v;
            private Texture2D _square, _hueBar;
            private RectTransform _squareMark, _hueMark;
            private Image _swatch;
            private Text _hex;
            private float _refreshAt;
            private bool _dirty;

            internal static void Close()
            {
                if (_open != null)
                {
                    _open.Finish();
                }
            }

            internal static void Open(Canvas canvas, Font font, UIModuleCustomizationSection section, string key, string title, Color start)
            {
                Close();
                RectTransform canvasRect = (RectTransform)canvas.transform;
                float w = canvasRect.rect.width, k = w / 1920f;

                // a dimmed backdrop: clicking outside the palette closes it
                RectTransform backdrop = CoopUi.Box("CoopColourPicker", canvas.transform, new Color(0f, 0f, 0f, 0.35f));
                CoopUi.Stretch(backdrop);
                backdrop.gameObject.AddComponent<Button>().onClick.AddListener(Close);
                Picker picker = backdrop.gameObject.AddComponent<Picker>();
                _open = picker;
                picker._section = section;
                picker._key = key;
                Color.RGBToHSV(start, out picker._h, out picker._s, out picker._v);

                float pad = 16f * k, square = 300f * k, bar = 32f * k;
                List<CustomizationColorTagDef> presets = Presets(section);
                int perRow = 8;
                float cell = (square + pad + bar) / perRow;
                int presetRows = (presets.Count + perRow - 1) / perRow;
                float width = pad * 3 + square + bar, height = pad * 6 + 40f * k + square + 44f * k + presetRows * cell + 56f * k;

                RectTransform panel = CoopUi.Box("Panel", backdrop, new Color(0.04f, 0.05f, 0.06f, 0.97f));
                panel.gameObject.AddComponent<Outline>().effectColor = new Color(1f, 1f, 1f, 0.2f);
                panel.anchorMin = panel.anchorMax = new Vector2(0f, 0.5f);
                panel.pivot = new Vector2(0f, 0.5f);
                panel.sizeDelta = new Vector2(width, height);
                panel.anchoredPosition = new Vector2(w * 0.34f, 0f);
                panel.gameObject.AddComponent<Button>().transition = Selectable.Transition.None; // clicks on the panel don't close it

                float y = -pad;
                Text heading = picker.Label(panel, font, title, Mathf.RoundToInt(26 * k), Color.white, new Vector2(pad, y), new Vector2(width - pad * 2, 40f * k));
                heading.alignment = TextAnchor.MiddleLeft;
                y -= 40f * k + pad;

                // saturation (across) and brightness (up) for the hue, and the hue bar beside it
                picker._square = new Texture2D(64, 64, TextureFormat.RGB24, false) { wrapMode = TextureWrapMode.Clamp };
                RawImage squareImage = picker.Raw(panel, picker._square, new Vector2(pad, y), new Vector2(square, square));
                squareImage.gameObject.AddComponent<Drag>().OnPick = (p, up) => { picker._s = p.x; picker._v = p.y; picker.Changed(up); };
                picker._squareMark = picker.Mark(squareImage.rectTransform, 14f * k);
                picker._hueBar = new Texture2D(1, 128, TextureFormat.RGB24, false) { wrapMode = TextureWrapMode.Clamp };
                for (int i = 0; i < 128; i++)
                {
                    picker._hueBar.SetPixel(0, i, Color.HSVToRGB(i / 127f, 1f, 1f));
                }
                picker._hueBar.Apply();
                RawImage hueImage = picker.Raw(panel, picker._hueBar, new Vector2(pad * 2 + square, y), new Vector2(bar, square));
                hueImage.gameObject.AddComponent<Drag>().OnPick = (p, up) => { picker._h = Mathf.Clamp01(p.y); picker.DrawSquare(); picker.Changed(up); };
                picker._hueMark = picker.Mark(hueImage.rectTransform, 10f * k);
                y -= square + pad;

                // what it is now
                RectTransform swatch = CoopUi.Box("Swatch", panel, Color.white);
                Place(swatch, new Vector2(pad, y), new Vector2(80f * k, 44f * k));
                picker._swatch = swatch.GetComponent<Image>();
                picker._hex = picker.Label(panel, font, "", Mathf.RoundToInt(22 * k), CoopUi.Muted, new Vector2(pad * 2 + 80f * k, y), new Vector2(200f * k, 44f * k));
                picker._hex.alignment = TextAnchor.MiddleLeft;
                y -= 44f * k + pad;

                // the game's presets for this colour
                for (int i = 0; i < presets.Count; i++)
                {
                    int at = i;
                    RectTransform cellRect = CoopUi.Box("Preset", panel, PresetColor(section, presets[i]));
                    Place(cellRect, new Vector2(pad + (i % perRow) * cell, y - (i / perRow) * cell), new Vector2(cell - 4f * k, cell - 4f * k));
                    cellRect.gameObject.AddComponent<Outline>().effectColor = new Color(0f, 0f, 0f, 0.6f);
                    cellRect.gameObject.AddComponent<Button>().onClick.AddListener(() => picker.UsePreset(at));
                }
                y -= presetRows * cell + pad;

                RectTransform done = CoopUi.Box("Done", panel, CoopUi.ButtonColor);
                Place(done, new Vector2(width - pad - 160f * k, y), new Vector2(160f * k, 48f * k));
                done.gameObject.AddComponent<Button>().onClick.AddListener(Close);
                Text doneText = picker.Label(done, font, "DONE", Mathf.RoundToInt(22 * k), Color.white, Vector2.zero, new Vector2(160f * k, 48f * k));
                doneText.alignment = TextAnchor.MiddleCenter;

                picker.DrawSquare();
                picker.Show();
            }

            private static List<CustomizationColorTagDef> Presets(UIModuleCustomizationSection section)
            {
                return (Traverse.Create(section).Field("_possibleValues").GetValue<List<CustomizationTagDef>>() ?? new List<CustomizationTagDef>())
                    .OfType<CustomizationColorTagDef>().ToList();
            }

            private static Color PresetColor(UIModuleCustomizationSection section, CustomizationColorTagDef tag)
            {
                return section.IsFancy ? Customization.FancyVehicleCustomizationPaletteDef.MatchColor(tag) : Customization.CustomizationPaletteDef.MatchColor(tag);
            }

            private Color Current => Color.HSVToRGB(_h, _s, _v);

            /// <summary>Picked in the palette: shown on the soldier at once (a few times a second while dragging), kept when let go.</summary>
            private void Changed(bool released)
            {
                Show();
                PreviewKey = _key;
                PreviewColor = Current;
                _dirty = true;
                if (released)
                {
                    Keep();
                }
            }

            private void Keep()
            {
                if (ArmourLooksEditor.Edited(out string looks))
                {
                    ArmourLooksEditor.SetEdited(ArmourLooks.With(looks, _key, Hex(Current)));
                }
                PreviewKey = null;
                _dirty = false;
                RefreshBay();
            }

            /// <summary>A preset: the soldier's colour is the game's own again (chosen as the arrows would).</summary>
            private void UsePreset(int index)
            {
                try
                {
                    PreviewKey = null;
                    _dirty = false;
                    if (ArmourLooksEditor.Edited(out string looks))
                    {
                        ArmourLooksEditor.SetEdited(ArmourLooks.With(looks, _key, null));
                    }
                    Traverse section = Traverse.Create(_section);
                    section.Property("CurrentIndex").SetValue(index);
                    section.Method("OnNewValue").GetValue();
                    Color.RGBToHSV(PresetColor(_section, Presets(_section)[index]), out _h, out _s, out _v);
                    DrawSquare();
                    Show();
                    RefreshBay();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            private void Update()
            {
                if (_dirty && PreviewKey != null && Time.unscaledTime >= _refreshAt)
                {
                    _refreshAt = Time.unscaledTime + 0.06f;
                    try
                    {
                        RefreshBay();
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }

            private void Finish()
            {
                if (_dirty)
                {
                    Keep();
                }
                PreviewKey = null;
                _open = null;
                if (_square != null)
                {
                    Destroy(_square);
                }
                if (_hueBar != null)
                {
                    Destroy(_hueBar);
                }
                Destroy(gameObject);
            }

            private void DrawSquare()
            {
                for (int x = 0; x < 64; x++)
                {
                    for (int y = 0; y < 64; y++)
                    {
                        _square.SetPixel(x, y, Color.HSVToRGB(_h, x / 63f, y / 63f));
                    }
                }
                _square.Apply();
            }

            private void Show()
            {
                _swatch.color = Current;
                _hex.text = Hex(Current);
                Move(_squareMark, _s, _v);
                Move(_hueMark, 0.5f, _h);
            }

            private static void Move(RectTransform mark, float x, float y)
            {
                mark.anchorMin = mark.anchorMax = new Vector2(Mathf.Clamp01(x), Mathf.Clamp01(y));
                mark.anchoredPosition = Vector2.zero;
            }

            private RectTransform Mark(RectTransform parent, float size)
            {
                RectTransform mark = CoopUi.Box("Mark", parent, new Color(0f, 0f, 0f, 0f));
                mark.sizeDelta = new Vector2(size, size);
                Outline ring = mark.gameObject.AddComponent<Outline>();
                ring.effectColor = Color.white;
                ring.effectDistance = new Vector2(2f, 2f);
                mark.GetComponent<Image>().raycastTarget = false;
                Image inner = CoopUi.Box("Dot", mark, Color.white).GetComponent<Image>();
                inner.rectTransform.sizeDelta = new Vector2(size * 0.3f, size * 0.3f);
                inner.raycastTarget = false;
                return mark;
            }

            private RawImage Raw(RectTransform parent, Texture texture, Vector2 at, Vector2 size)
            {
                GameObject go = new GameObject("Palette", typeof(RectTransform));
                go.transform.SetParent(parent, false);
                RawImage image = go.AddComponent<RawImage>();
                image.texture = texture;
                Place(image.rectTransform, at, size);
                return image;
            }

            private Text Label(RectTransform parent, Font font, string text, int size, Color color, Vector2 at, Vector2 box)
            {
                GameObject go = new GameObject("Label", typeof(RectTransform));
                go.transform.SetParent(parent, false);
                Text label = go.AddComponent<Text>();
                label.font = font;
                label.fontSize = size;
                label.color = color;
                label.text = text;
                label.raycastTarget = false;
                Place(label.rectTransform, at, box);
                return label;
            }

            /// <summary>Top-left placement inside the parent.</summary>
            private static void Place(RectTransform rect, Vector2 at, Vector2 size)
            {
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(0f, 1f);
                rect.sizeDelta = size;
                rect.anchoredPosition = at;
            }
        }

        /// <summary>Click or drag on a palette: where, from 0 to 1 across and up.</summary>
        private class Drag : MonoBehaviour, IPointerDownHandler, IDragHandler, IPointerUpHandler
        {
            internal Action<Vector2, bool> OnPick;

            public void OnPointerDown(PointerEventData data) => Pick(data, false);
            public void OnDrag(PointerEventData data) => Pick(data, false);
            public void OnPointerUp(PointerEventData data) => Pick(data, true);

            private void Pick(PointerEventData data, bool released)
            {
                RectTransform rect = (RectTransform)transform;
                if (RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, data.position, data.pressEventCamera, out Vector2 local))
                {
                    Rect r = rect.rect;
                    OnPick?.Invoke(new Vector2(Mathf.Clamp01((local.x - r.xMin) / r.width), Mathf.Clamp01((local.y - r.yMin) / r.height)), released);
                }
            }
        }
    }

    /// <summary>A soldier's free colour goes to the shader instead of their preset's.</summary>
    [HarmonyPatch(typeof(HighlightControllerComponent), nameof(HighlightControllerComponent.CustomizeColor))]
    internal static class HighlightControllerComponent_CustomizeColor_patch
    {
        public static void Prefix(HighlightControllerComponent __instance, string customParamName, ref Color paramColor)
        {
            try
            {
                if (!ArmourLooks.Any && CoopColours.PreviewKey == null)
                {
                    return;
                }
                string key = CoopColours.KeyFor(customParamName);
                if (key == null || !(__instance.Highlightable is Addon addon))
                {
                    return;
                }
                AddonsManager manager = addon.GetAddonsManager();
                if (manager == null)
                {
                    return;
                }
                if (CoopColours.PreviewKey == key && ArmourLooks.Owners.Bay()?.AddonsManager == manager)
                {
                    paramColor = CoopColours.PreviewColor;
                    return;
                }
                if (CoopColours.TryGet(ArmourLooks.LooksFor(manager), key, out Color color))
                {
                    paramColor = color;
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }
}
