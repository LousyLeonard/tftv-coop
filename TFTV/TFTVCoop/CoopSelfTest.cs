using Base.Core;
using Base.Serialization;
using Base.Utils.GameConsole;
using HarmonyLib;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Entities;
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
    /// coop_selftest [basic|delirium|osiris|all] [parallel] [siteId [siteId2]]: runs a Stage 1 comparison with no input.
    ///
    /// Single (default): set up the scenario, save a fork point F, launch a site mission, script the battle (limb
    /// broken, one killed, one wounded, win, Return to Geoscape), dump the vanilla return as V; load F, import the
    /// result, dump I; report the V/I differences.
    ///
    /// Parallel: two missions with two halves of the squad, as two players would play them from the same fork.
    /// V  = F, battle 1, battle 2 (one after the other, the vanilla reference);
    /// R2 = battle 2 played again from F (what a second player would send back);
    /// I12 = F, import R1, import R2;  I21 = F, import R2, import R1.
    /// Both import orders must match V. This is what the statistics merge (CoopStatsMerge) is for: with vanilla's
    /// replace-everything, the second import would wipe the first.
    ///
    /// Only for missions that sit on their site before launch (scavenging sites, nests, ...): the fork point is a save
    /// made before launch.
    /// </summary>
    internal static class CoopSelfTest
    {
        private class BattleSpec
        {
            public string Label;
            public int SiteId;
            public List<int> Squad = new List<int>();
            public int LimbId => Squad.Count > 0 ? Squad[0] : 0;
            public int KillId => Squad.Count > 1 ? Squad[1] : 0;
            public int WoundId => Squad.Count > 2 ? Squad[2] : 0;
        }

        private static bool _running;
        private static bool _waitingForLevel;     // a step launched a battle or loaded a save; continue on the next geoscape start
        private static BattleSpec _pendingBattle; // to script on the next tactical start
        private static BattleSpec _currentBattle;
        private static readonly Queue<Func<GeoLevelController, IEnumerator<NextUpdate>>> _steps = new Queue<Func<GeoLevelController, IEnumerator<NextUpdate>>>();

        private static string _stamp;
        private static string _forkName;
        private static bool _parallel;
        private static List<string> _routes = new List<string>(); // delegate mode: CoopDelegation routes to test
        private static bool _expectBattle, _battleDone;            // a loaded ticket's geoscape start comes before its battle
        private static BattleSpec _b1, _b2;
        private static readonly Dictionary<string, string> _results = new Dictionary<string, string>();
        private static readonly List<string> _log = new List<string>();

        // Scenarios: TFTV state set up by code before the fork point, so every campaign in the test starts from it.
        private static bool _delirium;   // the soldiers who die have Delirium -> DeadSoldiersDelirium (revenant candidates)
        private static bool _osiris;     // Project Osiris researched -> the dead soldiers' stats go to ProjectOsirisStats
        private const string OsirisResearchId = "PX_Project_Osiris_Research";

        private static IEnumerable<BattleSpec> Battles => new[] { _b1, _b2 }.Where(b => b != null);

        private static void Log(string message)
        {
            _log.Add(message);
            TFTVLogger.Always($"[Coop selftest] {message}");
        }

        private static void Abort(string message)
        {
            Log("ABORTED: " + message);
            WriteReport();
            Stop();
        }

        private static void Stop()
        {
            _running = false;
            _waitingForLevel = false;
            _pendingBattle = null;
            _currentBattle = null;
            _steps.Clear();
        }

        // ------------------------------------------------------------ start

        public static class Commands
        {
            [ConsoleCommand(Command = "coop_selftest", Description = "Usage: coop_selftest [basic|delirium|osiris|all] [parallel | delegate [battle|both]] [siteId [siteId2]]. Default all, single mission. Runs battles and imports by itself and compares them; report in coop\\dumps.")]
            public static void CoopSelfTestCommand(IConsole console, params string[] args)
            {
                try
                {
                    if (_running)
                    {
                        console.WriteLine("{0}", "A self-test is already running. Use coop_selftest_reset to clear it.");
                        return;
                    }
                    GeoLevelController level = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
                    if (level == null)
                    {
                        console.WriteLine("{0}", "coop_selftest must be run on the geoscape.");
                        return;
                    }

                    List<int> siteIds = new List<int>();
                    List<string> words = new List<string>();
                    foreach (string arg in args)
                    {
                        if (int.TryParse(arg, out int parsed)) siteIds.Add(parsed);
                        else words.Add(arg.ToLowerInvariant());
                    }
                    _parallel = words.Contains("parallel");
                    words.Remove("parallel");
                    _routes.Clear();
                    if (words.Remove("delegate"))
                    {
                        bool both = words.Remove("both");
                        bool battle = words.Remove("battle");
                        if (both || !battle) _routes.Add(CoopDelegation.Snapshot);
                        if (both || battle) _routes.Add(CoopDelegation.Battle);
                        if (_parallel)
                        {
                            console.WriteLine("{0}", "delegate and parallel can't be combined yet.");
                            return;
                        }
                    }
                    bool all = words.Count == 0 || words.Contains("all");
                    _delirium = all || words.Contains("delirium");
                    _osiris = all || words.Contains("osiris");
                    if (words.Contains("basic"))
                    {
                        _delirium = _osiris = false;
                    }

                    List<GeoSite> sites = PickSites(level, siteIds, _parallel ? 2 : 1);
                    if (sites == null)
                    {
                        console.WriteLine("{0}", $"Need {(_parallel ? 2 : 1)} site(s) with a mission; give site IDs (see coop_missions).");
                        return;
                    }

                    GeoVehicle vehicle = sites[0].GetPlayerVehiclesOnSite().FirstOrDefault(v => v.GetCharacterCount() > 0)
                        ?? level.PhoenixFaction.Vehicles.OrderByDescending(v => v.GetCharacterCount()).FirstOrDefault(v => v.GetCharacterCount() > 0);
                    if (vehicle == null)
                    {
                        console.WriteLine("{0}", "No Phoenix aircraft with soldiers aboard.");
                        return;
                    }
                    List<GeoCharacter> soldiers = vehicle.Soldiers.OrderBy(c => (int)c.Id).ToList();

                    _log.Clear();
                    _results.Clear();
                    _steps.Clear();
                    _stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
                    _forkName = $"coop_fork_{_stamp}";
                    _b1 = _b2 = null;

                    if (_parallel)
                    {
                        if (soldiers.Count < 4)
                        {
                            console.WriteLine("{0}", $"Parallel needs at least 4 soldiers on one aircraft; {vehicle.Name} has {soldiers.Count}.");
                            return;
                        }
                        int half = (soldiers.Count + 1) / 2;
                        _b1 = new BattleSpec { Label = "R1", SiteId = sites[0].SiteId, Squad = soldiers.Take(half).Select(c => (int)c.Id).ToList() };
                        _b2 = new BattleSpec { Label = "R2", SiteId = sites[1].SiteId, Squad = soldiers.Skip(half).Select(c => (int)c.Id).ToList() };
                    }
                    else
                    {
                        // a mission that already has a squad (e.g. a story mission in its launch autosave) keeps it
                        GeoSquad squad = (GeoSquad)AccessTools.Field(typeof(GeoMission), "_squad").GetValue(sites[0].ActiveMission)
                            ?? new GeoSquad(sites[0].ActiveMission.GetDefaultDeploymentSetup(level.PhoenixFaction, vehicle));
                        _b1 = new BattleSpec { Label = "R1", SiteId = sites[0].SiteId, Squad = squad.Units.Where(u => u.TemplateDef.IsHuman).Select(u => (int)u.Id).OrderBy(id => id).ToList() };
                    }

                    Log($"mode {(_parallel ? "parallel" : "single")}, scenarios: basic{(_delirium ? " + delirium" : "")}{(_osiris ? " + osiris" : "")}");
                    foreach (BattleSpec b in Battles)
                    {
                        GeoSite s = level.Map.AllSites.First(x => x.SiteId == b.SiteId);
                        Log($"battle {b.Label}: {s.ActiveMission.MissionDef?.name} at site {b.SiteId}, squad {string.Join(", ", b.Squad)} (limb {b.LimbId}, killed {b.KillId}, wounded {b.WoundId})");
                    }
                    console.WriteLine("{0}", $"Self-test started. It runs by itself; the report goes to {CoopStateDump.DumpFolder}.");

                    QueueSteps();
                    _running = true;
                    GameUtl.GameComponent<PhoenixGame>().Timing.Start(RunStepsCrt(level), CatchAndAbort);
                }
                catch (Exception e)
                {
                    Stop();
                    TFTVLogger.Error(e);
                }
            }

            [ConsoleCommand(Command = "coop_selftest_reset", Description = "Clears a stuck self-test.")]
            public static void CoopSelfTestReset(IConsole console)
            {
                Stop();
                console.WriteLine("{0}", "Self-test state cleared.");
            }
        }

        private static List<GeoSite> PickSites(GeoLevelController level, List<int> siteIds, int count)
        {
            List<GeoSite> withMission = level.Map.AllSites.Where(s => s.ActiveMission != null && !s.ActiveMission.IsCompleted).ToList();
            List<GeoSite> picked = siteIds.Select(id => withMission.FirstOrDefault(s => s.SiteId == id)).Where(s => s != null).ToList();
            foreach (GeoSite s in withMission.Where(s => s.Type == GeoSiteType.Scavenging && !s.ActiveMission.IsTemporaryMission).OrderBy(s => s.SiteId))
            {
                if (picked.Count >= count) break;
                if (!picked.Contains(s)) picked.Add(s);
            }
            return picked.Count >= count ? picked.Take(count).ToList() : null;
        }

        private static UpdateableExceptionAction CatchAndAbort(IUpdateable u, Exception e)
        {
            TFTVLogger.Error(e);
            Abort($"{e.GetType().Name}: {e.Message}");
            return UpdateableExceptionAction.CatchAndStop;
        }

        // ------------------------------------------------------------ the plan

        private static void QueueSteps()
        {
            _steps.Enqueue(SetupAndForkCrt);
            if (_routes.Count > 0)
            {
                // vanilla reference, then for each route: delegate from the fork point, play the ticket, import on the host
                _steps.Enqueue(level => LaunchCrt(level, _b1));
                _steps.Enqueue(level => CollectCrt(level, "R1"));
                _steps.Enqueue(level => DumpCrt(level, "V", "vanilla return"));
                foreach (string route in _routes)
                {
                    string label = "I_" + route;
                    _steps.Enqueue(LoadForkCrt);
                    _steps.Enqueue(level => DelegateCrt(level, _b1, route));
                    _steps.Enqueue(level => PlayTicketCrt(level, route));
                    _steps.Enqueue(level => CollectTicketResultCrt(level, "R_" + route));
                    _steps.Enqueue(level => LoadHostCrt(level));
                    _steps.Enqueue(level => ImportCrt(level, "R_" + route, _b1));
                    _steps.Enqueue(level => CheckDelegationClearedCrt(level, label));
                    _steps.Enqueue(level => DumpCrt(level, label, $"delegated ({route}), played from the ticket, imported on the host"));
                }
                _steps.Enqueue(level => ReportCrt(level, _routes.Select(r => "I_" + r).ToArray()));
                return;
            }
            if (!_parallel)
            {
                _steps.Enqueue(level => LaunchCrt(level, _b1));
                _steps.Enqueue(level => CollectCrt(level, "R1"));
                _steps.Enqueue(level => DumpCrt(level, "V", "vanilla return"));
                _steps.Enqueue(LoadForkCrt);
                _steps.Enqueue(level => ImportCrt(level, "R1", _b1));
                _steps.Enqueue(level => DumpCrt(level, "I", "import"));
                _steps.Enqueue(level => ReportCrt(level, "I"));
                return;
            }

            // vanilla reference: both battles one after the other
            _steps.Enqueue(level => LaunchCrt(level, _b1));
            _steps.Enqueue(level => CollectCrt(level, "R1"));
            _steps.Enqueue(level => LaunchCrt(level, _b2));
            _steps.Enqueue(level => CollectCrt(level, "R2 after R1 (unused)"));
            _steps.Enqueue(level => DumpCrt(level, "V", "vanilla, both battles"));
            // the second player's battle, played from the fork point
            _steps.Enqueue(LoadForkCrt);
            _steps.Enqueue(level => LaunchCrt(level, _b2));
            _steps.Enqueue(level => CollectCrt(level, "R2"));
            // host: both results into the fork point, in both orders
            _steps.Enqueue(LoadForkCrt);
            _steps.Enqueue(level => ImportCrt(level, "R1", _b1));
            _steps.Enqueue(level => ImportCrt(level, "R2", _b2));
            _steps.Enqueue(level => DumpCrt(level, "I12", "import R1 then R2"));
            _steps.Enqueue(LoadForkCrt);
            _steps.Enqueue(level => ImportCrt(level, "R2", _b2));
            _steps.Enqueue(level => ImportCrt(level, "R1", _b1));
            _steps.Enqueue(level => DumpCrt(level, "I21", "import R2 then R1"));
            _steps.Enqueue(level => ReportCrt(level, "I12", "I21"));
        }

        /// <summary>Runs queued steps until one changes level (launch or load) or the queue is empty.</summary>
        private static IEnumerator<NextUpdate> RunStepsCrt(GeoLevelController level)
        {
            _waitingForLevel = false;
            yield return NextUpdate.Seconds(2f); // let the geoscape (and any results screen) settle
            while (_running && _steps.Count > 0 && !_waitingForLevel)
            {
                yield return Timing.Current.Call(_steps.Dequeue()(level));
            }
            if (_running && _steps.Count == 0 && !_waitingForLevel)
            {
                Stop();
            }
        }

        /// <summary>Called at the end of TFTVGeoscape.OnGeoscapeStart.</summary>
        internal static void OnGeoscapeStart(GeoLevelController level)
        {
            if (!_running || !_waitingForLevel || level == null)
            {
                return;
            }
            if (_expectBattle && !_battleDone)
            {
                // a snapshot ticket's geoscape: CoopDelegation launches its battle; continue after the battle
                return;
            }
            _expectBattle = _battleDone = false;
            _currentBattle = null;
            GameUtl.GameComponent<PhoenixGame>().Timing.Start(RunStepsCrt(level), CatchAndAbort);
        }

        // ------------------------------------------------------------ steps

        private static IEnumerator<NextUpdate> SetupAndForkCrt(GeoLevelController level)
        {
            if (_delirium)
            {
                foreach (int id in Battles.SelectMany(b => new[] { b.KillId, b.WoundId }).Where(id => id > 0))
                {
                    GeoCharacter c = Soldier(level, id);
                    c.CharacterStats.Corruption.Set(3);
                    Log($"setup: {id} {c.DisplayName} Delirium set to 3");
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

            yield return Timing.Current.Call(GameUtl.GameComponent<PhoenixGame>().SaveManager.SaveWithName(_forkName, SerializationComponent.DefaultExtension));
            Log($"fork point saved as {_forkName}");
        }

        private static GeoCharacter Soldier(GeoLevelController level, int id)
        {
            return level.PhoenixFaction.Soldiers.FirstOrDefault(c => (int)c.Id == id) ?? throw new Exception($"soldier {id} not found");
        }

        private static IEnumerator<NextUpdate> LaunchCrt(GeoLevelController level, BattleSpec battle)
        {
            GeoSite site = level.Map.AllSites.FirstOrDefault(s => s.SiteId == battle.SiteId);
            GeoMission mission = site?.ActiveMission;
            if (mission == null || mission.IsCompleted)
            {
                Abort($"site {battle.SiteId} has no open mission to launch");
                yield break;
            }
            GeoSquad squad = new GeoSquad(mission.GetDefaultDeploymentSetup(battle.Squad.Select(id => Soldier(level, id)).ToList()));
            Log($"launch {battle.Label}: site {battle.SiteId} with {string.Join(", ", squad.Units.Select(u => $"{(int)u.Id} {u.DisplayName}"))}");
            _pendingBattle = battle;
            _waitingForLevel = true;
            mission.Launch(squad);
        }

        // ------------------------------------------------------------ delegate mode steps

        private static IEnumerator<NextUpdate> DelegateCrt(GeoLevelController level, BattleSpec battle, string route)
        {
            GeoSite site = level.Map.AllSites.FirstOrDefault(s => s.SiteId == battle.SiteId);
            GeoMission mission = site?.ActiveMission;
            if (mission == null || mission.IsCompleted)
            {
                Abort($"site {battle.SiteId} has no open mission to delegate");
                yield break;
            }
            GeoSquad squad = new GeoSquad(mission.GetDefaultDeploymentSetup(battle.Squad.Select(id => Soldier(level, id)).ToList()));
            CoopDelegation.Record before = CoopDelegation.LastDelegation;
            Log($"delegate ({route}): launching {mission.MissionDef?.name} at site {battle.SiteId} with delegation armed");
            CoopDelegation.Arm(route);
            if (route == CoopDelegation.Battle)
            {
                // the host's game enters the battle, saves it as the ticket, and loads the host save: continue there
                _waitingForLevel = true;
                mission.Launch(squad);
                yield break;
            }
            mission.Launch(squad);
            for (int i = 0; i < 600 && (CoopDelegation.Busy || CoopDelegation.LastDelegation == before); i++)
            {
                yield return NextUpdate.Seconds(0.1f);
            }
            if (CoopDelegation.LastDelegation == before)
            {
                Abort("the delegation did not complete (see the [Coop] lines in TFTV.log)");
                yield break;
            }
            Check("host after delegating", "mission is recorded as delegated", CoopDelegation.IsDelegated(mission));
            Check("host after delegating", "host stayed on the geoscape (no battle load)", GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>() == level);
        }

        private static IEnumerator<NextUpdate> PlayTicketCrt(GeoLevelController level, string route)
        {
            CoopDelegation.Record record = CoopDelegation.LastDelegation;
            Check("host", $"ticket {record?.TicketSave} written to the ticket folder", record != null && Directory.Exists(CoopDelegation.TicketFolder)
                && Directory.GetFiles(CoopDelegation.TicketFolder, "*" + record.TicketId + ".*").Any(f => !f.EndsWith(".json")));
            Check("host", "delegation is in the host's campaign", record != null && CoopDelegation.FindByTicket(record.TicketId) != null);
            PhoenixGame game = GameUtl.GameComponent<PhoenixGame>();
            PPSavegameMetaData ticket = game.SaveManager.GetSaves().OfType<PPSavegameMetaData>().FirstOrDefault(s => s.Name == record?.TicketSave);
            if (ticket == null)
            {
                Abort($"ticket save {record?.TicketSave} not found");
                yield break;
            }
            Log($"player: loading ticket {ticket.Name}");
            _pendingBattle = _b1;
            _expectBattle = route == CoopDelegation.Snapshot;
            _battleDone = false;
            CoopDelegation.SuppressLobby = true;
            _waitingForLevel = true;
            game.Timing.Start(game.SaveManager.LoadGame(ticket), CatchAndAbort);
        }

        private static IEnumerator<NextUpdate> CollectTicketResultCrt(GeoLevelController level, string label)
        {
            yield return Timing.Current.Call(CollectCrt(level, label));
            if (!_running)
            {
                yield break;
            }
            string sidecar = Path.ChangeExtension(_results[label], ".json");
            string ticketId = File.Exists(sidecar) ? Newtonsoft.Json.Linq.JObject.Parse(File.ReadAllText(sidecar))["TicketId"]?.ToString() : null;
            Check("player", $"result carries ticket {CoopDelegation.LastDelegation?.TicketId}", ticketId != null && ticketId == CoopDelegation.LastDelegation?.TicketId);
        }

        private static IEnumerator<NextUpdate> LoadHostCrt(GeoLevelController level)
        {
            PhoenixGame game = GameUtl.GameComponent<PhoenixGame>();
            string name = CoopDelegation.LastDelegation?.HostSave;
            PPSavegameMetaData host = game.SaveManager.GetSaves().OfType<PPSavegameMetaData>().FirstOrDefault(s => s.Name == name);
            if (host == null)
            {
                Abort($"host save {name} not found");
                yield break;
            }
            Log($"host: loading {name}");
            CoopDelegation.SuppressLobby = false;
            _waitingForLevel = true;
            game.Timing.Start(game.SaveManager.LoadGame(host), CatchAndAbort);
        }

        private static IEnumerator<NextUpdate> CheckDelegationClearedCrt(GeoLevelController level, string when)
        {
            Check(when, "delegation cleared after the import", CoopDelegation.FindByTicket(CoopDelegation.LastDelegation?.TicketId) == null);
            yield break;
        }

        private static IEnumerator<NextUpdate> CollectCrt(GeoLevelController level, string label)
        {
            string path = CoopMissionTransfer.LastExportPath;
            if (path == null || !File.Exists(path) || _results.ContainsValue(path))
            {
                Abort($"no new exported result after battle {label}");
                yield break;
            }
            _results[label] = path;
            Log($"result {label}: {Path.GetFileName(path)}");
        }

        private static IEnumerator<NextUpdate> LoadForkCrt(GeoLevelController level)
        {
            PhoenixGame game = GameUtl.GameComponent<PhoenixGame>();
            PPSavegameMetaData fork = game.SaveManager.GetSaves().OfType<PPSavegameMetaData>().FirstOrDefault(s => s.Name == _forkName);
            if (fork == null)
            {
                Abort($"fork save {_forkName} not found");
                yield break;
            }
            Log($"loading fork point {_forkName}");
            _waitingForLevel = true;
            game.Timing.Start(game.SaveManager.LoadGame(fork), CatchAndAbort);
        }

        private static IEnumerator<NextUpdate> ImportCrt(GeoLevelController level, string label, BattleSpec battle)
        {
            Log($"import {label} into site {battle.SiteId}");
            yield return Timing.Current.Call(CoopMissionTransfer.ImportCrt(_results[label], battle.SiteId, keepFiles: true));
            if (!CoopMissionTransfer.LastImportSucceeded)
            {
                Abort($"import of {label} did not complete (see the [Coop] lines in TFTV.log)");
                yield break;
            }
            yield return NextUpdate.Seconds(1f);
        }

        private static IEnumerator<NextUpdate> DumpCrt(GeoLevelController level, string name, string what)
        {
            yield return NextUpdate.Seconds(1f);
            CheckGeoscape(name, level);
            CoopStateDump.Write(level, $"selftest_{_stamp}_{name}");
            Log($"dumped {name} ({what})");
        }

        private static IEnumerator<NextUpdate> ReportCrt(GeoLevelController level, params string[] imports)
        {
            WriteReport(imports);
            Stop();
            yield break;
        }

        // ------------------------------------------------------------ battle: scripted damage, then win

        /// <summary>Called from TFTVTactical.OnTacticalStart (may run twice per level).</summary>
        internal static void OnTacticalStart(TacticalLevelController controller)
        {
            if (!_running || _pendingBattle == null || controller == null)
            {
                return;
            }
            _currentBattle = _pendingBattle;
            _pendingBattle = null;
            GameUtl.GameComponent<PhoenixGame>().Timing.Start(BattleCrt(controller, _currentBattle), CatchAndAbort);
        }

        private static IEnumerator<NextUpdate> BattleCrt(TacticalLevelController controller, BattleSpec battle)
        {
            // let the level settle (deployment, first-turn TFTV work)
            yield return NextUpdate.Seconds(3f);

            List<TacticalActor> soldiers = controller.GetFactionByCommandName("PX").TacticalActors
                .Where(a => a.IsAlive && (int)a.GeoUnitId > 0 && !a.HasGameTag(TFTVMain.Shared.SharedGameTags.VehicleTag))
                .ToList();
            Log($"battle {battle.Label}: {soldiers.Count} soldiers on the map");

            TacticalActor limb = soldiers.FirstOrDefault(a => (int)a.GeoUnitId == battle.LimbId);
            TacticalActor kill = soldiers.FirstOrDefault(a => (int)a.GeoUnitId == battle.KillId);
            TacticalActor wound = soldiers.FirstOrDefault(a => (int)a.GeoUnitId == battle.WoundId);
            if (kill != null)
            {
                Log($"battle {battle.Label}: {(int)kill.GeoUnitId} {kill.DisplayName} has Delirium {kill.CharacterStats.Corruption.IntValue} in battle");
            }

            if (limb != null) BreakLimb(battle, limb);
            if (kill != null) Damage(battle, kill, kill.Health + 1000f, "killed");
            if (wound != null) Damage(battle, wound, 20f, "wounded (20 damage)");

            yield return NextUpdate.Seconds(1f);
            if (_delirium) Check($"battle {battle.Label}", $"{battle.KillId} in DeadSoldiersDelirium", TFTVRevenant.DeadSoldiersDelirium.ContainsKey(battle.KillId));
            if (_osiris) Check($"battle {battle.Label}", $"{battle.KillId} in ProjectOsirisStats", TFTVRevenant.TFTVRevenantResearch.ProjectOsirisStats.ContainsKey(battle.KillId));

            yield return NextUpdate.Seconds(1f);
            Log($"battle {battle.Label}: win");
            TacticalLevelController.WinGame(null);

            // Press "Return to Geoscape" on the battle summary (TacticalView.GoToGeoscape, the button's handler).
            yield return NextUpdate.Seconds(5f);
            if (_running && _currentBattle == battle && controller != null && controller.IsGameOver && controller.View != null)
            {
                _battleDone = true;
                Log($"battle {battle.Label}: return to geoscape");
                AccessTools.Method(typeof(TacticalView), "GoToGeoscape").Invoke(controller.View, null);
            }
        }

        private static void BreakLimb(BattleSpec battle, TacticalActor actor)
        {
            string[] preferred = { "RightArm", "LeftArm", "Legs", "Head" };
            ItemSlot slot = preferred
                .Select(name => actor.BodyState.GetSlots().FirstOrDefault(s => string.Equals(s.GetSlotName(), name, StringComparison.OrdinalIgnoreCase)))
                .FirstOrDefault(s => s != null && s.GetHealth() != null && s.GetHealth() > 0f);
            if (slot == null)
            {
                Log($"battle {battle.Label}: {actor.DisplayName} has no breakable limb slot");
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
            Log($"battle {battle.Label}: {(int)actor.GeoUnitId} {actor.DisplayName}: {slot.GetSlotName()} hit for {damage:0} (limb health now {(float)slot.GetHealth():0}, actor health {(float)actor.Health:0})");
        }

        private static void Damage(BattleSpec battle, TacticalActor actor, float amount, string what)
        {
            ((IDamageReceiver)actor).ApplyDamage(new DamageResult { ArmorDamage = 0f, HealthDamage = amount, ImpactForce = Vector3.up * 200f, DamageOrigin = actor.Pos, Source = actor });
            Log($"battle {battle.Label}: {(int)actor.GeoUnitId} {actor.DisplayName}: {what} (health now {(float)actor.Health:0}, alive {actor.IsAlive})");
        }

        // ------------------------------------------------------------ checks

        private static void Check(string when, string what, bool ok)
        {
            Log($"check ({when}): {what}: {(ok ? "yes" : "NO")}");
        }

        /// <summary>Scenario checks on the geoscape, so a clean diff can't come from a scenario silently not happening.</summary>
        private static void CheckGeoscape(string when, GeoLevelController level)
        {
            PhoenixStatistics stats = GameUtl.GameComponent<PhoenixStatisticsManager>().CurrentGameStats;
            foreach (int id in Battles.Select(b => b.KillId).Where(id => id > 0))
            {
                Check(when, $"{id} dead in campaign statistics", stats.DeadSoldiers.Keys.Any(k => (int)k == id) && !stats.LivingSoldiers.Keys.Any(k => (int)k == id));
                if (_delirium)
                {
                    Check(when, $"{id} in DeadSoldiersDelirium", TFTVRevenant.DeadSoldiersDelirium.ContainsKey(id));
                }
                if (_osiris)
                {
                    Check(when, $"{id} in ProjectOsirisStats", TFTVRevenant.TFTVRevenantResearch.ProjectOsirisStats.ContainsKey(id));
                    Check(when, $"{id} skill-point refund deferred for Osiris", TFTVExperienceDistribution.PendingDeathSkillPointRefunds.ContainsKey(id));
                }
            }
        }

        // ------------------------------------------------------------ report

        private static void WriteReport(params string[] imports)
        {
            try
            {
                StringBuilder sb = new StringBuilder();
                sb.AppendLine($"# coop self-test {_stamp}");
                sb.AppendLine();
                sb.AppendLine("== steps");
                _log.ForEach(l => sb.AppendLine(l));

                int failedChecks = _log.Count(l => l.StartsWith("check") && l.EndsWith(": NO"));
                sb.AppendLine();
                sb.AppendLine(failedChecks == 0 ? "== checks: all passed" : $"== checks: {failedChecks} FAILED");

                string vPath = Path.Combine(CoopStateDump.DumpFolder, $"selftest_{_stamp}_V.txt");
                foreach (string import in imports)
                {
                    sb.AppendLine();
                    sb.AppendLine($"== differences, V (vanilla) vs {import}");
                    sb.AppendLine(Diff(vPath, Path.Combine(CoopStateDump.DumpFolder, $"selftest_{_stamp}_{import}.txt")));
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

        private static string Diff(string vPath, string iPath)
        {
            if (!File.Exists(vPath) || !File.Exists(iPath))
            {
                return "missing dump";
            }
            List<string> v = File.ReadAllLines(vPath).Skip(1).ToList(); // first line is the dump header
            List<string> i = File.ReadAllLines(iPath).Skip(1).ToList();
            StringBuilder sb = new StringBuilder();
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
            sb.Append(differences == 0 ? "none: identical" : $"{differences} differing line(s)");
            return sb.ToString();
        }
    }
}
