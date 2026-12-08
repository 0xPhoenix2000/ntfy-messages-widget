using System.Drawing;
using System.Windows.Forms;

namespace NtfyWidget;

// The window where you connect the widget to ntfy. Everything is laid out in a
// self-sizing column, so text wraps and nothing is cut off at any display scaling.
sealed class SettingsForm : Form
{
    readonly int W; // content width in device pixels
    readonly Settings saved = Settings.Load();

    readonly TextBox serverUrl = new();
    readonly TextBox topics = new();
    readonly NumericUpDown count = new() { Minimum = Settings.MinCount, Maximum = Settings.MaxCount };
    readonly RadioButton noAuth = new() { Text = "No login (public topics)", AutoSize = true };
    readonly RadioButton passwordAuth = new() { Text = "User name and password", AutoSize = true };
    readonly RadioButton tokenAuth = new() { Text = "Access token", AutoSize = true };
    readonly FlowLayoutPanel passwordPanel = Column();
    readonly FlowLayoutPanel tokenPanel = Column();
    readonly TextBox username = new();
    readonly TextBox password = new() { UseSystemPasswordChar = true };
    readonly TextBox token = new() { UseSystemPasswordChar = true };
    readonly Label secretHint = new();
    readonly TextBox result = new()
    {
        Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical,
        BorderStyle = BorderStyle.None, TabStop = false,
    };
    readonly Button testButton = new() { Text = "Test", AutoSize = true };
    readonly Button saveButton = new() { Text = "Save", AutoSize = true };
    readonly Button cancelButton = new() { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };

    public SettingsForm()
    {
        Text = "Ntfy Messages – Settings";
        Font = new Font("Segoe UI", 10f);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.None; // sizes below are scaled by hand from the monitor's DPI
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        W = LogicalToDeviceUnits(520);

        var root = Column();
        root.Padding = new Padding(LogicalToDeviceUnits(20));
        root.Controls.Add(Wrapped(new Label { Text = "Connect to ntfy", Font = new Font(Font.FontFamily, 13f, FontStyle.Bold) }));
        root.Controls.Add(Gap(4));

        // --- Server, topics, count ---------------------------------------------------
        root.Controls.Add(Wrapped(new Label { Text = "Server address" }));
        root.Controls.Add(Sized(serverUrl));
        serverUrl.PlaceholderText = "https://ntfy.example.com";

        root.Controls.Add(Wrapped(new Label { Text = "Topics" }));
        root.Controls.Add(Sized(topics));
        topics.PlaceholderText = "alerts, backups, home";
        root.Controls.Add(Wrapped(Hint("Separate several topics with commas. Their messages are shown together, newest first.")));
        root.Controls.Add(Gap(4));

        var countRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        var countLabel = new Label { Text = "Number of messages to show", AutoSize = true, Anchor = AnchorStyles.Left };
        countLabel.Margin = new Padding(0, LogicalToDeviceUnits(6), LogicalToDeviceUnits(10), 0);
        count.Width = LogicalToDeviceUnits(70);
        countRow.Controls.Add(countLabel);
        countRow.Controls.Add(count);
        root.Controls.Add(countRow);
        root.Controls.Add(Wrapped(Hint($"From {Settings.MinCount} to {Settings.MaxCount}. The small widget shows up to 2 of them, the medium up to 4, the large all.")));
        root.Controls.Add(Gap(8));

        // --- Login -------------------------------------------------------------------
        root.Controls.Add(Wrapped(new Label { Text = "Login", Font = new Font(Font, FontStyle.Bold) }));
        root.Controls.Add(noAuth);
        root.Controls.Add(passwordAuth);
        root.Controls.Add(tokenAuth);

        passwordPanel.Controls.Add(Wrapped(new Label { Text = "User name" }));
        passwordPanel.Controls.Add(Sized(username));
        passwordPanel.Controls.Add(Wrapped(new Label { Text = "Password" }));
        passwordPanel.Controls.Add(Sized(password));
        root.Controls.Add(passwordPanel);

        tokenPanel.Controls.Add(Wrapped(new Label { Text = "Access token" }));
        tokenPanel.Controls.Add(Sized(token));
        token.PlaceholderText = "tk_…";
        tokenPanel.Controls.Add(Wrapped(Hint("Create one in the ntfy web app: Account → Access tokens → Create access token.")));
        root.Controls.Add(tokenPanel);

        secretHint.ForeColor = SystemColors.GrayText;
        root.Controls.Add(Wrapped(secretHint));
        root.Controls.Add(Gap(8));

        // --- Result and buttons ------------------------------------------------------
        result.Width = W;
        result.Height = (int)(Font.GetHeight() * 4) + LogicalToDeviceUnits(6);
        result.BackColor = BackColor;
        root.Controls.Add(result);

        var buttons = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.RightToLeft, AutoSize = true, WrapContents = false,
            Margin = Padding.Empty, MinimumSize = new Size(W, 0),
        };
        foreach (var b in new[] { saveButton, testButton, cancelButton })
        {
            b.MinimumSize = new Size(LogicalToDeviceUnits(96), LogicalToDeviceUnits(32));
            b.Padding = new Padding(LogicalToDeviceUnits(8), 0, LogicalToDeviceUnits(8), 0);
            buttons.Controls.Add(b);
        }
        root.Controls.Add(buttons);

        Controls.Add(root);
        AcceptButton = saveButton;
        CancelButton = cancelButton;

        // Fill in what was saved.
        serverUrl.Text = saved.ServerUrl;
        topics.Text = string.Join(", ", saved.TopicList());
        count.Value = Math.Clamp(saved.MessageCount, Settings.MinCount, Settings.MaxCount);
        username.Text = saved.Username;
        noAuth.Checked = saved.Auth == AuthMode.None;
        passwordAuth.Checked = saved.Auth == AuthMode.Password;
        tokenAuth.Checked = saved.Auth == AuthMode.Token;
        if (saved.ProtectedSecret.Length > 0)
        {
            if (saved.Auth == AuthMode.Password) password.PlaceholderText = "Saved – leave empty to keep it";
            if (saved.Auth == AuthMode.Token) token.PlaceholderText = "Saved – leave empty to keep it";
        }
        UpdateAuth();
        foreach (var r in new[] { noAuth, passwordAuth, tokenAuth }) r.CheckedChanged += (s, e) => UpdateAuth();

        testButton.Click += async (s, e) => await Test();
        saveButton.Click += async (s, e) => await Save();
    }

    // On a screen too short for the whole window, cap its height and let it scroll.
    protected override void OnLoad(EventArgs e)
    {
        base.OnLoad(e);
        var wa = Screen.FromControl(this).WorkingArea;
        if (Height > wa.Height)
        {
            AutoSize = false;
            AutoScroll = true;
            Size = new Size(Width + SystemInformation.VerticalScrollBarWidth, wa.Height);
            Location = new Point(Location.X, wa.Top);
        }
    }

    void UpdateAuth()
    {
        passwordPanel.Visible = passwordAuth.Checked;
        tokenPanel.Visible = tokenAuth.Checked;
        secretHint.Visible = !noAuth.Checked;
        secretHint.Text = "The " + (tokenAuth.Checked ? "token" : "password") +
            " is stored encrypted, readable only by your Windows account.";
        SetResult("", null);
    }

    AuthMode SelectedAuth => passwordAuth.Checked ? AuthMode.Password : tokenAuth.Checked ? AuthMode.Token : AuthMode.None;

    // The settings as currently entered. An empty password/token box keeps the saved one,
    // as long as the login type hasn't changed.
    Settings Entered()
    {
        var s = new Settings
        {
            ServerUrl = serverUrl.Text.Trim(),
            Topics = string.Join(",", new Settings { Topics = topics.Text }.TopicList()),
            MessageCount = (int)count.Value,
            Auth = SelectedAuth,
            Username = username.Text.Trim(),
        };
        var typed = s.Auth == AuthMode.Password ? password.Text : s.Auth == AuthMode.Token ? token.Text.Trim() : "";
        if (typed.Length > 0) s.Secret = typed;
        else if (s.Auth != AuthMode.None && s.Auth == saved.Auth) s.ProtectedSecret = saved.ProtectedSecret;
        return s;
    }

    string? Validate(Settings s)
    {
        if (!NtfyClient.TryParseServerUrl(s.ServerUrl, out _, out var error)) return error;
        if (NtfyClient.CheckTopics(s.TopicList()) is { } topicError) return topicError;
        if (s.Auth == AuthMode.Password && s.Username.Length == 0) return "Enter the user name.";
        if (s.Auth == AuthMode.Password && s.ProtectedSecret.Length == 0) return "Enter the password.";
        if (s.Auth == AuthMode.Token && s.ProtectedSecret.Length == 0) return "Enter the access token.";
        return null;
    }

    async Task<bool> Test()
    {
        var s = Entered();
        if (Validate(s) is { } problem) { SetResult("✖ " + problem, false); return false; }
        SetResult("Checking…", null);
        testButton.Enabled = saveButton.Enabled = false;
        try
        {
            var snap = await NtfyClient.FetchAsync(s);
            SetResult(snap.Messages.Count == 0
                ? $"✔ Connected to {snap.Server}. No messages cached yet on these topics."
                : $"✔ Connected to {snap.Server}. Latest message: {snap.Messages[0].Time.ToLocalTime():ddd HH:mm} on \"{snap.Messages[0].Topic}\".", true);
            return true;
        }
        catch (Exception ex)
        {
            SetResult("✖ " + ex.Message, false);
            return false;
        }
        finally { testButton.Enabled = saveButton.Enabled = true; }
    }

    async Task Save()
    {
        if (!await Test()) return;
        Entered().Save();
        Log.Write("settings saved");
        await WidgetProvider.RefreshAllAsync(); // update any pinned widget right away
        Close();
    }

    public void SetResult(string text, bool? ok)
    {
        result.Text = text;
        result.ForeColor = ok == null ? SystemColors.ControlText : ok.Value ? Color.SeaGreen : Color.Firebrick;
    }

    public void ShowAuth(AuthMode mode)
    {
        noAuth.Checked = mode == AuthMode.None;
        passwordAuth.Checked = mode == AuthMode.Password;
        tokenAuth.Checked = mode == AuthMode.Token;
        UpdateAuth();
    }

    // --- layout helpers ------------------------------------------------------------------
    static FlowLayoutPanel Column() => new()
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
        AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty,
    };

    Label Wrapped(Label l)
    {
        l.AutoSize = true;
        l.MaximumSize = new Size(W, 0); // wrap at the content width
        l.Margin = new Padding(0, LogicalToDeviceUnits(2), 0, LogicalToDeviceUnits(2));
        return l;
    }

    static Label Hint(string text) => new() { Text = text, ForeColor = SystemColors.GrayText };

    TextBox Sized(TextBox t)
    {
        t.Width = W;
        t.Margin = new Padding(0, LogicalToDeviceUnits(2), 0, LogicalToDeviceUnits(4));
        return t;
    }

    Control Gap(int logical) => new Panel { Height = LogicalToDeviceUnits(logical), Width = 1, Margin = Padding.Empty };
}
