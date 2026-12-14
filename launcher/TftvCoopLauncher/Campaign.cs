using System.Text.Json;

namespace TftvCoopLauncher;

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
    public string? GameId { get; set; }
    public string? SaveName { get; set; }
    public string? UserSetName { get; set; }
    public string? IngameTime { get; set; }
    public string? SavedUtc { get; set; }
    public string? UpdatedBy { get; set; }
}

/// <summary>campaign/lock.json in the repo: who holds the campaign. No file: free.</summary>
internal sealed class LockInfo
{
    public string? HolderId { get; set; }
    public string? Holder { get; set; }
    public string? SinceUtc { get; set; }
}

/// <summary>What the game and the window are told (coop\campaign\state.json).</summary>
internal sealed class CampaignState
{
    public bool HasCampaign { get; set; }
    public string? GameId { get; set; }
    public string? UserSetName { get; set; }
    public string? IngameTime { get; set; }
    public string? UpdatedBy { get; set; }
    public string? SavedUtc { get; set; }
    public string? Holder { get; set; }
    public bool HolderIsMe { get; set; }
    public string? HeldSinceUtc { get; set; }
}

/// <summary>The campaign took a different turn than asked (e.g. Take while someone else holds it).</summary>
internal sealed class CampaignRefused : Exception
{
    public CampaignRefused(string message) : base(message)
    {
    }
}

/// <summary>
/// The shared campaign in the repo:
///   campaign/campaign.zsav + campaign.json   the latest save, pushed by the holder at every save
///   campaign/lock.json                       the holder (no file: free)
/// From the game: coop\outbox\campaign\campaign.zsav + .json (the mod exports each save of the campaign while this player
/// holds it; a "share" file there makes it the campaign). To the game: coop\campaign\campaign.zsav (the repo's latest)
/// and state.json (who holds it).
/// </summary>
internal sealed partial class SyncEngine
{
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    private string ExportFolder => Coop("outbox", "campaign");
    private string LocalFolder => Coop("campaign");

    private static T? ReadJson<T>(string path) where T : class
    {
        try
        {
            return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private static void WriteJson(string path, object value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        string temp = path + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(value, Json));
        File.Move(temp, path, overwrite: true);
    }

    /// <summary>Applies the action and the game's latest export to the repo copy (before commit); returns a note for the log.</summary>
    private string StageCampaign(CampaignAction action)
    {
        string lockPath = Repo("campaign", "lock.json");
        LockInfo? held = ReadJson<LockInfo>(lockPath);
        CampaignInfo? current = ReadJson<CampaignInfo>(Repo("campaign", "campaign.json"));
        bool mine = held?.HolderId == _settings.PlayerId;
        List<string> notes = new();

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
            CampaignInfo? export = ReadJson<CampaignInfo>(Path.Combine(ExportFolder, "campaign.json"));
            string exportSave = Path.Combine(ExportFolder, "campaign.zsav");
            bool sameGame = share || current == null || export?.GameId == current.GameId;
            // only saves made during this hold: an older export (from before a hand-back) must not overwrite what others played since
            LockInfo? hold = ReadJson<LockInfo>(lockPath);
            bool thisHold = share || (export != null && Time(export.SavedUtc) >= Time(hold?.SinceUtc));
            if (export != null && File.Exists(exportSave) && sameGame && thisHold && export.SavedUtc != current?.SavedUtc)
            {
                Directory.CreateDirectory(Repo("campaign"));
                File.Copy(exportSave, Repo("campaign", "campaign.zsav"), overwrite: true);
                export.UpdatedBy = _settings.PlayerName;
                WriteJson(Repo("campaign", "campaign.json"), export);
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
        WriteJson(lockPath, new LockInfo { HolderId = _settings.PlayerId, Holder = _settings.PlayerName, SinceUtc = DateTime.UtcNow.ToString("o") });
    }

    private static DateTime Time(string? utc) => DateTime.TryParse(utc, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime t)
        ? t.ToUniversalTime()
        : DateTime.MaxValue;

    private static string Local(string? utc) => DateTime.TryParse(utc, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime t)
        ? t.ToLocalTime().ToString("ddd HH:mm")
        : "?";

    /// <summary>After a successful push.</summary>
    private void CampaignPushed(CampaignAction action)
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
        CampaignInfo? info = ReadJson<CampaignInfo>(Repo("campaign", "campaign.json"));
        LockInfo? held = ReadJson<LockInfo>(Repo("campaign", "lock.json"));
        Directory.CreateDirectory(LocalFolder);
        string repoSave = Repo("campaign", "campaign.zsav");
        string localSave = Path.Combine(LocalFolder, "campaign.zsav");
        CampaignState? before = ReadJson<CampaignState>(Path.Combine(LocalFolder, "state.json"));
        if (info != null && File.Exists(repoSave) && (before?.SavedUtc != info.SavedUtc || !File.Exists(localSave)))
        {
            File.Copy(repoSave, localSave + ".tmp", overwrite: true);
            File.Move(localSave + ".tmp", localSave, overwrite: true);
        }
        CampaignState state = new()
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
        WriteJson(Path.Combine(LocalFolder, "state.json"), state);
        return state;
    }
}
