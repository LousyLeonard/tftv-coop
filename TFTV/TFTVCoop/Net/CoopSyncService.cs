using System;
using System.Threading;

namespace TFTV.TFTVCoop.Net
{
    /// <summary>
    /// Keeps syncing on a background thread: every SyncIntervalSeconds, and at once when asked (SYNC, a save of the campaign,
    /// LOAD COOP GAME, a campaign action). One sync at a time; RunNow runs one on the caller's thread (closing the game).
    /// </summary>
    internal sealed class CoopSyncService
    {
        private readonly object _syncLock = new object(); // one engine run at a time
        private readonly object _stateLock = new object();
        private readonly AutoResetEvent _wake = new AutoResetEvent(false);
        private CoopNetSettings _settings;
        private Thread _thread;
        private volatile bool _stopping;
        private CampaignAction _action = CampaignAction.None;
        private bool _handBackPending;
        private long _requested;
        private long _completed;
        private DateTime _nextSync = DateTime.UtcNow;

        /// <param name="handBackIfHeld">Hand the campaign back once a sync shows this player still holds it: the game has
        /// just started, so a lock this player holds is left from a session that ended without handing back (a crash).</param>
        public CoopSyncService(CoopNetSettings settings, bool handBackIfHeld)
        {
            _settings = settings;
            _handBackPending = handBackIfHeld;
        }

        /// <summary>Log lines, from any thread.</summary>
        public Action<string> Log = _ => { };

        /// <summary>Raised on the syncing thread after each sync: (asked for, rather than the timer; outcome).</summary>
        public event Action<bool, CoopSyncEngine.Outcome> Synced;

        public volatile bool Busy;
        public DateTime LastSyncUtc { get; private set; }
        public CoopSyncEngine.Outcome LastOutcome { get; private set; }
        public CampaignState Campaign { get; private set; }

        public CoopNetSettings Settings
        {
            get
            {
                lock (_stateLock)
                {
                    return _settings;
                }
            }
        }

        public bool HandBackPending
        {
            get
            {
                lock (_stateLock)
                {
                    return _handBackPending;
                }
            }
        }

        /// <summary>New settings (COOP SETTINGS saved): used from the next sync, which starts at once.</summary>
        public void UpdateSettings(CoopNetSettings settings)
        {
            lock (_stateLock)
            {
                _settings = settings;
                Campaign = null;
            }
            SyncNow();
        }

        public void Start()
        {
            if (_thread != null)
            {
                return;
            }
            _thread = new Thread(Loop) { IsBackground = true, Name = "tftv-coop sync" };
            _thread.Start();
        }

        /// <summary>Stops the loop; waits for a sync under way to finish, up to wait.</summary>
        public void Stop(TimeSpan wait)
        {
            _stopping = true;
            _wake.Set();
            _thread?.Join(wait);
        }

        /// <summary>Asks for a sync now; returns a number to pass to Done.</summary>
        public long SyncNow()
        {
            long ticket = Interlocked.Increment(ref _requested);
            _wake.Set();
            return ticket;
        }

        /// <summary>Whether a sync that started after SyncNow returned ticket has finished.</summary>
        public bool Done(long ticket) => Interlocked.Read(ref _completed) >= ticket;

        /// <summary>Runs a campaign action with a sync, at once.</summary>
        public long Request(CampaignAction action)
        {
            lock (_stateLock)
            {
                _action = action;
                if (action == CampaignAction.Take || action == CampaignAction.TakeOver)
                {
                    _handBackPending = false;
                }
            }
            return SyncNow();
        }

        /// <summary>Hands the campaign back as soon as a sync can (retried until it goes through, while this player holds it).</summary>
        public long RequestHandBack()
        {
            lock (_stateLock)
            {
                _handBackPending = true;
            }
            return SyncNow();
        }

        /// <summary>The holder is back in the campaign: a hand-back not yet done is no longer wanted.</summary>
        public void CancelHandBack()
        {
            lock (_stateLock)
            {
                _handBackPending = false;
                if (_action == CampaignAction.HandBack)
                {
                    _action = CampaignAction.None;
                }
            }
        }

        /// <summary>One sync on this thread, after any sync under way (waits up to wait for it); null if that one didn't finish.</summary>
        public CoopSyncEngine.Outcome RunNow(CampaignAction action, TimeSpan wait)
        {
            if (!Monitor.TryEnter(_syncLock, wait))
            {
                return null;
            }
            try
            {
                return RunLocked(action, true);
            }
            finally
            {
                Monitor.Exit(_syncLock);
            }
        }

        private CoopSyncEngine.Outcome RunLocked(CampaignAction action, bool asked)
        {
            CoopNetSettings settings = Settings;
            long served = Interlocked.Read(ref _requested);
            Busy = true;
            CoopSyncEngine.Outcome outcome;
            try
            {
                outcome = settings.Configured
                    ? new CoopSyncEngine(settings).Sync(action)
                    : new CoopSyncEngine.Outcome { Ok = false, Message = "not set up: see COOP SETTINGS" };
            }
            catch (Exception e)
            {
                outcome = new CoopSyncEngine.Outcome { Ok = false, Message = e.Message };
            }
            lock (_stateLock)
            {
                if (outcome.Campaign != null && ReferenceEquals(settings, _settings))
                {
                    Campaign = outcome.Campaign;
                }
                if (Campaign?.HolderIsMe != true)
                {
                    _handBackPending = false; // nothing (left) to hand back
                }
                LastSyncUtc = DateTime.UtcNow;
                LastOutcome = outcome;
                // the first sync only learns who holds the campaign: a hand-back left from a crash follows at once
                bool handBackNext = _handBackPending && Campaign?.HolderIsMe == true && action != CampaignAction.HandBack;
                _nextSync = DateTime.UtcNow.AddSeconds(handBackNext ? 0 : outcome.Ok ? settings.SyncIntervalSeconds : Math.Min(settings.SyncIntervalSeconds, 20));
            }
            Busy = false;
            if (Interlocked.Read(ref _completed) < served)
            {
                Interlocked.Exchange(ref _completed, served);
            }
            if (settings.Configured)
            {
                Log($"{(action != CampaignAction.None ? action + ": " : "")}{(outcome.Ok ? "ok" : "FAILED")}: {outcome.Message}");
            }
            try
            {
                Synced?.Invoke(asked, outcome);
            }
            catch (Exception e)
            {
                Log("Synced handler failed: " + e);
            }
            return outcome;
        }

        private void Loop()
        {
            while (!_stopping)
            {
                try
                {
                    CampaignAction action;
                    bool asked;
                    bool due;
                    lock (_stateLock)
                    {
                        asked = _action != CampaignAction.None || Interlocked.Read(ref _requested) > Interlocked.Read(ref _completed);
                        due = DateTime.UtcNow >= _nextSync && _settings.Configured;
                        action = CampaignAction.None;
                        if (asked || due)
                        {
                            action = _action;
                            _action = CampaignAction.None;
                            // a hand-back that hasn't gone through yet (asked for, or left from a crash) goes with the next sync
                            if (action == CampaignAction.None && _handBackPending && Campaign?.HolderIsMe == true)
                            {
                                action = CampaignAction.HandBack;
                            }
                        }
                    }
                    if (asked || due)
                    {
                        lock (_syncLock)
                        {
                            RunLocked(action, asked);
                        }
                    }
                }
                catch (Exception e)
                {
                    Busy = false;
                    Log("sync loop: " + e);
                    _nextSync = DateTime.UtcNow.AddSeconds(20);
                }
                _wake.WaitOne(500);
            }
        }
    }
}
