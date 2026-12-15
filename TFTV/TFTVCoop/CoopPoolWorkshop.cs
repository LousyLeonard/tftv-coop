using Base.Core;
using HarmonyLib;
using PhoenixPoint.Common.Entities.Characters;
using PhoenixPoint.Common.View.ViewModules;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.View;
using PhoenixPoint.Geoscape.View.ViewModules;
using PhoenixPoint.Geoscape.View.ViewStates;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Equipments;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using TFTV.TFTVCoop.Net;
using UnityEngine;
using UnityEngine.UI;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// The character pool in the game's own soldier editor, with the 3D model: CHARACTER POOL beside the geoscape's SYNC button
    /// (or the console's coop_pool) opens the editor on a stand-in soldier, made for the moment and never part of the campaign
    /// (in no base or aircraft, and removed when the editor closes). A CHARACTER POOL panel on the right lists the pool:
    /// a click loads that soldier onto the stand-in; NEW starts a new one; SAVE writes the stand-in to the pool (and syncs);
    /// DELETE removes it. Leaving with unsaved changes asks whether to save them.
    /// The editor offers every option to a stand-in: it only locks unique (tutorial) faces and augmented heads, and a stand-in
    /// has neither. A choice the soldier leaves open (a Random look, the faction's armour colours) shows as the stand-in's
    /// rolled value and stays open unless it is changed in the editor.
    /// </summary>
    internal static class CoopPoolWorkshop
    {
        private const string NewName = "New soldier";
        private const string TemplateName = "PX_Assault1_CharacterTemplateDef";

        private static GeoLevelController _level;
        private static GeoCharacter _standIn; // the one on show
        private static readonly Dictionary<TacCharacterDef, GeoCharacter> _standIns = new Dictionary<TacCharacterDef, GeoCharacter>();
        private static PoolSoldier _original; // as in the pool (or the new one, before editing)
        private static PoolSoldier _start;    // as the stand-in looked when it was loaded
        private static GameObject _panel;
        private static Panel _panelView;

        /// <summary>The stand-in is being made: it isn't a recruit, so the pool mustn't dress it.</summary>
        internal static bool Building;

        internal static bool Active => _standIn != null;

        /// <summary>The armour looks of the pool soldier being edited (ArmourLooks).</summary>
        internal static string PoolLooks => Active ? _original?.Looks : null;

        internal static void SetPoolLooks(string looks)
        {
            if (!Active || _original == null)
            {
                return;
            }
            SaveChanges();
            PoolSoldier soldier = _original.Copy();
            soldier.Looks = looks;
            Save(soldier);
            _original = soldier;
            _panelView?.SendLater();
        }

        /// <summary>The pool's panel on the right, where the look rows go in the pool's editor.</summary>
        internal static RectTransform PanelRect => _panel == null ? null : (RectTransform)_panel.transform;

        /// <summary>The appearance fields of a pool soldier (all strings), compared and merged one by one.</summary>
        private static readonly FieldInfo[] Fields = new[]
        {
            nameof(PoolSoldier.Name), nameof(PoolSoldier.Sex), nameof(PoolSoldier.Race), nameof(PoolSoldier.Face), nameof(PoolSoldier.Hair),
            nameof(PoolSoldier.FacialHair), nameof(PoolSoldier.HairColor), nameof(PoolSoldier.EyeColor), nameof(PoolSoldier.Voice),
            nameof(PoolSoldier.ArmorPrimary), nameof(PoolSoldier.ArmorSecondary), nameof(PoolSoldier.Pattern),
        }.Select(n => typeof(PoolSoldier).GetField(n)).ToArray();

        internal static void Open(GeoLevelController level)
        {
            if (Active || level == null)
            {
                return;
            }
            PoolSoldier first = CoopCharacterPool.Soldiers().FirstOrDefault();
            if (first == null)
            {
                first = NewSoldier();
                Save(first);
            }
            _level = level;
            _standIn = StandIn(first);
            if (_standIn == null)
            {
                _level = null;
                return;
            }
            _original = first;
            _start = FromIdentity(_standIn.Identity);
            TFTVLogger.Always("[Coop] character pool: opened in the soldier editor");
            level.View.ToCustomizeSoldierState(_standIn, _standIns.Values.ToList());
            UIModuleSoldierCustomization module = level.View.GeoscapeModules.SoldierCustomizationModule;
            _panel = new GameObject("CoopPoolPanel", typeof(RectTransform));
            _panel.transform.SetParent(module.transform, false);
            _panelView = _panel.AddComponent<Panel>();
            SideRows.Build(module);
            _panelView.Build(CoopUi.FontOf(module));
            ArmourLooksEditor.Build(); // again, now beside the pool's panel (four columns)
        }

        private static PoolSoldier NewSoldier()
        {
            PoolSoldier soldier = new PoolSoldier { Name = UniqueName(NewName, null), CreatedBy = PlayerName() };
            CoopCharacterPool.Randomize(soldier);
            return soldier;
        }

        /// <summary>name, or name (1), (2)... if another pool soldier has it (an old (n) is replaced, not added to).</summary>
        private static string UniqueName(string name, string id, bool numbered = false)
        {
            List<PoolSoldier> soldiers = CoopCharacterPool.Soldiers();
            bool Taken(string n) => soldiers.Any(s => s.Id != id && string.Equals(s.Name, n, StringComparison.OrdinalIgnoreCase));
            if (!numbered && !Taken(name))
            {
                return name;
            }
            string stem = System.Text.RegularExpressions.Regex.Replace(name, @"\s*\(\d+\)$", "");
            for (int n = 1; ; n++)
            {
                string candidate = $"{stem} ({n})";
                if (!Taken(candidate))
                {
                    return candidate;
                }
            }
        }

        /// <summary>
        /// The stand-in that wears the gear of soldier's class (TemplateFor: their faction's recruit of that class, or its most
        /// common recruit), made the first time it is needed and dressed as soldier. Stand-ins are Phoenix characters in no base
        /// or aircraft; they go when the editor closes.
        /// </summary>
        private static GeoCharacter StandIn(PoolSoldier soldier)
        {
            TacCharacterDef template = CoopCharacterPool.TemplateFor(soldier) ?? TFTVMain.Main.DefCache.GetDef<TacCharacterDef>(TemplateName);
            if (template == null)
            {
                TFTVLogger.Always($"[Coop] character pool: no template to dress {soldier.Name} in");
                return null;
            }
            if (_standIns.TryGetValue(template, out GeoCharacter existing))
            {
                return existing;
            }
            Building = true;
            try
            {
                GeoUnitDescriptor unit = _level.CharacterGenerator.GenerateUnit(_level.PhoenixFaction, template);
                CharacterIdentity identity = CoopCharacterPool.ToIdentity(soldier, CoopCharacterPool.FactionOf(_level, soldier.Faction), randomCustomization: false);
                unit.UseIdentity(identity);
                unit.Identity = new GeoUnitDescriptor.IdentityDescriptor(identity.Name, identity.Sex);
                PhoenixKit(unit, template);
                GeoCharacter standIn = _level.CreateCharacterFromDescriptor(unit);
                _standIns[template] = standIn;
                TFTVLogger.Always($"[Coop] character pool: stand-in in {template.name}");
                return standIn;
            }
            finally
            {
                Building = false;
            }
        }

        /// <summary>The weapon each Phoenix class is shown with.</summary>
        private static readonly Dictionary<string, string> PhoenixWeapons = new Dictionary<string, string>
        {
            { "Assault", "PX_AssaultRifle_WeaponDef" },
            { "Heavy", "PX_HeavyCannon_WeaponDef" },
            { "Sniper", "PX_SniperRifle_WeaponDef" },
        };

        /// <summary>
        /// Phoenix's recruit templates come with little or no armour (a recruit is kitted out in the base), so a Phoenix stand-in
        /// is shown in its class's standard Phoenix armour (PX_[class]_Helmet / Torso / Legs) and weapon instead. Only the
        /// preview: recruits still arrive as the game makes them.
        /// </summary>
        private static void PhoenixKit(GeoUnitDescriptor unit, TacCharacterDef template)
        {
            string className = template.ClassTag?.className;
            if (!template.name.StartsWith("PX_") || className == null)
            {
                return;
            }
            Dictionary<string, TacticalItemDef> items = TFTVMain.Repo.GetAllDefs<TacticalItemDef>()
                .Where(i => i.name.StartsWith("PX_" + className + "_") || PhoenixWeapons.ContainsValue(i.name))
                .GroupBy(i => i.name).ToDictionary(g => g.Key, g => g.First());
            TacticalItemDef Item(params string[] names) => names.Select(n => items.TryGetValue(n, out TacticalItemDef i) ? i : null).FirstOrDefault(i => i != null);
            List<TacticalItemDef> armour = new[]
            {
                Item($"PX_{className}_Helmet_BodyPartDef"),
                Item($"PX_{className}_Torso_BodyPartDef", $"PX_{className}_Torso_JumpPack_BodyPartDef"),
                Item($"PX_{className}_Legs_ItemDef", $"PX_{className}_Legs_BodyPartDef"),
            }.Where(i => i != null).ToList();
            if (armour.Count == 0)
            {
                TFTVLogger.Always($"[Coop] character pool: no Phoenix {className} armour found to show");
                return;
            }
            GameTagDef armourTag = GameUtl.GameComponent<PhoenixPoint.Common.Core.SharedData>().SharedGameTags.ArmorTag;
            unit.ArmorItems.RemoveAll(i => i.Tags.Contains(armourTag) && !i.IsPermanentAugment);
            unit.ArmorItems.AddRange(armour);
            TacticalItemDef weapon = PhoenixWeapons.TryGetValue(className, out string weaponName) ? Item(weaponName) : null;
            if (weapon != null && !unit.Equipment.Any(i => i is PhoenixPoint.Tactical.Entities.Weapons.WeaponDef))
            {
                unit.Equipment.Insert(0, weapon);
            }
        }

        /// <summary>Puts soldier on the stand-in of their class and shows it.</summary>
        private static void Load(PoolSoldier soldier)
        {
            GeoCharacter standIn = StandIn(soldier) ?? _standIn;
            if (standIn != _standIn)
            {
                _standIn = standIn;
                UIModuleActorCycle cycle = _level.View.GeoscapeModules.ActorCycleModule;
                GeoscapeViewContext context = Traverse.Create(cycle).Field("_context").GetValue<GeoscapeViewContext>();
                cycle.Init(_standIns.Values.ToList(), _standIn, context); // the model and the editor follow (CharacterChanged)
                cycle.RenameEnabled = true;
            }
            // shown in the colours of the faction they are kept for (Phoenix's when any)
            CharacterIdentity identity = CoopCharacterPool.ToIdentity(soldier, CoopCharacterPool.FactionOf(_level, soldier.Faction), randomCustomization: false);
            _standIn.Identity.CopyFrom(identity, CharacterIdentity.EmptyReplaceOperation.None);
            _original = soldier;
            _start = FromIdentity(_standIn.Identity);
            ShowStandIn();
        }

        private static void ShowStandIn()
        {
            if (_level.View.CurrentViewState is IUIStateSelectedCharacter state)
            {
                state.RefreshSelectedCharacter(); // as the game's load_customization does: the editor and the model follow
            }
        }

        /// <summary>The stand-in as a pool soldier: what changed since it was loaded, over what the pool had.</summary>
        private static PoolSoldier Current(out bool changed)
        {
            PoolSoldier now = FromIdentity(_standIn.Identity);
            PoolSoldier result = _original.Copy();
            changed = false;
            foreach (FieldInfo field in Fields)
            {
                string value = (string)field.GetValue(now);
                if (value != (string)field.GetValue(_start)) // changed in the editor: an open choice is closed
                {
                    field.SetValue(result, value);
                    changed |= value != (string)field.GetValue(_original);
                }
            }
            if (string.IsNullOrWhiteSpace(result.Name))
            {
                result.Name = _original.Name;
            }
            return result;
        }

        /// <summary>Writes the soldier to the pool's outbox; the sync sends it (asked for separately, so typing and clicking
        /// through options doesn't make a commit per change).</summary>
        private static void Save(PoolSoldier soldier)
        {
            soldier.UpdatedBy = PlayerName();
            soldier.UpdatedUtc = DateTime.UtcNow.ToString("o");
            soldier.CreatedBy = soldier.CreatedBy ?? soldier.UpdatedBy;
            CoopPool.Save(CoopCharacterPool.CoopFolder, soldier);
            _unsent = true;
            TFTVLogger.Always($"[Coop] character pool: saved {soldier.Name}");
        }

        private static bool _unsent;

        /// <summary>Saves the stand-in's changes, if any (a name another soldier has gets a number); true if it saved.</summary>
        internal static bool SaveChanges()
        {
            if (!Active)
            {
                return false;
            }
            PoolSoldier soldier = Current(out bool changed);
            if (!changed)
            {
                return false;
            }
            string name = UniqueName(soldier.Name, soldier.Id);
            if (name != soldier.Name)
            {
                soldier.Name = name;
                _standIn.Rename(name);
                ShowStandIn();
            }
            Save(soldier);
            _original = soldier;
            _start = FromIdentity(_standIn.Identity);
            return true;
        }

        /// <summary>Sends what was saved since the last send.</summary>
        internal static void Send()
        {
            if (_unsent)
            {
                _unsent = false;
                CoopSync.RequestSync();
            }
        }

        /// <summary>The editor closed: the last changes are saved and sent; the stand-in goes.</summary>
        internal static void Finish()
        {
            if (!Active)
            {
                return;
            }
            try
            {
                SaveChanges();
                Send();
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
            foreach (GeoCharacter standIn in _standIns.Values)
            {
                _level?.DestroyTacUnit(standIn);
            }
            if (_panel != null)
            {
                UnityEngine.Object.Destroy(_panel);
            }
            SideRows.Remove();
            Reset();
        }

        /// <summary>The arrows by the soldier's name, while the pool is in the editor; false when it isn't (the game's own cycling).</summary>
        internal static bool Step(int by)
        {
            if (!Active || _panelView == null)
            {
                return false;
            }
            try
            {
                _panelView.Step(by);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
            return true;
        }

        /// <summary>A level ended or a save loaded with the editor still open: forget the stand-in (it went with the level).</summary>
        internal static void Reset()
        {
            _standIn = null;
            _standIns.Clear();
            _level = null;
            _original = _start = null;
            _unsent = false;
            _panel = null;
            _panelView = null;
            Building = false;
        }

        private static PoolSoldier FromIdentity(CharacterIdentity identity) => new PoolSoldier
        {
            Name = identity.Name,
            Sex = identity.Sex == GeoCharacterSex.Female ? "Female" : "Male",
            Race = identity.RaceTag?.name,
            Face = identity.FaceTag?.name,
            Hair = identity.HairTag?.name,
            FacialHair = identity.FacialHairTag?.name,
            HairColor = identity.HairColorTag?.name,
            EyeColor = identity.EyeColorTag?.name,
            Voice = identity.VoiceProfileTag?.name,
            ArmorPrimary = identity.PrimaryColorTag?.name,
            ArmorSecondary = identity.SecondaryColorTag?.name,
            Pattern = identity.PatternTag?.name,
        };

        private static string PlayerName()
        {
            string name = CoopSync.Service.Settings.PlayerName;
            return string.IsNullOrWhiteSpace(name) ? Environment.UserName : name;
        }

        // ------------------------------------------------------------ the panel in the editor

        /// <summary>CHARACTER POOL on the right of the soldier editor: the pool's soldiers, NEW, SAVE, DELETE.</summary>
        private class Panel : MonoBehaviour
        {
            private CoopUi _ui;
            private RectTransform _list;
            private Text _title;
            private Text _message;
            private Text _delete;
            private List<PoolSoldier> _soldiers = new List<PoolSoldier>();
            private string _signature;
            private string _shownFor;
            private string _confirming;
            private float _confirmUntil;
            private float _nextRefresh;

            private const float Width = 360f;
            /// <summary>Design units to canvas units. The panel is sized by multiplying, not by scaling its transform:
            /// scaled-up text is drawn at its small size and stretched, which blurs it.</summary>
            private float _k = 1f;
            private float RowHeight => U(46f);
            private float U(float v) => v * _k;
            private int F(int size) => Mathf.RoundToInt(size * _k);
            // the personnel list's colours (the aircraft's crew list on the geoscape)
            private static readonly Color RowColor = new Color(0f, 0f, 0f, 0.85f);
            private static readonly Color RowHover = new Color(0.16f, 0.16f, 0.16f, 0.9f);
            private static readonly Color RowEdge = new Color(1f, 1f, 1f, 0.18f);
            private static readonly Color NameColor = new Color32(240, 166, 56, 255);
            private static readonly Color Selected = new Color32(255, 170, 0, 255);

            internal void Build(Font font)
            {
                _ui = new CoopUi(font);
                RectTransform rect = (RectTransform)transform;
                gameObject.AddComponent<LayoutElement>().ignoreLayout = true;
                rect.anchorMin = rect.anchorMax = rect.pivot = new Vector2(1f, 0.5f);

                // the editor's canvas is larger than the screen in pixels: size the panel to a share of it (about a fifth of its width)
                RectTransform canvas = (RectTransform)GetComponentInParent<Canvas>()?.rootCanvas.transform;
                _k = canvas != null && canvas.rect.width > 0f ? Mathf.Clamp(0.16f * canvas.rect.width / Width, 0.5f, 4f) : 1f;
                rect.sizeDelta = new Vector2(U(Width), U(720f));
                rect.anchoredPosition = new Vector2(U(-24f), U(-30f));
                CoopUi.Column(gameObject, new RectOffset(0, 0, 0, 0), U(4f));

                // a header tab like the crew list's "MANTICORE 1 | 5/6"
                RectTransform header = CoopUi.Box("Header", transform, RowColor);
                LayoutElement headerSize = header.gameObject.AddComponent<LayoutElement>();
                headerSize.minHeight = headerSize.preferredHeight = U(34f);
                _title = _ui.Label(header, "CHARACTER POOL", F(20), Color.white, FontStyle.Normal, U(34f));
                CoopUi.Stretch((RectTransform)_title.transform, U(12f));
                _title.alignment = TextAnchor.MiddleLeft;

                _list = CoopUi.ScrollList(transform, U(3f), Mathf.RoundToInt(U(10f)));
                _list.parent.GetComponent<Image>().color = new Color(0f, 0f, 0f, 0f);
                LayoutElement listSize = _list.parent.GetComponent<LayoutElement>();
                listSize.minHeight = RowHeight * 3f;
                listSize.preferredHeight = RowHeight * 9f;
                listSize.flexibleHeight = 1f;
                _message = _ui.Label(transform, "", F(17), CoopUi.Muted, FontStyle.Normal, U(46f));
                RectTransform row = _ui.Row(transform, RowHeight);
                LayoutElement rowSize = row.GetComponent<LayoutElement>();
                rowSize.preferredHeight = RowHeight;
                rowSize.flexibleHeight = 0f;
                row.GetComponent<HorizontalLayoutGroup>().spacing = U(3f);
                StyledRow(row, "NEW", OnNew, false, centred: true);
                StyledRow(row, "COPY", OnCopy, false, centred: true);
                _delete = StyledRow(row, "DELETE", OnDelete, false, centred: true);
                Refresh(force: true);
                Say("Changes save as you make them. Click a name to edit that soldier; click the name at the top to rename.", true);
            }

            /// <summary>A row like the personnel list's: black with a faint edge and the name in orange; the chosen one orange
            /// with dark text. Its label is returned.</summary>
            private Text StyledRow(Transform parent, string text, Action onClick, bool selected, bool centred = false)
            {
                RectTransform rect = CoopUi.Box("CoopPoolRow", parent, Color.white);
                Image image = rect.GetComponent<Image>();
                Outline edge = rect.gameObject.AddComponent<Outline>();
                edge.effectColor = RowEdge;
                edge.effectDistance = new Vector2(U(1f), -U(1f));
                LayoutElement size = rect.gameObject.AddComponent<LayoutElement>();
                size.minHeight = size.preferredHeight = RowHeight;
                size.flexibleWidth = 1f;
                Button button = rect.gameObject.AddComponent<Button>();
                button.targetGraphic = image;
                ColorBlock colors = button.colors;
                colors.normalColor = selected ? Selected : RowColor;
                colors.highlightedColor = selected ? Selected : RowHover;
                colors.pressedColor = Selected;
                colors.selectedColor = colors.normalColor;
                colors.colorMultiplier = 1f;
                colors.fadeDuration = 0.05f;
                button.colors = colors;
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
                Text label = _ui.Label(rect, text, F(centred ? 20 : 22), selected ? new Color(0.08f, 0.08f, 0.08f, 1f) : centred ? Color.white : NameColor, FontStyle.Normal, RowHeight);
                CoopUi.Stretch((RectTransform)label.transform, centred ? 0f : U(16f));
                label.alignment = centred ? TextAnchor.MiddleCenter : TextAnchor.MiddleLeft;
                label.horizontalOverflow = HorizontalWrapMode.Overflow;
                label.raycastTarget = false;
                return label;
            }

            private void OnSelect(PoolSoldier soldier)
            {
                if (_original?.Id == soldier.Id)
                {
                    return;
                }
                Leave();
                Load(soldier);
                Refresh(force: true);
                Say($"Editing {soldier.Name}.", true);
            }

            /// <summary>Done with the soldier on show: its last changes are saved and sent.</summary>
            private void Leave()
            {
                SaveChanges();
                Send();
                _lastSeen = null;
            }

            /// <summary>The name bar's arrows (and the game's previous/next keys): the pool's previous or next soldier.</summary>
            internal void Step(int by)
            {
                List<PoolSoldier> soldiers = CoopCharacterPool.Soldiers();
                int at = soldiers.FindIndex(s => s.Id == _original?.Id);
                if (soldiers.Count == 0 || soldiers.Count == 1 && at == 0)
                {
                    return;
                }
                OnSelect(soldiers[((at + by) % soldiers.Count + soldiers.Count) % soldiers.Count]);
            }

            private void OnNew()
            {
                Leave();
                PoolSoldier soldier = NewSoldier();
                Save(soldier);
                Send();
                Load(soldier);
                Refresh(force: true);
                Say($"{soldier.Name} added. Click the name at the top to rename them.", true);
            }

            private void OnCopy()
            {
                Leave();
                PoolSoldier copy = _original.Copy();
                copy.Id = Guid.NewGuid().ToString("N");
                copy.Name = UniqueName(copy.Name, null, numbered: true);
                copy.CreatedBy = PlayerName();
                Save(copy);
                Send();
                Load(copy);
                Refresh(force: true);
                Say($"Copied to {copy.Name}.", true);
            }

            /// <summary>
            /// Who the soldier joins as, one list: anyone, then for each faction "any class" and each of its classes
            /// (Phoenix Project, Phoenix Project Assault, ..., New Jericho, ...).
            /// </summary>
            internal void OnRecruit(int by)
            {
                List<KeyValuePair<string, string>> options = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(null, null) };
                foreach (string faction in CoopCharacterPool.Factions)
                {
                    options.Add(new KeyValuePair<string, string>(faction, null));
                    options.AddRange(CoopCharacterPool.Classes(faction).Select(c => new KeyValuePair<string, string>(faction, c.name)));
                }
                int at = Math.Max(0, options.FindIndex(o => o.Key == _original.Faction && o.Value == _original.Class));
                KeyValuePair<string, string> next = options[((at + by) % options.Count + options.Count) % options.Count];
                ChangeRecruit(s =>
                {
                    s.Faction = next.Key;
                    s.Class = next.Value;
                });
            }

            /// <summary>Saves a change to who they join as, and dresses them in that class's gear and faction's colours.</summary>
            private void ChangeRecruit(Action<PoolSoldier> change)
            {
                SaveChanges();
                PoolSoldier soldier = _original.Copy();
                change(soldier);
                Save(soldier);
                _sendAt = Time.unscaledTime + 20f;
                Load(soldier);
                _lastSeen = null;
                Refresh(force: true);
                string who = soldier.Class != null ? $"a {CoopCharacterPool.FactionName(soldier.Faction)} {CoopCharacterPool.ClassName(soldier.Class)}"
                    : soldier.Faction != null ? $"a {CoopCharacterPool.FactionName(soldier.Faction)} recruit (any class)" : "anyone's recruit (any class)";
                Say($"{soldier.Name} joins as {who}.", true);
            }

            private void OnDelete()
            {
                if (!Confirmed("delete", $"Remove {_original.Name} from the pool, for everyone? Press DELETE again. (Recruits already made stay.)"))
                {
                    _delete.text = "SURE?";
                    return;
                }
                string name = _original.Name;
                CoopPool.Remove(CoopCharacterPool.CoopFolder, _original.Id);
                _unsent = true;
                Send();
                PoolSoldier next = CoopCharacterPool.Soldiers().FirstOrDefault(s => s.Id != _original.Id);
                if (next == null)
                {
                    next = NewSoldier();
                    Save(next);
                    Send();
                }
                Load(next);
                _lastSeen = null;
                Refresh(force: true);
                Say($"{name} removed from the pool.", true);
            }

            private bool Confirmed(string what, string question)
            {
                if (_confirming == what && Time.unscaledTime < _confirmUntil)
                {
                    _confirming = null;
                    return true;
                }
                _confirming = what;
                _confirmUntil = Time.unscaledTime + 5f;
                Say(question, false);
                return false;
            }

            private void Say(string message, bool ok)
            {
                _message.text = message;
                _message.color = ok ? CoopUi.Good : CoopUi.Bad;
            }

            /// <summary>Rereads the pool (the sync may bring others' soldiers) and redraws the list if it, or the one loaded, changed.</summary>
            private void Refresh(bool force)
            {
                _soldiers = CoopCharacterPool.Soldiers();
                string signature = string.Join("|", _soldiers.Select(s => s.Id + ":" + s.Name));
                string shownFor = _original?.Id + ":" + _original?.Name;
                if (!force && signature == _signature && shownFor == _shownFor)
                {
                    return;
                }
                _signature = signature;
                _shownFor = shownFor;
                foreach (Transform child in _list.Cast<Transform>().ToList())
                {
                    Destroy(child.gameObject);
                }
                foreach (PoolSoldier soldier in _soldiers)
                {
                    PoolSoldier target = soldier;
                    StyledRow(_list, soldier.Name, () => OnSelect(target), _original?.Id == soldier.Id);
                }
                _title.text = $"CHARACTER POOL ({_soldiers.Count})";
                SideRows.Show();
            }

            private string _lastSeen;
            private float _settledAt;
            private float _sendAt;

            internal void SendLater() => _sendAt = Time.unscaledTime + 20f;

            /// <summary>Saves a change once the soldier has stayed the same for a moment (so clicking through hair styles saves
            /// the one you stop on), and sends saved changes after a quiet spell; leaving the soldier or the editor saves and
            /// sends at once.</summary>
            private void AutoSave()
            {
                PoolSoldier now = Current(out bool changed);
                string seen = string.Join("|", Fields.Select(f => (string)f.GetValue(now)));
                if (seen != _lastSeen)
                {
                    _lastSeen = seen;
                    _settledAt = Time.unscaledTime + 0.75f;
                    return;
                }
                if (changed && Time.unscaledTime >= _settledAt && SaveChanges())
                {
                    _sendAt = Time.unscaledTime + 20f;
                    _lastSeen = null;
                    Refresh(force: true);
                    Say($"{_original.Name} saved.", true);
                }
                if (_sendAt > 0f && Time.unscaledTime >= _sendAt)
                {
                    _sendAt = 0f;
                    Send();
                }
            }

            private void Update()
            {
                try
                {
                    if (!Active)
                    {
                        return;
                    }
                    if (_confirming != null && Time.unscaledTime >= _confirmUntil)
                    {
                        _confirming = null;
                    }
                    if (_confirming != "delete")
                    {
                        if (_delete != null) _delete.text = "DELETE";
                    }
                    AutoSave();
                    if (Time.unscaledTime >= _nextRefresh)
                    {
                        _nextRefresh = Time.unscaledTime + 1f;
                        Refresh(force: false);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    enabled = false;
                }
            }
        }

        // ------------------------------------------------------------ FACTION and CLASS among the editor's own options

        /// <summary>
        /// RECRUIT AS (faction and class in one) at the top of the editor's options on the left: a copy of its HEAD row (title, value, arrows), with
        /// the copy's own logic removed and the arrows wired to the pool. Made when the pool opens the editor, removed when it closes.
        /// </summary>
        private static class SideRows
        {
            private static GameObject _faction;

            internal static void Build(UIModuleSoldierCustomization module)
            {
                Remove();
                UIModuleCustomizationSection head = module.HeadCustomization;
                if (head == null)
                {
                    return;
                }
                _faction = Copy(head, "CoopPoolRecruit", "RECRUIT AS", by => _panelView?.OnRecruit(by), 0);
                Show();
            }

            internal static GameObject Copy(UIModuleCustomizationSection source, string name, string title, Action<int> step, int index)
            {
                GameObject row = UnityEngine.Object.Instantiate(source.gameObject, source.transform.parent, worldPositionStays: false);
                row.name = name;
                UIModuleCustomizationSection section = row.GetComponent<UIModuleCustomizationSection>();
                PhoenixPoint.Common.View.ViewControllers.PhoenixGeneralButton left = section.LeftArrow, right = section.RightArrow, centre = section.CentralButton;
                foreach (PhoenixPoint.Common.View.ViewControllers.PhoenixGeneralButton button in new[] { left, right, centre })
                {
                    button.gameObject.SetActive(true);
                    button.SetEnabled(true); // the source row may be switched off for the soldier on show ("Unique")
                }
                Text titleText = section.Title.GetComponent<Text>(), value = section.CurrentItem.GetComponent<Text>();
                if (section.ImageBox != null)
                {
                    section.ImageBox.gameObject.SetActive(false);
                }
                foreach (I2.Loc.Localize localize in row.GetComponentsInChildren<I2.Loc.Localize>(true))
                {
                    localize.enabled = false;
                    UnityEngine.Object.Destroy(localize);
                }
                UnityEngine.Object.DestroyImmediate(section);
                titleText.text = title;
                value.name = "CoopValue";
                void Step(int by)
                {
                    try
                    {
                        step(by);
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
                left.PointerClicked = () => Step(-1);
                right.PointerClicked = () => Step(+1);
                centre.PointerClicked = () => Step(+1);
                if (index >= 0)
                {
                    row.transform.SetSiblingIndex(index);
                }
                row.SetActive(true);
                return row;
            }

            internal static string RecruitLabel(string faction, string cls)
            {
                // short faction names: the value shares the row with the title
                string[] shortNames = { "PHOENIX", "NEW JERICHO", "ANU", "SYNEDRION" };
                int at = Array.IndexOf(CoopCharacterPool.Factions, faction);
                string who = at < 0 ? "ANYONE" : shortNames[at];
                return at < 0 ? who : cls == null ? $"{who} (ANY CLASS)" : $"{who} {CoopCharacterPool.ClassName(cls).ToUpperInvariant()}";
            }

            /// <summary>Shows who the loaded soldier joins as.</summary>
            internal static void Show()
            {
                PoolSoldier soldier = _original;
                if (soldier == null)
                {
                    return;
                }
                Set(_faction, RecruitLabel(soldier.Faction, soldier.Class), true);
            }

            private static void Set(GameObject row, string text, bool enabled)
            {
                if (row == null)
                {
                    return;
                }
                Text value = row.GetComponentsInChildren<Text>(true).FirstOrDefault(t => t.name == "CoopValue");
                if (value != null)
                {
                    value.text = text;
                }
                foreach (PhoenixPoint.Common.View.ViewControllers.PhoenixGeneralButton button in row.GetComponentsInChildren<PhoenixPoint.Common.View.ViewControllers.PhoenixGeneralButton>(true))
                {
                    button.SetEnabled(enabled);
                }
            }

            internal static void Remove()
            {
                if (_faction != null)
                {
                    UnityEngine.Object.Destroy(_faction);
                }
                _faction = null;
            }
        }

        /// <summary>A copy of an editor row (title, value, arrows) with its own logic removed and the arrows calling <paramref name="step"/>.</summary>
        internal static GameObject CopyRow(UIModuleCustomizationSection source, string name, string title, Action<int> step)
        {
            return SideRows.Copy(source, name, title, step, -1);
        }

        // ------------------------------------------------------------ the geoscape button

        private static readonly CoopGeoButton _button = new CoopGeoButton("CoopPoolButton", "Geoscape_UICanvasIcons_Actions_EliteSoldierRecruitment_uinomipmaps.png",
            () => Open(GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>()));

        /// <summary>CHARACTER POOL beside SYNC; called with the other coop buttons every couple of seconds.</summary>
        internal static void RefreshButton(GeoLevelController level)
        {
            _button.Show(level, true, 1, "CHARACTER", "POOL", pulse: false);
        }

        public static class Commands
        {
            [Base.Utils.GameConsole.ConsoleCommand(Command = "coop_pool", Description = "Opens the coop character pool in the soldier editor (geoscape).")]
            public static void CoopPoolCommand(Base.Utils.GameConsole.IConsole console)
            {
                GeoLevelController level = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
                if (level == null)
                {
                    console.WriteLine("{0}", "Load a geoscape first.");
                    return;
                }
                Open(level);
            }
        }
    }

    /// <summary>In the pool's editor, the name bar's arrows (and the previous/next keys) step through the pool.</summary>
    [HarmonyPatch(typeof(PhoenixPoint.Common.View.ViewModules.UIModuleActorCycle), nameof(PhoenixPoint.Common.View.ViewModules.UIModuleActorCycle.NextSoldier))]
    internal static class UIModuleActorCycle_NextSoldier_patch
    {
        public static bool Prefix() => !CoopPoolWorkshop.Step(+1);
    }

    [HarmonyPatch(typeof(PhoenixPoint.Common.View.ViewModules.UIModuleActorCycle), nameof(PhoenixPoint.Common.View.ViewModules.UIModuleActorCycle.PrevSoldier))]
    internal static class UIModuleActorCycle_PrevSoldier_patch
    {
        public static bool Prefix() => !CoopPoolWorkshop.Step(-1);
    }

    /// <summary>Leaving the soldier editor ends a character pool session (CoopPoolWorkshop).</summary>
    [HarmonyPatch(typeof(UIStateSoldierCustomization), "ExitState")]
    internal static class UIStateSoldierCustomization_ExitState_patch
    {
        public static void Postfix()
        {
            try
            {
                ArmourLooksEditor.Remove();
                if (CoopPoolWorkshop.Active)
                {
                    CoopPoolWorkshop.Finish();
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }
}
