using Base.Core;
using Base.Defs;
using Base.Serialization;
using Base.Serialization.General;
using Base.Utils;
using Base.Utils.GameConsole;
using HarmonyLib;
using Newtonsoft.Json;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
using PhoenixPoint.Common.Game;
using PhoenixPoint.Common.Levels.Params;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Geoscape.View.ViewStates;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// Stage 1 prototype for parallel missions ("fork and rebase"), see docs/stage1-mission-results.md.
    ///
    /// Export (any PC): when a battle ends, the TacticalGameResult is written with the game's own serializer to
    /// &lt;persistentDataPath&gt;\coop\result_&lt;time&gt;_&lt;mission type&gt;.zsav, plus a .json sidecar.
    ///
    /// Import (host, on the geoscape): console command coop_import [file] [siteId] finds the matching active
    /// mission, gives it the squad from the result, and runs the same steps vanilla runs when it returns from a
    /// battle: SetStatistics, autosave, GeoMission.Complete, results screen.
    ///
    /// Not handled yet: the TFTV state that crosses outside the result (revenants, Project Osiris, broken limbs,
    /// launch-time values); see the doc.
    /// </summary>
    internal static class CoopMissionTransfer
    {
        private const string SectionContents = "Contents";
        private const string SectionRuntimeDefs = "RuntimeDefs";
        private const string ResultPrefix = "result_";
        private const string ImportedSuffix = ".imported";

        private static string _lastMissionTypeName;

        internal static string CoopFolder => Path.Combine(Application.persistentDataPath, "coop");

        internal class ResultSidecar
        {
            public string MissionType;
            public string MissionId;
            public int EndedAtTurn;
            public string PhoenixState;
            public List<int> PhoenixUnitIds = new List<int>();
            public string ExportedAtUtc;
            // Set when the battle was played from a delegation ticket (CoopDelegation).
            public string TicketId;
            // Shared statistics counters at the start of the battle (CoopStatsMerge), so the host can add the battle's change.
            public Dictionary<string, int> StatsBase;

            // TFTV state that reaches the geoscape outside TacMissionResult (see docs/stage1-mission-results.md).
            // TFTVStamina.charactersWithDisabledBodyParts for this squad: broken limbs -> stamina 0 on the geoscape.
            public Dictionary<int, List<string>> DisabledBodyParts = new Dictionary<int, List<string>>();
            // TFTVRevenant.DeadSoldiersDelirium for soldiers who died in this battle.
            public Dictionary<int, int> DeadSoldiersDelirium = new Dictionary<int, int>();
            // TFTVRevenantResearch.ProjectOsirisStats for soldiers who died in this battle (only recorded once Project Osiris is researched).
            public Dictionary<int, int[]> ProjectOsirisStats = new Dictionary<int, int[]>();
            // TFTVRevenantResearch.SlugOGStrength for this squad (original strength of soldiers with Slug mutations; read by Osiris).
            public Dictionary<int, int> SlugOGStrength = new Dictionary<int, int>();
        }

        /// <summary>Full path of the result written by the most recent export in this session.</summary>
        internal static string LastExportPath { get; private set; }

        /// <summary>Called from TFTVTactical.OnTacticalEnd, while the tactical level still exists.</summary>
        internal static void RecordTacticalEnd(TacticalLevelController controller)
        {
            try
            {
                _lastMissionTypeName = controller?.TacMission?.MissionData?.MissionType?.name;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        // ---------------------------------------------------------------- export

        [HarmonyPatch(typeof(PhoenixGame), "ProcessTacticalGameResult")]
        internal static class PhoenixGame_ProcessTacticalGameResult_patch
        {
            public static void Postfix(TacticalGameResult tacGameResult, ref IEnumerator<NextUpdate> __result)
            {
                try
                {
                    if (tacGameResult?.Result == null || tacGameResult.IsTutorial)
                    {
                        return;
                    }

                    __result = ExportThen(tacGameResult, _lastMissionTypeName, __result);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        private static IEnumerator<NextUpdate> ExportThen(TacticalGameResult tacGameResult, string missionTypeName, IEnumerator<NextUpdate> original)
        {
            yield return Timing.Current.Call(ExportCrt(tacGameResult, missionTypeName), (IUpdateable u, Exception e) =>
            {
                // never let a failed export break the return to the geoscape
                TFTVLogger.Always("[Coop] export failed");
                TFTVLogger.Error(e);
                return UpdateableExceptionAction.CatchAndStop;
            });
            yield return Timing.Current.Call(original);
        }

        private static IEnumerator<NextUpdate> ExportCrt(TacticalGameResult tacGameResult, string missionTypeName)
        {
            // a delegated mission's battle goes to the outbox, for the campaign holder
            string folder = CoopDelegation.PlayingTicketId != null ? CoopDelegation.OutboxResults : CoopFolder;
            Directory.CreateDirectory(folder);

            string safeType = string.IsNullOrEmpty(missionTypeName) ? "unknown" : missionTypeName;
            string baseName = $"{ResultPrefix}{DateTime.UtcNow:yyyyMMdd_HHmmss}_{safeType}";
            string resultPath = Path.Combine(folder, baseName + SerializationComponent.DefaultExtension);
            string tempPath = resultPath + ".tmp";

            SerializationComponent serialization = GameUtl.GameComponent<PhoenixGame>().SaveManager.Serializer;
            DefRepository repo = GameUtl.GameComponent<DefRepository>();

            // Same layout as SerializationComponent.WriteSavegame: contents, then the runtime defs they referenced.
            HashSet<BaseDef> runtimeDefs = new HashSet<BaseDef>();
            BaseDef.GuidSerializedDelegate onDefWritten = def =>
            {
                if (repo.IsRuntimeDef(def))
                {
                    runtimeDefs.Add(def);
                }
            };

            List<IWriteSection> sections = new List<IWriteSection>
            {
                new FunctorWriteSection(() => SectionContents, () =>
                {
                    BaseDef.OnGuidSerialized += onDefWritten;
                    return new object[] { tacGameResult };
                }, () => BaseDef.OnGuidSerialized -= onDefWritten),
                new FunctorWriteSection(() => SectionRuntimeDefs, () =>
                {
                    BaseDef.SerializeDefContents = true;
                    return runtimeDefs.Cast<object>().ToList();
                }, () => BaseDef.SerializeDefContents = false)
            };

            ByRef<bool> success = new ByRef<bool>(false);
            using (FileStream stream = File.Create(tempPath))
            {
                yield return Timing.Current.Call(serialization.Serializer.Write(sections, SerializationComponent.DefaultExtension, stream, false, success, new TimeSlice(serialization.SerializeTimeSlice)));
            }

            if (!success.Value)
            {
                TFTVLogger.Always($"[Coop] export: serializer reported failure, {tempPath} left for inspection");
                yield break;
            }

            if (File.Exists(resultPath))
            {
                File.Delete(resultPath);
            }
            File.Move(tempPath, resultPath);

            FactionResult phoenix = tacGameResult.Result.FactionResults.FirstOrDefault(f => f.FactionDef == tacGameResult.LocalPlayerFaction);
            ResultSidecar sidecar = new ResultSidecar
            {
                MissionType = missionTypeName,
                TicketId = CoopDelegation.PlayingTicketId,
                StatsBase = CoopStatsMerge.StatsBase,
                MissionId = tacGameResult.Result.MissionId.ToString(),
                EndedAtTurn = tacGameResult.Result.EndedAtTurn,
                PhoenixState = phoenix?.State.ToString(),
                ExportedAtUtc = DateTime.UtcNow.ToString("o")
            };
            if (phoenix != null)
            {
                sidecar.PhoenixUnitIds = phoenix.GetUnitResultsData<TacActorUnitResult>().Select(u => (int)u.GeoUnitId).Where(id => id > 0).ToList();

                HashSet<int> squad = new HashSet<int>(sidecar.PhoenixUnitIds);
                foreach (KeyValuePair<int, List<string>> kv in TFTVStamina.charactersWithDisabledBodyParts ?? new Dictionary<int, List<string>>())
                {
                    if (squad.Contains(kv.Key))
                    {
                        sidecar.DisabledBodyParts[kv.Key] = kv.Value.ToList();
                    }
                }

                HashSet<int> dead = new HashSet<int>(phoenix.GetUnitResultsData<TacActorUnitResult>().Where(u => !u.IsAlive).Select(u => (int)u.GeoUnitId));
                foreach (KeyValuePair<int, int> kv in TFTVRevenant.DeadSoldiersDelirium ?? new Dictionary<int, int>())
                {
                    if (dead.Contains(kv.Key))
                    {
                        sidecar.DeadSoldiersDelirium[kv.Key] = kv.Value;
                    }
                }
                foreach (KeyValuePair<int, int[]> kv in TFTVRevenant.TFTVRevenantResearch.ProjectOsirisStats ?? new Dictionary<int, int[]>())
                {
                    if (dead.Contains(kv.Key))
                    {
                        sidecar.ProjectOsirisStats[kv.Key] = kv.Value.ToArray();
                    }
                }
                foreach (KeyValuePair<int, int> kv in TFTVRevenant.TFTVRevenantResearch.SlugOGStrength ?? new Dictionary<int, int>())
                {
                    if (squad.Contains(kv.Key))
                    {
                        sidecar.SlugOGStrength[kv.Key] = kv.Value;
                    }
                }
            }
            File.WriteAllText(Path.Combine(folder, baseName + ".json"), JsonConvert.SerializeObject(sidecar, Formatting.Indented));

            LastExportPath = resultPath;
            CoopStatsMerge.OnBattleExported();
            TFTVLogger.Always($"[Coop] exported {missionTypeName} ({sidecar.PhoenixState}, turn {sidecar.EndedAtTurn}, {runtimeDefs.Count} runtime defs, " +
                $"{sidecar.DisabledBodyParts.Count} with broken limbs, {sidecar.DeadSoldiersDelirium.Count} dead with Delirium, " +
                $"{sidecar.ProjectOsirisStats.Count} Osiris candidates, battle-start statistics {(sidecar.StatsBase != null ? "yes" : "MISSING")}) to {resultPath}");
        }

        // ---------------------------------------------------------------- import

        private static IEnumerator<NextUpdate> ReadResultCrt(string path, ByRef<TacticalGameResult> result)
        {
            SerializationComponent serialization = GameUtl.GameComponent<PhoenixGame>().SaveManager.Serializer;
            TimeSlice slice = new TimeSlice(serialization.SerializeTimeSlice);
            ByRef<IEnumerable<object>> contents = new ByRef<IEnumerable<object>>();
            ByRef<bool> success = new ByRef<bool>(false);

            Serializer.ProcessSectionsDelegate process = (sections, ok) => ReadSectionsCrt(sections, ok, contents, slice);

            using (FileStream stream = File.OpenRead(path))
            {
                yield return Timing.Current.Call(serialization.Serializer.Read(Path.GetExtension(path), stream, false, process, success));
            }

            result.Value = contents.Value?.OfType<TacticalGameResult>().FirstOrDefault();
        }

        private static IEnumerator<NextUpdate> ReadSectionsCrt(IEnumerable<IReadSection> sections, ByRef<bool> success, ByRef<IEnumerable<object>> contents, TimeSlice slice)
        {
            success.Value = false;
            List<IReadSection> list = sections.ToList();

            // runtime defs first, so the contents can resolve references to them
            IReadSection defsSection = list.FirstOrDefault(s => s.GetName() == SectionRuntimeDefs);
            if (defsSection != null)
            {
                ByRef<IEnumerable<object>> defs = new ByRef<IEnumerable<object>>();
                yield return Timing.Current.Call(defsSection.ReadObjects(defs, slice));
            }

            IReadSection contentsSection = list.FirstOrDefault(s => s.GetName() == SectionContents);
            if (contentsSection != null)
            {
                yield return Timing.Current.Call(contentsSection.ReadObjects(contents, slice));
            }

            success.Value = contents.Value != null;
        }

        internal static bool LastImportSucceeded { get; private set; }

        internal static IEnumerator<NextUpdate> ImportCrt(string path, int siteId, bool keepFiles = false)
        {
            LastImportSucceeded = false;
            GeoLevelController level = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
            if (level == null)
            {
                Report("coop_import must be run on the geoscape.");
                yield break;
            }

            ResultSidecar sidecar = null;
            string sidecarPath = Path.ChangeExtension(path, ".json");
            if (File.Exists(sidecarPath))
            {
                sidecar = JsonConvert.DeserializeObject<ResultSidecar>(File.ReadAllText(sidecarPath));
            }

            ByRef<TacticalGameResult> read = new ByRef<TacticalGameResult>();
            yield return Timing.Current.Call(ReadResultCrt(path, read));
            TacticalGameResult tacGameResult = read.Value;
            if (tacGameResult?.Result == null)
            {
                Report($"could not read a battle result from {path}");
                yield break;
            }
            TacMissionResult result = tacGameResult.Result;

            // A delegated mission: the ticket names its site.
            CoopDelegation.Record delegation = CoopDelegation.FindByTicket(sidecar?.TicketId);
            if (delegation != null)
            {
                siteId = delegation.SiteId;
                Report($"result is for ticket {delegation.TicketId}: {delegation.MissionDef} at site {delegation.SiteId}");
            }
            else if (sidecar?.TicketId != null)
            {
                // already applied, taken back with coop_undelegate, or from another campaign
                Report($"result is for ticket {sidecar.TicketId}, which is not an open delegation in this campaign; not applied");
                yield break;
            }

            // The mission ID is new on every launch, so match by mission type (and site ID if given).
            List<GeoMission> candidates = level.Map.AllSites
                .Where(s => s.ActiveMission != null && !s.ActiveMission.IsCompleted)
                .Where(s => siteId < 0 || s.SiteId == siteId)
                .Where(s => sidecar?.MissionType == null || s.ActiveMission.MissionDef?.name == sidecar.MissionType)
                .Select(s => s.ActiveMission)
                .ToList();

            if (candidates.Count != 1)
            {
                Report($"found {candidates.Count} active missions of type {sidecar?.MissionType ?? "<any>"}" +
                    (siteId >= 0 ? $" at site {siteId}" : "") +
                    (candidates.Count > 1 ? "; give a site ID: " + string.Join(", ", candidates.Select(m => $"{m.Site.SiteId} {m.MissionDef?.name}")) : "") +
                    ". Load the save from before the mission was launched.");
                if (candidates.Count == 0)
                {
                    List<GeoSite> active = level.Map.AllSites.Where(s => s.ActiveMission != null && !s.ActiveMission.IsCompleted).ToList();
                    Report($"active missions on this geoscape ({active.Count}): " +
                        string.Join(", ", active.Select(s => $"{s.SiteId} {s.ActiveMission.MissionDef?.name}")));
                }
                yield break;
            }
            GeoMission mission = candidates[0];

            // Complete() uses the squad that Launch() would have stored. Rebuild it from the units in the result.
            FactionResult phoenixResult = result.GetResultByFacionDef(level.PhoenixFaction.FactionDef.PPFactionDef);
            if (phoenixResult == null)
            {
                Report("the result has no Phoenix faction result");
                yield break;
            }

            List<GeoCharacter> units = new List<GeoCharacter>();
            List<int> missing = new List<int>();
            foreach (TacActorUnitResult unit in phoenixResult.GetUnitResultsData<TacActorUnitResult>())
            {
                if ((int)unit.GeoUnitId <= 0)
                {
                    continue;
                }
                if (level.GetTacUnitById(unit.GeoUnitId) is GeoCharacter character)
                {
                    units.Add(character);
                }
                else
                {
                    missing.Add((int)unit.GeoUnitId);
                }
            }

            if (missing.Count > 0)
            {
                Report($"{missing.Count} squad unit(s) from the result are not in this campaign (ids {string.Join(", ", missing)}); not importing");
                yield break;
            }

            // A mission this campaign launched itself (a delegated mission) still holds its squad; one imported into a save
            // from before the launch does not, and needs the launch's statistics bookkeeping too.
            bool launchedHere = AccessTools.Field(typeof(GeoMission), "_squad").GetValue(mission) != null;
            AccessTools.Field(typeof(GeoMission), "_squad").SetValue(mission, new GeoSquad(units));

            // TFTV state that vanilla has in memory before Complete: Delirium of the soldiers who died in the battle.
            if (sidecar?.DeadSoldiersDelirium != null)
            {
                foreach (KeyValuePair<int, int> kv in sidecar.DeadSoldiersDelirium)
                {
                    TFTVRevenant.DeadSoldiersDelirium[kv.Key] = kv.Value;
                }
            }
            // Project Osiris candidates must be known before Complete: TFTV's death refund (ActorKilledInGeoscape) defers
            // the skill-point refund for them.
            if (sidecar?.ProjectOsirisStats != null)
            {
                foreach (KeyValuePair<int, int[]> kv in sidecar.ProjectOsirisStats)
                {
                    TFTVRevenant.TFTVRevenantResearch.ProjectOsirisStats[kv.Key] = kv.Value;
                }
            }
            if (sidecar?.SlugOGStrength != null)
            {
                foreach (KeyValuePair<int, int> kv in sidecar.SlugOGStrength)
                {
                    TFTVRevenant.TFTVRevenantResearch.SlugOGStrength[kv.Key] = kv.Value;
                }
            }

            // Vanilla order on return from a battle (GeoLevelController level start): statistics, autosave, Complete.
            // Vanilla replaces the statistics with the battle's copy; this campaign may have moved on or taken other
            // results since the launch, so merge the battle's changes instead (CoopStatsMerge).
            PhoenixStatisticsManager stats = GameUtl.GameComponent<PhoenixStatisticsManager>();
            if (!launchedHere)
            {
                CoopStatsMerge.ApplyLaunchBookkeeping(stats, mission);
            }
            string merged = CoopStatsMerge.Merge(stats.CurrentGameStats, result.Statistics, sidecar?.StatsBase, new HashSet<int>(units.Select(u => (int)u.Id)));
            TFTVLogger.Always($"[Coop] statistics: {merged}{(launchedHere ? "" : " (launch bookkeeping applied)")}");
            stats.RecalculateAlienBases(level.AlienFaction);

            PhoenixGame game = GameUtl.GameComponent<PhoenixGame>();
            yield return Timing.Current.Call(game.SaveManager.AutosaveGame());

            TFTVLogger.Always($"[Coop] importing {Path.GetFileName(path)} into {mission.MissionDef?.name} at site {mission.Site.SiteId} with {units.Count} units");
            mission.Complete(result);

            // TFTV work that vanilla runs in OnGeoscapeStart, after Complete, on state from the battle: broken limbs
            // (TFTVStamina.CheckBrokenLimbs zeroes the limb and stamina, then clears the list).
            if (sidecar?.DisabledBodyParts != null && sidecar.DisabledBodyParts.Count > 0)
            {
                foreach (KeyValuePair<int, List<string>> kv in sidecar.DisabledBodyParts)
                {
                    if (!TFTVStamina.charactersWithDisabledBodyParts.TryGetValue(kv.Key, out List<string> parts))
                    {
                        TFTVStamina.charactersWithDisabledBodyParts[kv.Key] = parts = new List<string>();
                    }
                    parts.AddRange(kv.Value.Where(p => !parts.Contains(p)));
                }
                TFTVStamina.CheckBrokenLimbs(level.PhoenixFaction.Soldiers.ToList(), level);
            }
            // The rest of TFTVGeoscape.OnGeoscapeStart's battle follow-up, in the same order.
            TFTVRevenant.TFTVRevenantResearch.CheckRevenantResearchRequirements(level);
            TFTVProjectOsiris.RunProjectOsiris(level);

            if (delegation != null)
            {
                CoopDelegation.Completed(delegation);
            }
            LastImportSucceeded = true;

            level.View.ResetViewState(new UIStateInitial.Params
            {
                LastMission = mission,
                CompletedMissionResult = result
            });

            if (!keepFiles)
            {
                File.Move(path, path + ImportedSuffix);
                if (File.Exists(sidecarPath))
                {
                    File.Move(sidecarPath, sidecarPath + ImportedSuffix);
                }
            }

            Report($"imported {Path.GetFileName(path)}");
        }

        // The console that started the current import, so its messages show where the player typed the command.
        private static IConsole _console;

        internal static void Report(string message)
        {
            TFTVLogger.Always($"[Coop] {message}");
            Debug.Log($"[Coop] {message}");
            try
            {
                _console?.WriteLine("{0}", $"[Coop] {message}");
            }
            catch (Exception)
            {
                // console closed or gone; the log has it
            }
        }

        /// <summary>
        /// Newest result whose mission type is active on this geoscape; if none matches, the newest result.
        /// </summary>
        private static string NewestResultFile()
        {
            if (!Directory.Exists(CoopFolder))
            {
                return null;
            }
            List<FileInfo> files = new DirectoryInfo(CoopFolder)
                .GetFiles(ResultPrefix + "*" + SerializationComponent.DefaultExtension)
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList();

            GeoLevelController level = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
            if (level != null)
            {
                HashSet<string> activeTypes = new HashSet<string>(level.Map.AllSites
                    .Where(s => s.ActiveMission != null && !s.ActiveMission.IsCompleted && s.ActiveMission.MissionDef != null)
                    .Select(s => s.ActiveMission.MissionDef.name));

                foreach (FileInfo f in files)
                {
                    string sidecarPath = Path.ChangeExtension(f.FullName, ".json");
                    if (!File.Exists(sidecarPath))
                    {
                        continue;
                    }
                    ResultSidecar sidecar = JsonConvert.DeserializeObject<ResultSidecar>(File.ReadAllText(sidecarPath));
                    if (sidecar?.MissionType != null && activeTypes.Contains(sidecar.MissionType))
                    {
                        return f.FullName;
                    }
                }
            }

            return files.FirstOrDefault()?.FullName;
        }

        public static class Commands
        {
            [ConsoleCommand(Command = "coop_import", Description = "Usage: coop_import [file|latest] [siteId]. Applies an exported battle result to the matching mission on this geoscape.")]
            public static void CoopImport(IConsole console, params string[] args)
            {
                try
                {
                    string file = args.Length > 0 ? args[0] : "latest";
                    int siteId = args.Length > 1 && int.TryParse(args[1], out int parsed) ? parsed : -1;

                    string path = file == "latest" ? NewestResultFile() : (Path.IsPathRooted(file) ? file : Path.Combine(CoopFolder, file));
                    if (path == null || !File.Exists(path))
                    {
                        console.WriteLine("{0}", $"No result file found ({file}) in {CoopFolder}");
                        return;
                    }

                    console.WriteLine("{0}", $"Importing {path}");
                    _console = console;
                    GameUtl.GameComponent<PhoenixGame>().Timing.Start(ImportCrt(path, siteId), (IUpdateable u, Exception e) =>
                    {
                        Report($"import failed: {e.GetType().Name}: {e.Message} (details in TFTV.log)");
                        TFTVLogger.Error(e);
                        return UpdateableExceptionAction.CatchAndStop;
                    });
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            [ConsoleCommand(Command = "coop_missions", Description = "Lists the missions currently on the geoscape map, with site IDs, that a result could be imported into.")]
            public static void CoopMissions(IConsole console)
            {
                try
                {
                    GeoLevelController level = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
                    if (level == null)
                    {
                        console.WriteLine("{0}", "coop_missions must be run on the geoscape.");
                        return;
                    }
                    List<GeoSite> sites = level.Map.AllSites.Where(s => s.ActiveMission != null && !s.ActiveMission.IsCompleted).ToList();
                    console.WriteLine("{0}", $"{sites.Count} active mission(s):");
                    foreach (GeoSite s in sites)
                    {
                        string revealed = s.GetVisible(level.ViewerFaction) ? "visible" : "hidden";
                        console.WriteLine("{0}", $"  site {s.SiteId}  {s.Type}  {s.ActiveMission.MissionDef?.name}  ({revealed}, {s.LocalizedSiteName})");
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            [ConsoleCommand(Command = "coop_list",Description = "Lists exported battle results waiting in the coop folder.")]
            public static void CoopList(IConsole console)
            {
                if (!Directory.Exists(CoopFolder))
                {
                    console.WriteLine("{0}", $"No coop folder yet ({CoopFolder})");
                    return;
                }
                foreach (FileInfo f in new DirectoryInfo(CoopFolder).GetFiles(ResultPrefix + "*" + SerializationComponent.DefaultExtension).OrderBy(f => f.LastWriteTimeUtc))
                {
                    console.WriteLine("{0}", $"{f.Name}  {f.Length / 1024} KB");
                }
            }
        }
    }
}
