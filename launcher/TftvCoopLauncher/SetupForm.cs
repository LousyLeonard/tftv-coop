namespace TftvCoopLauncher;

/// <summary>Player name, campaign repo address, this player's public key, and a connection test.</summary>
internal sealed class SetupForm : Form
{
    private readonly Settings _settings;
    private readonly TextBox _name = new() { Dock = DockStyle.Fill };
    private readonly TextBox _repo = new() { Dock = DockStyle.Fill, PlaceholderText = "git@github.com:owner/our-campaign.git" };
    private readonly TextBox _key = new() { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true, Height = 54, Font = new Font(FontFamily.GenericMonospace, 8.5f) };
    private readonly Button _copy = new() { Text = "Copy", AutoSize = true };
    private readonly Button _newKey = new() { Text = "New key", AutoSize = true };
    private readonly Button _test = new() { Text = "Test connection", AutoSize = true };
    private readonly Label _result = new() { AutoSize = true, MaximumSize = new Size(520, 0), Padding = new Padding(0, 6, 0, 0) };
    private readonly Label _keyHelp = new()
    {
        AutoSize = true,
        MaximumSize = new Size(520, 0),
        ForeColor = SystemColors.GrayText,
        Text = "Send this key to the campaign owner. They add it to the repo under Settings > Deploy keys, with \"Allow write access\" ticked. " +
               "It opens only the campaign repo. Keep the private key (next to launcher.json) to yourself.",
    };

    public SetupForm(Settings settings, bool firstRun)
    {
        _settings = settings;
        Text = firstRun ? "tftv-coop: set up" : "tftv-coop: settings";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Padding = new Padding(12);
        Font = new Font("Segoe UI", 9f);
        Icon = AppIcon.Get();

        _name.Text = settings.PlayerName;
        _repo.Text = settings.RepoUrl ?? "";

        TableLayoutPanel grid = new() { AutoSize = true, ColumnCount = 2, Dock = DockStyle.Fill };
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        grid.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 530));

        Label intro = new()
        {
            AutoSize = true,
            MaximumSize = new Size(640, 0),
            Padding = new Padding(0, 0, 0, 10),
            Text = "The launcher sends delegated missions and battle results between players through the campaign's private git repo. " +
                   "The campaign owner gives everyone the repo address.",
        };
        grid.Controls.Add(intro, 0, 0);
        grid.SetColumnSpan(intro, 2);

        grid.Controls.Add(Caption("Your name"), 0, 1);
        grid.Controls.Add(_name, 1, 1);
        grid.Controls.Add(Caption("Campaign repo"), 0, 2);
        grid.Controls.Add(_repo, 1, 2);

        grid.Controls.Add(Caption("Your public key"), 0, 3);
        FlowLayoutPanel keyPanel = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, Dock = DockStyle.Fill, WrapContents = false };
        _key.Width = 520;
        keyPanel.Controls.Add(_key);
        FlowLayoutPanel keyButtons = new() { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        keyButtons.Controls.Add(_copy);
        keyButtons.Controls.Add(_newKey);
        keyPanel.Controls.Add(keyButtons);
        keyPanel.Controls.Add(_keyHelp);
        grid.Controls.Add(keyPanel, 1, 3);

        FlowLayoutPanel testPanel = new() { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new Padding(0, 8, 0, 0) };
        testPanel.Controls.Add(_test);
        testPanel.Controls.Add(_result);
        grid.Controls.Add(testPanel, 1, 4);

        Button save = new() { Text = "Save", AutoSize = true, DialogResult = DialogResult.None };
        Button cancel = new() { Text = firstRun ? "Quit" : "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        FlowLayoutPanel buttons = new() { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, Padding = new Padding(0, 12, 0, 0) };
        buttons.Controls.Add(cancel);
        buttons.Controls.Add(save);
        grid.Controls.Add(buttons, 0, 5);
        grid.SetColumnSpan(buttons, 2);

        Controls.Add(grid);
        AcceptButton = save;
        CancelButton = cancel;

        _copy.Click += (_, _) =>
        {
            if (_key.Text.Length > 0)
            {
                Clipboard.SetText(_key.Text);
                _copy.Text = "Copied";
            }
        };
        _newKey.Click += (_, _) =>
        {
            if (MessageBox.Show(this, "Make a new key? The current one stops working for this launcher: send the new key to the campaign owner.\n\nThe old key is kept as a backup next to launcher.json.",
                    "New key", MessageBoxButtons.OKCancel, MessageBoxIcon.Question) != DialogResult.OK)
            {
                return;
            }
            try
            {
                Launcher.ReplaceKey(_settings);
                _copy.Text = "Copy";
                ShowKey();
            }
            catch (Exception e)
            {
                _keyHelp.Text = "Couldn't make a key: " + e.Message;
            }
        };
        _repo.TextChanged += (_, _) => ShowKey();
        _test.Click += async (_, _) => await Test();
        save.Click += (_, _) =>
        {
            if (string.IsNullOrWhiteSpace(_repo.Text) || string.IsNullOrWhiteSpace(_name.Text))
            {
                _result.ForeColor = Color.Firebrick;
                _result.Text = "Enter your name and the campaign repo address.";
                return;
            }
            Apply();
            _settings.Save();
            DialogResult = DialogResult.OK;
            Close();
        };
        ShowKey();
    }

    private static Label Caption(string text) => new() { Text = text, AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Top, Padding = new Padding(0, 6, 10, 0) };

    private void Apply()
    {
        _settings.PlayerName = _name.Text.Trim();
        _settings.RepoUrl = _repo.Text.Trim();
        if (Launcher.NeedsSsh(_settings.RepoUrl))
        {
            Launcher.EnsureKey(_settings);
        }
    }

    /// <summary>An SSH address needs a key: create it as soon as one is typed, so it can be sent before anything else.</summary>
    private void ShowKey()
    {
        bool ssh = Launcher.NeedsSsh(_repo.Text.Trim()) || string.IsNullOrWhiteSpace(_repo.Text);
        if (ssh && Launcher.PublicKey == null)
        {
            try
            {
                Launcher.EnsureKey(_settings);
            }
            catch (Exception e)
            {
                _key.Text = "";
                _keyHelp.Text = "Couldn't create a key: " + e.Message;
                return;
            }
        }
        _key.Text = ssh ? Launcher.PublicKey ?? "" : "";
        _key.Enabled = _copy.Enabled = _newKey.Enabled = ssh;
        if (!ssh)
        {
            _keyHelp.Text = "A local folder or file:// address needs no key (for testing on one PC).";
        }
    }

    private async Task Test()
    {
        Apply();
        _test.Enabled = false;
        _result.ForeColor = SystemColors.ControlText;
        _result.Text = "Testing...";
        Settings snapshot = _settings;
        (bool ok, string message) = await Task.Run(() => Launcher.TestConnection(snapshot));
        _result.ForeColor = ok ? Color.ForestGreen : Color.Firebrick;
        _result.Text = message;
        _test.Enabled = true;
    }
}
