using System;
using System.IO;
using System.Threading;
using TFTV.TFTVCoop.Net;

// coop-cli: the game's coop sync, from the command line. The game syncs by itself (see COOP SETTINGS on its main menu);
// this is for tests on one PC, where it plays a second player (its own TFTVCOOP_HOME and coop folder):
//   setup <repo-url> [player-name] [coop-folder]   set the repo (and name, and coop folder); create the SSH key for an SSH repo
//   key | newkey                    show this player's public key / replace it
//   test                            check the repo can be read and written
//   sync                            one sync now
//   take | handback | takeover | break   the campaign lock, with a sync
//   run [--handback-if-held]        keep syncing in this console, as the game does
//   status                          show settings
// Don't run it on the same TFTVCOOP_HOME as a running game: both would sync the same folders.

namespace CoopCli
{
    internal static class Program
    {
        private static int Main(string[] args)
        {
            try
            {
                return Cli(args.Length == 0 ? new[] { "help" } : args);
            }
            catch (Exception e)
            {
                Console.WriteLine("FAILED: " + e.Message);
                return 1;
            }
        }

        private static int Cli(string[] args)
        {
            CoopNetSettings settings = CoopNetSettings.Load();
            switch (args[0].ToLowerInvariant())
            {
                case "setup":
                    if (args.Length < 2)
                    {
                        Console.WriteLine("usage: coop-cli setup <repo-url> [player-name] [coop-folder]");
                        return 2;
                    }
                    settings.RepoUrl = args[1];
                    if (args.Length > 2) settings.PlayerName = args[2];
                    if (args.Length > 3) settings.CoopFolder = args[3];
                    settings.Save();
                    Console.WriteLine($"Repo:   {settings.RepoUrl}");
                    Console.WriteLine($"Player: {settings.PlayerName}");
                    Console.WriteLine($"Coop:   {settings.CoopFolder}");
                    Console.WriteLine($"Saved:  {CoopNetSettings.SettingsPath}");
                    if (CoopNetSettings.NeedsSsh(settings.RepoUrl))
                    {
                        CoopGit.EnsureKey(settings);
                        ShowKey();
                    }
                    return 0;

                case "key":
                    CoopGit.EnsureKey(settings);
                    ShowKey();
                    return 0;

                case "newkey":
                    CoopGit.ReplaceKey(settings);
                    ShowKey();
                    return 0;

                case "test":
                {
                    bool ok = CoopGit.TestConnection(settings, out string message);
                    Console.WriteLine((ok ? "OK: " : "FAILED: ") + message);
                    return ok ? 0 : 1;
                }

                case "sync":
                case "take":
                case "takeover":
                case "handback":
                case "break":
                {
                    CampaignAction action = Action(args[0].ToLowerInvariant());
                    CoopSyncEngine.Outcome outcome = new CoopSyncEngine(settings).Sync(action);
                    Console.WriteLine((outcome.Ok ? "OK: " : "FAILED: ") + outcome.Message);
                    CampaignState c = outcome.Campaign;
                    if (c != null)
                    {
                        Console.WriteLine(!c.HasCampaign ? "No campaign shared yet."
                            : $"Campaign: {c.UserSetName} ({c.IngameTime}); holder: {(c.Holder == null ? "free" : c.HolderIsMe ? "you" : c.Holder)}");
                    }
                    return outcome.Ok ? 0 : 1;
                }

                case "run":
                {
                    if (!settings.Configured)
                    {
                        Console.WriteLine("No repo set: run  coop-cli setup <repo-url> [player-name]");
                        return 2;
                    }
                    Console.WriteLine($"Syncing with {settings.RepoUrl} as {settings.PlayerName}. Ctrl+C to stop.");
                    using (ManualResetEvent stop = new ManualResetEvent(false))
                    {
                        Console.CancelKeyPress += (s, e) => { e.Cancel = true; stop.Set(); };
                        // --handback-if-held: as the game does at start, hand back a lock left from a session that ended without it
                        bool handBack = Array.IndexOf(args, "--handback-if-held") >= 0;
                        CoopSyncService service = new CoopSyncService(settings, handBack);
                        service.Log = line => Console.WriteLine($"{DateTime.Now:HH:mm:ss} {line}");
                        service.Start();
                        stop.WaitOne();
                        service.Stop(TimeSpan.FromSeconds(30));
                    }
                    return 0;
                }

                case "status":
                    Console.WriteLine($"Settings: {CoopNetSettings.SettingsPath}");
                    Console.WriteLine($"Repo:     {settings.RepoUrl ?? "(not set)"}");
                    Console.WriteLine($"Player:   {settings.PlayerName} ({settings.PlayerId})");
                    Console.WriteLine($"Coop:     {settings.CoopFolder}");
                    Console.WriteLine($"Key:      {(File.Exists(CoopNetSettings.KeyPath) ? CoopNetSettings.KeyPath : "(none)")}");
                    Console.WriteLine($"Git:      {CoopGit.Executable}");
                    return 0;

                default:
                    Console.WriteLine("coop-cli: the game's coop sync from the command line, for tests (a second player on one PC)");
                    Console.WriteLine("  setup <repo-url> [player-name] [coop-folder]   set the campaign repo; create the SSH key for an SSH repo");
                    Console.WriteLine("  key | newkey                    show / replace this player's public key");
                    Console.WriteLine("  test                            check the repo can be read and written");
                    Console.WriteLine("  sync                            sync once");
                    Console.WriteLine("  take | handback | takeover | break   the campaign lock");
                    Console.WriteLine("  run                             keep syncing in this console");
                    Console.WriteLine("  status                          show settings");
                    Console.WriteLine("TFTVCOOP_HOME picks the player's folder (default %LOCALAPPDATA%\\TftvCoop).");
                    return args[0] == "help" || args[0] == "-h" || args[0] == "--help" || args[0] == "/?" ? 0 : 2;
            }
        }

        private static CampaignAction Action(string command)
        {
            switch (command)
            {
                case "take": return CampaignAction.Take;
                case "takeover": return CampaignAction.TakeOver;
                case "handback": return CampaignAction.HandBack;
                case "break": return CampaignAction.Break;
                default: return CampaignAction.None;
            }
        }

        private static void ShowKey()
        {
            Console.WriteLine();
            Console.WriteLine("This player's public key (safe to share):");
            Console.WriteLine();
            Console.WriteLine(CoopGit.PublicKey);
            Console.WriteLine();
            Console.WriteLine("The campaign owner adds it to the repo as a deploy key with write access:");
            Console.WriteLine("  GitHub: repo Settings > Deploy keys > Add deploy key, tick 'Allow write access'");
            Console.WriteLine("  or:     gh repo deploy-key add key.pub --allow-write --title <player>");
        }
    }
}
