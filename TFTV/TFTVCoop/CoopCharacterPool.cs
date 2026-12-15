using Base;
using Base.Core;
using Base.Defs;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Entities.Characters;
using PhoenixPoint.Common.Entities.GameTags;
using PhoenixPoint.Common.Entities.GameTagsSharedData;
using PhoenixPoint.Common.Entities.GameTagsTypes;
using PhoenixPoint.Geoscape.Core;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.Levels.Factions;
using PhoenixPoint.Tactical.Entities;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.CompilerServices;
using TFTV.TFTVCoop.Net;
using UnityEngine;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// The character pool, on the game's side: soldiers the group designs (in the game's soldier editor, CoopPoolWorkshop)
    /// join the campaign as recruits. The pool is kept in the campaign repo (pool\, Net\CoopPool).
    ///
    /// Only in the shared campaign (the GameId the sync last saw): the player's own games keep the game's recruits.
    /// Every new human recruit, whoever offers it (havens, the base's recruits, training, rewards: all are a GeoUnitDescriptor),
    /// may be a pool soldier instead: pool\pool.json's RecruitChance percent of the time (default 100), while the pool has a free one kept for that
    /// faction or for any (PoolSoldier.Faction); otherwise the game's own recruit.
    /// The game itself only lends recruits a name and sex from its built-in soldier list (CustomSoldierDbDef) and rolls the looks;
    /// a pool soldier keeps the whole appearance it was given.
    /// The save remembers which pool soldiers it has drawn (TFTVGSInstanceData.CoopPoolDrawn): a soldier is drawn once,
    /// and comes back only if 30 days later nobody of that name serves in Phoenix (an offer that was never taken up).
    /// </summary>
    internal static class CoopCharacterPool
    {
        /// <summary>Pool soldier ID -> the in-game day it was drawn, for the loaded campaign.</summary>
        internal static Dictionary<string, int> Drawn = new Dictionary<string, int>();

        private const int RedrawAfterDays = 30;

        internal static string CoopFolder => CoopMissionTransfer.CoopFolder;

        internal static List<PoolSoldier> Soldiers() => CoopPool.Soldiers(CoopFolder);

        internal static PoolSettings Settings() => CoopPool.Settings(CoopFolder);

        // ------------------------------------------------------------ what a soldier can look like

        private static HumanCustomizationDef Human => GameUtl.GameComponent<DefRepository>().GetComponent<SharedData>().SharedGameTags.HumanCustomization;

        private static GenderTagDef Gender(GeoCharacterSex sex)
        {
            SharedGameTagsDataDef tags = GameUtl.GameComponent<DefRepository>().GetComponent<SharedData>().SharedGameTags;
            return sex == GeoCharacterSex.Female ? tags.Genders.FemaleTag : tags.Genders.MaleTag;
        }

        internal static GeoCharacterSex SexOf(PoolSoldier soldier) =>
            string.Equals(soldier.Sex, "Female", StringComparison.OrdinalIgnoreCase) ? GeoCharacterSex.Female : GeoCharacterSex.Male;

        /// <summary>One thing the pool screen lets a player choose. Index -1 is the empty choice (Random, or the faction's colours).</summary>
        internal sealed class Slot
        {
            public string Title;
            public string EmptyLabel; // null: there is no empty choice
            public Func<PoolSoldier, int> Count;
            public Func<PoolSoldier, int> Get;
            public Action<PoolSoldier, int> Set;
            public Func<PoolSoldier, int, string> Label;
            public Func<int, Color?> Swatch = i => null;
            public Func<PoolSoldier, bool> Enabled = s => true;
        }

        private static string TagLabel(CustomizationTagDef tag, int index, string prefix)
        {
            try
            {
                if (tag?.CustomizationDisplay != null && !string.IsNullOrWhiteSpace(tag.CustomizationDisplay.LocalizationKey))
                {
                    string text = tag.CustomizationDisplay.Localize();
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        return text;
                    }
                }
            }
            catch (Exception)
            {
            }
            return $"{prefix} {index + 1}";
        }

        private static int IndexOf<T>(IList<T> options, string name) where T : BaseDef
        {
            if (name == null)
            {
                return -1;
            }
            for (int i = 0; i < options.Count; i++)
            {
                if (options[i] != null && options[i].name == name)
                {
                    return i;
                }
            }
            return -1;
        }

        private static T Find<T>(IList<T> options, string name) where T : BaseDef
        {
            int i = IndexOf(options, name);
            return i < 0 ? null : options[i];
        }

        private static Slot TagSlot<T>(string title, string empty, Func<IList<T>> options, Func<PoolSoldier, string> get, Action<PoolSoldier, string> set, string prefix, bool colour = false)
            where T : CustomizationTagDef
        {
            return new Slot
            {
                Title = title,
                EmptyLabel = empty,
                Count = s => options().Count,
                Get = s => IndexOf(options(), get(s)),
                Set = (s, i) => set(s, i < 0 ? null : options()[i].name),
                Label = (s, i) => TagLabel(options()[i], i, prefix),
                Swatch = i => colour ? Human.CustomizationPaletteDef.MatchColor(options()[i]) : (Color?)null,
            };
        }

        private static List<RaceTagDef> Races => Human.HumanRaceTags.ToList();

        /// <summary>The factions a pool soldier can be kept for (PoolSoldier.Faction), with their names on screen.</summary>
        internal static readonly string[] Factions = { "Phoenix", "NewJericho", "Anu", "Synedrion" };
        internal static readonly string[] FactionNames = { "Phoenix Project", "New Jericho", "Disciples of Anu", "Synedrion" };

        internal static string FactionName(string key)
        {
            int i = Array.IndexOf(Factions, key);
            return i < 0 ? "Any faction" : FactionNames[i];
        }

        /// <summary>The key of a recruiting faction (Factions), or null if it isn't one of them.</summary>
        internal static string FactionKey(GeoFaction faction)
        {
            GeoLevelController level = faction?.GeoLevel;
            return level == null ? null
                : faction == level.PhoenixFaction ? Factions[0]
                : faction == level.NewJerichoFaction ? Factions[1]
                : faction == level.AnuFaction ? Factions[2]
                : faction == level.SynedrionFaction ? Factions[3]
                : null;
        }

        private static readonly string[] FactionDefNames = { "Phoenix_GeoPhoenixFactionDef", "NewJericho_GeoFactionDef", "Anu_GeoFactionDef", "Synedrion_GeoFactionDef" };

        /// <summary>Changes the soldier's faction; a class that faction doesn't have is dropped.</summary>
        internal static void SetFaction(PoolSoldier soldier, string key)
        {
            soldier.Faction = key;
            if (soldier.Class != null && !Classes(key).Any(c => c.name == soldier.Class))
            {
                soldier.Class = null;
            }
        }

        private static readonly Dictionary<string, List<TacCharacterDef>> TemplateCache = new Dictionary<string, List<TacCharacterDef>>();

        /// <summary>
        /// Every human class template the faction can ever recruit (whatever the story has unlocked so far): its starting units
        /// and the units its research unlocks, with a recruit weight. Most common first. A null key: Phoenix's.
        /// </summary>
        internal static List<TacCharacterDef> Templates(string key)
        {
            int at = Math.Max(0, Array.IndexOf(Factions, key));
            if (TemplateCache.TryGetValue(Factions[at], out List<TacCharacterDef> cached))
            {
                return cached;
            }
            List<TacCharacterDef> templates = new List<TacCharacterDef>();
            GeoFactionDef faction = TFTVMain.Main.DefCache.GetDef<GeoFactionDef>(FactionDefNames[at]);
            if (faction != null)
            {
                templates.AddRange(faction.StartingUnits ?? new TacCharacterDef[0]);
                templates.AddRange(TFTVMain.Repo.GetAllDefs<PhoenixPoint.Geoscape.Entities.Research.ResearchDef>()
                    .Where(r => r.Faction == faction && r.Unlocks != null)
                    .SelectMany(r => r.Unlocks.OfType<PhoenixPoint.Geoscape.Entities.Research.Reward.UnitTemplateResearchRewardDef>())
                    .Where(u => u.Add && u.Template != null)
                    .Select(u => u.Template));
            }
            templates = templates.Where(t => t != null && t.RecruitSpawnWeight > 0f && t.IsHuman && !t.IsVehicle && !t.IsMutog && t.ClassTag != null)
                .Distinct()
                .OrderByDescending(t => t.RecruitSpawnWeight).ThenBy(t => t.name)
                .ToList();
            TemplateCache[Factions[at]] = templates;
            return templates;
        }

        /// <summary>The classes a faction recruits (none for "any faction").</summary>
        internal static List<ClassTagDef> Classes(string key)
        {
            return key == null ? new List<ClassTagDef>()
                : Templates(key).SelectMany(t => t.ClassTags).Where(c => c != null).Distinct().OrderBy(c => c.className).ToList();
        }

        internal static string ClassName(ClassTagDef tag)
        {
            string name = tag?.className ?? "?";
            return System.Text.RegularExpressions.Regex.Replace(name, "(?<=[a-z])(?=[A-Z])", " ");
        }

        internal static string ClassName(string tagName)
        {
            return tagName == null ? "Any class" : ClassName(Classes(null).Concat(Factions.SelectMany(Classes)).FirstOrDefault(c => c.name == tagName));
        }

        /// <summary>The template the editor dresses the soldier in: their class's in their faction (the most common one), else the
        /// faction's most common recruit.</summary>
        internal static TacCharacterDef TemplateFor(PoolSoldier soldier)
        {
            List<TacCharacterDef> templates = Templates(soldier.Faction);
            return templates.FirstOrDefault(t => soldier.Class != null && t.ClassTags.Any(c => c.name == soldier.Class))
                ?? templates.FirstOrDefault();
        }

        internal static GeoFaction FactionOf(GeoLevelController level, string key)
        {
            switch (Array.IndexOf(Factions, key))
            {
                case 1: return level.NewJerichoFaction;
                case 2: return level.AnuFaction;
                case 3: return level.SynedrionFaction;
                default: return level.PhoenixFaction;
            }
        }

        /// <summary>The choices, in the order the screen shows them. Head is race and face together, as in the game's own screen.</summary>
        internal static List<Slot> Slots()
        {
            return new List<Slot>
            {
                new Slot
                {
                    Title = "SEX",
                    Count = s => 2,
                    Get = s => SexOf(s) == GeoCharacterSex.Female ? 1 : 0,
                    Set = (s, i) => s.Sex = i == 1 ? "Female" : "Male",
                    Label = (s, i) => i == 1 ? "Female" : "Male",
                },
                new Slot
                {
                    Title = "FACTION",
                    EmptyLabel = "Any faction",
                    Count = s => Factions.Length,
                    Get = s => Array.IndexOf(Factions, s.Faction),
                    Set = (s, i) => SetFaction(s, i < 0 ? null : Factions[i]),
                    Label = (s, i) => FactionNames[i],
                },
                new Slot
                {
                    Title = "CLASS",
                    EmptyLabel = "Any class",
                    Count = s => Classes(s.Faction).Count,
                    Get = s => Classes(s.Faction).FindIndex(c => c.name == s.Class),
                    Set = (s, i) => s.Class = i < 0 ? null : Classes(s.Faction)[i].name,
                    Label = (s, i) => ClassName(Classes(s.Faction)[i]),
                    Enabled = s => s.Faction != null,
                },
                new Slot
                {
                    Title = "HEAD",
                    EmptyLabel = "Random",
                    Count = s => Races.Count * Human.FaceTags.Count,
                    Get = s =>
                    {
                        int race = IndexOf(Races, s.Race), face = IndexOf(Human.FaceTags, s.Face);
                        return race < 0 || face < 0 ? -1 : race * Human.FaceTags.Count + face;
                    },
                    Set = (s, i) =>
                    {
                        s.Race = i < 0 ? null : Races[i / Human.FaceTags.Count].name;
                        s.Face = i < 0 ? null : Human.FaceTags[i % Human.FaceTags.Count].name;
                    },
                    Label = (s, i) => $"Head {i + 1}",
                },
                TagSlot("HAIR", "Random", () => Human.HairTags, s => s.Hair, (s, v) => s.Hair = v, "Hair"),
                new Func<Slot>(() =>
                {
                    Slot beard = TagSlot("FACIAL HAIR", "Random", () => Human.FacialHairTags, s => s.FacialHair, (s, v) => s.FacialHair = v, "Style");
                    beard.Enabled = s => SexOf(s) == GeoCharacterSex.Male;
                    return beard;
                })(),
                TagSlot("HAIR COLOUR", "Random", () => Human.HairColorTags, s => s.HairColor, (s, v) => s.HairColor = v, "Colour", colour: true),
                TagSlot("EYE COLOUR", "Random", () => Human.EyeColorTags, s => s.EyeColor, (s, v) => s.EyeColor = v, "Colour", colour: true),
                TagSlot("VOICE", "Random", () => Human.VoiceProfileTags, s => s.Voice, (s, v) => s.Voice = v, "Voice"),
                TagSlot("ARMOUR COLOUR", "Faction's", () => Human.ArmorColorTags, s => s.ArmorPrimary, (s, v) => s.ArmorPrimary = v, "Colour", colour: true),
                TagSlot("ARMOUR TRIM", "Faction's", () => Human.ArmorSecondaryColorTags, s => s.ArmorSecondary, (s, v) => s.ArmorSecondary = v, "Colour", colour: true),
                TagSlot("PATTERN", "Faction's", () => Human.ArmorPatternsTags, s => s.Pattern, (s, v) => s.Pattern = v, "Pattern"),
            };
        }

        /// <summary>Every choice made at random (Sex and Name kept); armour left to the faction.</summary>
        internal static void Randomize(PoolSoldier soldier)
        {
            System.Random random = new System.Random();
            foreach (Slot slot in Slots())
            {
                if (slot.EmptyLabel == "Random" && slot.Count(soldier) > 0)
                {
                    slot.Set(soldier, random.Next(slot.Count(soldier)));
                }
            }
            if (SexOf(soldier) == GeoCharacterSex.Female)
            {
                soldier.FacialHair = Human.FacialHairTags.FirstOrDefault()?.name;
            }
        }

        // ------------------------------------------------------------ a pool soldier as a recruit

        /// <summary>The soldier's identity, as a recruit of faction (whose colours fill what the soldier leaves to the faction).</summary>
        internal static CharacterIdentity ToIdentity(PoolSoldier soldier, GeoFaction faction, bool randomCustomization)
        {
            HumanCustomizationDef human = Human;
            GeoCharacterSex sex = SexOf(soldier);
            CharacterIdentity identity = new CharacterIdentity
            {
                Name = soldier.Name,
                Sex = sex,
                RaceTag = Find(Races, soldier.Race) ?? Races.GetRandomElement(),
                HairTag = Find(human.HairTags, soldier.Hair),
                FacialHairTag = sex == GeoCharacterSex.Female ? human.FacialHairTags.FirstOrDefault() : Find(human.FacialHairTags, soldier.FacialHair),
                HairColorTag = Find(human.HairColorTags, soldier.HairColor) ?? human.RandomSoldiersHairColorTags.GetRandomElement(),
                EyeColorTag = Find(human.EyeColorTags, soldier.EyeColor),
                VoiceProfileTag = Find(human.VoiceProfileTags, soldier.Voice),
                PatternTag = Find(human.ArmorPatternsTags, soldier.Pattern),
            };
            FaceTagDef face = Find(human.FaceTags, soldier.Face);
            identity.InitEmptySettingsWithRandom(); // rolls what is still empty (and the face: it doesn't keep it)
            identity.FaceTag = face ?? identity.FaceTag;
            identity.Sex = sex;
            if (faction?.Def?.GeoFactionViewDef != null && !randomCustomization)
            {
                identity.ApplyFactionCustomization(faction.Def.GeoFactionViewDef);
            }
            CustomizationColorTagDef primary = Find(human.ArmorColorTags, soldier.ArmorPrimary);
            CustomizationColorTagDef secondary = Find(human.ArmorSecondaryColorTags, soldier.ArmorSecondary);
            identity.PrimaryColorTag = primary ?? identity.PrimaryColorTag;
            identity.SecondaryColorTag = secondary ?? identity.SecondaryColorTag;
            return identity;
        }

        /// <summary>Descriptors already considered, so one recruit is never rolled twice.</summary>
        private static readonly ConditionalWeakTable<GeoUnitDescriptor, object> Considered = new ConditionalWeakTable<GeoUnitDescriptor, object>();

        /// <summary>Perhaps makes this new recruit a pool soldier. sex: the one the game asked for, if any.</summary>
        internal static void Consider(GeoUnitDescriptor unit, GeoCharacterSex sex)
        {
            if (unit == null || CoopPoolWorkshop.Building || Considered.TryGetValue(unit, out _))
            {
                return;
            }
            Considered.Add(unit, null);
            if (unit.UnitType == null || !unit.UnitType.IsHuman || unit.UnitType.IsVehicle || unit.UnitType.IsMutog)
            {
                return;
            }
            GeoLevelController level = unit.Faction?.GeoLevel;
            string factionKey = FactionKey(unit.Faction);
            if (level == null || factionKey == null)
            {
                return; // only recruits: not the human enemies
            }
            if (CoopDelegation.PlayingTicketId != null)
            {
                return; // a delegated battle: the host's campaign recruits
            }
            string campaign = CoopCampaign.Read()?.GameId;
            if (campaign == null || GameUtl.GameComponent<PhoenixPoint.Common.Game.PhoenixGame>()?.SaveManager?.CurrentGameId.ToString() != campaign)
            {
                return; // only the shared campaign recruits from the pool, not the player's own games
            }
            List<GameTagDef> templateTags = unit.UnitType.TemplateDef.GetGameTags().ToList();
            if (templateTags.OfType<FaceTagDef>().Any())
            {
                return; // a set character
            }
            GenderTagDef templateGender = templateTags.OfType<GenderTagDef>().FirstOrDefault();
            if (templateGender != null)
            {
                sex = templateGender == Gender(GeoCharacterSex.Female) ? GeoCharacterSex.Female : GeoCharacterSex.Male;
            }

            List<PoolSoldier> soldiers = Soldiers();
            if (soldiers.Count == 0 || UnityEngine.Random.Range(0, 100) >= Settings().RecruitChance)
            {
                return;
            }
            int today = (int)level.Timing.Now.TimeSpan.TotalDays;
            HashSet<string> serving = new HashSet<string>(level.PhoenixFaction.Characters.Select(c => c.Identity?.Name).Where(n => n != null), StringComparer.OrdinalIgnoreCase);
            List<PoolSoldier> free = soldiers.Where(s =>
                    !string.IsNullOrWhiteSpace(s.Name)
                    && (sex == GeoCharacterSex.None || SexOf(s) == sex)
                    && (s.Faction == null || s.Faction == factionKey)
                    && (s.Class == null || unit.UnitType.TemplateDef.ClassTags.Any(c => c.name == s.Class))
                    && !serving.Contains(s.Name)
                    && (!Drawn.TryGetValue(s.Id, out int day) || today - day >= RedrawAfterDays))
                .ToList();
            if (free.Count == 0)
            {
                return;
            }
            PoolSoldier soldier = free.GetRandomElement();
            CharacterIdentity identity = ToIdentity(soldier, unit.Faction, level.CharacterGenerator.HasEnabledInitialRandomCustomization);
            unit.UseIdentity(identity);
            unit.Identity = new GeoUnitDescriptor.IdentityDescriptor(identity.Name, identity.Sex);
            Drawn[soldier.Id] = today;
            TFTVLogger.Always($"[Coop] character pool: {soldier.Name} (by {soldier.CreatedBy}) is a new recruit of {unit.Faction.Def?.name}");
        }
    }

    /// <summary>Haven recruits, the base's recruits and passengers get their name here: one of them may be a pool soldier.</summary>
    [HarmonyPatch(typeof(FactionCharacterGenerator), nameof(FactionCharacterGenerator.RandomizeIdentity), new[] { typeof(GeoUnitDescriptor), typeof(GeoCharacterSex) })]
    internal static class FactionCharacterGenerator_RandomizeIdentity_patch
    {
        public static void Postfix(GeoUnitDescriptor unit, GeoCharacterSex sex)
        {
            try
            {
                CoopCharacterPool.Consider(unit, sex);
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }

    /// <summary>
    /// Recruits made without a name (TFTV's training, incident personnel, rewards: GenerateUnit alone) get one when their
    /// identity is first asked for. A unit already named (e.g. a rescued soldier, from its battle) is left alone.
    /// </summary>
    [HarmonyPatch(typeof(GeoUnitDescriptor), nameof(GeoUnitDescriptor.GetIdentity))]
    internal static class GeoUnitDescriptor_GetIdentity_patch
    {
        public static void Prefix(GeoUnitDescriptor __instance, CharacterIdentity ____identity)
        {
            try
            {
                if (____identity == null && __instance.Identity == null)
                {
                    CoopCharacterPool.Consider(__instance, GeoCharacterSex.None);
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }
}
