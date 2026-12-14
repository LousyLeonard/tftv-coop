using Base.Core;
using Base.Utils;
using Base.Utils.GameConsole;
using PhoenixPoint.Common.Game;
using PhoenixPoint.Geoscape.Levels;
using System;
using System.Collections.Generic;
using System.IO;
using TFTV.TFTVCoop.Net;
using UnityEngine;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// The game's side of syncing with the campaign repo: one CoopSyncService on a background thread for the whole game
    /// (git and ssh run as hidden child processes), set up in COOP SETTINGS on the main menu.
    /// It syncs every 45 seconds, and at once on SYNC, a save of the campaign, LOAD COOP GAME and campaign actions.
    /// Closing the game hands the campaign back first; a hand-back that didn't happen (a crash) is done at the next start.
    /// </summary>
    internal static class CoopSync
    {
        private static CoopSyncService _service;
        private static long _lastAsked;

        /// <summary>The service, started on first use (the main menu).</summary>
        internal static CoopSyncService Service
        {
            get
            {
                if (_service == null)
                {
                    CoopGit.BundledFolder = TFTVMain.ModDirectory;
                    // the game has just started: a lock this player still holds is left from a session that ended without handing back
                    _service = new CoopSyncService(LoadSettings(), handBackIfHeld: true);
                    _service.Log = line => TFTVLogger.Always("[Coop] sync " + line);
                    _service.Start();
                    Application.wantsToQuit += WantsToQuit;
                    TFTVLogger.Always($"[Coop] sync started ({(_service.Settings.Configured ? _service.Settings.RepoUrl + " as " + _service.Settings.PlayerName : "not set up")}; git: {CoopGit.Executable})");
                }
                return _service;
            }
        }

        /// <summary>This player's settings, with the coop folder always the game's own.</summary>
        internal static CoopNetSettings LoadSettings()
        {
            CoopNetSettings settings;
            try
            {
                settings = CoopNetSettings.Load();
            }
            catch (Exception e)
            {
                TFTVLogger.Always($"[Coop] coop settings unreadable, starting fresh: {e.Message}");
                settings = new CoopNetSettings();
            }
            settings.CoopFolder = CoopMissionTransfer.CoopFolder;
            return settings;
        }

        internal static void SaveSettings(CoopNetSettings settings)
        {
            settings.CoopFolder = CoopMissionTransfer.CoopFolder;
            settings.Save();
            Service.UpdateSettings(settings.Copy());
        }

        internal static bool Configured => Service.Settings.Configured;

        internal static void RequestSync()
        {
            _lastAsked = Service.SyncNow();
        }

        internal static bool Syncing => Service.Busy || (_lastAsked > 0 && !Service.Done(_lastAsked));

        /// <summary>Asks for a sync and waits for it (up to timeoutSeconds); done.Value is false on timeout or when not set up.</summary>
        internal static IEnumerator<NextUpdate> SyncCrt(float timeoutSeconds, ByRef<bool> done, CampaignAction action = CampaignAction.None)
        {
            done.Value = false;
            if (!Configured)
            {
                yield break;
            }
            long ticket = action == CampaignAction.None ? Service.SyncNow() : Service.Request(action);
            _lastAsked = ticket;
            DateTime until = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (DateTime.UtcNow < until)
            {
                yield return NextUpdate.NextFrame; // real time: game timers stand still on the main menu and while paused
                if (Service.Done(ticket))
                {
                    done.Value = true;
                    yield break;
                }
            }
        }

        internal static string Describe()
        {
            CoopSyncService service = Service;
            if (!service.Settings.Configured)
            {
                return "NOT SET UP";
            }
            if (Syncing)
            {
                return "SYNCING...";
            }
            CoopSyncEngine.Outcome last = service.LastOutcome;
            if (last == null)
            {
                return "NOT YET";
            }
            if (!last.Ok)
            {
                return "FAILED";
            }
            double seconds = (DateTime.UtcNow - service.LastSyncUtc).TotalSeconds;
            return seconds < 60 ? "JUST NOW" : seconds < 3600 ? $"{(int)(seconds / 60)} MIN AGO" : $"{(int)(seconds / 3600)} H AGO";
        }

        // ------------------------------------------------------------ closing the game

        private static bool _quitReady;

        /// <summary>
        /// Before the game closes: the holder hands the campaign back (with their last save), and whatever waits in the outbox
        /// goes out. The game stays open for that (a few seconds, at most 30), then closes itself.
        /// </summary>
        private static bool WantsToQuit()
        {
            try
            {
                if (_quitReady || _service == null || !_service.Settings.Configured)
                {
                    return true;
                }
                bool holder = _service.Campaign?.HolderIsMe == true || CoopCampaign.Read()?.HolderIsMe == true;
                bool outbox = new CoopSyncEngine(_service.Settings).OutboxPending();
                if (!holder && !outbox)
                {
                    return true;
                }
                _quitReady = true; // whatever happens next, the second Quit goes through
                TFTVLogger.Always($"[Coop] closing the game: {(holder ? "handing the campaign back" : "sending the outbox")} first");
                GameUtl.GetMessageBox()?.ShowSimplePrompt(holder ? "Handing the coop campaign back..." : "Sending coop files...",
                    Base.UI.MessageBox.MessageBoxIcon.Information, Base.UI.MessageBox.MessageBoxButtons.OK, null);
                CoopSyncService service = _service;
                System.Threading.Thread worker = new System.Threading.Thread(() =>
                {
                    service.Stop(TimeSpan.FromSeconds(20));
                    CoopSyncEngine.Outcome outcome = service.RunNow(holder ? CampaignAction.HandBack : CampaignAction.None, TimeSpan.FromSeconds(5));
                    TFTVLogger.Always($"[Coop] on closing: {(outcome == null ? "a sync under way didn't finish" : (outcome.Ok ? "ok: " : "FAILED (finished at the next start): ") + outcome.Message)}");
                }) { IsBackground = true, Name = "tftv-coop quit" };
                worker.Start();
                GameUtl.GameComponent<PhoenixGame>().Timing.Start(QuitWhenDoneCrt(worker));
                return false;
            }
            catch (Exception e)
            {
                TFTVLogger.Error(e);
                return true;
            }
        }

        private static IEnumerator<NextUpdate> QuitWhenDoneCrt(System.Threading.Thread worker)
        {
            DateTime until = DateTime.UtcNow.AddSeconds(45);
            while (worker.IsAlive && DateTime.UtcNow < until)
            {
                yield return NextUpdate.NextFrame;
            }
            Application.Quit();
        }

        // ------------------------------------------------------------ geoscape SYNC button

        private static readonly CoopGeoButton _button = new CoopGeoButton("CoopSyncButton", "coop_sync.png", OnClicked);

        /// <summary>Called from the Battle Reports watcher every couple of seconds.</summary>
        internal static void RefreshButton(GeoLevelController level)
        {
            _button.Show(level, true, 0, "SYNC", Describe(), pulse: Syncing);
        }

        private static void OnClicked()
        {
            if (!Configured)
            {
                GameUtl.GetMessageBox().ShowSimplePrompt("Coop isn't set up yet, so nothing can be sent or received.\n\nSet it up in COOP SETTINGS on the main menu.",
                    Base.UI.MessageBox.MessageBoxIcon.Information, Base.UI.MessageBox.MessageBoxButtons.OK, null);
                return;
            }
            CoopSyncEngine.Outcome last = Service.LastOutcome;
            if (last != null && !last.Ok && !Syncing)
            {
                TFTVLogger.Always($"[Coop] last sync failed: {last.Message}");
            }
            RequestSync();
            RefreshButton(GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>());
        }

        // ------------------------------------------------------------ console

        public static class Commands
        {
            [ConsoleCommand(Command = "coop_sync", Description = "Syncs tickets, battle results and the shared campaign with the campaign repo now, and reports the outcome.")]
            public static void CoopSyncCommand(IConsole console)
            {
                Run(console, CampaignAction.None);
            }

            [ConsoleCommand(Command = "coop_takeover", Description = "Takes the shared campaign, even from the player holding it (they lose what they haven't saved). Then load it from LOAD COOP GAME.")]
            public static void CoopTakeOverCommand(IConsole console)
            {
                Run(console, CampaignAction.TakeOver);
            }

            [ConsoleCommand(Command = "coop_handback", Description = "Hands the shared campaign back now, with your last save of it.")]
            public static void CoopHandBackCommand(IConsole console)
            {
                Run(console, CampaignAction.HandBack);
            }

            [ConsoleCommand(Command = "coop_breaklock", Description = "Frees the shared campaign without taking it (the holder's later saves are no longer sent).")]
            public static void CoopBreakLockCommand(IConsole console)
            {
                Run(console, CampaignAction.Break);
            }

            private static void Run(IConsole console, CampaignAction action)
            {
                try
                {
                    if (!Configured)
                    {
                        console.WriteLine("{0}", "Coop isn't set up: see COOP SETTINGS on the main menu.");
                        return;
                    }
                    console.WriteLine("{0}", "Syncing...");
                    GameUtl.GameComponent<PhoenixGame>().Timing.Start(ReportCrt(console, action));
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            private static IEnumerator<NextUpdate> ReportCrt(IConsole console, CampaignAction action)
            {
                ByRef<bool> done = new ByRef<bool>();
                yield return Timing.Current.Call(SyncCrt(60f, done, action));
                CoopSyncEngine.Outcome last = Service.LastOutcome;
                console.WriteLine("{0}", !done.Value || last == null ? "No outcome within 60 seconds: see the TFTV log."
                    : last.Ok ? $"Synced: {last.NewTickets} new ticket(s), {last.NewResults} new result(s). {last.Message}"
                    : $"Sync failed: {last.Message}");
            }
        }
    }
}
