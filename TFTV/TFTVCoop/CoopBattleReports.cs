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
    /// coop_deliver stands in for the launcher on one machine: it moves outbox to inbox.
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
            List<Report> pending = Pending();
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

        /// <summary>
        /// A BATTLE REPORT(S) button beside the geoscape's Bases button, shown while reports wait, pulsing orange.
        /// Built from TFTV's Recruits button (same top label / icon / bottom label layout), or from Bases if that is missing.
        /// </summary>
        private static class ReportsButton
        {
            private const string Name = "CoopReportsButton";
            private static PhoenixGeneralButton _button;
            private static Text _top;
            private static Text _bottom;

            internal static void Refresh(GeoLevelController level, int count)
            {
                if (_button == null)
                {
                    if (count == 0)
                    {
                        return;
                    }
                    Create(level);
                    if (_button == null)
                    {
                        return;
                    }
                }
                bool show = count > 0;
                if (_button.gameObject.activeSelf != show)
                {
                    _button.gameObject.SetActive(show);
                }
                if (show)
                {
                    Place();
                    if (_top != null) _top.text = "BATTLE";
                    if (_bottom != null) _bottom.text = count == 1 ? "REPORT" : $"REPORTS ({count})";
                }
            }

            private static PhoenixGeneralButton Bases(GeoLevelController level) => level.View.GeoscapeModules.BaseManagementModule?.OpenModuleButton;

            private static void Create(GeoLevelController level)
            {
                PhoenixGeneralButton bases = Bases(level);
                if (bases == null)
                {
                    return;
                }
                Transform recruits = bases.transform.parent.Find("UIButton_Icon_Recruits");
                GameObject template = recruits != null ? recruits.gameObject : bases.gameObject;
                GameObject clone = UnityEngine.Object.Instantiate(template, bases.transform.parent, worldPositionStays: false);
                clone.name = Name;
                clone.SetActive(true);
                _button = clone.GetComponent<PhoenixGeneralButton>();

                foreach (HotkeyController hotkey in clone.GetComponentsInChildren<HotkeyController>(true))
                {
                    if (hotkey.HotkeyIcon != null) hotkey.HotkeyIcon.gameObject.SetActive(false);
                    if (hotkey.HotkeyText != null) hotkey.HotkeyText.gameObject.SetActive(false);
                    hotkey.enabled = false;
                    UnityEngine.Object.Destroy(hotkey);
                }
                foreach (Localize localize in clone.GetComponentsInChildren<Localize>(true))
                {
                    localize.enabled = false;
                }

                List<Text> texts = clone.GetComponentsInChildren<Text>(true).ToList();
                _top = texts.FirstOrDefault(t => t.name == "Label_Top");
                _bottom = texts.FirstOrDefault(t => t.name == "Label_Bottom");
                if (_top == null)
                {
                    // the Bases layout: one label
                    _bottom = texts.FirstOrDefault(t => t.gameObject.activeSelf);
                }
                foreach (Text other in texts.Where(t => t != _top && t != _bottom))
                {
                    other.text = "";
                }

                Image icon = (clone.transform.Find("Group/TFTV_ContentStack/Image_Icon")
                    ?? clone.transform.Find("Group/TFTV_VerticalStack/Image_Icon")
                    ?? clone.transform.Find("Group/Image_Icon"))?.GetComponent<Image>();
                Sprite sprite = Helper.CreateSpriteFromImageFile("objective.png");
                if (icon != null && sprite != null)
                {
                    icon.sprite = sprite;
                    icon.preserveAspect = true;
                }

                if (_button.BaseButton != null)
                {
                    _button.BaseButton.onClick.RemoveAllListeners(); // the clone mustn't open Bases or the recruits overlay
                    _button.BaseButton.onClick.AddListener(OnClicked);
                }
                _button.PointerClicked = null;
                clone.AddComponent<Pulse>().Init(icon, _top, _bottom);
                TFTVLogger.Always($"[Coop] Battle Reports button created from {template.name}");
            }

            /// <summary>Left of the Bases button, and of TFTV's Recruits button when that one is shown.</summary>
            private static void Place()
            {
                GeoLevelController level = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
                PhoenixGeneralButton bases = level == null ? null : Bases(level);
                if (bases == null)
                {
                    return;
                }
                RectTransform baseRect = (RectTransform)bases.transform;
                RectTransform rect = (RectTransform)_button.transform;
                Transform recruits = bases.transform.parent.Find("UIButton_Icon_Recruits");
                int slots = recruits != null && recruits.gameObject.activeSelf ? 2 : 1;
                rect.anchorMin = baseRect.anchorMin;
                rect.anchorMax = baseRect.anchorMax;
                rect.pivot = baseRect.pivot;
                rect.sizeDelta = baseRect.sizeDelta;
                rect.anchoredPosition = baseRect.anchoredPosition + new Vector2(-(baseRect.sizeDelta.x + 16f) * slots, 0f);
            }

            private static void OnClicked()
            {
                try
                {
                    GeoLevelController level = GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>();
                    Report report = Pending().FirstOrDefault();
                    if (level != null && report != null && !_prompting && !_applying)
                    {
                        Prompt(level, report);
                    }
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }
        }

        /// <summary>Pulses the button's icon and labels between white and TFTV orange while it is shown.</summary>
        private class Pulse : MonoBehaviour
        {
            private static readonly Color Orange = new Color32(210, 138, 48, 255);
            private Graphic[] _graphics;

            internal void Init(params Graphic[] graphics)
            {
                _graphics = graphics.Where(g => g != null).ToArray();
            }

            private void Update()
            {
                if (_graphics == null)
                {
                    return;
                }
                float t = (Mathf.Sin(Time.unscaledTime * 4f) + 1f) / 2f;
                Color color = Color.Lerp(Color.white, Orange, t);
                foreach (Graphic graphic in _graphics)
                {
                    graphic.color = color;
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
        /// LOAD TACTICAL MISSION on the main menu, under Load Game: the game's own load screen, listing only the
        /// tickets waiting in the inbox. The normal Load Game list hides ticket saves.
        /// </summary>
        internal static class TicketMenu
        {
            private const string Label = "LOAD TACTICAL MISSION";
            private static PhoenixGeneralButton _button;
            private static PhoenixGeneralButton _loadGame;
            private static Text _label;

            /// <summary>Set while the main menu's load screen is open; Tickets when opened from LOAD TACTICAL MISSION.</summary>
            internal static bool LoadScreenOpen;
            internal static bool TicketMode;
            private static Text _title;
            private static string _titleText;

            /// <summary>Called from TFTV's HomeScreenView.InitView patch.</summary>
            internal static void OnMainMenu(HomeScreenView view)
            {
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
                    // the menu stays open while tickets arrive (launcher, coop_deliver): check every couple of seconds
                    _loadGame.transform.parent.gameObject.AddComponent<MenuWatcher>();
                    TFTVLogger.Always("[Coop] LOAD TACTICAL MISSION button created");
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
                if (_label != null)
                {
                    _label.text = count > 1 ? $"{Label} ({count})" : Label;
                }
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

            private static void OnClicked()
            {
                GameUtl.GameComponent<PhoenixGame>().Timing.Start(OpenCrt(), (u, e) =>
                {
                    TicketMode = false;
                    TFTVLogger.Error(e);
                    return UpdateableExceptionAction.CatchAndStop;
                });
            }

            /// <summary>Makes each waiting ticket one of this player's saves, then opens the load screen in ticket mode.</summary>
            private static IEnumerator<NextUpdate> OpenCrt()
            {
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
                TicketMode = true;
                _loadGame.PointerClicked?.Invoke(); // the main menu opens its load screen as for Load Game
            }

            /// <summary>Whether the load screen lists this save.</summary>
            internal static bool Listed(SavegameMetaData save)
            {
                bool ticket = save?.Name != null && save.Name.StartsWith("coop_ticket_");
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

        // ------------------------------------------------------------ stand-in for the launcher

        public static class Commands
        {
            [ConsoleCommand(Command = "coop_deliver", Description = "Stands in for the launcher on one machine: moves tickets and battle results from coop\\outbox to coop\\inbox.")]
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
