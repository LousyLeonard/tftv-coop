using Newtonsoft.Json;
using System;
using System.Collections.Generic;
using System.IO;

namespace TFTV.TFTVCoop.Net
{
    /// <summary>
    /// This player's coop settings (settings.json in Home). Shared by the mod and the coop-cli test tool, so no Unity here.
    /// </summary>
    internal sealed class CoopNetSettings
    {
        /// <summary>The campaign repo, e.g. git@github.com:owner/campaign.git (a local path or file:// URL works for testing).</summary>
        public string RepoUrl;

        /// <summary>The name this player's commits and the campaign lock carry.</summary>
        public string PlayerName = Environment.UserName;

        /// <summary>Identifies this player in the campaign lock (names can repeat).</summary>
        public string PlayerId = Guid.NewGuid().ToString("N");

        /// <summary>The game's coop folder. The mod always sets it to Application.persistentDataPath\coop; coop-cli uses it as saved.</summary>
        public string CoopFolder = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            "AppData", "LocalLow", "Snapshot Games Inc", "Phoenix Point", "coop");

        /// <summary>Seconds between automatic syncs.</summary>
        public int SyncIntervalSeconds = 45;

        [JsonIgnore]
        public bool Configured => !string.IsNullOrWhiteSpace(RepoUrl) && !string.IsNullOrWhiteSpace(PlayerName);

        /// <summary>%LOCALAPPDATA%\TftvCoop, or TFTVCOOP_HOME (lets one PC act as two players in tests).</summary>
        public static string Home
        {
            get
            {
                string home = Environment.GetEnvironmentVariable("TFTVCOOP_HOME");
                return !string.IsNullOrEmpty(home)
                    ? home
                    : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TftvCoop");
            }
        }

        public static string SettingsPath => Path.Combine(Home, "settings.json");
        private static string OldSettingsPath => Path.Combine(Home, "launcher.json"); // written by the old launcher
        public static string KeyPath => Path.Combine(Home, "id_ed25519");
        public static string KnownHostsPath => Path.Combine(Home, "known_hosts");
        public static string RepoFolder => Path.Combine(Home, "repo");
        public static string StatePath => Path.Combine(Home, "state.json");

        public static bool NeedsSsh(string url) => url != null && (url.StartsWith("git@") || url.StartsWith("ssh://"));

        public static CoopNetSettings Load()
        {
            string path = File.Exists(SettingsPath) ? SettingsPath : File.Exists(OldSettingsPath) ? OldSettingsPath : null;
            if (path == null)
            {
                return new CoopNetSettings();
            }
            string json = File.ReadAllText(path);
            CoopNetSettings settings = JsonConvert.DeserializeObject<CoopNetSettings>(json) ?? new CoopNetSettings();
            if (path != SettingsPath || !json.Contains("\"PlayerId\""))
            {
                settings.Save(); // keep the player ID: the campaign lock knows this player by it
            }
            return settings;
        }

        public void Save()
        {
            Directory.CreateDirectory(Home);
            CoopNetFiles.WriteJson(SettingsPath, this);
        }

        public CoopNetSettings Copy() => (CoopNetSettings)MemberwiseClone();
    }

    /// <summary>What this player has sent and delivered, so it neither re-delivers its own tickets nor loses track of inbox files.</summary>
    internal sealed class CoopSyncState
    {
        public HashSet<string> Sent = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Delivered = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        public static CoopSyncState Load()
        {
            CoopSyncState state = CoopNetFiles.ReadJson<CoopSyncState>(CoopNetSettings.StatePath) ?? new CoopSyncState();
            // JSON.NET fills the sets without the comparer: rebuild them case-insensitive
            state.Sent = new HashSet<string>(state.Sent ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);
            state.Delivered = new HashSet<string>(state.Delivered ?? new HashSet<string>(), StringComparer.OrdinalIgnoreCase);
            return state;
        }

        public void Save()
        {
            Directory.CreateDirectory(CoopNetSettings.Home);
            CoopNetFiles.WriteJson(CoopNetSettings.StatePath, this);
        }
    }

    internal static class CoopNetFiles
    {
        public static T ReadJson<T>(string path) where T : class
        {
            try
            {
                return File.Exists(path) ? JsonConvert.DeserializeObject<T>(File.ReadAllText(path)) : null;
            }
            catch (Exception)
            {
                return null;
            }
        }

        /// <summary>Writes through a temporary file, so a reader never sees half a file.</summary>
        public static void WriteJson(string path, object value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp = path + ".tmp";
            File.WriteAllText(temp, JsonConvert.SerializeObject(value, Formatting.Indented));
            Replace(temp, path);
        }

        /// <summary>File.Move with overwrite (not in .NET Framework).</summary>
        public static void Replace(string source, string target)
        {
            if (File.Exists(target))
            {
                File.Delete(target);
            }
            File.Move(source, target);
        }

        public static void DeleteFolder(string folder)
        {
            if (!Directory.Exists(folder))
            {
                return;
            }
            foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            {
                File.SetAttributes(file, FileAttributes.Normal); // git marks pack files read-only
            }
            Directory.Delete(folder, true);
        }
    }
}
