using System.Diagnostics;
using System.Text.Json;

namespace TftvCoopLauncher;

/// <summary>What the window and the command line share: the player's key, the status file the game reads, connection tests, and the inbox lists.</summary>
internal static class Launcher
{
    public static bool NeedsSsh(string? url) => url != null && (url.StartsWith("git@") || url.StartsWith("ssh://"));

    public static string? PublicKey => File.Exists(Settings.KeyPath + ".pub") ? File.ReadAllText(Settings.KeyPath + ".pub").Trim() : null;

    public static void EnsureKey(Settings settings)
    {
        if (File.Exists(Settings.KeyPath))
        {
            return;
        }
        Directory.CreateDirectory(Settings.Home);
        ProcessStartInfo info = new(Git.SshKeygen) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (string arg in new[] { "-q", "-t", "ed25519", "-N", "", "-C", $"tftv-coop {settings.PlayerName}", "-f", Settings.KeyPath })
        {
            info.ArgumentList.Add(arg);
        }
        using Process process = Process.Start(info)!;
        string error = process.StandardError.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException("ssh-keygen failed: " + error);
        }
    }

    /// <summary>Moves the key aside (id_ed25519.old-<time>) and makes a new one: a deploy key can be on only one repo.</summary>
    public static void ReplaceKey(Settings settings)
    {
        string stamp = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        foreach (string file in new[] { Settings.KeyPath, Settings.KeyPath + ".pub" })
        {
            if (File.Exists(file))
            {
                File.Move(file, file.Replace("id_ed25519", "id_ed25519.old-" + stamp));
            }
        }
        EnsureKey(settings);
    }

    /// <summary>Writes coop\sync\status.json for the game: a heartbeat, plus the outcome of a sync when given.</summary>
    public static void WriteStatus(Settings settings, SyncEngine.Outcome? outcome, DateTime? syncStartedUtc = null)
    {
        string folder = Path.Combine(settings.CoopFolder, "sync");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, "status.json");
        Dictionary<string, object?> status = new();
        if (File.Exists(path))
        {
            try
            {
                status = JsonSerializer.Deserialize<Dictionary<string, object?>>(File.ReadAllText(path)) ?? new();
            }
            catch (Exception)
            {
            }
        }
        status["HeartbeatUtc"] = DateTime.UtcNow;
        status["Player"] = settings.PlayerName;
        status["Repo"] = settings.RepoUrl;
        if (outcome != null)
        {
            status["LastSyncUtc"] = syncStartedUtc ?? DateTime.UtcNow;
            status["Ok"] = outcome.Ok;
            status["Message"] = outcome.Message;
            status["NewTickets"] = outcome.NewTickets;
            status["NewResults"] = outcome.NewResults;
        }
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(status, new JsonSerializerOptions { WriteIndented = true }));
        File.Move(temp, path, overwrite: true); // the game never reads half a file
    }

    /// <summary>Checks that the repo can be read, and written (a dry-run push: GitHub refuses it for a read-only key).</summary>
    public static (bool Ok, string Message) TestConnection(Settings settings)
    {
        if (string.IsNullOrWhiteSpace(settings.RepoUrl))
        {
            return (false, "Enter the campaign repo address.");
        }
        Git.Result read = Git.Run(Settings.Home, settings, "ls-remote", "--heads", settings.RepoUrl);
        if (!read.Ok)
        {
            return (false, "Can't reach the repo. " + Explain(read.Output));
        }
        string temp = Path.Combine(Path.GetTempPath(), "tftv-coop-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            // a copy of the repo, not a new one, so the test commit has the repo's own hash format (SHA-1 or SHA-256)
            Git.Result clone = Git.Run(temp, settings, "clone", "-q", "--depth", "1", settings.RepoUrl, "r");
            if (!clone.Ok)
            {
                return (false, "Can't copy the repo. " + Explain(clone.Output));
            }
            string work = Path.Combine(temp, "r");
            Git.Run(work, settings, "commit", "-q", "--allow-empty", "-m", "write test");
            Git.Result write = Git.Run(work, settings, "push", "--dry-run", "-q", settings.RepoUrl, "HEAD:refs/heads/tftv-coop-write-test");
            return write.Ok
                ? (true, "Connected: the repo can be read and written.")
                : (false, "The repo can be read but not written. " + Explain(write.Output));
        }
        finally
        {
            try
            {
                foreach (string file in Directory.GetFiles(temp, "*", SearchOption.AllDirectories)) File.SetAttributes(file, FileAttributes.Normal);
                Directory.Delete(temp, recursive: true);
            }
            catch (Exception)
            {
            }
        }
    }

    /// <summary>Turns git and ssh errors into something a player can act on.</summary>
    public static string Explain(string output)
    {
        string o = output.ToLowerInvariant();
        if (o.Contains("hash algorithm") || o.Contains("object format") || o.Contains("object-format"))
        {
            return "The repo uses SHA-256 hashes, which the launcher doesn't support: create the campaign repo again without the SHA-256 option.";
        }
        if (o.Contains("repository not found") || o.Contains("does not appear to be a git repository") || o.Contains("not found"))
        {
            return "The repo wasn't found: check the address.";
        }
        if (o.Contains("permission denied (publickey)") || o.Contains("access denied") || o.Contains("could not read from remote"))
        {
            return "This player's key isn't added to the repo yet: send the public key to the campaign owner.";
        }
        if (o.Contains("read only") || o.Contains("read-only") || o.Contains("write access"))
        {
            return "The key was added without write access: the owner should tick 'Allow write access'.";
        }
        if (o.Contains("could not resolve hostname") || o.Contains("network is unreachable") || o.Contains("timed out"))
        {
            return "No connection to the server.";
        }
        string first = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault() ?? "";
        return first;
    }

    internal sealed record Item(string Title, string Detail, DateTime Time);

    /// <summary>Tickets in coop\inbox\tickets, newest first.</summary>
    public static List<Item> WaitingTickets(Settings settings)
    {
        SyncState state = SyncState.Load();
        return Read(Path.Combine(settings.CoopFolder, "inbox", "tickets"), (doc, data) =>
        {
        string title = Str(doc, "DisplayName") ?? Str(doc, "MissionTitle") ?? Str(doc, "MissionDef") ?? "Mission";
        List<string> squad = doc.TryGetProperty("SquadNames", out JsonElement names) && names.ValueKind == JsonValueKind.Array
            ? names.EnumerateArray().Select(n => n.GetString() ?? "").ToList()
            : new List<string>();
            string detail = squad.Count > 0 ? "Squad: " + string.Join(", ", squad) : "";
            if (state.Sent.Contains(data))
            {
                detail = "(delegated by you) " + detail;
            }
            return (title, detail);
        });
    }

    /// <summary>Battle results in coop\inbox\results, newest first.</summary>
    public static List<Item> WaitingResults(Settings settings) => Read(Path.Combine(settings.CoopFolder, "inbox", "results"), (doc, _) =>
    {
        string type = Str(doc, "MissionType") ?? "Mission";
        int cut = type.IndexOf("_CustomMissionTypeDef", StringComparison.Ordinal);
        if (cut < 0) cut = type.IndexOf("MissionTypeDef", StringComparison.Ordinal);
        string title = cut > 0 ? type[..cut].TrimEnd('_') : type;
        string state = Str(doc, "PhoenixState") ?? "";
        return (title, state == "Won" ? "Victory" : state == "Lost" ? "Defeat" : state);
    });

    private static string? Str(JsonElement doc, string name) =>
        doc.TryGetProperty(name, out JsonElement value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static List<Item> Read(string folder, Func<JsonElement, string, (string Title, string Detail)> describe)
    {
        List<Item> items = new();
        if (!Directory.Exists(folder))
        {
            return items;
        }
        foreach (string json in Directory.GetFiles(folder, "*.json"))
        {
            if (Directory.GetFiles(folder, Path.GetFileNameWithoutExtension(json) + ".*").Length < 2)
            {
                continue;
            }
            try
            {
                using JsonDocument doc = JsonDocument.Parse(File.ReadAllText(json));
                string data = Path.GetFileName(Directory.GetFiles(folder, Path.GetFileNameWithoutExtension(json) + ".*").First(f => !f.EndsWith(".json", StringComparison.OrdinalIgnoreCase)));
                (string title, string detail) = describe(doc.RootElement, data);
                items.Add(new Item(title, detail, File.GetLastWriteTime(json)));
            }
            catch (Exception)
            {
                items.Add(new Item(Path.GetFileNameWithoutExtension(json), "", File.GetLastWriteTime(json)));
            }
        }
        return items.OrderByDescending(i => i.Time).ToList();
    }
}
