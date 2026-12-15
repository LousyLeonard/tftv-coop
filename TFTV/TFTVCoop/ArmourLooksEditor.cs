using Base.Core;
using PhoenixPoint.Common.Entities.Addons;
using PhoenixPoint.Common.View.ViewModules;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.View.ViewModules;
using PhoenixPoint.Tactical.Entities.Equipments;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// HELMET LOOK / TORSO LOOK / LEGS LOOK on the right of the soldier in the game's soldier editor (ArmourLooks): copies of the
    /// editor's HEAD row, arrows stepping through every armour model for the slot ("AS WORN" first). Shift steps 10 at a time.
    /// Shown for human soldiers. In the character pool's editor they sit in the pool's panel (above NEW / COPY / DELETE) and edit
    /// the pool soldier, whose looks a recruit drawn from them gets.
    /// </summary>
    internal static class ArmourLooksEditor
    {
        private static GameObject _box;

        /// <summary>Called as the soldier editor opens.</summary>
        internal static void Build()
        {
            try
            {
                Remove();
                GeoLevelController level = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
                UIModuleSoldierCustomization module = level?.View?.GeoscapeModules?.SoldierCustomizationModule;
                // copied from ARMOR PATTERN: always on (HEAD is switched off for unique soldiers, and a copy would be too)
                UIModuleCustomizationSection head = module?.PatternCustomization ?? module?.HeadCustomization;
                if (head == null)
                {
                    return;
                }
                Canvas canvas = head.GetComponentInParent<Canvas>()?.rootCanvas;
                if (canvas == null)
                {
                    return;
                }
                RectTransform source = (RectTransform)head.transform;
                RectTransform canvasRect = (RectTransform)canvas.transform;
                float width = source.rect.width, height = source.rect.height, gap = height * 0.15f;

                float total = height * 3 + gap * 2;
                _box = new GameObject("CoopArmourLooks", typeof(RectTransform));
                RectTransform box = (RectTransform)_box.transform;
                box.SetParent(canvas.transform, false);
                box.anchorMin = box.anchorMax = new Vector2(1f, 0.5f);
                box.pivot = new Vector2(1f, 0.5f);
                float scale = canvas.transform.lossyScale.x > 0 ? source.lossyScale.x / canvas.transform.lossyScale.x : 1f;
                RectTransform pool = CoopPoolWorkshop.PanelRect;
                if (pool != null)
                {
                    // selectors - soldier - looks - pool: the looks just left of the pool's panel (its right edge is in by a fifteenth
                    // of its width), a little smaller; the soldier and the left options make room (Layout)
                    scale *= 0.85f;
                    float poolLeft = pool.rect.width * (1f + 24f / 360f);
                    box.anchoredPosition = new Vector2(-poolLeft - canvasRect.rect.width * 0.01f - width * scale * 0.13f, canvasRect.rect.height * 0.12f);
                    _layout = new Layout(head.transform.parent as RectTransform, -canvasRect.rect.width * 0.06f, module, canvas);
                }
                else
                {
                    // on the right of the soldier, clear of the screen's edge (the right arrow sits outside the row)
                    box.anchoredPosition = new Vector2(-canvasRect.rect.width * 0.03f - width * scale * 0.15f, canvasRect.rect.height * 0.12f);
                }
                box.localScale = Vector3.one * scale;
                box.sizeDelta = new Vector2(width, total);

                Text[] values = new Text[ArmourLooks.Slots.Length];
                for (int i = 0; i < ArmourLooks.Slots.Length; i++)
                {
                    string slot = ArmourLooks.Slots[i];
                    GameObject row = CoopPoolWorkshop.CopyRow(head, "CoopLook" + slot, ArmourLooks.SlotTitles[i], by => Step(slot, by));
                    RectTransform rect = (RectTransform)row.transform;
                    rect.SetParent(box, false);
                    rect.localScale = Vector3.one;
                    foreach (LayoutElement element in row.GetComponents<LayoutElement>())
                    {
                        element.ignoreLayout = true;
                    }
                    rect.anchorMin = new Vector2(0f, 1f);
                    rect.anchorMax = new Vector2(1f, 1f);
                    rect.pivot = new Vector2(0.5f, 1f);
                    rect.sizeDelta = new Vector2(0f, height);
                    rect.anchoredPosition = new Vector2(0f, -i * (height + gap));
                    Text value = row.GetComponentsInChildren<Text>(true).FirstOrDefault(t => t.name == "CoopValue");
                    if (value != null)
                    {
                        value.resizeTextForBestFit = true;
                        value.resizeTextMinSize = Math.Max(8, value.fontSize / 2);
                        value.resizeTextMaxSize = value.fontSize;
                        value.horizontalOverflow = HorizontalWrapMode.Wrap;
                        value.verticalOverflow = VerticalWrapMode.Truncate;
                    }
                    values[i] = value;
                }
                CoopColours.Build(module, canvas);
                View view = box.gameObject.AddComponent<View>();
                view.Module = module;
                view.Values = values;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                Remove();
            }
        }

        private static Layout _layout;

        /// <summary>Called as the soldier editor closes.</summary>
        internal static void Remove()
        {
            CoopColours.Remove();
            _layout?.Undo();
            _layout = null;
            if (_box != null)
            {
                UnityEngine.Object.Destroy(_box);
            }
            _box = null;
        }

        /// <summary>The looks of whoever is edited: a key for change detection, or null when nobody's armour can take a look.</summary>
        private static string Who(out string looks)
        {
            looks = null;
            if (CoopPoolWorkshop.Active)
            {
                looks = CoopPoolWorkshop.PoolLooks;
                return "pool";
            }
            GeoCharacter soldier = Soldier();
            if (soldier == null)
            {
                return null;
            }
            ArmourLooks.Looks.TryGetValue(soldier.Id, out looks);
            return soldier.Id.ToString();
        }

        /// <summary>Someone is edited whose looks (and colours) can be set; their looks string.</summary>
        internal static bool Edited(out string looks) => Who(out looks) != null;

        /// <summary>Keeps a new looks string for whoever is edited (the pool soldier, or the soldier on show).</summary>
        internal static void SetEdited(string looks)
        {
            if (CoopPoolWorkshop.Active)
            {
                CoopPoolWorkshop.SetPoolLooks(looks);
                return;
            }
            GeoCharacter soldier = Soldier();
            if (soldier == null)
            {
                return;
            }
            if (string.IsNullOrEmpty(looks))
            {
                ArmourLooks.Looks.Remove(soldier.Id);
            }
            else
            {
                ArmourLooks.Looks[soldier.Id] = looks;
            }
        }

        /// <summary>The soldier on show in the editor, if their armour can take a look.</summary>
        private static GeoCharacter Soldier()
        {
            GeoCharacter soldier = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>()?.View?.GeoscapeModules?.ActorCycleModule?.CurrentCharacter;
            return soldier?.TemplateDef != null && soldier.TemplateDef.IsHuman && !soldier.TemplateDef.IsMutoid && !soldier.TemplateDef.IsVehicle ? soldier : null;
        }

        /// <summary>The armour piece worn on a slot by the soldier on show (for the log).</summary>
        private static TacticalItemDef Worn(string slot)
        {
            AddonsCharacterBuilder bay = ArmourLooks.Owners.Bay();
            return bay?.Addons.OfType<TacticalItemDef>().FirstOrDefault(i => ArmourLooks.SlotOfItem(i) == slot);
        }

        private static void Step(string slot, int by)
        {
            if (Who(out string looks) == null)
            {
                return;
            }
            if (Input.GetKey(KeyCode.LeftShift) || Input.GetKey(KeyCode.RightShift))
            {
                by *= 10;
            }
            List<TacticalItemDef> options = ArmourLooks.Options(slot);
            TacticalItemDef current = ArmourLooks.Item(ArmourLooks.Slot(looks, slot));
            int count = options.Count + 1; // position 0 = as worn
            int at = current == null ? 0 : options.IndexOf(current) + 1;
            at = ((at + by) % count + count) % count;
            TacticalItemDef chosen = at == 0 ? null : options[at - 1];
            if (CoopPoolWorkshop.Active)
            {
                CoopPoolWorkshop.SetPoolLooks(ArmourLooks.With(looks, slot, chosen?.name));
            }
            else
            {
                ArmourLooks.Set(Soldier().Id, slot, chosen?.name);
            }
            TFTVLogger.Always($"[Coop] armour looks: {slot} -> {ArmourLooks.Describe(chosen)}; worn {ArmourLooks.Describe(Worn(slot))}");
            ArmourLooks.RefreshAll();
        }

        /// <summary>
        /// The pool editor's four columns (left options, soldier, looks, pool): the left options move left and the soldier to the
        /// middle of the screen. Kept each frame (the game may put them back, e.g. on a new stand-in) and undone when the editor closes.
        /// </summary>
        private class Layout
        {
            private readonly RectTransform _options;
            private readonly Vector2 _optionsAt;
            private readonly float _shift;
            private Transform _model;
            private Vector3 _modelAt, _modelDelta;
            private float _screenShift; // how far the soldier moved on screen, in pixels: the bits that go with it move as far
            private readonly UIModuleSoldierCustomization _module;
            private readonly Canvas _canvas;
            private readonly List<KeyValuePair<RectTransform, Vector2>> _followers = new List<KeyValuePair<RectTransform, Vector2>>();
            private bool _followersFound;

            internal Layout(RectTransform options, float shift, UIModuleSoldierCustomization module, Canvas canvas)
            {
                _options = options;
                _shift = shift;
                _module = module;
                _canvas = canvas;
                if (_options != null)
                {
                    _optionsAt = _options.anchoredPosition;
                }
            }

            internal void Keep()
            {
                if (_options != null && (_options.anchoredPosition - _optionsAt).sqrMagnitude < 0.01f)
                {
                    _options.anchoredPosition = _optionsAt + new Vector2(_shift, 0f);
                }
                // the squad bay's scene root is what the game places (per class, on every soldier shown): it is moved, and moved
                // again whenever the game puts it back
                Transform model = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>()?.SceneReferences?.SquadBay?.SceneRoot;
                if (model == null)
                {
                    return;
                }
                if (model != _model || (model.position - _setAt).sqrMagnitude > 1e-8f)
                {
                    _model = model;
                    _modelAt = model.position;
                    Transform hips = ArmourLooks.Owners.Bay()?.AddonsManager?.RigRoot;
                    _modelDelta = MiddleOfScreen(model, hips != null ? hips.position : model.position, out float shift);
                    if (_screenShift == 0f)
                    {
                        _screenShift = shift;
                    }
                    model.position = _modelAt + _modelDelta;
                    _setAt = model.position;
                }
                Follow();
            }

            private Vector3 _setAt = new Vector3(float.NaN, 0f, 0f);

            /// <summary>How far to move the soldier, in the world, to stand in the middle of the screen.</summary>
            private static bool _logged;

            /// <summary>How far to move the scene root so the soldier (measured at <paramref name="at"/>) stands mid-screen; the
            /// move as a share of the screen's width.</summary>
            private static Vector3 MiddleOfScreen(Transform model, Vector3 at, out float screenShift)
            {
                screenShift = 0f;
                // the camera that sees the soldier: in front of it and in view
                Camera camera = Camera.allCameras.Where(c => c.isActiveAndEnabled && c.targetTexture == null)
                    .Where(c =>
                    {
                        Vector3 v = c.WorldToViewportPoint(at);
                        return v.z > 0f && v.x > 0f && v.x < 1f && v.y > -0.5f && v.y < 1.5f;
                    })
                    .OrderByDescending(c => c.depth).FirstOrDefault();
                if (!_logged)
                {
                    _logged = true;
                    TFTVLogger.Always($"[Coop] armour looks: soldier at {at}, cameras {string.Join(", ", Camera.allCameras.Select(c => $"{c.name}(depth {c.depth}, sees {c.WorldToViewportPoint(at)})"))}; using {camera?.name}");
                }
                if (camera == null)
                {
                    return Vector3.zero;
                }
                Vector3 onScreen = camera.WorldToScreenPoint(at);
                if (onScreen.z <= 0f)
                {
                    return Vector3.zero;
                }
                Vector3 target = camera.ScreenToWorldPoint(new Vector3(camera.pixelRect.x + camera.pixelRect.width * 0.47f, onScreen.y, onScreen.z));
                screenShift = (camera.pixelRect.x + camera.pixelRect.width * 0.47f - onScreen.x) / camera.pixelRect.width;
                return target - at;
            }

            /// <summary>The name bar (with its arrows) and HIDE HELMET / RANDOMIZE move with the soldier.</summary>
            private void Follow()
            {
                if (_screenShift == 0f)
                {
                    return;
                }
                if (!_followersFound)
                {
                    _followersFound = true;
                    UIModuleActorCycle cycle = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>()?.View?.GeoscapeModules?.ActorCycleModule;
                    // (the name bar isn't moved: it already follows the soldier by itself)
                    // HIDE HELMET and RANDOMIZE together (with the toggle's label), else each with its label
                    Transform toggle = _module?.HideHelmetToggle?.transform, randomize = _module?.RandomizeButton?.transform;
                    RectTransform both = Shared(toggle, randomize, _module?.transform);
                    if (both != null)
                    {
                        AddFollower(both);
                    }
                    else
                    {
                        AddFollower((toggle?.parent != null && toggle.parent != _module.transform ? toggle.parent : toggle) as RectTransform);
                        AddFollower(randomize as RectTransform);
                    }
                }
                // the soldier's move as a share of the screen, in the canvas's units, then in each element's parent's
                float canvasShift = _screenShift * ((RectTransform)_canvas.transform).rect.width;
                foreach (KeyValuePair<RectTransform, Vector2> follower in _followers)
                {
                    RectTransform rect = follower.Key;
                    if (rect == null || (rect.anchoredPosition - follower.Value).sqrMagnitude >= 0.01f || rect.parent == null)
                    {
                        continue;
                    }
                    float parentScale = rect.parent.lossyScale.x;
                    float local = parentScale > 0f ? canvasShift * _canvas.transform.lossyScale.x / parentScale : canvasShift;
                    rect.anchoredPosition = follower.Value + new Vector2(local, 0f);
                }
            }

            private void AddFollower(RectTransform rect)
            {
                if (rect != null && _followers.All(f => f.Key != rect))
                {
                    _followers.Add(new KeyValuePair<RectTransform, Vector2>(rect, rect.anchoredPosition));
                }
            }

            /// <summary>The smallest UI element holding both (the name bar holding its two arrows), never the whole module.</summary>
            private static RectTransform Shared(Transform a, Transform b, Transform module)
            {
                if (a == null || b == null)
                {
                    return null;
                }
                for (Transform t = a.parent; t != null && t != module; t = t.parent)
                {
                    if (b.IsChildOf(t))
                    {
                        return t as RectTransform;
                    }
                }
                return null;
            }

            internal void Undo()
            {
                try
                {
                    foreach (KeyValuePair<RectTransform, Vector2> follower in _followers)
                    {
                        if (follower.Key != null)
                        {
                            follower.Key.anchoredPosition = follower.Value;
                        }
                    }
                    if (_options != null)
                    {
                        _options.anchoredPosition = _optionsAt;
                    }
                    if (_model != null && (_model.position - (_modelAt + _modelDelta)).sqrMagnitude < 1e-4f)
                    {
                        _model.position = _modelAt;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        private class View : MonoBehaviour
        {
            internal UIModuleSoldierCustomization Module;
            internal Text[] Values;
            private string _shown;
            private readonly List<GameObject> _rows = new List<GameObject>();

            private void Start()
            {
                foreach (Transform child in transform)
                {
                    _rows.Add(child.gameObject);
                }
            }

            /// <summary>After the game's own updates, so a soldier it puts back (on every rebuild) is moved again before it's drawn.</summary>
            private void LateUpdate()
            {
                try
                {
                    _layout?.Keep();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            private void Update()
            {
                try
                {
                    string looks = null;
                    string who = Module != null && Module.isActiveAndEnabled ? Who(out looks) : null;
                    bool show = who != null;
                    foreach (GameObject row in _rows)
                    {
                        if (row.activeSelf != show)
                        {
                            row.SetActive(show);
                        }
                    }
                    if (!show)
                    {
                        _shown = null;
                        return;
                    }
                    string key = who + "|" + looks;
                    if (key == _shown)
                    {
                        return;
                    }
                    _shown = key;
                    for (int i = 0; i < Values.Length; i++)
                    {
                        if (Values[i] != null)
                        {
                            TacticalItemDef look = ArmourLooks.Item(ArmourLooks.Slot(looks, ArmourLooks.Slots[i]));
                            Values[i].text = look == null ? "AS WORN" : ArmourLooks.DisplayName(look);
                        }
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    enabled = false;
                }
            }
        }
    }
}
