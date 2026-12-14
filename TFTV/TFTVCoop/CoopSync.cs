using Base.Core;
using Base.Utils;
using Base.Utils.GameConsole;
using Newtonsoft.Json;
using PhoenixPoint.Common.Game;
using PhoenixPoint.Geoscape.Levels;
using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace TFTV.TFTVCoop
{
    /// <summary>
    /// Talks to the launcher through two files in coop\sync; the mod never touches the network.
    /// - request: written by the mod to ask for a sync now (the launcher otherwise syncs on its own every minute or so);
    /// - status.json: written by the launcher, with a heartbeat while it runs and the outcome of its last sync.
    /// </summary>
    internal static class CoopSync
    {
        internal class Status
        {
            public DateTime HeartbeatUtc;
            public DateTime LastSyncUtc;
            public bool Ok;
            public string Message;
            public int NewTickets;
            public int NewResults;
            public string Player;
            public string Repo;
        }

        internal static string Folder => Path.Combine(CoopMissionTransfer.CoopFolder, "sync");
        private static string RequestPath => Path.Combine(Folder, "request");
        private static string StatusPath => Path.Combine(Folder, "status.json");

        private static DateTime _requestedUtc = DateTime.MinValue;

        internal static Status Read()
        {
            try
            {
                return File.Exists(StatusPath) ? JsonConvert.DeserializeObject<Status>(File.ReadAllText(StatusPath)) : null;
            }
            catch (Exception)
            {
                return null; // being rewritten by the launcher
            }
        }

        internal static bool LauncherRunning(Status status) => status != null && (DateTime.UtcNow - status.HeartbeatUtc.ToUniversalTime()).TotalSeconds < 20;

        /// <summary>Whether a sync asked for is still under way.</summary>
        internal static bool Syncing(Status status) => _requestedUtc > DateTime.MinValue && (status == null || status.LastSyncUtc.ToUniversalTime() < _requestedUtc)
            && (DateTime.UtcNow - _requestedUtc).TotalSeconds < 60;

        internal static void RequestSync()
        {
            Directory.CreateDirectory(Folder);
            _requestedUtc = DateTime.UtcNow;
            File.WriteAllText(RequestPath, _requestedUtc.ToString("o"));
            TFTVLogger.Always("[Coop] sync requested");
        }

        /// <summary>Asks for a sync and waits for it (up to timeoutSeconds); done.Value is false on timeout or with no launcher.</summary>
        internal static IEnumerator<NextUpdate> SyncCrt(float timeoutSeconds, ByRef<bool> done)
        {
            done.Value = false;
            if (!LauncherRunning(Read()))
            {
                yield break;
            }
            RequestSync();
            DateTime until = DateTime.UtcNow.AddSeconds(timeoutSeconds);
            while (DateTime.UtcNow < until)
            {
                yield return NextUpdate.NextFrame; // real time: game timers stand still on the main menu and while paused
                if (Time.frameCount % 10 == 0 && !Syncing(Read()))
                {
                    done.Value = true;
                    yield break;
                }
            }
        }

        internal static string Describe(Status status)
        {
            if (!LauncherRunning(status))
            {
                return "LAUNCHER OFF";
            }
            if (Syncing(status))
            {
                return "SYNCING...";
            }
            if (status.LastSyncUtc == default)
            {
                return "NOT YET";
            }
            if (!status.Ok)
            {
                return "FAILED";
            }
            double seconds = (DateTime.UtcNow - status.LastSyncUtc.ToUniversalTime()).TotalSeconds;
            return seconds < 60 ? "JUST NOW" : seconds < 3600 ? $"{(int)(seconds / 60)} MIN AGO" : $"{(int)(seconds / 3600)} H AGO";
        }

        // ------------------------------------------------------------ geoscape SYNC button

        private static readonly CoopGeoButton _button = new CoopGeoButton("CoopSyncButton", "coop_sync.png", OnClicked);

        /// <summary>Called from the Battle Reports watcher every couple of seconds.</summary>
        internal static void RefreshButton(GeoLevelController level)
        {
            Status status = Read();
            _button.Show(level, true, 0, "SYNC", Describe(status), pulse: Syncing(status));
        }

        private static void OnClicked()
        {
            Status status = Read();
            if (!LauncherRunning(status))
            {
                GameUtl.GetMessageBox().ShowSimplePrompt("The tftv-coop launcher is not running, so nothing can be sent or received.\n\nStart it, then press SYNC again.",
                    Base.UI.MessageBox.MessageBoxIcon.Information, Base.UI.MessageBox.MessageBoxButtons.OK, null);
                return;
            }
            if (!status.Ok && !Syncing(status) && status.LastSyncUtc != default)
            {
                TFTVLogger.Always($"[Coop] last sync failed: {status.Message}");
            }
            RequestSync();
            RefreshButton(GameUtl.CurrentLevel()?.GetComponent<GeoLevelController>());
        }

        // ------------------------------------------------------------ console

        public static class Commands
        {
            [ConsoleCommand(Command = "coop_sync", Description = "Asks the tftv-coop launcher to sync tickets and battle results now, and reports the outcome.")]
            public static void CoopSyncCommand(IConsole console)
            {
                try
                {
                    Status status = Read();
                    if (!LauncherRunning(status))
                    {
                        console.WriteLine("{0}", "The launcher is not running (no heartbeat in coop\\sync\\status.json).");
                        return;
                    }
                    console.WriteLine("{0}", "Syncing...");
                    GameUtl.GameComponent<PhoenixGame>().Timing.Start(ReportCrt(console));
                }
                catch (Exception e)
                {
                    TFTVLogger.Error(e);
                }
            }

            private static IEnumerator<NextUpdate> ReportCrt(IConsole console)
            {
                ByRef<bool> done = new ByRef<bool>();
                yield return Timing.Current.Call(SyncCrt(30f, done));
                Status status = Read();
                console.WriteLine("{0}", !done.Value ? "No answer from the launcher within 30 seconds."
                    : status.Ok ? $"Synced: {status.NewTickets} new ticket(s), {status.NewResults} new result(s). {status.Message}"
                    : $"Sync failed: {status.Message}");
            }
        }
    }
}
