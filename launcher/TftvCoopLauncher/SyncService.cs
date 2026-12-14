namespace TftvCoopLauncher;

/// <summary>
/// Keeps syncing in the background: every SyncIntervalSeconds, at once when the game writes coop\sync\request,
/// or when SyncNow is called; and writes the game's heartbeat every 5 seconds.
/// </summary>
internal sealed class SyncService : IDisposable
{
    private readonly Settings _settings;
    private readonly AutoResetEvent _wake = new(false);
    private readonly CancellationTokenSource _stop = new();
    private Thread? _thread;
    private volatile bool _syncNow;
    private CampaignAction _action = CampaignAction.None;
    private bool _gameSeen;
    private bool _handBackPending;
    private DateTime _nextGameCheck = DateTime.MinValue;

    public SyncService(Settings settings)
    {
        _settings = settings;
    }

    /// <summary>Raised on the sync thread after each sync: (requested by the game or the player, outcome).</summary>
    public event Action<bool, SyncEngine.Outcome>? Synced;

    /// <summary>Raised on the sync thread when a sync starts.</summary>
    public event Action? Syncing;

    public bool Busy { get; private set; }
    public DateTime? LastSyncUtc { get; private set; }
    public SyncEngine.Outcome? LastOutcome { get; private set; }
    public CampaignState? Campaign { get; private set; }

    /// <summary>Whether Phoenix Point is running (checked every couple of seconds).</summary>
    public bool GameRunning { get; private set; }

    /// <summary>Runs a campaign action with the next sync, at once.</summary>
    public void Request(CampaignAction action)
    {
        lock (this)
        {
            _action = action;
        }
        SyncNow();
    }

    public void Start()
    {
        _thread = new Thread(Loop) { IsBackground = true, Name = "sync" };
        _thread.Start();
    }

    public void SyncNow()
    {
        _syncNow = true;
        _wake.Set();
    }

    private void Loop()
    {
        string request = Path.Combine(_settings.CoopFolder, "sync", "request");
        string handBack = Path.Combine(_settings.CoopFolder, "sync", "handback");
        string take = Path.Combine(_settings.CoopFolder, "sync", "take");
        SyncEngine engine = new(_settings);
        DateTime nextSync = DateTime.UtcNow;
        DateTime nextHeartbeat = DateTime.UtcNow;
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                CheckGame();
                CampaignAction action;
                lock (this)
                {
                    action = _action;
                    _action = CampaignAction.None;
                }
                // the game asks for a hand-back when its player loads something other than the campaign
                if (File.Exists(handBack))
                {
                    File.Delete(handBack);
                    _handBackPending = true; // until it has gone through (a failed sync retries)
                }
                // the game asks to take the campaign when its player loads it while it is free
                if (File.Exists(take))
                {
                    File.Delete(take);
                    if (action == CampaignAction.None)
                    {
                        action = CampaignAction.Take;
                        _handBackPending = false;
                    }
                }
                if (_handBackPending && Campaign?.HolderIsMe == true && action == CampaignAction.None)
                {
                    action = CampaignAction.HandBack;
                }
                // ... and the holder closing the game hands it back too
                if (Campaign?.HolderIsMe == true && _gameSeen && !GameRunning && action == CampaignAction.None)
                {
                    action = CampaignAction.HandBack;
                }
                bool asked = _syncNow || File.Exists(request) || action != CampaignAction.None;
                if (asked || DateTime.UtcNow >= nextSync)
                {
                    _syncNow = false;
                    if (File.Exists(request))
                    {
                        File.Delete(request);
                    }
                    DateTime started = DateTime.UtcNow;
                    Busy = true;
                    Syncing?.Invoke();
                    SyncEngine.Outcome outcome = engine.Sync(action);
                    if (outcome.Campaign != null)
                    {
                        Campaign = outcome.Campaign;
                    }
                    if (Campaign?.HolderIsMe != true)
                    {
                        _gameSeen = false; // watch the game again from the next take
                        _handBackPending = false;
                    }
                    else if (action is CampaignAction.Take or CampaignAction.TakeOver)
                    {
                        _handBackPending = false; // taken again since
                    }
                    else if (GameRunning)
                    {
                        _gameSeen = true;
                    }
                    Busy = false;
                    LastSyncUtc = started;
                    LastOutcome = outcome;
                    Launcher.WriteStatus(_settings, outcome, started);
                    Synced?.Invoke(asked, outcome);
                    nextSync = DateTime.UtcNow.AddSeconds(outcome.Ok ? _settings.SyncIntervalSeconds : Math.Min(_settings.SyncIntervalSeconds, 20));
                    nextHeartbeat = DateTime.UtcNow.AddSeconds(5);
                }
                else if (DateTime.UtcNow >= nextHeartbeat)
                {
                    Launcher.WriteStatus(_settings, null);
                    nextHeartbeat = DateTime.UtcNow.AddSeconds(5);
                }
            }
            catch (Exception e)
            {
                Busy = false;
                SyncEngine.Outcome failed = new() { Ok = false, Message = e.Message };
                LastOutcome = failed;
                Synced?.Invoke(false, failed);
                nextSync = DateTime.UtcNow.AddSeconds(20);
            }
            WaitHandle.WaitAny(new[] { _wake, _stop.Token.WaitHandle }, 500);
        }
    }

    private void CheckGame()
    {
        if (DateTime.UtcNow < _nextGameCheck)
        {
            return;
        }
        _nextGameCheck = DateTime.UtcNow.AddSeconds(2);
        System.Diagnostics.Process[] found = System.Diagnostics.Process.GetProcessesByName("PhoenixPointWin64");
        GameRunning = found.Length > 0;
        foreach (System.Diagnostics.Process process in found)
        {
            process.Dispose();
        }
        if (GameRunning && Campaign?.HolderIsMe == true)
        {
            _gameSeen = true;
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _thread?.Join(TimeSpan.FromSeconds(10)); // let a sync under way finish
        _wake.Dispose();
        _stop.Dispose();
    }
}
