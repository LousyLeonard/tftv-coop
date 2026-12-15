using Base.Assets;
using Base.Core;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities.Addons;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Entities.Items;
using PhoenixPoint.Common.View.ViewModules;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.View.DataObjects;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.View.ViewControllers;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using TFTV.TFTVCoop.Net;
using UnityEngine;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// Armour looks: a soldier can show any armour model in the game for their helmet, torso and legs, while the armour they
    /// actually wear keeps giving the stats (and stays gated by research and manufacturing as before). No look: the worn armour shows.
    ///
    /// How: every model the game draws comes from its skin data, <c>AddonSkinDataBase.GetVisuals(tags)</c>, asked by the part
    /// (an <c>Addon</c>). For an armour part of a soldier with a look, the look item's part for the same slot answers instead.
    /// The worn item stays the real item: stats, body-part health, damage and disabled limbs are untouched. The soldier a part
    /// belongs to: in battle, the actor whose <c>AddonsManager</c> it is; in the geoscape squad bay, the soldier on show; for a
    /// battle portrait, the actor being rendered. A look's art is loaded on demand (the worn armour shows until it is in).
    ///
    /// Kept by soldier id (<c>GeoTacUnitId</c>, the same in the geoscape and in battle) in the geoscape save and the battle save
    /// (TFTVGSInstanceData / TFTVTacInstanceData), so delegated battles show them too. Any armour model may be chosen, enemy and
    /// alien ones included; a look that throws while being attached is dropped for the session (logged), not crashing the game.
    /// </summary>
    internal static class ArmourLooks
    {
        internal static readonly string[] Slots = { "Head", "Torso", "Legs" };
        internal static readonly string[] SlotTitles = { "HELMET LOOK", "TORSO LOOK", "LEGS LOOK" };

        /// <summary>Soldier id -> "Head=ItemDefName;Torso=...;Legs=..." (only the slots that have a look).</summary>
        internal static Dictionary<int, string> Looks = new Dictionary<int, string>();

        private static readonly HashSet<string> Broken = new HashSet<string>();

        internal static void Clear()
        {
            Looks = new Dictionary<int, string>();
            Broken.Clear();
            Loading.Reset();
            Owners.Reset();
        }

        // ------------------------------------------------------------ data

        /// <summary>Looks are in play: some soldier has one, or the character pool's editor is open (its soldiers' looks are in the pool).</summary>
        internal static bool Any => Looks.Count > 0 || CoopPoolWorkshop.Active;

        internal static string Get(int soldier, string slot)
        {
            Looks.TryGetValue(soldier, out string all);
            return Slot(all, slot);
        }

        /// <summary>The item name for a slot in a looks string ("Head=...;Torso=...;Legs=..."), or null.</summary>
        internal static string Slot(string all, string slot)
        {
            if (string.IsNullOrEmpty(all))
            {
                return null;
            }
            foreach (string pair in all.Split(';'))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0 && pair.Substring(0, eq) == slot)
                {
                    string value = pair.Substring(eq + 1);
                    return value.Length == 0 ? null : value;
                }
            }
            return null;
        }

        /// <summary>A looks string with one slot changed (null: as worn); null when no slot has a look.</summary>
        internal static string With(string all, string slot, string itemName)
        {
            // every key kept (armour slots and the colours of TFTVCoop/CoopColours share the string), in a stable order
            Dictionary<string, string> map = new Dictionary<string, string>();
            foreach (string pair in (all ?? "").Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries))
            {
                int eq = pair.IndexOf('=');
                if (eq > 0)
                {
                    map[pair.Substring(0, eq)] = pair.Substring(eq + 1);
                }
            }
            map[slot] = string.IsNullOrEmpty(itemName) ? null : itemName;
            string result = string.Join(";", map.Where(p => p.Value != null).Select(p => p.Key + "=" + p.Value));
            return result.Length == 0 ? null : result;
        }

        internal static void Set(int soldier, string slot, string itemName)
        {
            Looks.TryGetValue(soldier, out string old);
            string all = With(old, slot, itemName);
            if (all == null)
            {
                Looks.Remove(soldier);
            }
            else
            {
                Looks[soldier] = all;
            }
        }

        // ------------------------------------------------------------ the armour in the game

        private static Dictionary<string, List<TacticalItemDef>> _options;
        private static Dictionary<string, TacticalItemDef> _byName;

        private static GameTagDef ArmourTag => GameUtl.GameComponent<SharedData>().SharedGameTags.ArmorTag;

        /// <summary>Head / Torso / Legs for a human slot's name (Human_Head_SlotDef, Human_Legs_SlotDef, Human_LeftLeg_SlotDef...), else null.</summary>
        private static string SlotOf(string slotName)
        {
            if (slotName == null || !slotName.StartsWith("Human_") || slotName.Contains("Attachment"))
            {
                return null;
            }
            return slotName.Contains("Head") ? "Head" : slotName.Contains("Torso") ? "Torso" : slotName.Contains("Leg") ? "Legs" : null;
        }

        /// <summary>The slot an armour piece (or one of its sub-parts) is worn on: its first required slot's name.</summary>
        private static string FirstSlot(AddonDef def)
        {
            AddonDef.RequiredSlotBind[] binds = def?.RequiredSlotBinds;
            return binds != null && binds.Length > 0 ? binds[0].RequiredSlot?.name : null;
        }

        /// <summary>Armour (and augments, mutations) worn on a soldier's head, torso or legs: what a look replaces, and what it can be.</summary>
        private static bool IsArmour(TacticalItemDef item, out string slot)
        {
            slot = null;
            // the model may be on the piece or only on its parts (legs: a left and a right leg)
            if (item == null || ((IEnumerable<AddonDef>)item).All(d => d?.SkinData == null))
            {
                return false;
            }
            slot = SlotOf(FirstSlot(item));
            return slot != null && (item.IsPermanentAugment || item.Tags != null && item.Tags.Contains(ArmourTag));
        }

        internal static string SlotOfItem(TacticalItemDef item) => IsArmour(item, out string slot) ? slot : null;

        /// <summary>Every armour model in the game for a slot (all factions, enemies and skins; not gated by progress), by name.</summary>
        internal static List<TacticalItemDef> Options(string slot)
        {
            if (_options == null)
            {
                _options = Slots.ToDictionary(s => s, s => new List<TacticalItemDef>());
                _byName = new Dictionary<string, TacticalItemDef>();
                foreach (TacticalItemDef item in TFTVMain.Repo.GetAllDefs<TacticalItemDef>())
                {
                    if (IsArmour(item, out string itemSlot) && !_byName.ContainsKey(item.name))
                    {
                        _byName[item.name] = item;
                        _options[itemSlot].Add(item);
                    }
                }
                foreach (List<TacticalItemDef> list in _options.Values)
                {
                    list.Sort((a, b) => string.Compare(DisplayName(a), DisplayName(b), StringComparison.OrdinalIgnoreCase));
                }
                TFTVLogger.Always($"[Coop] armour looks: {_options["Head"].Count} helmets, {_options["Torso"].Count} torsos, {_options["Legs"].Count} legs");
                if (_options["Legs"].Count == 0)
                {
                    // what leg pieces look like, to see why none qualified
                    foreach (TacticalItemDef item in TFTVMain.Repo.GetAllDefs<TacticalItemDef>().Where(i => i.name.Contains("Leg")).Take(6))
                    {
                        TFTVLogger.Always($"[Coop] armour looks: leg piece {item.name}: slots {string.Join(",", (item.RequiredSlotBinds ?? new AddonDef.RequiredSlotBind[0]).Select(b => b.RequiredSlot?.name))}, "
                            + $"skin {item.SkinData?.name}, armour tag {item.Tags?.Contains(ArmourTag)}, parts {string.Join(",", ((IEnumerable<AddonDef>)item).Select(d => $"{d?.name}[{FirstSlot(d)}|{d?.SkinData?.name}]"))}");
                    }
                }
            }
            return _options[slot];
        }

        internal static TacticalItemDef Item(string name)
        {
            Options(Slots[0]);
            return name != null && _byName.TryGetValue(name, out TacticalItemDef item) ? item : null;
        }

        /// <summary>The item's name in the game, with its Def name when that name is shared (skins, factions' variants).</summary>
        internal static string DisplayName(TacticalItemDef item)
        {
            if (item == null)
            {
                return "";
            }
            // the game's own names are mostly just HELMET / TORSO / LEGS: the Def's name says which one it is
            return item.name.Replace("_BodyPartDef", "").Replace("_ItemDef", "").Replace("_", " ").Trim();
        }

        /// <summary>An armour piece's parts for the log: name[slot|skin data, hide rule].</summary>
        internal static string Describe(ItemDef item)
        {
            return item == null ? "none" : $"{item.name}: " + string.Join(", ", ((IEnumerable<AddonDef>)item).Select(d => $"{d?.name}[{FirstSlot(d)}|{d?.SkinData?.name}|{d?.HideWeakVisuals}]"));
        }

        private static readonly HashSet<string> Logged = new HashSet<string>();

        /// <summary>Logs the model's parts after a look change: slot, piece, strong or weak, shown, model.</summary>
        internal static void LogTree(AddonsManager manager)
        {
            if (manager?.RootAddon == null)
            {
                TFTVLogger.Always("[Coop] armour looks: model has no root");
                return;
            }
            List<string> lines = new List<string>();
            foreach (Addon addon in manager.RootAddon.ToList())
            {
                Addon.AddonSlotImpl slot = addon.ParentSlot as Addon.AddonSlotImpl;
                lines.Add($"{slot?.SlotDef?.name ?? "root"}:{addon.AddonDef?.name}{(slot != null && slot.StrongAddon == addon ? "" : "(weak)")}{(addon.IsVisible ? "" : "(hidden)")}={addon.VisualsSourcePrefab?.name}");
            }
            TFTVLogger.Always("[Coop] armour looks: model " + string.Join("; ", lines));
        }

        /// <summary>Logs a swap the first time it happens (what the worn part shows instead).</summary>
        internal static void LogSwap(Addon worn, AddonDef look, GameObject prefab)
        {
            string line = $"{worn.AddonDef?.name} shows {look?.name} ({prefab?.name ?? "no model"})";
            if (Logged.Count < 400 && Logged.Add(line))
            {
                TFTVLogger.Always("[Coop] armour looks: " + line);
            }
        }

        // ------------------------------------------------------------ which look a part shows

        /// <summary>The look item chosen for the armour piece this part belongs to, or null.</summary>
        private static TacticalItemDef LookItemFor(Addon addon)
        {
            if (!Any || addon?.AddonDef == null)
            {
                return null;
            }
            Addon root = addon;
            for (int guard = 0; root.MainAddon != null && guard < 8; guard++)
            {
                root = root.MainAddon;
            }
            if (!IsArmour(root.AddonDef as TacticalItemDef, out string slot))
            {
                return null;
            }
            TacticalItemDef look = Item(Slot(LooksFor(addon.GetAddonsManager()), slot));
            return look == null || look == root.AddonDef ? null : look;
        }

        /// <summary>The looks string (armour and colours) of whoever this model is: the pool soldier on the stand-in, or a soldier.</summary>
        internal static string LooksFor(AddonsManager manager)
        {
            if (manager == null)
            {
                return null;
            }
            if (CoopPoolWorkshop.Active)
            {
                AddonsCharacterBuilder bay = Owners.Bay();
                return bay != null && bay.AddonsManager == manager ? CoopPoolWorkshop.PoolLooks : null;
            }
            int? soldier = Owners.Of(manager);
            if (soldier == null)
            {
                return null;
            }
            Looks.TryGetValue(soldier.Value, out string all);
            return all;
        }

        /// <summary>The look's part for this armour part of a soldier with a look, or null (the worn armour's own model).</summary>
        internal static AddonDef LookPartFor(Addon addon)
        {
            return Look(addon, out AddonDef part) == LookKind.Part && part.SkinData != null ? part : null;
        }

        internal enum LookKind
        {
            /// <summary>No look (or not loaded yet): the worn part as it is.</summary>
            None,
            /// <summary>The look's part for the same slot takes over.</summary>
            Part,
            /// <summary>The look has no part for this slot (the worn helmet's "helmet hair", arms a look hasn't got...): the worn
            /// part shows nothing and hides nothing, as if it weren't there.</summary>
            Absent,
        }

        internal static LookKind Look(Addon addon, out AddonDef part)
        {
            part = null;
            TacticalItemDef look = LookItemFor(addon);
            if (look == null || Broken.Contains(look.name))
            {
                return LookKind.None;
            }
            if (!Loading.IsLoaded(look))
            {
                Loading.Request(look);
                return LookKind.None;
            }
            string partSlot = FirstSlot(addon.AddonDef);
            part = ((IEnumerable<AddonDef>)look).FirstOrDefault(d => d != null && FirstSlot(d) == partSlot);
            return part == null ? LookKind.Absent : LookKind.Part;
        }


        /// <summary>
        /// What an armour piece hides under it (its HideWeakVisuals: head, hair...): the look's rule when it shows a look, so an
        /// open look over a closed helmet shows the face and a closed look over an open one hides it.
        /// </summary>
        internal static AddonDef.HideMode HideMode(Addon strong)
        {
            AddonDef part = null;
            switch (Any ? Look(strong, out part) : LookKind.None)
            {
                case LookKind.Absent:
                    return AddonDef.HideMode.Show;
                case LookKind.Part:
                    return part.HideWeakVisuals; // the uniform stays hidden under a look: gaps between pieces are better than uniform poking through
                default:
                    return strong.AddonDef.HideWeakVisuals;
            }
        }

        private static readonly MethodInfo DetachVisualsMethod = AccessTools.Method(typeof(Addon), "DetachVisuals");
        private static readonly MethodInfo AttachRecursivelyMethod = AccessTools.Method(typeof(Addon), "TryAttachVisualsRecursively");
        private static readonly object HideVisualsMode = Enum.ToObject(AccessTools.Inner(typeof(Addon), "DetachMode"), 1);

        /// <summary>Shows or hides what is under a piece with a look, by the look's rule (after its model was swapped in place).</summary>
        internal static void ApplyHide(Addon strong, AddonsManager manager)
        {
            if (!(strong?.ParentSlot is Addon.AddonSlotImpl slot) || slot.StrongAddon != strong)
            {
                return;
            }
            AddonDef.HideMode mode = HideMode(strong);
            bool hide = mode != AddonDef.HideMode.Show;
            foreach (Addon weak in slot._weakAddons.ToList())
            {
                if (weak.OwnTags.OfType<AlwaysVisibleAddonTagDef>().Any())
                {
                    continue;
                }
                if (hide)
                {
                    // as the game does: the piece under it only, or (HideAllRecursively) everything hanging from that piece too
                    // (the bare torso under a torso carries the head's slot: hiding all of it would hide the helmet)
                    foreach (Addon part in mode == AddonDef.HideMode.HideAllRecursively ? weak.ToList() : new List<Addon> { weak })
                    {
                        DetachVisualsMethod.Invoke(part, new[] { manager, HideVisualsMode });
                    }
                }
                else
                {
                    AttachRecursivelyMethod.Invoke(weak, new[] { manager, HideVisualsMode });
                }
            }
        }

        /// <summary>Redraws the armour of every soldier on screen (after a look changed or its art arrived).</summary>
        internal static void RefreshAll()
        {
            AddonsCharacterBuilder bay = Owners.Bay();
            if (bay != null)
            {
                Rebuild(bay);
                return;
            }
            foreach (AddonsManager manager in Owners.Managers())
            {
                Refresh(manager);
            }
        }

        /// <summary>
        /// The squad bay's model is rebuilt with fresh armour pieces, so everything is worked out again: the look's models, and what
        /// the look's helmet hides (hair, face).
        /// </summary>
        internal static void Rebuild(AddonsCharacterBuilder builder)
        {
            if (builder?.AddonsManager == null)
            {
                return;
            }
            // the whole model: one piece is the one the others hang from (the legs), and rebuilding around a missing one
            // leaves the rest hanging from whatever piece comes first
            foreach (KeyValuePair<ItemDef, Item> piece in builder.AddonInstances.ToList())
            {
                try
                {
                    piece.Value?.Destroy();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
            builder.AddonInstances.Clear();
            builder.StartRebuildCharacter();
            Runner.Later(() => LogTree(builder.AddonsManager));
        }

        internal static void Refresh(AddonsManager manager)
        {
            if (manager?.RootAddon == null)
            {
                return;
            }
            List<Addon> addons = manager.RootAddon.ToList();
            foreach (Addon addon in addons)
            {
                try
                {
                    addon.RefreshTags();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
            foreach (Addon addon in addons)
            {
                try
                {
                    if (addon.ParentSlot is Addon.AddonSlotImpl slot && slot.StrongAddon == addon && slot._weakAddons.Count > 0 && Look(addon, out _) != LookKind.None)
                    {
                        ApplyHide(addon, manager);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>A look threw while its model was attached: it isn't shown again this session.</summary>
        internal static bool MarkBroken(Addon addon, Exception e)
        {
            TacticalItemDef look = null;
            try
            {
                look = LookItemFor(addon);
            }
            catch (Exception)
            {
            }
            if (look == null)
            {
                return false; // not a look's doing: the game's own error stands
            }
            if (Broken.Add(look.name))
            {
                TFTVLogger.Always($"[Coop] armour looks: {look.name} failed on {addon.AddonDef?.name} and is shown as the worn armour from now on: {e}");
                Runner.Later(RefreshAll);
            }
            return true;
        }

        /// <summary>A soldier joining Phoenix who was drawn from the character pool gets that pool soldier's looks.</summary>
        internal static void OnJoined(GeoCharacter character)
        {
            if (character == null || Looks.ContainsKey(character.Id) || CoopCharacterPool.Drawn == null || CoopCharacterPool.Drawn.Count == 0)
            {
                return;
            }
            string name = character.Identity?.Name;
            PoolSoldier soldier = CoopCharacterPool.Soldiers().FirstOrDefault(s => s.Name == name && CoopCharacterPool.Drawn.ContainsKey(s.Id));
            if (!string.IsNullOrEmpty(soldier?.Looks))
            {
                Looks[character.Id] = soldier.Looks;
                TFTVLogger.Always($"[Coop] armour looks: {name} joins with the pool's looks {soldier.Looks}");
            }
        }

        // ------------------------------------------------------------ whose part is it

        internal static class Owners
        {
            private static readonly ConditionalWeakTable<AddonsManager, object> Actors = new ConditionalWeakTable<AddonsManager, object>();
            private static readonly Dictionary<AddonsCharacterBuilder, int> Portraits = new Dictionary<AddonsCharacterBuilder, int>();

            internal static void Reset()
            {
                Portraits.Clear();
            }

            internal static void Portrait(AddonsCharacterBuilder builder, TacticalActor actor)
            {
                if (builder != null && actor != null)
                {
                    Portraits[builder] = actor.GeoUnitId;
                }
            }

            internal static int? Of(AddonsManager manager)
            {
                if (manager == null)
                {
                    return null;
                }
                GeoLevelController geo = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
                if (geo != null)
                {
                    UIModuleActorCycle cycle = geo.View?.GeoscapeModules?.ActorCycleModule;
                    if (cycle != null)
                    {
                        Traverse t = Traverse.Create(cycle);
                        if (t.Field("_charBuilder").GetValue<AddonsCharacterBuilder>()?.AddonsManager == manager)
                        {
                            GeoCharacter shown = t.Field("_displayedCharacter").GetValue<UnitDisplayData>()?.BaseObject as GeoCharacter ?? cycle.CurrentCharacter;
                            return shown?.Id;
                        }
                    }
                    return null;
                }
                foreach (KeyValuePair<AddonsCharacterBuilder, int> portrait in Portraits)
                {
                    if (portrait.Key != null && portrait.Key.AddonsManager == manager)
                    {
                        return portrait.Value;
                    }
                }
                if (Actors.TryGetValue(manager, out object known))
                {
                    return (int?)known;
                }
                TacticalLevelController tac = GameUtl.CurrentLevel()?.GetComponent<TacticalLevelController>();
                TacticalActor actor = tac?.Map?.GetActors<TacticalActor>().FirstOrDefault(a => a.AddonsManager == manager);
                if (actor == null)
                {
                    return null; // not (yet) an actor on the map: asked again next time
                }
                int id = actor.GeoUnitId;
                Actors.Add(manager, id);
                return id;
            }

            /// <summary>The geoscape squad bay's model (the soldier on show), or null.</summary>
            internal static AddonsCharacterBuilder Bay()
            {
                UIModuleActorCycle cycle = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>()?.View?.GeoscapeModules?.ActorCycleModule;
                return cycle == null ? null : Traverse.Create(cycle).Field("_charBuilder").GetValue<AddonsCharacterBuilder>();
            }

            /// <summary>The soldiers drawn now, for a redraw: the squad bay's, or every actor in battle.</summary>
            internal static IEnumerable<AddonsManager> Managers()
            {
                GeoLevelController geo = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
                if (geo != null)
                {
                    UIModuleActorCycle cycle = geo.View?.GeoscapeModules?.ActorCycleModule;
                    AddonsManager bay = cycle == null ? null : Traverse.Create(cycle).Field("_charBuilder").GetValue<AddonsCharacterBuilder>()?.AddonsManager;
                    return bay == null ? Enumerable.Empty<AddonsManager>() : new[] { bay };
                }
                TacticalLevelController tac = GameUtl.CurrentLevel()?.GetComponent<TacticalLevelController>();
                return tac?.Map?.GetActors<TacticalActor>().Where(a => Looks.ContainsKey(a.GeoUnitId)).Select(a => a.AddonsManager).Where(m => m != null).ToList()
                    ?? Enumerable.Empty<AddonsManager>();
            }
        }

        // ------------------------------------------------------------ loading a look's art

        private static class Loading
        {
            private static readonly List<AssetsReferencesLoader> Loaders = new List<AssetsReferencesLoader>();
            private static readonly HashSet<TacticalItemDef> Loaded = new HashSet<TacticalItemDef>();
            private static readonly HashSet<TacticalItemDef> Requested = new HashSet<TacticalItemDef>();
            private static UnityEngine.Object _level;

            internal static void Reset()
            {
                foreach (AssetsReferencesLoader loader in Loaders)
                {
                    try
                    {
                        loader.Dispose();
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
                Loaders.Clear();
                _level = null;
                Loaded.Clear();
                Requested.Clear();
            }

            internal static bool IsLoaded(TacticalItemDef look)
            {
                CheckLevel();
                return Loaded.Contains(look);
            }

            /// <summary>A new level loads its own art: what this one loaded is released with it.</summary>
            private static void CheckLevel()
            {
                UnityEngine.Object level = GameUtl.CurrentLevel();
                if (level != _level)
                {
                    Reset();
                    _level = level;
                }
            }

            internal static void Request(TacticalItemDef look)
            {
                CheckLevel();
                if (!Requested.Add(look))
                {
                    return;
                }
                try
                {
                    AssetsReferencesLoader loader = new AssetsReferencesLoader();
                    Loaders.Add(loader);
                    object[] art = ((IEnumerable<AddonDef>)look).Select(d => d?.SkinData).Where(d => d != null).Cast<object>().ToArray();
                    loader.StartLoadingRoots(art, "TFTV armour looks", () =>
                    {
                        Loaded.Add(look);
                        Runner.Later(RefreshAll);
                    });
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    Broken.Add(look.name);
                }
            }
        }

        // ------------------------------------------------------------ work for the next frame

        /// <summary>Runs work outside the game's own model code (a redraw from inside it could recurse).</summary>
        internal class Runner : MonoBehaviour
        {
            private static Runner _instance;
            private static readonly List<Action> Pending = new List<Action>();

            internal static void Later(Action action)
            {
                if (_instance == null)
                {
                    GameObject go = new GameObject("TFTV_ArmourLooks");
                    DontDestroyOnLoad(go);
                    _instance = go.AddComponent<Runner>();
                }
                if (!Pending.Contains(action))
                {
                    Pending.Add(action);
                }
            }

            private void Update()
            {
                if (Pending.Count == 0)
                {
                    return;
                }
                List<Action> now = Pending.ToList();
                Pending.Clear();
                foreach (Action action in now)
                {
                    try
                    {
                        action();
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }
        }

        [ThreadStatic] internal static bool Inside;
    }

    /// <summary>Every skin data's GetVisuals: an armour part of a soldier with a look shows the look's part instead.</summary>
    [HarmonyPatch]
    internal static class AddonSkinData_GetVisuals_patch
    {
        public static IEnumerable<MethodBase> TargetMethods()
        {
            return typeof(AddonSkinDataBase).Assembly.GetTypes()
                .Where(t => typeof(AddonSkinDataBase).IsAssignableFrom(t))
                .Select(t => t.GetMethod(nameof(AddonSkinDataBase.GetVisuals), BindingFlags.Public | BindingFlags.Instance | BindingFlags.DeclaredOnly, null, new[] { typeof(IGameTagsProvider) }, null))
                .Where(m => m != null && !m.IsAbstract);
        }

        public static bool Prefix(AddonSkinDataBase __instance, IGameTagsProvider tagsProvider, ref GameObject __result)
        {
            if (ArmourLooks.Inside || !(tagsProvider is Addon addon))
            {
                return true;
            }
            try
            {
                ArmourLooks.LookKind kind = ArmourLooks.Look(addon, out AddonDef part);
                if (kind == ArmourLooks.LookKind.None || part?.SkinData == __instance)
                {
                    return true;
                }
                if (part?.SkinData == null)
                {
                    ArmourLooks.LogSwap(addon, part, null); // the look has nothing here: the worn part shows nothing
                    __result = null;
                    return false;
                }
                ArmourLooks.Inside = true;
                GameObject prefab = part.SkinData.GetVisuals(addon);
                if (prefab == null)
                {
                    return true;
                }
                ArmourLooks.LogSwap(addon, part, prefab);
                __result = prefab;
                return false;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return true;
            }
            finally
            {
                ArmourLooks.Inside = false;
            }
        }
    }

    /// <summary>A look whose model throws while being attached is dropped, instead of taking the soldier (or the game) down.</summary>
    [HarmonyPatch(typeof(Addon), nameof(Addon.RefreshTags))]
    internal static class Addon_RefreshTags_patch
    {
        public static Exception Finalizer(Exception __exception, Addon __instance)
        {
            if (__exception == null || !ArmourLooks.Any)
            {
                return __exception;
            }
            return ArmourLooks.MarkBroken(__instance, __exception) ? null : __exception;
        }
    }

    [HarmonyPatch(typeof(Addon), "AttachVisuals")]
    internal static class Addon_AttachVisuals_patch
    {
        public static Exception Finalizer(Exception __exception, Addon __instance)
        {
            if (__exception == null || !ArmourLooks.Any)
            {
                return __exception;
            }
            return ArmourLooks.MarkBroken(__instance, __exception) ? null : __exception;
        }
    }

    /// <summary>Hair and head under a helmet follow the look's helmet (an open look shows the hair, a closed one hides it).</summary>
    [HarmonyPatch(typeof(Addon), "IsHiddenByDirectStrongAddon", MethodType.Getter)]
    internal static class Addon_IsHiddenByDirectStrongAddon_patch
    {
        public static void Postfix(Addon __instance, ref bool __result)
        {
            try
            {
                if (!ArmourLooks.Any || !(__instance.ParentSlot is Addon.AddonSlotImpl slot) || slot.StrongAddon == null || slot.StrongAddon == __instance
                    || __instance.OwnTags.OfType<AlwaysVisibleAddonTagDef>().Any())
                {
                    return;
                }
                __result = ArmourLooks.HideMode(slot.StrongAddon) != AddonDef.HideMode.Show;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }

    /// <summary>A piece attached (or re-shown) hides what is under it by its look's rule, not the worn armour's.</summary>
    [HarmonyPatch(typeof(Addon), "HideVisualsUsingHidePolicy")]
    internal static class Addon_HideVisualsUsingHidePolicy_patch
    {
        public static bool Prefix(Addon __instance, AddonsManager manager)
        {
            try
            {
                if (!ArmourLooks.Any || ArmourLooks.Look(__instance, out _) == ArmourLooks.LookKind.None)
                {
                    return true;
                }
                ArmourLooks.ApplyHide(__instance, manager);
                return false;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return true;
            }
        }
    }

    /// <summary>"Hidden by a piece above it" also goes by the looks' rules.</summary>
    [HarmonyPatch(typeof(Addon), "ShouldBeHiddenByParents")]
    internal static class Addon_ShouldBeHiddenByParents_patch
    {
        public static void Postfix(Addon __instance, ref bool __result)
        {
            try
            {
                if (!ArmourLooks.Any || __instance.OwnTags.OfType<AlwaysVisibleAddonTagDef>().Any())
                {
                    return;
                }
                bool hidden = false;
                Addon addon = __instance;
                for (int guard = 0; !hidden && guard < 16 && addon.ParentSlot is Addon.AddonSlotImpl slot; guard++)
                {
                    Addon strong = slot.StrongAddon;
                    if (strong != null && strong != addon)
                    {
                        AddonDef.HideMode mode = ArmourLooks.HideMode(strong);
                        hidden = addon == __instance ? mode != AddonDef.HideMode.Show : mode == AddonDef.HideMode.HideAllRecursively;
                    }
                    addon = slot.Owner;
                }
                __result = hidden;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }

    /// <summary>
    /// The squad bay keeps its model when the next soldier wears the same armour: with looks, that model may still show the last
    /// soldier's look, so it is redrawn for the soldier now shown.
    /// </summary>
    [HarmonyPatch(typeof(UIModuleActorCycle), nameof(UIModuleActorCycle.DisplaySoldier), new Type[] { typeof(UnitDisplayData), typeof(bool), typeof(bool), typeof(bool) })]
    internal static class UIModuleActorCycle_DisplaySoldier_patch
    {
        public static void Postfix(AddonsCharacterBuilder ____charBuilder)
        {
            try
            {
                if (ArmourLooks.Any && ____charBuilder != null)
                {
                    ArmourLooks.Refresh(____charBuilder.AddonsManager);
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }

    /// <summary>The squad bar's portraits in battle are drawn on a model of their own: it is told whose they are.</summary>
    [HarmonyPatch(typeof(SquadMemberScrollerController), "RenderPortrait")]
    internal static class SquadMemberScrollerController_RenderPortrait_patch
    {
        public static void Prefix(SquadMemberScrollerController __instance, TacticalActor actor)
        {
            try
            {
                if (ArmourLooks.Any)
                {
                    ArmourLooks.Owners.Portrait(Traverse.Create(__instance).Field("_charBuilder").GetValue<AddonsCharacterBuilder>(), actor);
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }
}
