using Base.Core;
using Base.Serialization;
using Base.Utils.GameConsole;
using HarmonyLib;
using Newtonsoft.Json;
using PhoenixPoint.Common.Core;
using PhoenixPoint.Common.Game;
using PhoenixPoint.Common.Levels.Params;
using PhoenixPoint.Geoscape.Entities;
using PhoenixPoint.Geoscape.Entities.Missions;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Tactical.Levels;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// Delegating a mission: the host launches it as usual, the mod hands it to another player as a ticket, and the
    /// host carries on. Works the same way for every mission type, since every launch goes through
    /// GeoLevelController.LaunchTacticalGame (see CLAUDE.md, "Rule: every mission type").
    ///
    /// Host: `coop_delegate [battle]` arms the next launch. When the host launches (deployment screen as usual),
    /// LaunchTacticalGame is intercepted after GeoMission.Launch has set the squad, threat level and launch-time
    /// TFTV state. The mod records the delegation and writes two saves, neither with a mission-to-complete, so loading
    /// them never takes vanilla's no-result branch (which cancels raids and clears Behemoth missions):
    /// - coop_ticket_&lt;id&gt;: for the player who will play the battle;
    /// - coop_host_&lt;id&gt;: the host's campaign with the mission delegated (written last, so "Continue" picks it).
    /// Routes:
    /// - snapshot (default): the ticket is the geoscape at launch; the host stays on the geoscape, no battle load.
    ///   The player's game rebuilds the battle from it with the game's own GeoMission.PrepareTacticalGame.
    /// - battle: the host's game enters the battle; once the squad is deployed the mod saves the battle as the ticket
    ///   (coop_ticket_&lt;id&gt;, a tactical save) and loads coop_host_&lt;id&gt;.
    ///
    /// Player: loading coop_ticket_&lt;id&gt; plays the battle (snapshot: the mod launches it on load; battle: it is
    /// the battle). The result export carries the ticket ID. After the battle the game goes to the main menu.
    ///
    /// Host, while delegated: the mission can't be relaunched or cancelled, and timed missions (haven defence, alien
    /// base assault) stop their timers. coop_import matches the result to the delegation by ticket ID.
    /// </summary>
    public static class CoopDelegation
    {
        public class Record
        {
            public string TicketId;
            public string Route;            // "snapshot" or "battle"
            public int SiteId;
            public string MissionDef;
            public string MissionTitle; // the mission's name as the game shows it
            public string MissionClass;
            public List<int> Squad = new List<int>();
            public List<string> SquadNames = new List<string>();
            public string WinTriggerEventID; // story missions
            public string LoseTriggerEventID;
            public string TicketSave;        // save name the player loads
            public string HostSave;          // save name of the host's campaign after delegating
            public string CreatedUtc;
            public string GameTime;
            public List<string> Aircraft = new List<string>(); // the aircraft carrying the squad, as the players named them
            public string SiteName;
            public string DisplayName;       // what the ticket list shows: aircraft, then mission
        }

        /// <summary>
        /// "MANTICORE-1 + HELIOS-2: Lost Haven", so a player recognises their own aircraft among several tickets.
        /// A squad not on an aircraft (base defence) is named by its site.
        /// </summary>
        internal static string TicketDisplayName(Record record)
        {
            string who = record.Aircraft != null && record.Aircraft.Count > 0 ? string.Join(" + ", record.Aircraft) : record.SiteName;
            string what = record.MissionTitle ?? record.MissionDef;
            return string.IsNullOrEmpty(who) ? what : $"{who}: {what}";
        }

        public const string Snapshot = "snapshot";
        public const string Battle = "battle";

        /// <summary>Open delegations in the loaded campaign; saved in TFTVGSInstanceData.CoopDelegations.</summary>
        public static List<Record> Records = new List<Record>();

        // Local hand-off folders. A launcher (Stage 2) will sync them with the shared store; until then coop_deliver
        // moves outbox to inbox on one machine. Host: outbox\tickets out, inbox\results in. Player: inbox\tickets in, outbox\results out.
        internal static string TicketFolder => Path.Combine(CoopMissionTransfer.CoopFolder, "outbox", "tickets");
        internal static string OutboxResults => Path.Combine(CoopMissionTransfer.CoopFolder, "outbox", "results");
        internal static string InboxTickets => Path.Combine(CoopMissionTransfer.CoopFolder, "inbox", "tickets");
        internal static string InboxResults => Path.Combine(CoopMissionTransfer.CoopFolder, "inbox", "results");
        internal static string DoneFolder => Path.Combine(CoopMissionTransfer.CoopFolder, "inbox", "done");

        private static string _armedRoute;      // the next launch is delegated by this route
        private static bool _bypass;            // our own relaunch of a ticket's battle
        private static Record _battleTicket;    // battle route: save the battle on tactical start
        internal static Record LastDelegation { get; private set; }
        internal static bool Busy { get; private set; }

        /// <summary>Set while this game plays a ticket's battle; the export carries it, and the return goes to the menu.</summary>
        internal static string PlayingTicketId { get; set; }
        /// <summary>The self-test keeps the geoscape after a ticket's battle instead of going to the main menu.</summary>
        internal static bool SuppressLobby;

        private static GeoMission _armedMission; // set by the Delegate button: only this mission's launch is delegated

        internal static void Arm(string route, GeoMission mission = null)
        {
            _armedRoute = route;
            _armedMission = mission;
        }

        internal static void Disarm() => Arm(null);

        /// <summary>Drops an arm set by the Delegate button; one set from the console stays.</summary>
        internal static void DisarmButton()
        {
            if (_armedMission != null)
            {
                Disarm();
            }
        }

        /// <summary>Whether the Delegate button is offered for this mission.</summary>
        internal static bool CanDelegate(GeoMission mission) => !IsTutorial(mission) && !IsDelegated(mission);

        /// <summary>Name of the save being loaded (PhoenixSaveManager.LatestSave is the newest save, not the loaded one).</summary>
        internal static string LoadedSave { get; private set; }

        /// <summary>Called from TFTV's combined PhoenixGame.FinishLevelAndLoadGame patch.</summary>
        internal static void OnLoadingSave(PPSavegameMetaData save)
        {
            LoadedSave = save?.Name;
            CoopCampaign.OnLoading(save);
            // a ticket battle is re-identified from what is loaded: the ticket itself, or a mid-battle save of it (TFTVTacInstanceData)
            PlayingTicketId = null;
        }

        internal static Record Find(GeoMission mission)
        {
            if (mission?.Site == null)
            {
                return null;
            }
            return Records.FirstOrDefault(r => r.SiteId == mission.Site.SiteId && r.MissionDef == mission.MissionDef?.name);
        }

        internal static bool IsDelegated(GeoMission mission) => Find(mission) != null;

        internal static Record FindByTicket(string ticketId) => ticketId == null ? null : Records.FirstOrDefault(r => r.TicketId == ticketId);

        internal static void Completed(Record record)
        {
            Records.Remove(record);
            TFTVLogger.Always($"[Coop] delegation {record.TicketId} completed");
        }

        private static void Say(string message)
        {
            TFTVLogger.Always($"[Coop] {message}");
            UnityEngine.Debug.Log($"[Coop] {message}");
            CoopMissionTransfer.Report(message);
        }

        private static bool IsTutorial(GeoMission mission) => mission?.MissionDef?.name?.Contains("Tutorial") == true;

        // ------------------------------------------------------------ host: intercept the launch

        [HarmonyPatch(typeof(GeoLevelController), nameof(GeoLevelController.LaunchTacticalGame))]
        internal static class GeoLevelController_LaunchTacticalGame_patch
        {
            public static bool Prefix(GeoLevelController __instance, GeoMission mission, PlayTacticalGameLevelResult gameParams)
            {
                try
                {
                    if (_bypass || _armedRoute == null)
                    {
                        return true;
                    }
                    string route = _armedRoute;
                    GeoMission armedFor = _armedMission;
                    Disarm();
                    if (armedFor != null && armedFor != mission)
                    {
                        return true;
                    }
                    if (IsTutorial(mission))
                    {
                        Say("tutorial missions are not delegated; launching it normally");
                        return true;
                    }
                    if (GameUtl.GameComponent<TacticalBattleSimulator>()?.Enabled == true)
                    {
                        return true;
                    }
                    GameUtl.GameComponent<PhoenixGame>().Timing.Start(DelegateCrt(__instance, mission, gameParams, route), (u, e) =>
                    {
                        Busy = false;
                        TFTVLogger.Error(e);
                        Say($"delegation failed: {e.GetType().Name}: {e.Message}");
                        return UpdateableExceptionAction.CatchAndStop;
                    });
                    return false;
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return true;
                }
            }
        }

        private static IEnumerator<NextUpdate> DelegateCrt(GeoLevelController level, GeoMission mission, PlayTacticalGameLevelResult gameParams, string route)
        {
            Busy = true;
            PhoenixGame game = GameUtl.GameComponent<PhoenixGame>();

            // what vanilla's LaunchTacticalGame does before its coroutine
            GameUtl.GameComponent<PhoenixStatisticsManager>().OnStartMission(mission);
            level.View.FinishQueriedState();

            // This coroutine starts inside GeoMission.Launch; let Launch finish (it counts the mission for each soldier,
            // and TFTV's Launch postfix runs) so the ticket holds the state vanilla's battle autosave would.
            yield return NextUpdate.NextFrame;

            GeoSquad squad = (GeoSquad)AccessTools.Field(typeof(GeoMission), "_squad").GetValue(mission);
            string id = $"{DateTime.UtcNow:yyyyMMdd_HHmmss}_{mission.Site.SiteId}";
            Record record = new Record
            {
                TicketId = id,
                Route = route,
                SiteId = mission.Site.SiteId,
                MissionDef = mission.MissionDef?.name,
                MissionTitle = mission.MissionName?.Localize(),
                MissionClass = mission.GetType().Name,
                Squad = squad.Units.Select(u => (int)u.Id).ToList(),
                SquadNames = squad.Units.Select(u => u.DisplayName).ToList(),
                WinTriggerEventID = (mission as GeoCustomMission)?.WinTriggerEventID,
                LoseTriggerEventID = (mission as GeoCustomMission)?.LoseTriggerEventID,
                TicketSave = $"coop_ticket_{id}",
                HostSave = $"coop_host_{id}",
                CreatedUtc = DateTime.UtcNow.ToString("o"),
                GameTime = level.Timing.Now.DateTime.ToString(),
            };
            record.Aircraft = mission.Site.Vehicles.Where(v => v.Units.Any(u => squad.Units.Contains(u))).Select(v => v.Name).Distinct().ToList();
            record.SiteName = mission.Site.LocalizedSiteName;
            record.DisplayName = TicketDisplayName(record);
            Records.Add(record);
            Say($"delegating {record.MissionDef} at site {record.SiteId} ({route}) with {string.Join(", ", record.SquadNames)}");

            if (route == Snapshot)
            {
                yield return Timing.Current.Call(game.SaveManager.SaveWithName(record.TicketSave, SerializationComponent.DefaultExtension));
                record.TicketSave = game.SaveManager.LatestSave?.Name ?? record.TicketSave;
                CopyTicket(record, game.SaveManager.LatestSave);
                yield return Timing.Current.Call(game.SaveManager.SaveWithName(record.HostSave, SerializationComponent.DefaultExtension));
                record.HostSave = game.SaveManager.LatestSave?.Name ?? record.HostSave;
                WriteTicketInfo(record);
                level.View.ResetViewState();
                Say($"delegated: ticket {record.TicketSave} is ready in {TicketFolder}; carry on");
                LastDelegation = record;
                Busy = false;
                yield break;
            }

            // battle route: save the host's side first, then enter the battle as vanilla would
            yield return Timing.Current.Call(game.SaveManager.SaveWithName(record.HostSave, SerializationComponent.DefaultExtension));
            record.HostSave = game.SaveManager.LatestSave?.Name ?? record.HostSave;
            _battleTicket = record;
            level.View.UpdateStateStack = false;
            IEnumerator<NextUpdate> launch = (IEnumerator<NextUpdate>)AccessTools.Method(typeof(GeoLevelController), "LaunchTacticalGameCrt").Invoke(level, new object[] { mission, gameParams });
            level.GameTiming.Start(launch);
        }

        private static void CopyTicket(Record record, PPSavegameMetaData save)
        {
            string path = SaveFilePath(save);
            if (path == null)
            {
                Say($"ticket save {record.TicketSave} written, but its file was not found to copy");
                return;
            }
            Directory.CreateDirectory(TicketFolder);
            File.Copy(path, Path.Combine(TicketFolder, record.TicketSave + Path.GetExtension(path)), true);
        }

        /// <summary>A save just written has no Path in its metadata; it sits next to the other saves, named after the save.</summary>
        private static string SaveFilePath(PPSavegameMetaData save)
        {
            if (save == null)
            {
                return null;
            }
            if (save.Path != null && File.Exists(save.Path))
            {
                return save.Path;
            }
            // Path is relative to the player's save folder (Steam\<SteamID64>), so look for it under the game's data folder.
            string file = Path.GetFileName(save.Path ?? save.Name + SerializationComponent.DefaultExtension);
            return Directory.GetFiles(Path.Combine(UnityEngine.Application.persistentDataPath, "Steam"), file, SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
        }

        private static void WriteTicketInfo(Record record)
        {
            Directory.CreateDirectory(TicketFolder);
            File.WriteAllText(Path.Combine(TicketFolder, record.TicketSave + ".json"), JsonConvert.SerializeObject(record, Formatting.Indented));
        }

        // ------------------------------------------------------------ battle route: save the battle, back to the host

        /// <summary>Called from TFTVTactical.OnTacticalStart, after TFTV's deployment phase has released.</summary>
        internal static void OnTacticalStart(TacticalLevelController controller)
        {
            if (controller == null)
            {
                return;
            }
            if (_battleTicket != null)
            {
                Record record = _battleTicket;
                _battleTicket = null;
                GameUtl.GameComponent<PhoenixGame>().Timing.Start(SaveBattleTicketCrt(record));
                return;
            }
            // a battle ticket loaded by the player who plays it
            string loaded = LoadedSave;
            if (PlayingTicketId == null && loaded != null && loaded.StartsWith("coop_ticket_"))
            {
                LoadedSave = null;
                PlayingTicketId = loaded.Substring("coop_ticket_".Length);
                Say($"playing ticket {PlayingTicketId}");
            }
        }

        private static IEnumerator<NextUpdate> SaveBattleTicketCrt(Record record)
        {
            yield return NextUpdate.Seconds(2f);
            PhoenixGame game = GameUtl.GameComponent<PhoenixGame>();
            yield return Timing.Current.Call(game.SaveManager.SaveWithName(record.TicketSave, SerializationComponent.DefaultExtension));
            record.TicketSave = game.SaveManager.LatestSave?.Name ?? record.TicketSave;
            CopyTicket(record, game.SaveManager.LatestSave);
            WriteTicketInfo(record);
            Say($"battle ticket {record.TicketSave} saved; returning to the geoscape");

            PPSavegameMetaData host = game.SaveManager.GetSaves().OfType<PPSavegameMetaData>().FirstOrDefault(s => s.Name == record.HostSave);
            if (host == null)
            {
                Say($"host save {record.HostSave} not found; load it by hand");
                yield break;
            }
            LastDelegation = record;
            Busy = false;
            game.Timing.Start(game.SaveManager.LoadGame(host));
        }

        // ------------------------------------------------------------ geoscape start: player side, and tidying

        /// <summary>Called at the end of TFTVGeoscape.OnGeoscapeStart, before the self-test hook.</summary>
        internal static void OnGeoscapeStart(GeoLevelController level)
        {
            try
            {
                if (level == null)
                {
                    return;
                }

                // drop delegations whose mission is gone (another campaign, or completed elsewhere)
                Records.RemoveAll(r => !level.Map.AllSites.Any(s => s.SiteId == r.SiteId && s.ActiveMission != null && s.ActiveMission.MissionDef?.name == r.MissionDef));

                // back from a ticket's battle: the result is exported, this copy of the campaign is done
                if (PlayingTicketId != null)
                {
                    string ticket = PlayingTicketId;
                    PlayingTicketId = null;
                    Say($"ticket {ticket} played; the result is in {OutboxResults}");
                    CoopBattleReports.TicketPlayed(ticket);
                    if (!SuppressLobby)
                    {
                        GameUtl.GameComponent<PhoenixGame>().FinishLevelAndGoToLobby();
                    }
                    return;
                }

                // a snapshot ticket was loaded: play its battle
                Record record = LoadedSave == null ? null : Records.FirstOrDefault(r => r.Route == Snapshot && r.TicketSave == LoadedSave);
                if (record != null)
                {
                    LoadedSave = null;
                    GameUtl.GameComponent<PhoenixGame>().Timing.Start(PlayTicketCrt(level, record));
                }
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
            }
        }

        private static IEnumerator<NextUpdate> PlayTicketCrt(GeoLevelController level, Record record)
        {
            yield return NextUpdate.Seconds(1f);
            GeoSite site = level.Map.AllSites.FirstOrDefault(s => s.SiteId == record.SiteId);
            GeoMission mission = site?.ActiveMission;
            GeoSquad squad = mission == null ? null : (GeoSquad)AccessTools.Field(typeof(GeoMission), "_squad").GetValue(mission);
            if (squad == null)
            {
                Say($"ticket {record.TicketId}: mission or squad not found at site {record.SiteId}");
                yield break;
            }
            PlayingTicketId = record.TicketId;
            Say($"playing ticket {record.TicketId}: {record.MissionDef} with {string.Join(", ", record.SquadNames)}");

            // the battle is built exactly as GeoMission.Launch builds it, from this copy of the campaign at launch
            PlayTacticalGameLevelResult gameParams = (PlayTacticalGameLevelResult)AccessTools.Method(typeof(GeoMission), "PrepareTacticalGame").Invoke(mission, new object[] { site, squad });
            _bypass = true;
            try
            {
                level.LaunchTacticalGame(mission, gameParams);
            }
            finally
            {
                _bypass = false;
            }
        }

        // ------------------------------------------------------------ host: delegated missions stay put

        /// <summary>Called from TFTV's combined GeoMission.Launch patch: a delegated mission can't be launched again.</summary>
        internal static bool AllowLaunch(GeoMission mission)
        {
            Record record = Find(mission);
            if (record == null)
            {
                return true;
            }
            Say($"{record.MissionDef} at site {record.SiteId} is delegated (ticket {record.TicketId}); coop_undelegate {record.TicketId} to take it back");
            return false;
        }

        /// <summary>
        /// False when the game tries to cancel a delegated mission: it stays on the host's map until its result arrives.
        /// GeoMission.Cancel and GeoPhoenixBaseDefenseMission.Cancel call this from TFTV's own Cancel patches
        /// (TFTVBaseDefenseGeoscape); the other overrides are patched below. Each override has to be stopped itself:
        /// skipping only base.Cancel() still runs the override's own clean-up (a story mission clears the site's
        /// mission and re-sets its story event, which then fires again).
        /// </summary>
        internal static bool AllowCancel(GeoMission mission)
        {
            if (!IsDelegated(mission))
            {
                return true;
            }
            TFTVLogger.Always($"[Coop] kept delegated mission {mission.MissionDef?.name} at site {mission.Site?.SiteId} from being cancelled; called from:\n{Environment.StackTrace}");
            return false;
        }

        [HarmonyPatch]
        internal static class GeoMission_CancelOverrides_patch
        {
            public static IEnumerable<MethodBase> TargetMethods()
            {
                yield return AccessTools.Method(typeof(GeoCustomMission), nameof(GeoMission.Cancel));
                yield return AccessTools.Method(typeof(GeoAncientSiteMission), nameof(GeoMission.Cancel));
                yield return AccessTools.Method(typeof(GeoSabotageZoneMission), nameof(GeoMission.Cancel));
                yield return AccessTools.Method(typeof(GeoStealAircraftMission), nameof(GeoMission.Cancel));
                yield return AccessTools.Method(typeof(GeoStealResearchMission), nameof(GeoMission.Cancel));
                yield return AccessTools.Method(typeof(GeoStealResourcesFromHavenMission), nameof(GeoMission.Cancel));
            }

            public static bool Prefix(GeoMission __instance)
            {
                try
                {
                    return AllowCancel(__instance);
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    return true;
                }
            }
        }

        [HarmonyPatch(typeof(GeoUpdateableMission), "Update")]
        internal static class GeoUpdateableMission_Update_patch
        {
            public static bool Prefix(GeoUpdateableMission __instance, ref NextUpdate __result)
            {
                try
                {
                    if (IsDelegated(__instance))
                    {
                        // timer frozen while the battle is played elsewhere; look again in a day
                        __result = NextUpdate.Days(1);
                        return false;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
                return true;
            }
        }

        // ------------------------------------------------------------ console

        public static class Commands
        {
            [ConsoleCommand(Command = "coop_delegate", Description = "Usage: coop_delegate [battle]. The next mission you launch is delegated instead of played (default route: snapshot).")]
            public static void Delegate(IConsole console, params string[] args)
            {
                string route = args.Any(a => a.Equals("battle", StringComparison.OrdinalIgnoreCase)) ? Battle : Snapshot;
                Arm(route);
                console.WriteLine("{0}", $"The next mission you launch will be delegated ({route}). coop_delegate_cancel to undo.");
            }

            [ConsoleCommand(Command = "coop_delegate_cancel", Description = "The next launch is played normally.")]
            public static void DelegateCancel(IConsole console)
            {
                _armedRoute = null;
                console.WriteLine("{0}", "The next launch is played normally.");
            }

            [ConsoleCommand(Command = "coop_delegations", Description = "Lists delegated missions in this campaign.")]
            public static void List(IConsole console)
            {
                if (Records.Count == 0)
                {
                    console.WriteLine("{0}", "No delegated missions.");
                }
                foreach (Record r in Records)
                {
                    console.WriteLine("{0}", $"{r.TicketId}: {r.MissionDef} at site {r.SiteId}, {r.Route}, squad {string.Join(", ", r.SquadNames)}");
                }
            }

            [ConsoleCommand(Command = "coop_undelegate", Description = "Usage: coop_undelegate ticketId. Takes a delegated mission back; any result for it will no longer import.")]
            public static void Undelegate(IConsole console, string ticketId)
            {
                Record r = FindByTicket(ticketId);
                if (r == null)
                {
                    console.WriteLine("{0}", $"No delegation {ticketId}.");
                    return;
                }
                Records.Remove(r);
                console.WriteLine("{0}", $"{r.MissionDef} at site {r.SiteId} is yours again.");
            }
        }
    }
}
