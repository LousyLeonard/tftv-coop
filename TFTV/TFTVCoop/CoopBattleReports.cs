using Base.Core;
using Base.Platforms;
using Base.Serialization;
using Base.UI.MessageBox;
using Base.Utils;
using Base.Utils.GameConsole;
using HarmonyLib;
using I2.Loc;
using Newtonsoft.Json;
using PhoenixPoint.Common.Game;
using PhoenixPoint.Common.Saves;
using PhoenixPoint.Common.View.ViewControllers;
using PhoenixPoint.Geoscape.Levels;
using PhoenixPoint.Common.View.ViewModules;
using PhoenixPoint.Geoscape.View.ViewStates;
using PhoenixPoint.Home.View;
using PhoenixPoint.Home.View.ViewModules;
using PhoenixPoint.Home.View.ViewStates;
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.UI;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// The hand-off around a delegated mission, through local folders (see CoopDelegation's folder notes):
    /// - campaign holder: results arriving in inbox\results are announced like a geoscape event (time pauses,
    ///   "A Battle Report has arrived. Debrief now?"); a REPORTS button on the geoscape keeps any put off for later;
    /// - player: a ticket arriving in inbox\tickets is offered on the main menu ("play it now?").
    /// CoopSync moves them through the campaign repo; coop_deliver stands in for it on one machine (outbox to inbox).
    /// </summary>
    internal static class CoopBattleReports
    {
        internal class Report
        {
            public string ResultPath;
            public string SidecarPath;
            public CoopDelegation.Record Record;
            public string Outcome;
        }

        private static readonly HashSet<string> _announced = new HashSet<string>(); // ticket IDs prompted since this geoscape loaded
        private static bool _prompting;
        private static bool _applying;

        // ------------------------------------------------------------ campaign holder: battle reports

        /// <summary>Called from TFTVGeoscape.OnGeoscapeStart.</summary>
        internal static void OnGeoscapeStart(GeoLevelController level)
        {
            _announced.Clear();
            _prompting = false;
            _applying = false;
            if (level != null && level.GetComponent<Watcher>() == null)
            {
                level.gameObject.AddComponent<Watcher>().Level = level;
            }
            CoopCampaign.OnGeoscapeStart(level);
        }

        /// <summary>Results in the inbox for a mission this campaign has delegated.</summary>
        internal static List<Report> Pending()
        {
            List<Report> reports = new List<Report>();
            if (!Directory.Exists(CoopDelegation.InboxResults))
            {
                return reports;
            }
            foreach (string json in Directory.GetFiles(CoopDelegation.InboxResults, "*.json"))
            {
                try
                {
                    string result = Path.ChangeExtension(json, SerializationComponent.DefaultExtension);
                    if (!File.Exists(result))
                    {
                        continue; // still arriving
                    }
                    CoopMissionTransfer.ResultSidecar sidecar = JsonConvert.DeserializeObject<CoopMissionTransfer.ResultSidecar>(File.ReadAllText(json));
                    CoopDelegation.Record record = CoopDelegation.FindByTicket(sidecar?.TicketId);
                    if (record == null)
                    {
                        continue; // not this campaign's, or already applied
                    }
                    reports.Add(new Report { ResultPath = result, SidecarPath = json, Record = record, Outcome = sidecar.PhoenixState });
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
            return reports.OrderBy(r => File.GetLastWriteTimeUtc(r.ResultPath)).ToList();
        }

        private static string Title(CoopDelegation.Record record) => string.IsNullOrEmpty(record.MissionTitle) ? record.MissionDef : record.MissionTitle;

        private static string OutcomeText(string state) =>
            state == "Won" ? "Mission accomplished" : state == "Lost" || state == "Defeated" ? "Mission failed" : state ?? "Outcome unknown";

        /// <summary>Checks the inbox every couple of seconds while this geoscape is open.</summary>
        private class Watcher : MonoBehaviour
        {
            internal GeoLevelController Level;

            private IEnumerator Start()
            {
                WaitForSecondsRealtime wait = new WaitForSecondsRealtime(2f);
                while (true)
                {
                    yield return wait;
                    try
                    {
                        Tick(Level);
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                }
            }
        }

        private static void Tick(GeoLevelController level)
        {
            if (level == null || level.View == null)
            {
                return;
            }
            // Battle Reports are the campaign holder's: a copy of the shared campaign without the lock gets none
            List<Report> pending = CoopCampaign.LoadedWithoutLock() ? new List<Report>() : Pending();
            CoopSync.RefreshButton(level);
            CoopPoolWorkshop.RefreshButton(level);
            ReportsButton.Refresh(level, pending.Count);

            if (_prompting || _applying || CoopDelegation.Busy || !(level.View.CurrentViewState is UIStateVehicleSelected))
            {
                return;
            }
            Report fresh = pending.FirstOrDefault(r => !_announced.Contains(r.Record.TicketId));
            if (fresh != null)
            {
                _announced.Add(fresh.Record.TicketId);
                Prompt(level, fresh);
            }
        }

        /// <summary>The event-style popup: time stops; DEBRIEF NOW applies the result, LATER keeps it under the REPORTS button.</summary>
        internal static void Prompt(GeoLevelController level, Report report)
        {
            _prompting = true;
            level.Timing.Paused = true;
            string squad = report.Record.SquadNames != null ? string.Join(", ", report.Record.SquadNames) : "";
            string text = $"A Battle Report has arrived.\n\n<b>{Title(report.Record)}</b>\n{OutcomeText(report.Outcome)}\n\nSquad: {squad}\n\nDebrief now?";
            Dictionary<MessageBoxButtons, string> labels = new Dictionary<MessageBoxButtons, string>
            {
                { MessageBoxButtons.Yes, "DEBRIEF NOW" },
                { MessageBoxButtons.No, "LATER" },
            };
            GameUtl.GetMessageBox().ShowSimplePrompt(text, MessageBoxIcon.Question, MessageBoxButtons.YesNo, labels, res =>
            {
                _prompting = false;
                if (res.DialogResult == MessageBoxResult.Yes)
                {
                    Apply(report);
                }
            });
        }

        private static void Apply(Report report)
        {
            _applying = true;
            GameUtl.GameComponent<PhoenixGame>().Timing.Start(ApplyCrt(report), (u, e) =>
            {
                _applying = false;
                TFTVLogger.Error(e);
                CoopMissionTransfer.Report($"debrief failed: {e.GetType().Name}: {e.Message} (details in TFTV.log)");
                return UpdateableExceptionAction.CatchAndStop;
            });
        }

        private static IEnumerator<NextUpdate> ApplyCrt(Report report)
        {
            yield return Timing.Current.Call(CoopMissionTransfer.ImportCrt(report.ResultPath, -1, keepFiles: true));
            if (CoopMissionTransfer.LastImportSucceeded)
            {
                MoveToDone(report.ResultPath);
                MoveToDone(report.SidecarPath);
            }
            _applying = false;
        }

        private static void MoveToDone(string path)
        {
            if (!File.Exists(path))
            {
                return;
            }
            Directory.CreateDirectory(CoopDelegation.DoneFolder);
            string target = Path.Combine(CoopDelegation.DoneFolder, Path.GetFileName(path));
            if (File.Exists(target))
            {
                File.Delete(target);
            }
            File.Move(path, target);
        }

        /// <summary>BATTLE REPORT(S) beside the geoscape's Bases button (after SYNC and CHARACTER POOL), shown and pulsing while reports wait.</summary>
        private static class ReportsButton
        {
            private static readonly CoopGeoButton _button = new CoopGeoButton("CoopReportsButton", "objective.png", OnClicked);

            internal static void Refresh(GeoLevelController level, int count)
            {
                _button.Show(level, count > 0, 2, "BATTLE", count == 1 ? "REPORT" : $"REPORTS ({count})", pulse: true);
            }

            private static void OnClicked()
            {
                GeoLevelController level = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
                Report report = Pending().FirstOrDefault();
                if (level != null && report != null && !_prompting && !_applying)
                {
                    Prompt(level, report);
                }
            }
        }

        // ------------------------------------------------------------ player: waiting tickets

        /// <summary>Tickets waiting in the inbox for this player (ticket save + its .json).</summary>
        internal static List<CoopDelegation.Record> WaitingTickets()
        {
            List<CoopDelegation.Record> tickets = new List<CoopDelegation.Record>();
            if (!Directory.Exists(CoopDelegation.InboxTickets))
            {
                return tickets;
            }
            foreach (string json in Directory.GetFiles(CoopDelegation.InboxTickets, "*.json").OrderBy(File.GetLastWriteTimeUtc))
            {
                try
                {
                    if (!File.Exists(Path.ChangeExtension(json, SerializationComponent.DefaultExtension)))
                    {
                        continue;
                    }
                    CoopDelegation.Record record = JsonConvert.DeserializeObject<CoopDelegation.Record>(File.ReadAllText(json));
                    if (record?.TicketSave != null)
                    {
                        tickets.Add(record);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
            return tickets;
        }

        /// <summary>
        /// LOAD COOP GAME on the main menu, under Load Game: the game's own load screen, listing only the
        /// tickets waiting in the inbox. The normal Load Game list hides ticket saves.
        /// </summary>
        internal static class TicketMenu
        {
            private const string Label = "LOAD COOP GAME";
            private static PhoenixGeneralButton _button;
            private static PhoenixGeneralButton _loadGame;
            private static Text _label;

            /// <summary>Set while the main menu's load screen is open; Tickets when opened from LOAD COOP GAME.</summary>
            internal static bool LoadScreenOpen;
            internal static bool TicketMode;
            private static Text _title;
            private static string _titleText;

            /// <summary>Called from TFTV's HomeScreenView.InitView patch.</summary>
            internal static void OnMainMenu(HomeScreenView view)
            {
                CoopCampaign.OnMainMenu();
                UIModuleMainMenuButtons menu = view.HomeScreenModules.MainMenuButtonsModule;
                _loadGame = menu.LoadGameButton;
                if (_button == null)
                {
                    GameObject clone = UnityEngine.Object.Instantiate(_loadGame.gameObject, _loadGame.transform.parent, worldPositionStays: false);
                    clone.name = "CoopLoadTacticalMissionButton";
                    clone.transform.SetSiblingIndex(_loadGame.transform.GetSiblingIndex() + 1);
                    _button = clone.GetComponent<PhoenixGeneralButton>();
                    _button.PointerClicked = OnClicked; // handlers aren't copied by Instantiate
                    foreach (HotkeyController hotkey in clone.GetComponentsInChildren<HotkeyController>(true))
                    {
                        hotkey.enabled = false;
                        UnityEngine.Object.Destroy(hotkey);
                    }
                    foreach (Localize localize in clone.GetComponentsInChildren<Localize>(true))
                    {
                        localize.enabled = false;
                    }
                    _label = clone.GetComponentsInChildren<Text>(true).FirstOrDefault(t => t.gameObject.activeSelf);
                    _settingsButton = MenuButton("CoopSettingsButton", SettingsLabel, clone.transform.GetSiblingIndex() + 1, () => CoopSettingsScreen.Open(_loadGame));
                    // the menu stays open while tickets arrive (sync, coop_deliver): check every couple of seconds
                    _loadGame.transform.parent.gameObject.AddComponent<MenuWatcher>();
                    // the menu's row was getting long: it wraps onto two rows, in the same order
                    CoopMenuRows.Build(_loadGame);
                    TFTVLogger.Always("[Coop] LOAD COOP GAME button created");
                }
                Refresh();
            }

            internal static void Refresh()
            {
                if (_button == null)
                {
                    return;
                }
                int count = WaitingTickets().Count;
                if (!_button.gameObject.activeSelf)
                {
                    _button.gameObject.SetActive(true); // always offered; the list is empty when nothing waits
                }
                // coop games come through the campaign repo: until coop is set up the option is dimmed and opens COOP SETTINGS
                bool configured = CoopSync.Configured;
                if (_label != null && !_opening)
                {
                    _label.text = count > 1 ? $"{Label} ({count})" : Label;
                    _label.color = configured ? Color.white : new Color(1f, 1f, 1f, 0.35f);
                }
            }

            private const string SettingsLabel = "COOP SETTINGS";
            private static PhoenixGeneralButton _settingsButton;

            /// <summary>Another main-menu button like Load Game, placed at siblingIndex.</summary>
            private static PhoenixGeneralButton MenuButton(string name, string text, int siblingIndex, Action onClick)
            {
                GameObject clone = UnityEngine.Object.Instantiate(_loadGame.gameObject, _loadGame.transform.parent, worldPositionStays: false);
                clone.name = name;
                clone.transform.SetSiblingIndex(siblingIndex);
                PhoenixGeneralButton button = clone.GetComponent<PhoenixGeneralButton>();
                button.PointerClicked = () =>
                {
                    try
                    {
                        onClick();
                    }
                    catch (Exception e)
                    {
                        TFTVLogger.Error(e);
                    }
                };
                foreach (HotkeyController hotkey in clone.GetComponentsInChildren<HotkeyController>(true))
                {
                    hotkey.enabled = false;
                    UnityEngine.Object.Destroy(hotkey);
                }
                foreach (Localize localize in clone.GetComponentsInChildren<Localize>(true))
                {
                    localize.enabled = false;
                }
                Text label = clone.GetComponentsInChildren<Text>(true).FirstOrDefault(t => t.gameObject.activeSelf);
                if (label != null)
                {
                    label.text = text;
                }
                clone.SetActive(true);
                return button;
            }

            private class MenuWatcher : MonoBehaviour
            {
                private IEnumerator Start()
                {
                    WaitForSecondsRealtime wait = new WaitForSecondsRealtime(2f);
                    while (true)
                    {
                        yield return wait;
                        try
                        {
                            Refresh();
                        }
                        catch (Exception e)
                        {
                            TFTVLogger.Error(e);
                        }
                    }
                }
            }

            private static bool _opening;

            private static void OnClicked()
            {
                if (_opening)
                {
                    return; // already fetching tickets
                }
                if (!CoopSync.Configured)
                {
                    CoopSettingsScreen.Open(_loadGame); // dimmed: set coop up first
                    return;
                }
                _opening = true;
                GameUtl.GameComponent<PhoenixGame>().Timing.Start(OpenCrt(), (u, e) =>
                {
                    _opening = false;
                    TicketMode = false;
                    TFTVLogger.Error(e);
                    return UpdateableExceptionAction.CatchAndStop;
                });
            }

            /// <summary>Makes each waiting ticket one of this player's saves, then opens the load screen in ticket mode.</summary>
            private static IEnumerator<NextUpdate> OpenCrt()
            {
                // fetch new tickets first
                if (_label != null) _label.text = "SYNCING...";
                yield return Timing.Current.Call(CoopSync.SyncCrt(10f, new ByRef<bool>()));
                _opening = false;
                Refresh();
                PhoenixGame game = GameUtl.GameComponent<PhoenixGame>();
                string saveFolder = GameUtl.GameComponent<PlatformComponent>().Platform.GetPlatformData().GetFilePathRoot();
                Dictionary<string, PPSavegameMetaData> allSaves = (Dictionary<string, PPSavegameMetaData>)AccessTools.Field(typeof(PhoenixSaveManager), "_allSaves").GetValue(game.SaveManager);
                foreach (CoopDelegation.Record record in WaitingTickets())
                {
                    string ticket = Path.Combine(CoopDelegation.InboxTickets, record.TicketSave + SerializationComponent.DefaultExtension);
                    File.Copy(ticket, Path.Combine(saveFolder, record.TicketSave + SerializationComponent.DefaultExtension), true);
                    ByRef<SavegameMetaData> meta = new ByRef<SavegameMetaData>();
                    yield return Timing.Current.Call(game.SaveManager.GetSaveGame(record.TicketSave, meta));
                    if (meta.Value is PPSavegameMetaData save)
                    {
                        allSaves[save.Name] = save; // into the list the load screen shows, without rescanning every save
                    }
                    else
                    {
                        TFTVLogger.Always($"[Coop] ticket save {record.TicketSave} could not be read after copying it to {saveFolder}");
                    }
                }
                yield return Timing.Current.Call(CoopCampaign.PrepareForLoadCrt(allSaves));
                TicketMode = true;
                _loadGame.PointerClicked?.Invoke(); // the main menu opens its load screen as for Load Game
            }

            /// <summary>The name a ticket's slot shows: its aircraft and mission, and "(yours)" for a ticket this player delegated; null for other saves.</summary>
            internal static string SlotName(PPSavegameMetaData save)
            {
                if (TicketMode && CoopCampaign.IsCampaignEntry(save))
                {
                    return CoopCampaign.SlotName();
                }
                if (!TicketMode || save?.Name == null || !save.Name.StartsWith("coop_ticket_"))
                {
                    return null;
                }
                CoopDelegation.Record record = WaitingTickets().FirstOrDefault(r => r.TicketSave == save.Name);
                if (record == null)
                {
                    return null;
                }
                string name = record.DisplayName ?? CoopDelegation.TicketDisplayName(record);
                return Yours(record) ? name + " (yours)" : name;
            }

            /// <summary>Whether this player delegated the ticket: the sync keeps what it sent in outbox\sent.</summary>
            internal static bool Yours(CoopDelegation.Record record)
            {
                string file = record.TicketSave + SerializationComponent.DefaultExtension;
                return File.Exists(Path.Combine(CoopMissionTransfer.CoopFolder, "outbox", "sent", file))
                    || File.Exists(Path.Combine(CoopDelegation.TicketFolder, file));
            }

            /// <summary>Whether the load screen lists this save.</summary>
            internal static bool Listed(SavegameMetaData save)
            {
                bool ticket = save?.Name != null && save.Name.StartsWith("coop_ticket_");
                if (CoopCampaign.IsCampaignEntry(save))
                {
                    return TicketMode; // the shared campaign, for its holder: only in LOAD COOP GAME
                }
                if (!TicketMode)
                {
                    return !ticket;
                }
                return ticket && WaitingTickets().Any(r => r.TicketSave == save.Name);
            }

            internal static void OnLoadScreenOpened(UIModuleSaveGame module)
            {
                LoadScreenOpen = true;
                if (!TicketMode || _loadGame == null)
                {
                    return;
                }
                // the screen's title reads like the Load Game button; say what this list is
                string loadText = _loadGame.GetComponentsInChildren<Text>(true).FirstOrDefault(t => t.gameObject.activeSelf)?.text;
                _title = module.GetComponentsInChildren<Text>(true)
                    .FirstOrDefault(t => loadText != null && string.Equals(t.text?.Trim(), loadText.Trim(), StringComparison.OrdinalIgnoreCase)
                        && t.GetComponentInParent<UIModuleSaveGameSlot>() == null);
                if (_title != null)
                {
                    _titleText = _title.text;
                    Localize localize = _title.GetComponent<Localize>();
                    if (localize != null) localize.enabled = false;
                    _title.text = Label;
                }
            }

            internal static void OnLoadScreenClosed()
            {
                LoadScreenOpen = false;
                TicketMode = false;
                if (_title != null)
                {
                    _title.text = _titleText;
                    Localize localize = _title.GetComponent<Localize>();
                    if (localize != null) localize.enabled = true;
                    _title = null;
                }
            }
        }

        /// <summary>In the ticket list, a ticket slot shows its aircraft and mission instead of coop_ticket_<id>, and says when it is your own.</summary>
        [HarmonyPatch(typeof(UIModuleSaveGameSlot), nameof(UIModuleSaveGameSlot.InitUsedSaveSlot))]
        internal static class UIModuleSaveGameSlot_InitUsedSaveSlot_patch
        {
            public static void Postfix(UIModuleSaveGameSlot __instance, PPSavegameMetaData data)
            {
                try
                {
                    CoopCampaign.DecorateSlot(__instance, data);
                    string name = TicketMenu.SlotName(data);
                    if (name != null && __instance.SaveNameField != null)
                    {
                        __instance.SaveNameField.text = name;
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(PhoenixSaveManager), nameof(PhoenixSaveManager.GetSaves))]
        internal static class PhoenixSaveManager_GetSaves_patch
        {
            public static void Postfix(ref IEnumerable<SavegameMetaData> __result)
            {
                try
                {
                    if (TicketMenu.LoadScreenOpen)
                    {
                        __result = __result.Where(TicketMenu.Listed).ToList();
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(UIStateHomeLoadGame), "PushState")]
        internal static class UIStateHomeLoadGame_PushState_patch
        {
            public static void Prefix(UIStateHomeLoadGame __instance)
            {
                try
                {
                    UIModulePauseScreen pause = Traverse.Create(__instance).Property("_pauseScreenModule").GetValue<UIModulePauseScreen>();
                    TicketMenu.OnLoadScreenOpened(pause?.LoadGameModule);
                }
                catch (Exception e)
                {
                    TicketMenu.LoadScreenOpen = true;
                    TFTVLogger.Error(e);
                }
            }
        }

        [HarmonyPatch(typeof(UIStateHomeLoadGame), "ExitState")]
        internal static class UIStateHomeLoadGame_ExitState_patch
        {
            public static void Postfix()
            {
                try
                {
                    TicketMenu.OnLoadScreenClosed();
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>Called when a ticket's battle has been exported: the ticket is done.</summary>
        internal static void TicketPlayed(string ticketId)
        {
            if (ticketId == null || !Directory.Exists(CoopDelegation.InboxTickets))
            {
                return;
            }
            foreach (string file in Directory.GetFiles(CoopDelegation.InboxTickets, "*" + ticketId + ".*"))
            {
                MoveToDone(file);
            }
        }

        // ------------------------------------------------------------ stand-in for the sync, on one machine

        public static class Commands
        {
            [ConsoleCommand(Command = "coop_deliver", Description = "Stands in for the sync on one machine: moves tickets and battle results from coop\\outbox to coop\\inbox.")]
            public static void CoopDeliver(IConsole console)
            {
                try
                {
                    int tickets = Move(CoopDelegation.TicketFolder, CoopDelegation.InboxTickets);
                    int results = Move(CoopDelegation.OutboxResults, CoopDelegation.InboxResults);
                    console.WriteLine("{0}", $"Delivered {tickets} ticket file(s) and {results} result file(s) to {Path.Combine(CoopMissionTransfer.CoopFolder, "inbox")}.");
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    console.WriteLine("{0}", $"coop_deliver failed: {e.Message}");
                }
            }

            [ConsoleCommand(Command = "coop_requeue", Description = "For testing: puts the most recently finished ticket and battle result from coop\\inbox\\done back in the inbox.")]
            public static void CoopRequeue(IConsole console)
            {
                try
                {
                    if (!Directory.Exists(CoopDelegation.DoneFolder))
                    {
                        console.WriteLine("{0}", "Nothing in coop\\inbox\\done.");
                        return;
                    }
                    List<string> moved = new List<string>();
                    foreach (var (prefix, target) in new[] { ("coop_ticket_", CoopDelegation.InboxTickets), ("result_", CoopDelegation.InboxResults) })
                    {
                        string newest = Directory.GetFiles(CoopDelegation.DoneFolder, prefix + "*.json").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault();
                        if (newest == null)
                        {
                            continue;
                        }
                        Directory.CreateDirectory(target);
                        foreach (string file in new[] { newest, Path.ChangeExtension(newest, SerializationComponent.DefaultExtension) }.Where(File.Exists))
                        {
                            File.Copy(file, Path.Combine(target, Path.GetFileName(file)), true);
                        }
                        moved.Add(Path.GetFileNameWithoutExtension(newest));
                    }
                    console.WriteLine("{0}", moved.Count == 0 ? "Nothing to requeue." : "Back in the inbox: " + string.Join(", ", moved));
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                    console.WriteLine("{0}", $"coop_requeue failed: {e.Message}");
                }
            }

            private static int Move(string from, string to)
            {
                if (!Directory.Exists(from))
                {
                    return 0;
                }
                Directory.CreateDirectory(to);
                int count = 0;
                foreach (string file in Directory.GetFiles(from))
                {
                    string target = Path.Combine(to, Path.GetFileName(file));
                    if (File.Exists(target))
                    {
                        File.Delete(target);
                    }
                    File.Move(file, target);
                    count++;
                }
                return count;
            }
        }
    }
}
