using Base.Core;
using I2.Loc;
using PhoenixPoint.Common.View.ViewControllers;
using PhoenixPoint.Geoscape.Levels;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// A square geoscape button in the row of the Bases button (bottom right): built from TFTV's Recruits button
    /// (top label / icon / bottom label), or from Bases if that is missing. Slots count leftwards from Bases, after
    /// TFTV's own buttons there (Recruits, slot 1; Marketplace, slot 2) when they are shown.
    /// </summary>
    internal class CoopGeoButton
    {
        private readonly string _name;
        private readonly string _iconFile;
        private readonly Action _onClick;
        private PhoenixGeneralButton _button;
        private int _fontSize;

        /// <summary>
        /// A label wider than the button (CHARACTER) spilled over the edges and its neighbours: it is drawn smaller until it fits
        /// inside the button, at most the game's own size.
        /// </summary>
        private void Fit(Text label)
        {
            if (_button == null || _fontSize <= 0)
            {
                return;
            }
            float room = ((RectTransform)_button.transform).rect.width - 8f;
            label.fontSize = _fontSize;
            while (label.fontSize > 8 && label.preferredWidth > room)
            {
                label.fontSize--;
            }
        }
        private Text _top;
        private Text _bottom;
        private Image _icon;
        private Pulse _pulse;

        internal CoopGeoButton(string name, string iconFile, Action onClick)
        {
            _name = name;
            _iconFile = iconFile;
            _onClick = onClick;
        }

        internal bool Exists => _button != null;

        /// <summary>Shows the button in the given slot (counting coop slots from 0), or hides it.</summary>
        internal void Show(GeoLevelController level, bool show, int coopSlot, string top, string bottom, bool pulse)
        {
            if (_button == null)
            {
                if (!show)
                {
                    return;
                }
                Create(level);
                if (_button == null)
                {
                    return;
                }
            }
            if (_button.gameObject.activeSelf != show)
            {
                _button.gameObject.SetActive(show);
            }
            if (!show)
            {
                return;
            }
            Place(level, coopSlot);
            if (_top != null && _top.text != top) { _top.text = top; Fit(_top); }
            if (_bottom != null && _bottom.text != bottom) { _bottom.text = bottom; Fit(_bottom); }
            _pulse.Active = pulse;
        }

        private static PhoenixGeneralButton Bases(GeoLevelController level) => level?.View?.GeoscapeModules?.BaseManagementModule?.OpenModuleButton;

        private void Create(GeoLevelController level)
        {
            PhoenixGeneralButton bases = Bases(level);
            if (bases == null)
            {
                return;
            }
            Transform recruits = bases.transform.parent.Find("UIButton_Icon_Recruits");
            GameObject template = recruits != null ? recruits.gameObject : bases.gameObject;
            GameObject clone = UnityEngine.Object.Instantiate(template, bases.transform.parent, worldPositionStays: false);
            clone.name = _name;
            clone.SetActive(true);
            _button = clone.GetComponent<PhoenixGeneralButton>();

            foreach (HotkeyController hotkey in clone.GetComponentsInChildren<HotkeyController>(true))
            {
                if (hotkey.HotkeyIcon != null) hotkey.HotkeyIcon.gameObject.SetActive(false);
                if (hotkey.HotkeyText != null) hotkey.HotkeyText.gameObject.SetActive(false);
                hotkey.enabled = false;
                UnityEngine.Object.Destroy(hotkey);
            }
            foreach (Localize localize in clone.GetComponentsInChildren<Localize>(true))
            {
                localize.enabled = false;
            }

            List<Text> texts = clone.GetComponentsInChildren<Text>(true).ToList();
            _top = texts.FirstOrDefault(t => t.name == "Label_Top");
            _bottom = texts.FirstOrDefault(t => t.name == "Label_Bottom");
            if (_top == null)
            {
                _bottom = texts.FirstOrDefault(t => t.gameObject.activeSelf); // the Bases layout: one label
            }
            _fontSize = (_top ?? _bottom)?.fontSize ?? 0;
            foreach (Text other in texts.Where(t => t != _top && t != _bottom))
            {
                other.text = "";
            }

            _icon = (clone.transform.Find("Group/TFTV_ContentStack/Image_Icon")
                ?? clone.transform.Find("Group/TFTV_VerticalStack/Image_Icon")
                ?? clone.transform.Find("Group/Image_Icon"))?.GetComponent<Image>();
            Sprite sprite = _iconFile == null ? null : Helper.CreateSpriteFromImageFile(_iconFile);
            if (_icon != null && sprite != null)
            {
                _icon.sprite = sprite;
                _icon.preserveAspect = true;
            }

            if (_button.BaseButton != null)
            {
                _button.BaseButton.onClick.RemoveAllListeners(); // the clone mustn't open Bases or the recruits overlay
                _button.BaseButton.onClick.AddListener(() =>
                {
                    try
                    {
                        _onClick();
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                });
            }
            _button.PointerClicked = null;
            _pulse = clone.AddComponent<Pulse>();
            _pulse.Init(_icon, _top, _bottom);
            TFTVLogger.Always($"[Coop] geoscape button {_name} created from {template.name}");
        }

        private void Place(GeoLevelController level, int coopSlot)
        {
            PhoenixGeneralButton bases = Bases(level);
            if (bases == null)
            {
                return;
            }
            RectTransform baseRect = (RectTransform)bases.transform;
            RectTransform rect = (RectTransform)_button.transform;
            // TFTV's own buttons come first: Recruits in slot 1, Marketplace in slot 2 (when shown)
            Transform recruits = bases.transform.parent.Find("UIButton_Icon_Recruits");
            Transform marketplace = bases.transform.parent.Find("UIButton_Icon_Marketplace");
            int taken = marketplace != null && marketplace.gameObject.activeSelf ? 2 : recruits != null && recruits.gameObject.activeSelf ? 1 : 0;
            int slot = coopSlot + 1 + taken;
            rect.anchorMin = baseRect.anchorMin;
            rect.anchorMax = baseRect.anchorMax;
            rect.pivot = baseRect.pivot;
            rect.sizeDelta = baseRect.sizeDelta;
            rect.anchoredPosition = baseRect.anchoredPosition + new Vector2(-(baseRect.sizeDelta.x + 16f) * slot, 0f);
        }

        /// <summary>Pulses the icon and labels between white and TFTV orange while Active.</summary>
        private class Pulse : MonoBehaviour
        {
            private static readonly Color Orange = new Color32(210, 138, 48, 255);
            private Graphic[] _graphics;
            internal bool Active;

            internal void Init(params Graphic[] graphics)
            {
                _graphics = graphics.Where(g => g != null).ToArray();
            }

            private void Update()
            {
                if (_graphics == null)
                {
                    return;
                }
                Color color = Color.white;
                if (Active)
                {
                    float t = (Mathf.Sin(Time.unscaledTime * 4f) + 1f) / 2f;
                    color = Color.Lerp(Color.white, Orange, t);
                }
                foreach (Graphic graphic in _graphics)
                {
                    graphic.color = color;
                }
            }
        }
    }
}
