using Base.Core;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Tactical.Levels;
using System.Collections.Generic;
using System.Linq;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// Change-based merge of the campaign statistics a battle result carries.
    ///
    /// Vanilla, on return from a battle, replaces the whole PhoenixStatistics with the copy the battle ended with
    /// (PhoenixStatisticsManager.SetStatistics). That copy started at launch, so applying several delegated results
    /// that way keeps only the last one. Instead the host keeps its own statistics and takes from the battle:
    /// - the squad's own entries (SoldierStats, living -> dead moves, ground vehicle deaths): the squad is the
    ///   battle's alone, so its values replace the host's;
    /// - the shared counters the battle adds to (shots, explosives, healings, kills per faction and class): the host
    ///   adds the battle's change, i.e. the value at the end of the battle minus the value at its start.
    /// The start values are captured when the battle starts (StatsBase) and saved with tactical saves, so a battle
    /// that is saved and resumed still has them.
    ///
    /// What the battle changes in the statistics comes from PhoenixStatisticsManager's tactical handlers
    /// (OnActorKilled, ActivateAbility, ActorWounded, OnGameOver). Launch-time changes (mission count, missions
    /// participated) are made on the geoscape when the mission is launched, see ApplyLaunchBookkeeping.
    /// </summary>
    internal static class CoopStatsMerge
    {
        /// <summary>Shared counters at the start of the current battle. Null outside a battle.</summary>
        internal static Dictionary<string, int> StatsBase;

        private static object _baseLevel;
        private static bool _baseFromSave;

        internal static Dictionary<string, int> Counters(PhoenixStatistics stats)
        {
            Dictionary<string, int> counters = new Dictionary<string, int>();
            if (stats?.GeoscapeStats == null)
            {
                return counters;
            }
            GeoscapeStats geo = stats.GeoscapeStats;
            counters["ShotsFired"] = geo.ShotsFired;
            counters["ExplosivesFired"] = geo.ExplosivesFired;
            counters["HealingsUsed"] = geo.HealingsUsed;
            foreach (FactionStats faction in geo.FactionStatsList.Where(f => f?.FactionDef != null))
            {
                foreach (EnemyKilledStat killed in faction.KilledByPhoenix.Where(k => k?.Class != null))
                {
                    counters[KillKey(faction.FactionDef.name, killed.Class.name)] = killed.KillCount;
                }
            }
            return counters;
        }

        private static string KillKey(string faction, string classTag) => $"kills|{faction}|{classTag}";

        // ------------------------------------------------------------ battle side: capture the start values

        /// <summary>Called from TFTVTactical.OnTacticalStart (may run twice per level).</summary>
        internal static void OnTacticalStart(TacticalLevelController controller)
        {
            if (controller == null || ReferenceEquals(_baseLevel, controller))
            {
                return;
            }
            _baseLevel = controller;
            if (_baseFromSave && StatsBase != null)
            {
                // a resumed battle: keep the start values saved with it
                _baseFromSave = false;
                return;
            }
            _baseFromSave = false;
            StatsBase = Counters(GameUtl.GameComponent<PhoenixStatisticsManager>()?.CurrentGameStats);
            TFTVLogger.Always($"[Coop] battle start statistics captured ({StatsBase.Count} counters)");
        }

        /// <summary>Called from TFTVTactical.ProcessTacticalInstanceData when a tactical save is loaded.</summary>
        internal static void OnTacticalSaveLoaded(Dictionary<string, int> saved)
        {
            StatsBase = saved;
            _baseFromSave = saved != null;
            _baseLevel = null;
        }

        /// <summary>Called once the battle's result has been exported.</summary>
        internal static void OnBattleExported()
        {
            StatsBase = null;
            _baseLevel = null;
            _baseFromSave = false;
        }

        // ------------------------------------------------------------ host side: merge

        /// <summary>
        /// The statistics changes vanilla makes when a mission is launched (GeoLevelController.LaunchTacticalGame:
        /// OnStartMission). Only for a mission this campaign did not launch itself, e.g. an import into a save from
        /// before the launch. Missions participated per soldier come with the squad's entries.
        /// </summary>
        internal static void ApplyLaunchBookkeeping(PhoenixStatisticsManager manager, PhoenixPoint.Geoscape.Entities.GeoMission mission)
        {
            manager.OnStartMission(mission);
        }

        /// <returns>A one-line summary of what was merged.</returns>
        internal static string Merge(PhoenixStatistics host, PhoenixStatistics battle, Dictionary<string, int> battleStart, ICollection<int> squad)
        {
            if (host == null || battle == null)
            {
                return "no statistics in the result";
            }

            // 1. the squad's own entries
            int living = 0, dead = 0;
            foreach (KeyValuePair<GeoTacUnitId, SoldierStats> kv in battle.DeadSoldiers.Where(kv => squad.Contains((int)kv.Key)))
            {
                host.LivingSoldiers.Remove(kv.Key);
                host.DeadSoldiers[kv.Key] = kv.Value.Clone();
                dead++;
            }
            foreach (KeyValuePair<GeoTacUnitId, SoldierStats> kv in battle.LivingSoldiers.Where(kv => squad.Contains((int)kv.Key)))
            {
                host.LivingSoldiers[kv.Key] = kv.Value.Clone();
                living++;
            }
            foreach (GroundVehicleStat vehicle in battle.GeoscapeStats.GroundVehicles.Where(v => squad.Contains((int)v.GeoUnitId)))
            {
                GroundVehicleStat hostVehicle = host.GeoscapeStats.GroundVehicles.FirstOrDefault(v => v.GeoUnitId == vehicle.GeoUnitId);
                if (hostVehicle != null)
                {
                    hostVehicle.DeathDetails = vehicle.DeathDetails; // the result is a fresh deserialized copy, nothing else holds it
                }
            }
            host.GameWon |= battle.GameWon;

            // 2. the shared counters: add the battle's change
            if (battleStart == null)
            {
                return $"squad statistics merged ({living} living, {dead} dead); shared counters NOT merged: the result has no battle-start values";
            }
            int changed = 0;
            GeoscapeStats geo = host.GeoscapeStats;
            geo.ShotsFired += Delta(battle.GeoscapeStats.ShotsFired, battleStart, "ShotsFired", ref changed);
            geo.ExplosivesFired += Delta(battle.GeoscapeStats.ExplosivesFired, battleStart, "ExplosivesFired", ref changed);
            geo.HealingsUsed += Delta(battle.GeoscapeStats.HealingsUsed, battleStart, "HealingsUsed", ref changed);
            foreach (FactionStats faction in battle.GeoscapeStats.FactionStatsList.Where(f => f?.FactionDef != null))
            {
                foreach (EnemyKilledStat killed in faction.KilledByPhoenix.Where(k => k?.Class != null))
                {
                    int delta = Delta(killed.KillCount, battleStart, KillKey(faction.FactionDef.name, killed.Class.name), ref changed);
                    if (delta != 0)
                    {
                        geo.GetStatsForFaction(faction.FactionDef).GetKilledStats(killed.Class).KillCount += delta;
                    }
                }
            }
            return $"squad statistics merged ({living} living, {dead} dead), {changed} shared counter(s) changed";
        }

        private static int Delta(int end, Dictionary<string, int> start, string key, ref int changed)
        {
            int delta = end - (start.TryGetValue(key, out int s) ? s : 0);
            if (delta != 0)
            {
                changed++;
            }
            return delta;
        }
    }
}
