using System.Text.Json;

namespace TftvCoopLauncher;

/// <summary>Where the launcher keeps its files, and its settings (launcher.json).</summary>
internal sealed class Settings
{
    /// <summary>The campaign repo, e.g. git@github.com:owner/campaign.git (a local path or file:// URL works for testing).</summary>
    public string? RepoUrl { get; set; }

    /// <summary>The name this player's commits carry.</summary>
    public string PlayerName { get; set; } = Environment.UserName;

    /// <summary>Identifies this player in the campaign lock (names can repeat).</summary>
    public string PlayerId { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>The game's coop folder (Application.persistentDataPath\coop).</summary>
    public string CoopFolder { get; set; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        "AppData", "LocalLow", "Snapshot Games Inc", "Phoenix Point", "coop");

    /// <summary>Seconds between automatic syncs while running.</summary>
    public int SyncIntervalSeconds { get; set; } = 45;

    /// <summary>The launcher's own folder: %LOCALAPPDATA%\TftvCoop, or TFTVCOOP_HOME (lets one PC act as two players in tests).</summary>
    public static string Home => Environment.GetEnvironmentVariable("TFTVCOOP_HOME") is { Length: > 0 } home
        ? home
        : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TftvCoop");

    public static string SettingsPath => Path.Combine(Home, "launcher.json");
    public static string KeyPath => Path.Combine(Home, "id_ed25519");
    public static string KnownHostsPath => Path.Combine(Home, "known_hosts");
    public static string RepoFolder => Path.Combine(Home, "repo");
    public static string StatePath => Path.Combine(Home, "state.json");

    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static Settings Load()
    {
        if (!File.Exists(SettingsPath))
        {
            return new Settings();
        }
        string json = File.ReadAllText(SettingsPath);
        Settings settings = JsonSerializer.Deserialize<Settings>(json) ?? new Settings();
        if (!json.Contains("\"PlayerId\""))
        {
            settings.Save(); // keep the new player ID: the campaign lock knows this player by it
        }
        return settings;
    }

    public void Save()
    {
        Directory.CreateDirectory(Home);
        File.WriteAllText(SettingsPath, JsonSerializer.Serialize(this, Json));
    }
}

/// <summary>What this launcher has sent and delivered, so it neither re-delivers its own tickets nor loses track of inbox files.</summary>
internal sealed class SyncState
{
    public HashSet<string> Sent { get; set; } = new(StringComparer.OrdinalIgnoreCase);
    public HashSet<string> Delivered { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public static SyncState Load() => File.Exists(Settings.StatePath)
        ? JsonSerializer.Deserialize<SyncState>(File.ReadAllText(Settings.StatePath)) ?? new SyncState()
        : new SyncState();

    public void Save()
    {
        Directory.CreateDirectory(Settings.Home);
        File.WriteAllText(Settings.StatePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
