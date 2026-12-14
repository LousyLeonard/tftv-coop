using System.Runtime.InteropServices;
using TftvCoopLauncher;

// tftv-coop launcher. With no arguments it opens its window (setup on first run). Command line, for tests and scripts:
//   setup <repo-url> [player-name]   set the repo (and name), create this player's SSH key, show the public key
//   key                              show this player's public key again
//   test                             check the repo can be read and written
//   sync                             one sync now
//   run                              keep syncing in this console (every SyncIntervalSeconds, or at once when the game asks)
//   status                           show settings and the last sync
// From PowerShell, add  | Out-Host  so it waits for the command to finish.
// The game never touches the network: it asks for a sync through coop\sync\request and reads coop\sync\status.json.

internal static class Program
{
    [DllImport("kernel32.dll")]
    private static extern bool AttachConsole(int processId);

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length == 0)
        {
            ApplicationConfiguration.Initialize();
            using Mutex single = new(true, "TftvCoopLauncher_" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Settings.Home.ToLowerInvariant())))[..16], out bool first);
            if (!first)
            {
                MessageBox.Show("The tftv-coop launcher is already running: look for its icon next to the clock.", "tftv-coop", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            Application.Run(new MainForm());
            return 0;
        }

        if (!Console.IsOutputRedirected)
        {
            AttachConsole(-1); // a window app: borrow the console it was started from
        }
        try
        {
            return Cli(args);
        }
        catch (Exception e)
        {
            Console.WriteLine("FAILED: " + e.Message);
            return 1;
        }
    }

    private static int Cli(string[] args)
    {
        Settings settings = Settings.Load();
        switch (args[0].ToLowerInvariant())
        {
            case "setup":
                if (args.Length < 2)
                {
                    Console.WriteLine("usage: tftv-coop-launcher setup <repo-url> [player-name]");
                    return 2;
                }
                settings.RepoUrl = args[1];
                if (args.Length > 2)
                {
                    settings.PlayerName = args[2];
                }
                settings.Save();
                Console.WriteLine($"Repo:   {settings.RepoUrl}");
                Console.WriteLine($"Player: {settings.PlayerName}");
                Console.WriteLine($"Saved:  {Settings.SettingsPath}");
                if (Launcher.NeedsSsh(settings.RepoUrl))
                {
                    Launcher.EnsureKey(settings);
                    ShowKey();
                }
                return 0;

            case "newkey":
                Launcher.ReplaceKey(settings);
                ShowKey();
                return 0;

            case "take":
            case "takeover":
            case "handback":
            case "break":
            {
                CampaignAction action = args[0].ToLowerInvariant() switch
                {
                    "take" => CampaignAction.Take,
                    "takeover" => CampaignAction.TakeOver,
                    "handback" => CampaignAction.HandBack,
                    _ => CampaignAction.Break,
                };
                SyncEngine.Outcome outcome = new SyncEngine(settings).Sync(action);
                Launcher.WriteStatus(settings, outcome);
                Console.WriteLine((outcome.Ok ? "OK: " : "FAILED: ") + outcome.Message);
                CampaignState? c = outcome.Campaign;
                Console.WriteLine(c == null ? "" : !c.HasCampaign ? "No campaign shared yet." : $"Campaign: {c.UserSetName} ({c.IngameTime}); holder: {(c.Holder == null ? "free" : c.HolderIsMe ? "you" : c.Holder)}");
                return outcome.Ok ? 0 : 1;
            }

            case "key":
                Launcher.EnsureKey(settings);
                ShowKey();
                return 0;

            case "test":
            {
                (bool ok, string message) = Launcher.TestConnection(settings);
                Console.WriteLine((ok ? "OK: " : "FAILED: ") + message);
                return ok ? 0 : 1;
            }

            case "sync":
            {
                SyncEngine.Outcome outcome = new SyncEngine(settings).Sync();
                Launcher.WriteStatus(settings, outcome);
                Console.WriteLine((outcome.Ok ? "OK: " : "FAILED: ") + outcome.Message);
                return outcome.Ok ? 0 : 1;
            }

            case "run":
            {
                if (string.IsNullOrWhiteSpace(settings.RepoUrl))
                {
                    Console.WriteLine("No repo set: run  tftv-coop-launcher setup <repo-url> [player-name]");
                    return 2;
                }
                Console.WriteLine($"Syncing with {settings.RepoUrl} as {settings.PlayerName}. Ctrl+C to stop.");
                using ManualResetEventSlim stop = new();
                Console.CancelKeyPress += (_, e) => { e.Cancel = true; stop.Set(); };
                using SyncService service = new(settings);
                service.Synced += (asked, outcome) =>
                    Console.WriteLine($"{DateTime.Now:HH:mm:ss} {(asked ? "requested " : "")}{(outcome.Ok ? "ok" : "FAILED")}: {outcome.Message}");
                service.Start();
                stop.Wait();
                return 0;
            }

            case "status":
                Console.WriteLine($"Settings: {Settings.SettingsPath}");
                Console.WriteLine($"Repo:     {settings.RepoUrl ?? "(not set)"}");
                Console.WriteLine($"Player:   {settings.PlayerName}");
                Console.WriteLine($"Coop:     {settings.CoopFolder}");
                Console.WriteLine($"Key:      {(File.Exists(Settings.KeyPath) ? Settings.KeyPath : "(none)")}");
                Console.WriteLine($"Git:      {Git.Executable}");
                string statusFile = Path.Combine(settings.CoopFolder, "sync", "status.json");
                Console.WriteLine(File.Exists(statusFile) ? File.ReadAllText(statusFile) : "No sync yet.");
                return 0;

            default:
                Console.WriteLine("tftv-coop launcher (no arguments: open the window)");
                Console.WriteLine("  setup <repo-url> [player-name]   set the campaign repo and create this player's SSH key");
                Console.WriteLine("  key                              show this player's public key");
                Console.WriteLine("  newkey                           replace this player's key (the old one is kept as a backup)");
                Console.WriteLine("  test                             check the repo can be read and written");
                Console.WriteLine("  sync                             sync once");
                Console.WriteLine("  take | handback | takeover | break   the campaign lock");
                Console.WriteLine("  run                              keep syncing in this console");
                Console.WriteLine("  status                           show settings and the last sync");
                return args[0] is "help" or "-h" or "--help" or "/?" ? 0 : 2;
        }
    }

    private static void ShowKey()
    {
        Console.WriteLine();
        Console.WriteLine("This player's public key (safe to share):");
        Console.WriteLine();
        Console.WriteLine(Launcher.PublicKey);
        Console.WriteLine();
        Console.WriteLine("The campaign owner adds it to the repo as a deploy key with write access:");
        Console.WriteLine("  GitHub: repo Settings > Deploy keys > Add deploy key, tick 'Allow write access'");
        Console.WriteLine("  or:     gh repo deploy-key add key.pub --allow-write --title <player>");
    }
}
