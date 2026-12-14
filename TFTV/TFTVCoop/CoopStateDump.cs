using Base.Core;
using Base.Entities.Statuses;
using Base.Utils.GameConsole;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Events;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.Levels.Factions;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// Writes the geoscape campaign state to a sorted text file, so two campaigns (e.g. vanilla return from a battle
    /// vs. coop_import of the same result) can be compared with a file diff instead of by eye.
    ///
    /// Written to &lt;persistentDataPath&gt;\coop\dumps\. Automatically after every GeoMission.Complete
    /// ("after_&lt;mission type&gt;_&lt;time&gt;.txt"), and on demand with the console command coop_dump [name].
    /// </summary>
    internal static class CoopStateDump
    {
        internal static string DumpFolder => Path.Combine(CoopMissionTransfer.CoopFolder, "dumps");

        [HarmonyPatch(typeof(GeoMission), nameof(GeoMission.Complete))]
        internal static class GeoMission_Complete_patch
        {
            public static void Postfix(GeoMission __instance)
            {
                try
                {
                    string name = $"after_{__instance?.MissionDef?.name ?? "mission"}_{DateTime.Now:yyyyMMdd_HHmmss}";
                    string path = Write(__instance?.Site?.GeoLevel, name);
                    TFTVLogger.Always($"[Coop] state dump written to {path}");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        public static class Commands
        {
            [ConsoleCommand(Command = "coop_dump", Description = "Usage: coop_dump [name]. Writes the campaign state to coop\\dumps\\<name>.txt for comparing with a file diff.")]
            public static void CoopDump(IConsole console, params string[] args)
            {
                try
                {
                    GeoLevelController level = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
                    if (level == null)
                    {
                        console.WriteLine("{0}", "coop_dump must be run on the geoscape.");
                        return;
                    }
                    string name = args.Length > 0 ? args[0] : $"dump_{DateTime.Now:yyyyMMdd_HHmmss}";
                    string path = Write(level, name);
                    console.WriteLine("{0}", $"State written to {path}");
                }
                catch (Exception e)
                {
                    console.WriteLine("{0}", $"coop_dump failed: {e.Message}");
                    TFTVLogger.Error(e);
                }
            }
        }

        internal static string Write(GeoLevelController level, string name)
        {
            if (level == null)
            {
                throw new InvalidOperationException("no geoscape level");
            }

            foreach (char c in Path.GetInvalidFileNameChars())
            {
                name = name.Replace(c, '_');
            }

            Directory.CreateDirectory(DumpFolder);
            string path = Path.Combine(DumpFolder, name + ".txt");

            StringBuilder sb = new StringBuilder();
            sb.AppendLine($"# coop state dump '{name}' written {DateTime.Now:yyyy-MM-dd HH:mm:ss}");

            Section(sb, "time", () => Line(sb, $"geoscape time {level.Timing.Now.DateTime:yyyy-MM-dd HH:mm}"));
            Section(sb, "phoenix", () => DumpPhoenix(sb, level));
            Section(sb, "characters", () => DumpCharacters(sb, level));
            Section(sb, "storage", () => DumpStorage(sb, level));
            Section(sb, "research", () => DumpResearch(sb, level));
            Section(sb, "diplomacy", () => DumpDiplomacy(sb, level));
            Section(sb, "missions", () => DumpMissions(sb, level));
            Section(sb, "event variables", () => DumpEventVariables(sb, level));
            Section(sb, "statistics", () => DumpStatistics(sb));
            Section(sb, "tftv", () => DumpTftv(sb));

            File.WriteAllText(path, sb.ToString());
            return path;
        }

        private static void Section(StringBuilder sb, string title, Action body)
        {
            sb.AppendLine();
            sb.AppendLine($"== {title}");
            try
            {
                body();
            }
            catch (Exception e)
            {
                sb.AppendLine($"!! section failed: {e.GetType().Name}: {e.Message}");
            }
        }

        private static void Line(StringBuilder sb, string text) => sb.AppendLine(text);

        private static string N(float f) => f.ToString("0.##", CultureInfo.InvariantCulture);

        private static string Stat(StatusStat s) => s == null ? "-" : $"{N(s)}/{N(s.Max.EndValue)}";

        private static void DumpPhoenix(StringBuilder sb, GeoLevelController level)
        {
            GeoPhoenixFaction px = level.PhoenixFaction;
            Line(sb, $"skillpoints {px.Skillpoints}");
            foreach (ResourceType type in Enum.GetValues(typeof(ResourceType)).Cast<ResourceType>().OrderBy(t => t.ToString()))
            {
                try
                {
                    Line(sb, $"resource {type} {N(px.Wallet[type].Value)}");
                }
                catch (KeyNotFoundException)
                {
                }
            }
            Line(sb, $"alien evolution progress {AccessTools.Field(typeof(GeoAlienFaction), "_evolutionProgress")?.GetValue(level.AlienFaction)}");
        }

        private static void DumpCharacters(StringBuilder sb, GeoLevelController level)
        {
            foreach (GeoCharacter c in level.PhoenixFaction.Characters.OrderBy(c => (int)c.Id))
            {
                Line(sb, $"[{(int)c.Id}] {c.DisplayName}");
                Line(sb, $"  template {c.TemplateDef?.name}  alive {c.IsAlive}  classes {string.Join(",", c.ClassTags.Select(t => t.name).OrderBy(n => n))}");
                Line(sb, $"  level {c.LevelProgression?.Level}  xp {c.LevelProgression?.Experience}  skillpoints {c.Progression?.SkillPoints}");
                Line(sb, $"  health {Stat(c.Health)}  stamina {Stat(c.Fatigue?.Stamina)}");
                if (c.CharacterStats != null)
                {
                    Line(sb, $"  endurance {Stat(c.CharacterStats.Endurance)}  willpower {Stat(c.CharacterStats.Willpower)}  speed {Stat(c.CharacterStats.Speed)}  corruption {N(c.CharacterStats.Corruption)}");
                }
                Line(sb, $"  abilities {string.Join(", ", (c.Progression?.Abilities ?? new List<PhoenixPoint.Tactical.Entities.Abilities.TacticalAbilityDef>()).Select(a => a.name).OrderBy(n => n))}");
                Line(sb, $"  armour {Items(c.ArmourItems)}");
                Line(sb, $"  equipment {Items(c.EquipmentItems)}");
                Line(sb, $"  inventory {Items(c.InventoryItems)}");
                Line(sb, $"  tags {string.Join(", ", c.GameTags.Select(t => t.name).OrderBy(n => n))}");
            }
        }

        private static string Items(IEnumerable<GeoItem> items)
        {
            return string.Join(", ", (items ?? Enumerable.Empty<GeoItem>())
                .Select(i => $"{i.ItemDef?.name}x{i.CommonItemData?.Count}({i.CommonItemData?.CurrentCharges})")
                .OrderBy(s => s));
        }

        private static void DumpStorage(StringBuilder sb, GeoLevelController level)
        {
            foreach (KeyValuePair<string, int> item in level.PhoenixFaction.ItemStorage.Items
                .Select(kv => new KeyValuePair<string, int>(kv.Key.name, kv.Value.CommonItemData?.Count ?? 0))
                .OrderBy(kv => kv.Key))
            {
                Line(sb, $"{item.Key} {item.Value}");
            }
        }

        private static void DumpResearch(StringBuilder sb, GeoLevelController level)
        {
            foreach (string id in level.PhoenixFaction.Research.Completed.Select(r => r.ResearchID).OrderBy(id => id))
            {
                Line(sb, $"done {id}");
            }
        }

        private static void DumpDiplomacy(StringBuilder sb, GeoLevelController level)
        {
            foreach (GeoFaction faction in level.Factions.OrderBy(f => f.PPFactionDef?.name))
            {
                if (faction.Diplomacy == null)
                {
                    continue;
                }
                foreach (string relation in faction.Diplomacy.Relations.Select(r => $"{faction.PPFactionDef?.name} -> {r.WithParty}: {r.Diplomacy}").OrderBy(s => s))
                {
                    Line(sb, relation);
                }
            }
        }

        private static void DumpMissions(StringBuilder sb, GeoLevelController level)
        {
            foreach (GeoSite s in level.Map.AllSites.OrderBy(s => s.SiteId))
            {
                if (s.ActiveMission == null && s.State != GeoSiteState.Destroyed)
                {
                    continue;
                }
                Line(sb, $"site {s.SiteId} {s.Type} state {s.State} owner {s.Owner?.PPFactionDef?.name} mission {s.ActiveMission?.MissionDef?.name ?? "-"} completed {s.ActiveMission?.IsCompleted}");
            }
        }

        private static void DumpEventVariables(StringBuilder sb, GeoLevelController level)
        {
            GeoscapeEventSystem events = level.EventSystem;
            if (AccessTools.Field(typeof(GeoscapeEventSystem), "_customVariables")?.GetValue(events) is Dictionary<string, int> vars)
            {
                foreach (KeyValuePair<string, int> v in vars.OrderBy(v => v.Key))
                {
                    Line(sb, $"{v.Key} = {v.Value}");
                }
            }
        }

        private static void DumpStatistics(StringBuilder sb)
        {
            PhoenixStatistics stats = GameUtl.GameComponent<PhoenixStatisticsManager>()?.CurrentGameStats;
            if (stats == null)
            {
                return;
            }
            Line(sb, $"GameWon {stats.GameWon}");
            foreach (MissionStat m in stats.Missions.Values.OrderBy(m => m.MissionDef?.name))
            {
                Line(sb, $"mission {m.MissionDef?.name} total {m.Total}");
            }
            foreach (System.Reflection.FieldInfo f in typeof(GeoscapeStats).GetFields().Where(f => f.FieldType == typeof(int)).OrderBy(f => f.Name))
            {
                Line(sb, $"geoscape {f.Name} {f.GetValue(stats.GeoscapeStats)}");
            }
            foreach (FactionStats faction in stats.GeoscapeStats.FactionStatsList.OrderBy(f => f.FactionDef?.name))
            {
                Line(sb, $"faction {faction.FactionDef?.name} havens {faction.SurvivingHavens}/{faction.DestroyedHavens} population {faction.SurvivingPopulation} relations {faction.RelationsWithPhoenix} " +
                    $"kills {string.Join(", ", faction.KilledByPhoenix.OrderBy(k => k.Class?.name).Select(k => $"{k.Class?.name}x{k.KillCount}"))}");
            }
            foreach (GroundVehicleStat v in stats.GeoscapeStats.GroundVehicles.OrderBy(v => (int)v.GeoUnitId))
            {
                Line(sb, $"vehicle {(int)v.GeoUnitId} {v.Class?.name} dead {v.DeathDetails != null}");
            }
            foreach (KeyValuePair<GeoTacUnitId, SoldierStats> kv in stats.LivingSoldiers.Select(kv => kv).Concat(stats.DeadSoldiers).OrderBy(kv => (int)kv.Key))
            {
                SoldierStats s = kv.Value;
                string state = stats.DeadSoldiers.ContainsKey(kv.Key) ? (stats.LivingSoldiers.ContainsKey(kv.Key) ? "LIVING+DEAD" : "dead") : "living";
                Line(sb, $"soldier {(int)kv.Key} {s.Name} {state} level {s.Level} xp {s.CurrentXP} missions {s.MissionsParticipated} wounded {s.TimedWounded} " +
                    $"kills {s.EnemiesKilled.Sum(k => k.KillCount)} abilities {s.AbilitiesUsed.Count} items {s.ItemsUsed.Count} " +
                    $"classes {string.Join("/", s.ClassesSpecialized.Select(c => c?.name))} death {(s.DeathCause != null ? "yes" : "no")}");
            }
        }

        private static void DumpTftv(StringBuilder sb)
        {
            Line(sb, $"DeadSoldiersDelirium {Dict(TFTVRevenant.DeadSoldiersDelirium)}");
            Line(sb, $"revenantID {TFTVRevenant.revenantID}  revenantSpawned {TFTVRevenant.revenantSpawned}");
            Line(sb, $"RevenantPoints {TFTVRevenant.TFTVRevenantResearch.RevenantPoints}  RevenantCaptured {TFTVRevenant.TFTVRevenantResearch.RevenantCaptured}");
            Line(sb, $"ProjectOsirisStats {string.Join(", ", (TFTVRevenant.TFTVRevenantResearch.ProjectOsirisStats ?? new Dictionary<int, int[]>()).OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:[{string.Join(",", kv.Value)}]"))}");
            Line(sb, $"ProjectOsiris {TFTVRevenant.TFTVRevenantResearch.ProjectOsiris}  IdProjectOsirisCandidate {(int)TFTVProjectOsiris.IdProjectOsirisCandidate}");
            Line(sb, $"SlugOGStrength {Dict(TFTVRevenant.TFTVRevenantResearch.SlugOGStrength)}");
            Line(sb, $"PendingDeathSkillPointRefunds {Dict(TFTVExperienceDistribution.PendingDeathSkillPointRefunds)}");
            Line(sb, $"charactersWithDisabledBodyParts {string.Join(", ", (TFTVStamina.charactersWithDisabledBodyParts ?? new Dictionary<int, List<string>>()).OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:[{string.Join(",", kv.Value.OrderBy(x => x))}]"))}");
        }

        private static string Dict(Dictionary<int, int> d)
        {
            return d == null ? "-" : string.Join(", ", d.OrderBy(kv => kv.Key).Select(kv => $"{kv.Key}:{kv.Value}"));
        }
    }
}
