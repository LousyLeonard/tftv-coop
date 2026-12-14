namespace TftvCoopLauncher;

/// <summary>
/// The launcher's window: sync status, Sync now, what waits in the inbox, and a log. Closing it keeps the launcher
/// running in the notification area (Quit from the tray icon's menu stops it).
/// </summary>
internal sealed class MainForm : Form
{
    private Settings _settings = Settings.Load();
    private SyncService? _service;
    private bool _quitting;
    private bool _toldAboutTray;

    private readonly Label _status = new() { AutoSize = true, Font = new Font("Segoe UI Semibold", 13f) };
    private readonly Label _detail = new() { AutoSize = true, ForeColor = SystemColors.GrayText, MaximumSize = new Size(640, 0) };
    private readonly Button _syncNow = new() { Text = "Sync now", AutoSize = true };
    private readonly Button _settingsButton = new() { Text = "Settings", AutoSize = true };
    private readonly Button _folder = new() { Text = "Open coop folder", AutoSize = true };
    private readonly Label _campaign = new() { AutoSize = true, MaximumSize = new Size(620, 0), Font = new Font("Segoe UI", 10f) };
    private readonly Button _play = new() { Text = "Play campaign", AutoSize = true, Font = new Font("Segoe UI Semibold", 9.5f) };
    private readonly Button _handBack = new() { Text = "Hand back", AutoSize = true };
    private readonly Button _takeOver = new() { Text = "Take over", AutoSize = true };
    private readonly ListView _tickets = List("Missions waiting for you to play");
    private readonly ListView _results = List("Battle reports waiting for the campaign");
    private readonly TextBox _log = new() { Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, Font = new Font(FontFamily.GenericMonospace, 8.5f) };
    private readonly NotifyIcon _tray = new() { Text = "tftv-coop launcher", Visible = true };
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 1000 };
    private int _tick;

    public MainForm()
    {
        Text = "tftv-coop launcher";
        Icon = AppIcon.Get();
        _tray.Icon = Icon;
        Font = new Font("Segoe UI", 9f);
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(680, 660);
        MinimumSize = new Size(560, 460);
        Padding = new Padding(12);

        TableLayoutPanel layout = new() { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7 };
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 30));
        layout.RowStyles.Add(new RowStyle(SizeType.Percent, 40));

        layout.Controls.Add(_status, 0, 0);
        layout.Controls.Add(_detail, 0, 1);
        FlowLayoutPanel campaignButtons = new() { AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0, 6, 0, 0) };
        campaignButtons.Controls.Add(_play);
        campaignButtons.Controls.Add(_handBack);
        campaignButtons.Controls.Add(_takeOver);
        FlowLayoutPanel campaignPanel = new() { AutoSize = true, Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        campaignPanel.Controls.Add(_campaign);
        campaignPanel.Controls.Add(campaignButtons);
        GroupBox campaignGroup = new() { Text = "Campaign", Dock = DockStyle.Fill, AutoSize = true, Padding = new Padding(8) };
        campaignGroup.Controls.Add(campaignPanel);
        FlowLayoutPanel buttons = new() { AutoSize = true, Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 8) };
        buttons.Controls.Add(_syncNow);
        buttons.Controls.Add(_settingsButton);
        buttons.Controls.Add(_folder);
        layout.Controls.Add(buttons, 0, 2);
        layout.Controls.Add(campaignGroup, 0, 3);
        layout.Controls.Add(Group("Missions waiting for you", _tickets), 0, 4);
        layout.Controls.Add(Group("Battle reports waiting for the campaign holder", _results), 0, 5);
        layout.Controls.Add(Group("Log", _log), 0, 6);
        Controls.Add(layout);

        ContextMenuStrip menu = new();
        menu.Items.Add("Open", null, (_, _) => ShowWindow());
        menu.Items.Add("Sync now", null, (_, _) => SyncNow());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit", null, (_, _) => Quit());
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => ShowWindow();
        _tray.BalloonTipClicked += (_, _) => ShowWindow();

        _syncNow.Click += (_, _) => SyncNow();
        _play.Click += (_, _) => PlayCampaign();
        _handBack.Click += (_, _) => _service?.Request(CampaignAction.HandBack);
        _takeOver.Click += (_, _) =>
        {
            string holder = _service?.Campaign?.Holder ?? "someone";
            if (MessageBox.Show(this, $"{holder} holds the campaign. Take it over?\n\nYou get their last saved state; anything {holder} plays after their last save is lost, and their saves stop being shared.",
                    "Take over", MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) == DialogResult.OK)
            {
                _service?.Request(CampaignAction.TakeOver);
            }
        };
        _settingsButton.Click += (_, _) => OpenSettings(firstRun: false);
        _folder.Click += (_, _) =>
        {
            Directory.CreateDirectory(_settings.CoopFolder);
            System.Diagnostics.Process.Start("explorer.exe", _settings.CoopFolder);
        };
        _timer.Tick += (_, _) => Refresh(lists: ++_tick % 2 == 0);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        if (string.IsNullOrWhiteSpace(_settings.RepoUrl) && !OpenSettings(firstRun: true))
        {
            Quit();
            return;
        }
        StartService();
        _timer.Start();
        Refresh(lists: true);
    }

    private static ListView List(string name) => new()
    {
        Name = name,
        Dock = DockStyle.Fill,
        View = View.Details,
        FullRowSelect = true,
        HeaderStyle = ColumnHeaderStyle.Nonclickable,
        Columns = { { "Mission", 200 }, { "", 300 }, { "Arrived", 120 } },
    };

    private static GroupBox Group(string title, Control content)
    {
        GroupBox group = new() { Text = title, Dock = DockStyle.Fill, Padding = new Padding(8) };
        group.Controls.Add(content);
        return group;
    }

    // ------------------------------------------------------------ sync

    private void StartService()
    {
        _service?.Dispose();
        _service = new SyncService(_settings);
        _service.Syncing += () => BeginInvoke(() => Refresh(lists: false));
        _service.Synced += (asked, outcome) => BeginInvoke(() => OnSynced(asked, outcome));
        Log($"Syncing with {_settings.RepoUrl} as {_settings.PlayerName}.");
        _service.Start();
    }

    private void SyncNow()
    {
        _service?.SyncNow();
        Refresh(lists: false);
    }

    private void OnSynced(bool asked, SyncEngine.Outcome outcome)
    {
        if (_startGameAfterTake && _service?.Campaign?.HolderIsMe == true)
        {
            _startGameAfterTake = false;
            StartGame();
        }
        else if (_startGameAfterTake && !outcome.Ok)
        {
            _startGameAfterTake = false; // refused: the log says why
        }
        bool holder = _service?.Campaign?.HolderIsMe == true;
        if (_wasHolder && !holder && _service?.Campaign?.Holder is string other)
        {
            Notify("The campaign was taken over", $"{other} took over the campaign. Your saves are no longer shared.");
        }
        _wasHolder = holder;
        bool quiet = outcome.Ok && outcome.Message.StartsWith("sent 0, finished 0, received 0 ticket(s) and 0 result(s)");
        if (!quiet || asked)
        {
            Log((asked ? "sync now: " : "") + (outcome.Ok ? outcome.Message : "FAILED: " + Launcher.Explain(outcome.Message)));
        }
        if (outcome.NewTickets > 0)
        {
            Notify("A delegated mission is waiting for you", "In the game: main menu > LOAD COOP GAME.");
        }
        if (outcome.NewResults > 0)
        {
            Notify("A battle report has arrived", "Whoever holds the campaign is offered it in the geoscape.");
        }
        Refresh(lists: true);
    }

    private void Notify(string title, string text)
    {
        _tray.BalloonTipTitle = title;
        _tray.BalloonTipText = text;
        _tray.ShowBalloonTip(8000);
    }

    // ------------------------------------------------------------ display

    private void Refresh(bool lists)
    {
        if (_service == null)
        {
            return;
        }
        if (_service.Busy)
        {
            _status.Text = "Syncing...";
            _status.ForeColor = SystemColors.ControlText;
        }
        else if (_service.LastOutcome is { Ok: false } failed)
        {
            _status.Text = "Sync failed";
            _status.ForeColor = Color.Firebrick;
            _detail.Text = Launcher.Explain(failed.Message) + "  Retrying shortly.";
        }
        else if (_service.LastSyncUtc is DateTime last)
        {
            double seconds = (DateTime.UtcNow - last).TotalSeconds;
            _status.Text = seconds < 10 ? "Synced just now" : seconds < 90 ? $"Synced {(int)seconds} seconds ago" : $"Synced {(int)(seconds / 60)} minutes ago";
            _status.ForeColor = Color.ForestGreen;
        }
        else
        {
            _status.Text = "Starting...";
        }
        if (_service.LastOutcome is not { Ok: false })
        {
            _detail.Text = $"{_settings.RepoUrl}  ·  playing as {_settings.PlayerName}";
        }
        _syncNow.Enabled = !_service.Busy;
        RefreshCampaign();
        _tray.Text = Truncate("tftv-coop: " + _status.Text, 63);

        if (lists)
        {
            Fill(_tickets, Launcher.WaitingTickets(_settings), "Nothing waiting.");
            Fill(_results, Launcher.WaitingResults(_settings), "Nothing waiting.");
        }
    }

    private void RefreshCampaign()
    {
        CampaignState? c = _service?.Campaign;
        bool busy = _service?.Busy == true;
        if (c == null)
        {
            _campaign.Text = "Checking the campaign...";
            _play.Enabled = _handBack.Enabled = _takeOver.Enabled = false;
            return;
        }
        if (!c.HasCampaign)
        {
            _campaign.Text = "No campaign shared yet. To share one: in the game, load it and type coop_share in the console.";
            _play.Enabled = _handBack.Enabled = _takeOver.Enabled = false;
            return;
        }
        string what = $"{c.UserSetName}  ·  {c.IngameTime}  ·  last saved by {c.UpdatedBy}";
        string who = c.Holder == null ? "Free: anyone can play it."
            : c.HolderIsMe ? $"You hold it (since {Since(c.HeldSinceUtc)}). In the game: LOAD COOP GAME > the campaign. Closing the game or loading something else hands it back."
            : $"{c.Holder} holds it (since {Since(c.HeldSinceUtc)}).";
        _campaign.Text = what + Environment.NewLine + who;
        _play.Enabled = !busy && (c.Holder == null || c.HolderIsMe);
        _play.Text = c.HolderIsMe ? "Start the game" : "Play campaign";
        _handBack.Visible = c.HolderIsMe;
        _handBack.Enabled = !busy;
        _takeOver.Visible = c.Holder != null && !c.HolderIsMe;
        _takeOver.Enabled = !busy;
    }

    private static string Since(string? utc) => DateTime.TryParse(utc, null, System.Globalization.DateTimeStyles.RoundtripKind, out DateTime t)
        ? t.ToLocalTime().ToString("ddd HH:mm")
        : "?";

    /// <summary>Takes the campaign (if free) and starts Phoenix Point through Steam, unless it is running.</summary>
    private void PlayCampaign()
    {
        if (_service?.Campaign?.HolderIsMe != true)
        {
            _startGameAfterTake = true;
            _service?.Request(CampaignAction.Take);
            return;
        }
        StartGame();
    }

    private bool _startGameAfterTake;
    private bool _wasHolder;

    private void StartGame()
    {
        if (_service?.GameRunning == true)
        {
            Log("Phoenix Point is already running: load the campaign from LOAD COOP GAME.");
            return;
        }
        Log("Starting Phoenix Point through Steam (choose to play with mods).");
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("steam://run/839770") { UseShellExecute = true });
    }

    private static string Truncate(string text, int max) => text.Length <= max ? text : text[..max];

    private static void Fill(ListView list, List<Launcher.Item> items, string empty)
    {
        List<string> rows = items.Select(i => $"{i.Title}|{i.Detail}|{i.Time}").ToList();
        if (list.Tag is List<string> shown && shown.SequenceEqual(rows))
        {
            return;
        }
        list.Tag = rows;
        list.BeginUpdate();
        list.Items.Clear();
        foreach (Launcher.Item item in items)
        {
            list.Items.Add(new ListViewItem(new[] { item.Title, item.Detail, item.Time.ToString("ddd HH:mm") }));
        }
        if (items.Count == 0)
        {
            list.Items.Add(new ListViewItem(new[] { empty, "", "" }) { ForeColor = SystemColors.GrayText });
        }
        list.EndUpdate();
    }

    private void Log(string line)
    {
        _log.AppendText($"{DateTime.Now:HH:mm:ss}  {line}{Environment.NewLine}");
        if (_log.Lines.Length > 300)
        {
            _log.Lines = _log.Lines[^200..];
        }
    }

    // ------------------------------------------------------------ settings, window, quit

    private bool OpenSettings(bool firstRun)
    {
        Settings edited = Settings.Load();
        using SetupForm form = new(edited, firstRun);
        if (form.ShowDialog(this) != DialogResult.OK)
        {
            return false;
        }
        bool changed = edited.RepoUrl != _settings.RepoUrl || edited.PlayerName != _settings.PlayerName;
        _settings = edited;
        if (changed && !firstRun)
        {
            Log("Settings changed.");
            StartService();
        }
        return true;
    }

    private void ShowWindow()
    {
        Show();
        WindowState = FormWindowState.Normal;
        Activate();
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (!_quitting && e.CloseReason == CloseReason.UserClosing)
        {
            e.Cancel = true; // keep syncing in the notification area
            Hide();
            if (!_toldAboutTray)
            {
                _toldAboutTray = true;
                Notify("Still syncing", "The launcher keeps running here. Right-click the icon to quit.");
            }
            return;
        }
        base.OnFormClosing(e);
    }

    private void Quit()
    {
        _quitting = true;
        _timer.Stop();
        _tray.Visible = false;
        _service?.Dispose();
        _service = null;
        Close();
        Application.Exit();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            _service?.Dispose();
            _tray.Dispose();
            _timer.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal static class AppIcon
{
    private static Icon? _icon;

    /// <summary>The exe's own icon (app.ico).</summary>
    public static Icon Get() => _icon ??= Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application;
}
