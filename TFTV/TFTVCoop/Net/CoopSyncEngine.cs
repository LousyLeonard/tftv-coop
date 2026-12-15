using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;

namespace TFTV.TFTVCoop.Net
{
    /// <summary>What a sync does about the shared campaign, besides tickets and results.</summary>
    internal enum CampaignAction
    {
        None,
        /// <summary>Take the lock if it is free (or already this player's).</summary>
        Take,
        /// <summary>Take the lock whoever holds it.</summary>
        TakeOver,
        /// <summary>Push the latest save and free the lock.</summary>
        HandBack,
        /// <summary>Free the lock without taking it.</summary>
        Break,
    }

    /// <summary>The campaign's latest save, as campaign/campaign.json in the repo and coop\outbox\campaign\campaign.json from the game.</summary>
    internal sealed class CampaignInfo
    {
        public string GameId;
        public string SaveName;
        public string UserSetName;
        public string IngameTime;
        public string SavedUtc;
        public string UpdatedBy;
    }

    /// <summary>campaign/lock.json in the repo: who holds the campaign. No file: free.</summary>
    internal sealed class LockInfo
    {
        public string HolderId;
        public string Holder;
        public string SinceUtc;
    }

    /// <summary>Who holds the campaign, as the game reads it (coop\campaign\state.json).</summary>
    internal sealed class CampaignState
    {
        public bool HasCampaign;
        public string GameId;
        public string UserSetName;
        public string IngameTime;
        public string UpdatedBy;
        public string SavedUtc;
        public string Holder;
        public bool HolderIsMe;
        public string HeldSinceUtc;
    }

    /// <summary>The campaign took a different turn than asked (e.g. Take while someone else holds it).</summary>
    internal sealed class CampaignRefused : Exception
    {
        public CampaignRefused(string message) : base(message)
        {
        }
    }

    /// <summary>
    /// Moves tickets, battle results and the shared campaign between the game's coop folder and the campaign repo:
    ///   coop\outbox\tickets, coop\outbox\results  -> repo tickets\, results\   (then to coop\outbox\sent)
    ///   repo tickets\  -> coop\inbox\tickets   (to everyone, the sender too: the host can play a ticket after all; the game marks its own)
    ///   repo results\  -> coop\inbox\results   (the mod only offers those for the loaded campaign)
    ///   coop\inbox\done (played tickets, applied results) -> removed from the repo, so nobody gets them again
    ///   coop\outbox\campaign (the holder's latest save) -> repo campaign\ ; repo campaign\ -> coop\campaign (+ state.json)
    ///   repo campaign\lock.json: the holder (no file: free)
    ///   coop\outbox\pool (this player's character pool edits) -> repo pool\ ; repo pool\ -> coop\pool (CoopPool)
    /// Each sync starts from the remote's latest commit, so a rejected push is simply redone on top of it; taking the lock
    /// is a commit whose push is refused if someone else pushed first, so two players taking at once get one winner.
    /// Not thread-safe: CoopSyncService runs one sync at a time.
    /// </summary>
    internal sealed class CoopSyncEngine
    {
        private const string Branch = "main";
        private readonly CoopNetSettings _settings;

        public CoopSyncEngine(CoopNetSettings settings)
        {
            _settings = settings;
        }

        private string Coop(params string[] parts) => Path.Combine(new[] { _settings.CoopFolder }.Concat(parts).ToArray());
        private static string Repo(params string[] parts) => Path.Combine(new[] { CoopNetSettings.RepoFolder }.Concat(parts).ToArray());
        private string RepoDir => CoopNetSettings.RepoFolder;

        internal sealed class Outcome
        {
            public bool Ok;
            public string Message = "";
            public int NewTickets;
            public int NewResults;
            public CampaignState Campaign;
        }

        public Outcome Sync(CampaignAction action = CampaignAction.None)
        {
            Outcome outcome = new Outcome();
            try
            {
                if (string.IsNullOrWhiteSpace(_settings.RepoUrl))
                {
                    throw new InvalidOperationException("no campaign repo set: see COOP SETTINGS");
                }
                EnsureClone();
                CoopSyncState state = CoopSyncState.Load();

                // outbound: up to 4 attempts, each from the remote's latest commit
                List<string> pushed = new List<string>();
                Dictionary<string, DateTime> poolStaged = new Dictionary<string, DateTime>();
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
                    poolStaged = CoopPool.Stage(_settings.CoopFolder, Repo("pool"));
                    Check(CoopGit.Run(RepoDir, _settings, "add", "-A", "--", "."));
                    if (CoopGit.Run(RepoDir, _settings, "status", "--porcelain").Output.Length == 0)
                    {
                        done = true; // nothing to send
                        break;
                    }
                    string message = $"{_settings.PlayerName}: {pushed.Count(IsData)} file(s) sent, {removed} finished{(campaignNote.Length > 0 ? "; " + campaignNote : "")}"
                        + (poolStaged.Count > 0 ? $"; character pool: {poolStaged.Count} change(s)" : "");
                    Check(CoopGit.Run(RepoDir, _settings, "commit", "-q", "-m", message));
                    CoopGit.Result push = CoopGit.Run(RepoDir, _settings, "push", "-q", "origin", "HEAD:" + Branch);
                    if (push.Ok)
                    {
                        done = true;
                        CampaignPushed();
                        foreach (string file in pushed)
                        {
                            MoveToSent(file);
                            state.Sent.Add(Path.GetFileName(file));
                        }
                    }
                    else if (!IsRejection(push.Output))
                    {
                        throw new InvalidOperationException("push failed: " + CoopGit.Explain(push.Output));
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
                CoopPool.Mirror(Repo("pool"), _settings.CoopFolder);
                CoopPool.Sent(poolStaged); // pushed (or already in the repo): after the mirror, so the soldier never vanishes from view
                state.Save();

                outcome.Ok = true;
                outcome.Message = $"sent {pushed.Count(IsData)}, finished {removed}, received {outcome.NewTickets} ticket(s) and {outcome.NewResults} result(s)"
                    + (campaignNote.Length > 0 ? "; " + campaignNote : "");
            }
            catch (Exception e)
            {
                outcome.Ok = false;
                outcome.Message = e.Message;
                try
                {
                    if (Directory.Exists(Path.Combine(RepoDir, ".git")))
                    {
                        outcome.Campaign = UpdateLocalCampaign(); // e.g. a refused take: still show who holds it
                    }
                }
                catch (Exception)
                {
                }
            }
            return outcome;
        }

        private static bool IsData(string file) => !file.EndsWith(".json", StringComparison.OrdinalIgnoreCase);

        private static bool Has(string text, string part) => text.IndexOf(part, StringComparison.OrdinalIgnoreCase) >= 0;

        private static bool IsRejection(string output) => Has(output, "rejected") || Has(output, "fetch first") || Has(output, "non-fast-forward");

        private static void Check(CoopGit.Result result)
        {
            if (!result.Ok)
            {
                throw new InvalidOperationException(CoopGit.Explain(result.Output));
            }
        }

        // ------------------------------------------------------------ repo

        private void EnsureClone()
        {
            if (Directory.Exists(Path.Combine(RepoDir, ".git")))
            {
                CoopGit.Result url = CoopGit.Run(RepoDir, _settings, "remote", "get-url", "origin");
                if (url.Ok && url.Output.Trim() == _settings.RepoUrl)
                {
                    return;
                }
                CoopNetFiles.DeleteFolder(RepoDir); // the repo changed
            }
            Directory.CreateDirectory(CoopNetSettings.Home);
            Check(CoopGit.Run(CoopNetSettings.Home, _settings, "clone", "-q", "--depth", "1", _settings.RepoUrl, RepoDir));
        }

        /// <summary>Fetches the remote's latest commit; false if the remote has no commits yet.</summary>
        private bool Fetch()
        {
            CoopGit.Result fetch = CoopGit.Run(RepoDir, _settings, "fetch", "-q", "--depth", "1", "origin", Branch);
            if (fetch.Ok)
            {
                return true;
            }
            if (Has(fetch.Output, "couldn't find remote ref"))
            {
                return false;
            }
            throw new InvalidOperationException("fetch failed: " + CoopGit.Explain(fetch.Output));
        }

        private void ResetToRemote(bool remoteEmpty)
        {
            if (remoteEmpty)
            {
                // a new campaign repo: start the branch from nothing
                Check(CoopGit.Run(RepoDir, _settings, "symbolic-ref", "HEAD", "refs/heads/" + Branch));
                CoopGit.Run(RepoDir, _settings, "rm", "-rq", "--cached", "--ignore-unmatch", ".");
                CoopGit.Run(RepoDir, _settings, "update-ref", "-d", "refs/heads/" + Branch);
            }
            else
            {
                Check(CoopGit.Run(RepoDir, _settings, "checkout", "-q", "-B", Branch, "FETCH_HEAD", "--force"));
            }
            CoopGit.Run(RepoDir, _settings, "clean", "-qfdx");
        }

        // ------------------------------------------------------------ outbound

        private List<string> StageOutbox()
        {
            List<string> staged = new List<string>();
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
                        File.Copy(file, Repo(kind, Path.GetFileName(file)), true);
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
            if (!File.Exists(file))
            {
                return;
            }
            string sent = Coop("outbox", "sent");
            Directory.CreateDirectory(sent);
            CoopNetFiles.Replace(file, Path.Combine(sent, Path.GetFileName(file)));
        }

        // ------------------------------------------------------------ inbound

        private int Deliver(string kind, string inbox, CoopSyncState state)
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
                File.Copy(data, Path.Combine(inbox, dataName), true);
                File.Copy(json, Path.Combine(inbox, Path.GetFileName(json)), true);
                state.Delivered.Add(dataName);
                state.Delivered.Add(Path.GetFileName(json));
                if (!state.Sent.Contains(dataName))
                {
                    count++; // only others' tickets are news
                }
            }
            return count;
        }

        /// <summary>A delivered ticket or result that has left the repo (played or applied elsewhere) leaves this inbox too.</summary>
        private void Withdraw(CoopSyncState state)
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

        // ------------------------------------------------------------ the shared campaign

        private string ExportFolder => Coop("outbox", "campaign");
        private string LocalFolder => Coop("campaign");

        /// <summary>Applies the action and the game's latest export to the repo copy (before commit); returns a note for the log.</summary>
        private string StageCampaign(CampaignAction action)
        {
            string lockPath = Repo("campaign", "lock.json");
            LockInfo held = CoopNetFiles.ReadJson<LockInfo>(lockPath);
            CampaignInfo current = CoopNetFiles.ReadJson<CampaignInfo>(Repo("campaign", "campaign.json"));
            bool mine = held?.HolderId == _settings.PlayerId;
            List<string> notes = new List<string>();

            // a share request: this export becomes the campaign (a new one, or a replacement), and this player holds it
            bool share = File.Exists(Path.Combine(ExportFolder, "share"));
            if (share && held != null && !mine)
            {
                throw new CampaignRefused($"{held.Holder} holds the campaign: it can't be replaced now");
            }

            switch (action)
            {
                case CampaignAction.Take:
                    if (current == null && !share)
                    {
                        throw new CampaignRefused("There is no campaign yet: in the game, load it and type coop_share");
                    }
                    if (held != null && !mine)
                    {
                        throw new CampaignRefused($"{held.Holder} holds the campaign (since {Local(held.SinceUtc)})");
                    }
                    if (!mine)
                    {
                        WriteLock(lockPath);
                        notes.Add("took the campaign");
                        mine = true;
                    }
                    break;
                case CampaignAction.TakeOver:
                    if (!mine)
                    {
                        WriteLock(lockPath);
                        notes.Add(held == null ? "took the campaign" : $"took the campaign over from {held.Holder}");
                        mine = true;
                    }
                    break;
                case CampaignAction.Break:
                    if (held != null)
                    {
                        File.Delete(lockPath);
                        notes.Add($"freed the campaign ({held.Holder} held it)");
                        mine = false;
                    }
                    break;
            }

            if (share)
            {
                if (!mine)
                {
                    WriteLock(lockPath);
                    mine = true;
                }
                notes.Add("shared the campaign");
            }

            // the holder's latest save goes up (also when handing back)
            if (mine)
            {
                CampaignInfo export = CoopNetFiles.ReadJson<CampaignInfo>(Path.Combine(ExportFolder, "campaign.json"));
                string exportSave = Path.Combine(ExportFolder, "campaign.zsav");
                bool sameGame = share || current == null || export?.GameId == current.GameId;
                // only saves made during this hold: an older export (from before a hand-back) must not overwrite what others played since
                LockInfo hold = CoopNetFiles.ReadJson<LockInfo>(lockPath);
                bool thisHold = share || (export != null && Time(export.SavedUtc) >= Time(hold?.SinceUtc));
                if (export != null && File.Exists(exportSave) && sameGame && thisHold && export.SavedUtc != current?.SavedUtc)
                {
                    Directory.CreateDirectory(Repo("campaign"));
                    File.Copy(exportSave, Repo("campaign", "campaign.zsav"), true);
                    export.UpdatedBy = _settings.PlayerName;
                    CoopNetFiles.WriteJson(Repo("campaign", "campaign.json"), export);
                    notes.Add($"campaign saved ({export.UserSetName}, {export.IngameTime})");
                }
                else if (export != null && !sameGame)
                {
                    notes.Add("the game's last save is from another campaign: not sent");
                }
            }

            if (action == CampaignAction.HandBack && mine)
            {
                File.Delete(lockPath);
                notes.Add("handed the campaign back");
            }
            return string.Join("; ", notes);
        }

        private void WriteLock(string lockPath)
        {
            CoopNetFiles.WriteJson(lockPath, new LockInfo { HolderId = _settings.PlayerId, Holder = _settings.PlayerName, SinceUtc = DateTime.UtcNow.ToString("o") });
        }

        private static DateTime Time(string utc) => DateTime.TryParse(utc, null, DateTimeStyles.RoundtripKind, out DateTime t)
            ? t.ToUniversalTime()
            : DateTime.MaxValue;

        internal static string Local(string utc) => DateTime.TryParse(utc, null, DateTimeStyles.RoundtripKind, out DateTime t)
            ? t.ToLocalTime().ToString("ddd HH:mm")
            : "?";

        /// <summary>After a successful push.</summary>
        private void CampaignPushed()
        {
            string share = Path.Combine(ExportFolder, "share");
            if (File.Exists(share))
            {
                File.Delete(share);
            }
        }

        /// <summary>Copies the repo's campaign save to coop\campaign and tells the game who holds it.</summary>
        private CampaignState UpdateLocalCampaign()
        {
            CampaignInfo info = CoopNetFiles.ReadJson<CampaignInfo>(Repo("campaign", "campaign.json"));
            LockInfo held = CoopNetFiles.ReadJson<LockInfo>(Repo("campaign", "lock.json"));
            Directory.CreateDirectory(LocalFolder);
            string repoSave = Repo("campaign", "campaign.zsav");
            string localSave = Path.Combine(LocalFolder, "campaign.zsav");
            CampaignState before = CoopNetFiles.ReadJson<CampaignState>(Path.Combine(LocalFolder, "state.json"));
            if (info != null && File.Exists(repoSave) && (before?.SavedUtc != info.SavedUtc || !File.Exists(localSave)))
            {
                File.Copy(repoSave, localSave + ".tmp", true);
                CoopNetFiles.Replace(localSave + ".tmp", localSave);
            }
            CampaignState state = new CampaignState
            {
                HasCampaign = info != null,
                GameId = info?.GameId,
                UserSetName = info?.UserSetName,
                IngameTime = info?.IngameTime,
                UpdatedBy = info?.UpdatedBy,
                SavedUtc = info?.SavedUtc,
                Holder = held?.Holder,
                HolderIsMe = held != null && held.HolderId == _settings.PlayerId,
                HeldSinceUtc = held?.SinceUtc,
            };
            CoopNetFiles.WriteJson(Path.Combine(LocalFolder, "state.json"), state);
            return state;
        }

        /// <summary>Whether anything waits in the outbox to be sent.</summary>
        public bool OutboxPending()
        {
            foreach (string kind in new[] { "tickets", "results" })
            {
                string outbox = Coop("outbox", kind);
                if (Directory.Exists(outbox) && Directory.GetFiles(outbox, "*.json").Length > 0)
                {
                    return true;
                }
            }
            return File.Exists(Path.Combine(ExportFolder, "share")) || CoopPool.Pending(_settings.CoopFolder);
        }
    }
}
