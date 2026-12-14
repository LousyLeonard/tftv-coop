using System.Text.Json;

namespace TftvCoopLauncher;

/// <summary>
/// Moves tickets and battle results between the game's coop folder and the campaign repo:
///   coop\outbox\tickets, coop\outbox\results  -> repo tickets\, results\   (then to coop\outbox\sent)
///   repo tickets\  -> coop\inbox\tickets   (to everyone, the sender too: the host can play a ticket after all; the game marks its own)
///   repo results\  -> coop\inbox\results   (the mod only offers those for the loaded campaign)
///   coop\inbox\done (played tickets, applied results) -> removed from the repo, so nobody gets them again
/// Each sync starts from the remote's latest commit, so a rejected push is simply redone on top of it.
/// </summary>
internal sealed partial class SyncEngine
{
    private const string Branch = "main";
    private readonly Settings _settings;

    public SyncEngine(Settings settings)
    {
        _settings = settings;
    }

    private string Coop(params string[] parts) => Path.Combine(new[] { _settings.CoopFolder }.Concat(parts).ToArray());
    private static string Repo(params string[] parts) => Path.Combine(new[] { Settings.RepoFolder }.Concat(parts).ToArray());

    internal sealed class Outcome
    {
        public bool Ok;
        public string Message = "";
        public int NewTickets;
        public int NewResults;
        public CampaignState? Campaign;
    }

    public Outcome Sync(CampaignAction action = CampaignAction.None)
    {
        Outcome outcome = new();
        try
        {
            if (string.IsNullOrWhiteSpace(_settings.RepoUrl))
            {
                throw new InvalidOperationException("no repo set: run  tftv-coop-launcher setup <repo>");
            }
            EnsureClone();
            SyncState state = SyncState.Load();

            // outbound: up to 4 attempts, each from the remote's latest commit
            List<string> pushed = new();
            int removed = 0;
            string campaignNote = "";
            bool done = false;
            for (int attempt = 1; attempt <= 4 && !done; attempt++)
            {
                bool remoteEmpty = !Fetch();
                ResetToRemote(remoteEmpty);
                pushed = StageOutbox();
                removed = RemoveFinished();
                campaignNote = StageCampaign(action);
                Check(Git.Run(Settings.RepoFolder, _settings, "add", "-A", "--", "."));
                if (Git.Run(Settings.RepoFolder, _settings, "status", "--porcelain").Output.Length == 0)
                {
                    done = true; // nothing to send
                    break;
                }
                string message = $"{_settings.PlayerName}: {pushed.Count(IsData)} file(s) sent, {removed} finished{(campaignNote.Length > 0 ? "; " + campaignNote : "")}";
                Check(Git.Run(Settings.RepoFolder, _settings, "commit", "-q", "-m", message));
                Git.Result push = Git.Run(Settings.RepoFolder, _settings, "push", "-q", "origin", $"HEAD:{Branch}");
                if (push.Ok)
                {
                    done = true;
                    CampaignPushed(action);
                    foreach (string file in pushed)
                    {
                        MoveToSent(file);
                        state.Sent.Add(Path.GetFileName(file));
                    }
                }
                else if (!IsRejection(push.Output))
                {
                    throw new InvalidOperationException("push failed: " + push.Output);
                }
                // rejected: someone pushed first; start again from their commit
            }
            if (!done)
            {
                throw new InvalidOperationException("push kept being rejected; will retry");
            }

            // inbound
            outcome.NewTickets = Deliver("tickets", Coop("inbox", "tickets"), state);
            outcome.NewResults = Deliver("results", Coop("inbox", "results"), state);
            Withdraw(state);
            outcome.Campaign = UpdateLocalCampaign();
            state.Save();

            outcome.Ok = true;
            outcome.Message = $"sent {pushed.Count(IsData)}, finished {removed}, received {outcome.NewTickets} ticket(s) and {outcome.NewResults} result(s)" + (campaignNote.Length > 0 ? "; " + campaignNote : "");
        }
        catch (Exception e)
        {
            outcome.Ok = false;
            outcome.Message = e.Message;
            try
            {
                outcome.Campaign = UpdateLocalCampaign(); // e.g. a refused take: still show who holds it
            }
            catch (Exception)
            {
            }
        }
        return outcome;
    }

    private static bool IsData(string file) => !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

    private static bool IsRejection(string output) =>
        output.Contains("rejected", StringComparison.OrdinalIgnoreCase) || output.Contains("fetch first", StringComparison.OrdinalIgnoreCase)
        || output.Contains("non-fast-forward", StringComparison.OrdinalIgnoreCase);

    private static void Check(Git.Result result)
    {
        if (!result.Ok)
        {
            throw new InvalidOperationException(result.Output);
        }
    }

    // ------------------------------------------------------------ repo

    private void EnsureClone()
    {
        if (Directory.Exists(Path.Combine(Settings.RepoFolder, ".git")))
        {
            Git.Result url = Git.Run(Settings.RepoFolder, _settings, "remote", "get-url", "origin");
            if (url.Ok && url.Output.Trim() == _settings.RepoUrl)
            {
                return;
            }
            DeleteFolder(Settings.RepoFolder); // the repo changed
        }
        Directory.CreateDirectory(Settings.Home);
        Check(Git.Run(Settings.Home, _settings, "clone", "-q", "--depth", "1", _settings.RepoUrl!, Settings.RepoFolder));
    }

    /// <summary>Fetches the remote's latest commit; false if the remote has no commits yet.</summary>
    private bool Fetch()
    {
        Git.Result fetch = Git.Run(Settings.RepoFolder, _settings, "fetch", "-q", "--depth", "1", "origin", Branch);
        if (fetch.Ok)
        {
            return true;
        }
        if (fetch.Output.Contains("couldn't find remote ref", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        throw new InvalidOperationException("fetch failed: " + fetch.Output);
    }

    private void ResetToRemote(bool remoteEmpty)
    {
        if (remoteEmpty)
        {
            // a new campaign repo: start the branch from nothing
            Check(Git.Run(Settings.RepoFolder, _settings, "symbolic-ref", "HEAD", $"refs/heads/{Branch}"));
            Git.Run(Settings.RepoFolder, _settings, "rm", "-rq", "--cached", "--ignore-unmatch", ".");
            Git.Run(Settings.RepoFolder, _settings, "update-ref", "-d", $"refs/heads/{Branch}");
        }
        else
        {
            Check(Git.Run(Settings.RepoFolder, _settings, "checkout", "-q", "-B", Branch, "FETCH_HEAD", "--force"));
        }
        Git.Run(Settings.RepoFolder, _settings, "clean", "-qfdx");
    }

    // ------------------------------------------------------------ outbound

    private List<string> StageOutbox()
    {
        List<string> staged = new();
        foreach (string kind in new[] { "tickets", "results" })
        {
            string outbox = Coop("outbox", kind);
            if (!Directory.Exists(outbox))
            {
                continue;
            }
            Directory.CreateDirectory(Repo(kind));
            // the game writes the data file before its .json, so a .json marks a complete pair
            foreach (string json in Directory.GetFiles(outbox, "*.json"))
            {
                string[] pair = Directory.GetFiles(outbox, Path.GetFileNameWithoutExtension(json) + ".*");
                if (pair.Length < 2)
                {
                    continue;
                }
                foreach (string file in pair)
                {
                    File.Copy(file, Repo(kind, Path.GetFileName(file)), overwrite: true);
                    staged.Add(file);
                }
            }
        }
        return staged;
    }

    /// <summary>Played tickets and applied results (in this player's inbox\done) leave the repo.</summary>
    private int RemoveFinished()
    {
        string doneFolder = Coop("inbox", "done");
        if (!Directory.Exists(doneFolder))
        {
            return 0;
        }
        int removed = 0;
        foreach (string done in Directory.GetFiles(doneFolder))
        {
            foreach (string kind in new[] { "tickets", "results" })
            {
                string inRepo = Repo(kind, Path.GetFileName(done));
                if (File.Exists(inRepo))
                {
                    File.Delete(inRepo);
                    if (IsData(inRepo)) removed++;
                }
            }
        }
        return removed;
    }

    private void MoveToSent(string file)
    {
        string sent = Coop("outbox", "sent");
        Directory.CreateDirectory(sent);
        string target = Path.Combine(sent, Path.GetFileName(file));
        File.Move(file, target, overwrite: true);
    }

    // ------------------------------------------------------------ inbound

    private int Deliver(string kind, string inbox, SyncState state)
    {
        string source = Repo(kind);
        if (!Directory.Exists(source))
        {
            return 0;
        }
        string doneFolder = Coop("inbox", "done");
        int count = 0;
        foreach (string json in Directory.GetFiles(source, "*.json"))
        {
            string name = Path.GetFileNameWithoutExtension(json);
            string[] pair = Directory.GetFiles(source, name + ".*");
            if (pair.Length < 2)
            {
                continue;
            }
            string data = pair.First(IsData);
            string dataName = Path.GetFileName(data);
            if (File.Exists(Path.Combine(doneFolder, dataName)) || File.Exists(Path.Combine(inbox, dataName)))
            {
                continue;
            }
            Directory.CreateDirectory(inbox);
            // data first, .json last: the game treats a .json with its data file as complete
            File.Copy(data, Path.Combine(inbox, dataName), overwrite: true);
            File.Copy(json, Path.Combine(inbox, Path.GetFileName(json)), overwrite: true);
            state.Delivered.Add(dataName);
            state.Delivered.Add(Path.GetFileName(json));
            if (!state.Sent.Contains(dataName))
            {
                count++; // only others' tickets are news (no "a mission is waiting" for your own)
            }
        }
        return count;
    }

    /// <summary>A delivered ticket or result that has left the repo (played or applied elsewhere) leaves this inbox too.</summary>
    private void Withdraw(SyncState state)
    {
        foreach (string name in state.Delivered.ToList())
        {
            if (File.Exists(Repo("tickets", name)) || File.Exists(Repo("results", name)))
            {
                continue;
            }
            foreach (string kind in new[] { "tickets", "results" })
            {
                string inInbox = Coop("inbox", kind, name);
                if (File.Exists(inInbox))
                {
                    File.Delete(inInbox);
                }
            }
            state.Delivered.Remove(name);
        }
    }

    private static void DeleteFolder(string folder)
    {
        foreach (string file in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal); // git marks pack files read-only
        }
        Directory.Delete(folder, recursive: true);
    }
}
