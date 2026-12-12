using Base.Core;
using Base.Serialization;
using Base.Utils.GameConsole;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Game;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Entities.Research;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Tactical.Entities;
using PhoenixPoint.Tactical.Entities.Equipments;
using PhoenixPoint.Tactical.Levels;
using PhoenixPoint.Tactical.View;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using UnityEngine;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// coop_selftest [siteId]: runs the whole Stage 1 comparison with no input.
    ///
    /// 1. Geoscape: saves a fork point ("coop_fork_&lt;stamp&gt;"), then launches a site mission with the default squad.
    /// 2. Battle: breaks a limb on the first soldier, kills the second, wounds the third (through the game's own damage
    ///    code, so TFTV's tactical patches run), then wins. The battle result is exported as usual.
    /// 3. Back on the geoscape (vanilla return): dumps the state as V.
    /// 4. Loads the fork point, imports the exported result, dumps the state as I.
    /// 5. Writes coop\dumps\selftest_&lt;stamp&gt;_report.txt: what was scripted, and every line that differs between V and I.
    ///
    /// Only for missions that sit on their site before launch (scavenging sites, nests, ...): the fork point is a save
    /// made before launch.
    /// </summary>
    internal static class CoopSelfTest
    {
        private enum Phase { None, Launching, InBattle, BattleScripted, LoadingFork }

        private static Phase _phase = Phase.None;
        private static string _stamp;
        private static string _forkName;
        private static int _siteId = -1;
        private static string _resultPath;
        private static readonly List<string> _log = new List<string>();

        // Scenarios: TFTV state set up by code before the fork point, so both V and I start from it.
        private static bool _delirium;   // the soldier who dies has Delirium -> DeadSoldiersDelirium (revenant candidate)
        private static bool _osiris;     // Project Osiris researched -> the dead soldier's stats go to ProjectOsirisStats
        private const string OsirisResearchId = "PX_Project_Osiris_Research";

        // Geoscape unit IDs picked before launch: limb broken, killed, wounded.
        private static int _limbId, _killId, _woundId;

        private static void Log(string message)
        {
            _log.Add(message);
            TFTVLogger.Always($"[Coop selftest] {message}");
        }

        private static void Abort(string message)
        {
            Log("ABORTED: " + message);
            WriteReport(null, null);
            _phase = Phase.None;
        }

        // ------------------------------------------------------------ 1. geoscape: fork point + launch

        public static class Commands
        {
            [ConsoleCommand(Command = "coop_selftest", Description = "Usage: coop_selftest [basic|delirium|osiris|all] [siteId]. Default all. Sets up the scenario, saves a fork point, launches a site mission, scripts injuries, a death and a win, then compares vanilla return against coop_import. Report in coop\\dumps.")]
            public static void CoopSelfTestCommand(IConsole console, params string[] args)
            {
                try
                {
                    if (_phase != Phase.None)
                    {
                        console.WriteLine("{0}", $"A self-test is already running (phase {_phase}). Use coop_selftest_reset to clear it.");
                        return;
                    }
                    GeoLevelController level = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
                    if (level == null)
                    {
                        console.WriteLine("{0}", "coop_selftest must be run on the geoscape.");
                        return;
                    }

                    int siteId = -1;
                    List<string> words = new List<string>();
                    foreach (string arg in args)
                    {
                        if (int.TryParse(arg, out int parsed)) siteId = parsed;
                        else words.Add(arg.ToLowerInvariant());
                    }
                    bool all = words.Count == 0 || words.Contains("all");
                    _delirium = all || words.Contains("delirium");
                    _osiris = all || words.Contains("osiris");
                    if (words.Contains("basic"))
                    {
                        _delirium = _osiris = false;
                    }
                    GeoSite site = PickSite(level, siteId);
                    if (site == null)
                    {
                        console.WriteLine("{0}", siteId >= 0 ? $"Site {siteId} has no active mission." : "No scavenging site with a mission found; give a site ID (see coop_missions).");
                        return;
                    }

                    GeoVehicle vehicle = site.GetPlayerVehiclesOnSite().FirstOrDefault(v => v.GetCharacterCount() > 0)
                        ?? level.PhoenixFaction.Vehicles.FirstOrDefault(v => v.GetCharacterCount() > 0);
                    if (vehicle == null)
                    {
                        console.WriteLine("{0}", "No Phoenix aircraft with soldiers aboard.");
                        return;
                    }

                    _log.Clear();
                    _stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    _forkName = $"coop_fork_{_stamp}";
                    _siteId = site.SiteId;
                    _resultPath = null;
                    Log($"scenarios: basic{(_delirium ? " + delirium" : "")}{(_osiris ? " + osiris" : "")}");
                    Log($"mission {site.ActiveMission.MissionDef?.name} at site {site.SiteId}, squad from {vehicle.Name}");
                    console.WriteLine("{0}", $"Self-test started on site {site.SiteId}. It runs by itself; the report goes to {CoopStateDump.DumpFolder}.");

                    _phase = Phase.Launching;
                    GameUtl.GameComponent<PhoenixGame>().Timing.Start(LaunchCrt(site, vehicle), CatchAndAbort);
                }
                catch (Exception e)
                {
                    _phase = Phase.None;
                    TFTVLogger.Error(e);
                }
            }

            [ConsoleCommand(Command = "coop_selftest_reset", Description = "Clears a stuck self-test.")]
            public static void CoopSelfTestReset(IConsole console)
            {
                _phase = Phase.None;
                console.WriteLine("{0}", "Self-test state cleared.");
            }
        }

        private static UpdateableExceptionAction CatchAndAbort(IUpdateable u, Exception e)
        {
            TFTVLogger.Error(e);
            Abort($"{e.GetType().Name}: {e.Message}");
            return UpdateableExceptionAction.CatchAndStop;
        }

        private static GeoSite PickSite(GeoLevelController level, int siteId)
        {
            IEnumerable<GeoSite> withMission = level.Map.AllSites.Where(s => s.ActiveMission != null && !s.ActiveMission.IsCompleted && !s.ActiveMission.IsTemporaryMission);
            if (siteId >= 0)
            {
                return withMission.FirstOrDefault(s => s.SiteId == siteId);
            }
            return withMission.Where(s => s.Type == GeoSiteType.Scavenging).OrderBy(s => s.SiteId).FirstOrDefault();
        }

        private static IEnumerator<NextUpdate> LaunchCrt(GeoSite site, GeoVehicle vehicle)
        {
            PhoenixGame game = GameUtl.GameComponent<PhoenixGame>();
            GeoLevelController level = site.GeoLevel;
            GeoMission mission = site.ActiveMission;
            GeoSquad squad = new GeoSquad(mission.GetDefaultDeploymentSetup(level.PhoenixFaction, vehicle));

            List<GeoCharacter> soldiers = squad.Units.Where(u => u.TemplateDef.IsHuman).OrderBy(u => (int)u.Id).ToList();
            _limbId = soldiers.Count > 0 ? (int)soldiers[0].Id : 0;
            _killId = soldiers.Count > 1 ? (int)soldiers[1].Id : 0;
            _woundId = soldiers.Count > 2 ? (int)soldiers[2].Id : 0;

            // Scenario setup, before the fork point so the vanilla and import campaigns both have it.
            if (_delirium)
            {
                foreach (GeoCharacter c in soldiers.Where(c => (int)c.Id == _killId || (int)c.Id == _woundId))
                {
                    c.CharacterStats.Corruption.Set(3);
                    Log($"setup: {(int)c.Id} {c.DisplayName} Delirium set to 3");
                }
            }
            if (_osiris)
            {
                ResearchElement osiris = level.PhoenixFaction.Research.AllResearchesArray.FirstOrDefault(r => r.ResearchDef.Id == OsirisResearchId);
                if (osiris == null)
                {
                    Log($"setup: research {OsirisResearchId} not found; Osiris scenario skipped");
                    _osiris = false;
                }
                else
                {
                    if (!osiris.IsCompleted)
                    {
                        level.PhoenixFaction.Research.CompleteResearch(osiris);
                    }
                    TFTVRevenant.TFTVRevenantResearch.CheckProjectOsiris(level);
                    Log($"setup: {OsirisResearchId} completed (Project Osiris active: {TFTVRevenant.TFTVRevenantResearch.ProjectOsiris})");
                }
            }

            yield return Timing.Current.Call(game.SaveManager.SaveWithName(_forkName, SerializationComponent.DefaultExtension));
            Log($"fork point saved as {_forkName}");

            Log($"launching with {squad.Units.Count} units: {string.Join(", ", squad.Units.Select(u => $"{(int)u.Id} {u.DisplayName}"))}");
            _phase = Phase.InBattle;
            mission.Launch(squad);
        }

        // ------------------------------------------------------------ 2. battle: scripted damage, then win

        /// <summary>Called from TFTVTactical.OnTacticalStart.</summary>
        internal static void OnTacticalStart(TacticalLevelController controller)
        {
            // OnTacticalStart can run twice (TFTV's deployment phase defers it); script the battle once.
            if (_phase != Phase.InBattle || controller == null)
            {
                return;
            }
            _phase = Phase.BattleScripted;
            GameUtl.GameComponent<PhoenixGame>().Timing.Start(BattleCrt(controller), CatchAndAbort);
        }

        private static IEnumerator<NextUpdate> BattleCrt(TacticalLevelController controller)
        {
            // let the level settle (deployment, first-turn TFTV work)
            yield return NextUpdate.Seconds(3f);

            List<TacticalActor> soldiers = controller.GetFactionByCommandName("PX").TacticalActors
                .Where(a => a.IsAlive && (int)a.GeoUnitId > 0 && !a.HasGameTag(TFTVMain.Shared.SharedGameTags.VehicleTag))
                .OrderBy(a => (int)a.GeoUnitId)
                .ToList();
            Log($"battle: {soldiers.Count} soldiers on the map");

            TacticalActor limb = soldiers.FirstOrDefault(a => (int)a.GeoUnitId == _limbId);
            TacticalActor kill = soldiers.FirstOrDefault(a => (int)a.GeoUnitId == _killId);
            TacticalActor wound = soldiers.FirstOrDefault(a => (int)a.GeoUnitId == _woundId);
            if (kill != null)
            {
                Log($"battle: {(int)kill.GeoUnitId} {kill.DisplayName} has Delirium {kill.CharacterStats.Corruption.IntValue} in battle");
            }

            if (limb != null)
            {
                BreakLimb(limb);
            }
            if (kill != null)
            {
                Damage(kill, kill.Health + 1000f, "killed");
            }
            if (wound != null)
            {
                Damage(wound, 20f, "wounded (20 damage)");
            }

            yield return NextUpdate.Seconds(1f);
            if (_delirium) Check("in battle", "dead soldier recorded in DeadSoldiersDelirium", TFTVRevenant.DeadSoldiersDelirium.ContainsKey(_killId));
            if (_osiris) Check("in battle", "dead soldier recorded in ProjectOsirisStats", TFTVRevenant.TFTVRevenantResearch.ProjectOsirisStats.ContainsKey(_killId));

            yield return NextUpdate.Seconds(1f);
            Log("battle: win");
            TacticalLevelController.WinGame(null);

            // Press "Return to Geoscape" on the battle summary (TacticalView.GoToGeoscape, the button's handler).
            yield return NextUpdate.Seconds(5f);
            if (_phase == Phase.BattleScripted && controller != null && controller.IsGameOver && controller.View != null)
            {
                Log("battle: return to geoscape");
                AccessTools.Method(typeof(TacticalView), "GoToGeoscape").Invoke(controller.View, null);
            }
        }

        private static void Check(string when, string what, bool ok)
        {
            Log($"check ({when}): {what}: {(ok ? "yes" : "NO")}");
        }

        /// <summary>Scenario checks on the geoscape, so a clean diff can't come from the scenario silently not happening.</summary>
        private static void CheckGeoscape(string when, GeoLevelController level)
        {
            if (_delirium)
            {
                Check(when, $"DeadSoldiersDelirium has {_killId}", TFTVRevenant.DeadSoldiersDelirium.ContainsKey(_killId));
            }
            if (_osiris)
            {
                Check(when, $"ProjectOsirisStats has {_killId}", TFTVRevenant.TFTVRevenantResearch.ProjectOsirisStats.ContainsKey(_killId));
                Check(when, $"skill-point refund for {_killId} deferred for Osiris", TFTVExperienceDistribution.PendingDeathSkillPointRefunds.ContainsKey(_killId));
            }
        }

        private static void BreakLimb(TacticalActor actor)
        {
            string[] preferred = { "RightArm", "LeftArm", "Legs", "Head" };
            ItemSlot slot = preferred
                .Select(name => actor.BodyState.GetSlots().FirstOrDefault(s => string.Equals(s.GetSlotName(), name, StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault(s => s != null && s.GetHealth() != null && s.GetHealth() > 0f);
            if (slot == null)
            {
                Log($"battle: {actor.DisplayName} has no breakable limb slot");
                return;
            }

            IDamageReceiver receiver;
            switch (slot.DamageHandler)
            {
                case DamageHandler.AttachedItem:
                    receiver = slot.GetAllDirectItems().FirstOrDefault(it => it.Enabled);
                    break;
                case DamageHandler.ParentItem:
                    receiver = slot.OwnerItem;
                    break;
                default:
                    receiver = slot;
                    break;
            }
            float damage = slot.GetHealth() + 1f;
            receiver?.ApplyDamage(new DamageResult { ArmorDamage = 0f, HealthDamage = damage, ImpactForce = Vector3.up * 200f, DamageOrigin = actor.Pos, Source = actor });
            Log($"battle: {(int)actor.GeoUnitId} {actor.DisplayName}: {slot.GetSlotName()} hit for {damage:0} (limb health now {(float)slot.GetHealth():0}, actor health {(float)actor.Health:0})");
        }

        private static void Damage(TacticalActor actor, float amount, string what)
        {
            ((IDamageReceiver)actor).ApplyDamage(new DamageResult { ArmorDamage = 0f, HealthDamage = amount, ImpactForce = Vector3.up * 200f, DamageOrigin = actor.Pos, Source = actor });
            Log($"battle: {(int)actor.GeoUnitId} {actor.DisplayName}: {what} (health now {(float)actor.Health:0}, alive {actor.IsAlive})");
        }

        // ------------------------------------------------------------ 3./4. geoscape: dump V, load fork, import, dump I

        /// <summary>Called at the end of TFTVGeoscape.OnGeoscapeStart.</summary>
        internal static void OnGeoscapeStart(GeoLevelController level)
        {
            if (level == null)
            {
                return;
            }
            if (_phase == Phase.BattleScripted)
            {
                GameUtl.GameComponent<PhoenixGame>().Timing.Start(AfterVanillaReturnCrt(level), CatchAndAbort);
            }
            else if (_phase == Phase.LoadingFork)
            {
                GameUtl.GameComponent<PhoenixGame>().Timing.Start(AfterForkLoadedCrt(level), CatchAndAbort);
            }
        }

        private static IEnumerator<NextUpdate> AfterVanillaReturnCrt(GeoLevelController level)
        {
            yield return NextUpdate.Seconds(1f);

            _resultPath = CoopMissionTransfer.LastExportPath;
            if (_resultPath == null || !File.Exists(_resultPath))
            {
                Abort("no exported result found after the battle");
                yield break;
            }
            Log($"vanilla return: result exported to {Path.GetFileName(_resultPath)}");
            CheckGeoscape("vanilla return", level);
            CoopStateDump.Write(level, $"selftest_{_stamp}_V");
            Log("vanilla return: dumped V");

            PhoenixGame game = GameUtl.GameComponent<PhoenixGame>();
            PPSavegameMetaData fork = game.SaveManager.GetSaves().OfType<PPSavegameMetaData>().FirstOrDefault(s => s.Name == _forkName);
            if (fork == null)
            {
                Abort($"fork save {_forkName} not found");
                yield break;
            }
            Log($"loading fork point {_forkName}");
            _phase = Phase.LoadingFork;
            game.Timing.Start(game.SaveManager.LoadGame(fork), CatchAndAbort);
        }

        private static IEnumerator<NextUpdate> AfterForkLoadedCrt(GeoLevelController level)
        {
            _phase = Phase.None;
            yield return NextUpdate.Seconds(1f);

            Log("fork loaded: importing");
            yield return Timing.Current.Call(CoopMissionTransfer.ImportCrt(_resultPath, _siteId));
            if (!CoopMissionTransfer.LastImportSucceeded)
            {
                Abort("coop_import did not complete (see the [Coop] lines in TFTV.log)");
                yield break;
            }

            yield return NextUpdate.Seconds(1f);
            CheckGeoscape("import", level);
            CoopStateDump.Write(level, $"selftest_{_stamp}_I");
            Log("import: dumped I");

            WriteReport(Path.Combine(CoopStateDump.DumpFolder, $"selftest_{_stamp}_V.txt"), Path.Combine(CoopStateDump.DumpFolder, $"selftest_{_stamp}_I.txt"));
        }

        // ------------------------------------------------------------ 5. report

        private static void WriteReport(string vPath, string iPath)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine($"# coop self-test {_stamp}");
                sb.AppendLine();
                sb.AppendLine("== steps");
                _log.ForEach(l => sb.AppendLine(l));

                if (vPath != null && iPath != null && File.Exists(vPath) && File.Exists(iPath))
                {
                    List<string> v = File.ReadAllLines(vPath).Skip(1).ToList(); // first line is the dump header
                    List<string> i = File.ReadAllLines(iPath).Skip(1).ToList();
                    sb.AppendLine();
                    sb.AppendLine("== differences (V = vanilla return, I = coop_import)");
                    int differences = 0;
                    if (v.Count == i.Count)
                    {
                        string section = "";
                        string character = "";
                        for (int n = 0; n < v.Count; n++)
                        {
                            if (v[n].StartsWith("== ")) section = v[n];
                            if (v[n].StartsWith("[")) character = v[n];
                            if (v[n] != i[n])
                            {
                                differences++;
                                sb.AppendLine($"{section} {(section == "== characters" ? character : "")}");
                                sb.AppendLine($"  V: {v[n]}");
                                sb.AppendLine($"  I: {i[n]}");
                            }
                        }
                    }
                    else
                    {
                        foreach (string line in v.Except(i)) { differences++; sb.AppendLine($"  only V: {line}"); }
                        foreach (string line in i.Except(v)) { differences++; sb.AppendLine($"  only I: {line}"); }
                    }
                    sb.AppendLine(differences == 0 ? "none: V and I are identical" : $"{differences} differing line(s)");
                }

                Directory.CreateDirectory(CoopStateDump.DumpFolder);
                string reportPath = Path.Combine(CoopStateDump.DumpFolder, $"selftest_{_stamp}_report.txt");
                File.WriteAllText(reportPath, sb.ToString());
                TFTVLogger.Always($"[Coop selftest] report written to {reportPath}");
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }
    }
}
