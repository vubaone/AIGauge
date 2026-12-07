using System.ComponentModel;
using System.Security;
using System.Security.Cryptography;

namespace AIGauge;

internal sealed class SettingsDialog : Form
{
    private readonly CheckBox claude = new() { AutoSize = true, Text = "Claude" };
    private readonly CheckBox codex = new() { AutoSize = true, Text = "Codex" };
    private readonly CheckBox mistral = new() { AutoSize = true, Text = "Mistral" };
    private readonly CheckBox menuClaude = new() { AutoSize = true, Text = "Claude" };
    private readonly CheckBox menuCodex = new() { AutoSize = true, Text = "Codex" };
    private readonly CheckBox menuMistral = new() { AutoSize = true, Text = "Mistral" };
    private readonly CheckBox launchAtLogin = new() { AutoSize = true, Text = "Launch at sign-in" };
    private readonly CheckBox askBeforeRefresh = new() { AutoSize = true, Text = "Confirm token-spending refreshes" };
    private readonly QuotaClient client;
    private readonly IReadOnlyDictionary<Provider, QuotaResult> latestResults;
    private readonly Dictionary<Provider, QuotaResult> checkedResults = [];
    private readonly Dictionary<Provider, Label> connectionLabels = [];
    private readonly NumericUpDown interval = new() { Minimum = 0, Maximum = 3600, Increment = 30, Width = 70 };
    private readonly ComboBox display = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    private readonly ComboBox signInBrowser = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
    private readonly Label status = new() { AutoSize = true, MaximumSize = new(440, 0) };
    private readonly System.Windows.Forms.Timer browserSignInTimer = new() { Interval = 2000 };
    private (Provider Provider, BrowserIntegration Browser)? waitingForBrowser;
    private bool waitingForCompanion;
    private DateTimeOffset browserSignInOpened;

    public Preferences Saved { get; private set; }

    public SettingsDialog(Preferences preferences, bool storeUnreadable, Icon icon, QuotaClient client,
        IReadOnlyDictionary<Provider, QuotaResult> latestResults)
    {
        this.client = client;
        this.latestResults = latestResults;
        Saved = preferences;
        Text = "AIGauge Settings";
        Icon = icon;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        StartPosition = FormStartPosition.CenterScreen;
        MaximizeBox = false;
        MinimizeBox = false;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        claude.Checked = preferences.ShowClaude;
        codex.Checked = preferences.ShowCodex;
        mistral.Checked = preferences.ShowMistral;
        menuClaude.Checked = preferences.ShowsInMenu(Provider.Claude);
        menuCodex.Checked = preferences.ShowsInMenu(Provider.Codex);
        menuMistral.Checked = preferences.ShowsInMenu(Provider.Mistral);
        try { launchAtLogin.Checked = LaunchAtLogin.Enabled; }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException) { launchAtLogin.Enabled = false; }
        askBeforeRefresh.Checked = preferences.ConfirmWindowRefresh;
        interval.Value = Math.Clamp(preferences.RefreshSeconds, 0, 3600);
        interval.AccessibleName = "Refresh interval in seconds, zero turns off automatic checks";
        display.Items.AddRange(["System tray", "Floating bar"]);
        display.SelectedIndex = preferences.Display == QuotaDisplay.FloatingBar ? 1 : 0;
        display.AccessibleName = "Quota display";
        signInBrowser.Items.AddRange(["In AIGauge", "Default browser", "Microsoft Edge", "Google Chrome"]);
        signInBrowser.SelectedIndex = Enum.IsDefined(preferences.SignInBrowser) ? (int)preferences.SignInBrowser : 0;
        signInBrowser.AccessibleName = "Sign-in browser for Claude and Mistral";
        var companion = SignInButton("Set up companion…", () => UseBrowser(null));
        companion.Enabled = SelectedBrowser != SignInBrowser.Embedded;
        signInBrowser.SelectedIndexChanged += (_, _) =>
        {
            companion.Enabled = SelectedBrowser != SignInBrowser.Embedded;
            waitingForBrowser = null;
            UpdateConnectionLabels();
        };
        browserSignInTimer.Tick += (_, _) =>
        {
            UpdateConnectionLabels();
            ContinueBrowserSignIn();
        };
        var browserOptions = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        browserOptions.Controls.AddRange([signInBrowser, companion]);
        if (storeUnreadable) status.Text = "Saved settings could not be read. Saving will replace them.";

        var providers = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        providers.Controls.AddRange([claude, codex, mistral]);
        var save = new Button { Text = "Save", AutoSize = true };
        save.Click += (_, _) => SaveSettings();
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        AcceptButton = save;
        CancelButton = cancel;
        var buttons = new FlowLayoutPanel
        {
            AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false
        };
        buttons.Controls.AddRange([save, cancel]);

        var layout = new TableLayoutPanel
        {
            ColumnCount = 2, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
            Margin = Padding.Empty, Padding = new(15), MinimumSize = new(480, 0)
        };
        layout.ColumnStyles.Add(new(SizeType.AutoSize));
        layout.ColumnStyles.Add(new(SizeType.Percent, 100));
        layout.Controls.Add(FieldLabel("Tray providers"), 0, 0);
        layout.Controls.Add(providers, 1, 0);
        var menuProviders = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        menuProviders.Controls.AddRange([menuClaude, menuCodex, menuMistral]);
        layout.Controls.Add(FieldLabel("Menu providers"), 0, 1);
        layout.Controls.Add(menuProviders, 1, 1);
        layout.Controls.Add(FieldLabel("Quota display"), 0, 2);
        layout.Controls.Add(display, 1, 2);
        layout.Controls.Add(FieldLabel("Auto-check (s, 0 = off)"), 0, 3);
        layout.Controls.Add(interval, 1, 3);
        layout.Controls.Add(launchAtLogin, 1, 4);
        layout.Controls.Add(FieldLabel("Window refresh"), 0, 5);
        var scheduling = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        scheduling.Controls.AddRange([askBeforeRefresh, SignInButton("Schedule…", OpenSchedules)]);
        layout.Controls.Add(scheduling, 1, 5);
        layout.Controls.Add(FieldLabel("Sign-in browser"), 0, 6);
        layout.Controls.Add(browserOptions, 1, 6);
        layout.Controls.Add(FieldLabel("Claude"), 0, 7);
        layout.Controls.Add(ConnectionRow(Provider.Claude, SignInButton("Sign in to Claude…", () => SignIn(Provider.Claude)),
            SignInButton("Accounts…", ManageClaudeAccounts)), 1, 7);
        layout.Controls.Add(FieldLabel("Codex"), 0, 8);
        var codexLogin = new Button { Text = "Check ChatGPT sign-in…", AutoSize = true };
        codexLogin.Click += async (_, _) => await SignInToCodex(codexLogin);
        layout.Controls.Add(ConnectionRow(Provider.Codex, codexLogin), 1, 8);
        layout.Controls.Add(FieldLabel("Mistral"), 0, 9);
        var apiKey = new Button { AutoSize = true, Text = "API key…" };
        apiKey.Click += async (_, _) => await SaveMistralApiKey(apiKey);
        layout.Controls.Add(ConnectionRow(Provider.Mistral, SignInButton("Sign in to Mistral…", () => SignIn(Provider.Mistral)), apiKey), 1, 9);
        layout.Controls.Add(status, 0, 10);
        layout.SetColumnSpan(status, 2);
        layout.Controls.Add(buttons, 0, 11);
        layout.SetColumnSpan(buttons, 2);
        Controls.Add(layout);
        Shown += (_, _) => { UpdateConnectionLabels(); browserSignInTimer.Start(); };
    }

    private static Label FieldLabel(string name) => new() { Text = name, AutoSize = true, Anchor = AnchorStyles.Left };

    private FlowLayoutPanel ConnectionRow(Provider provider, params Button[] buttons)
    {
        var value = new Label { AutoSize = true, Anchor = AnchorStyles.Left, Margin = new(8, 3, 3, 3) };
        connectionLabels.Add(provider, value);
        var panel = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        panel.Controls.AddRange(buttons);
        panel.Controls.Add(value);
        return panel;
    }

    private static Button SignInButton(string name, Action signIn)
    {
        var button = new Button { Text = name, AutoSize = true };
        button.Click += (_, _) => signIn();
        return button;
    }

    private void SignIn(Provider provider)
    {
        waitingForBrowser = null;
        if (SelectedBrowser != SignInBrowser.Embedded)
        {
            UseBrowser(provider);
            return;
        }

        var browserSettings = Saved with { SignInBrowser = SignInBrowser.Embedded,
            UseMistralApiKey = provider != Provider.Mistral && Saved.UseMistralApiKey };
        using var dialog = new ProviderSignInDialog(provider, browserSettings, client, Icon!);
        if (dialog.ShowDialog(this) == DialogResult.OK && dialog.Connected is { } connected && SavePreferences(connected))
        {
            if (dialog.VerifiedQuota is { } quota) checkedResults[provider] = quota;
            status.Text = $"{provider} connected.";
            UpdateConnectionLabels();
        }
    }

    private SignInBrowser SelectedBrowser => (SignInBrowser)signInBrowser.SelectedIndex;

    private void UseBrowser(Provider? provider)
    {
        waitingForBrowser = null;
        try
        {
            var browser = BrowserIntegration.Resolve(SelectedBrowser);
            if (browser is null)
            {
                status.Text = "Choose Microsoft Edge or Google Chrome for browser sign-in.";
                return;
            }
            browser.RegisterCompanion();
            if (!SavePreferences(Saved with { SignInBrowser = SelectedBrowser,
                UseMistralApiKey = provider != Provider.Mistral && Saved.UseMistralApiKey })) return;

            if (provider.HasValue && BrowserQuotaBridge.IsCompanionOnline(browser))
            {
                waitingForBrowser = (provider.Value, browser);
                waitingForCompanion = true;
                ContinueBrowserSignIn();
                return;
            }

            using var setup = new BrowserCompanionDialog(browser.DisplayName, Icon!);
            if (setup.ShowDialog(this) != DialogResult.OK) return;

            browser.Open(browser.ExtensionsPage);
            if (provider is { } pending)
            {
                waitingForBrowser = (pending, browser);
                waitingForCompanion = true;
                status.Text = $"Waiting for the AIGauge companion in {browser.DisplayName}. Sign-in will continue when it connects.";
            }
            else status.Text = $"Load the companion in {browser.DisplayName}, then use a sign-in button.";
        }
        catch (InvalidOperationException ex) { status.Text = ex.Message; }
        catch (Exception ex) when (ex is Win32Exception or IOException or UnauthorizedAccessException or SecurityException)
        {
            status.Text = "Windows could not set up or open that browser. Check that it is installed.";
        }
    }

    private void ContinueBrowserSignIn()
    {
        if (waitingForBrowser is not { } pending) return;
        if (waitingForCompanion && !BrowserQuotaBridge.IsCompanionOnline(pending.Browser)) return;

        var (provider, browser) = pending;
        var result = BrowserQuotaBridge.Read(provider, Saved);
        if (result.IsConnected)
        {
            waitingForBrowser = null;
            status.Text = result.Quota is not null ? $"{provider} connected through {browser.DisplayName}." : $"{provider} signed in. {result.Detail}";
        }
        else if (waitingForCompanion)
        {
            waitingForCompanion = false;
            try
            {
                var queued = BrowserQuotaBridge.RequestRefresh(browser);
                browser.Open(provider == Provider.Claude ? QuotaClient.ClaudeSignIn : QuotaClient.MistralDashboard);
                browserSignInOpened = DateTimeOffset.UtcNow;
                status.Text = queued ? $"Complete {provider} sign-in in {browser.DisplayName}. AIGauge will check quota."
                    : $"Could not queue a check. Click the AIGauge companion icon after signing in to {provider}.";
            }
            catch (Win32Exception)
            {
                waitingForBrowser = null;
                status.Text = $"Windows could not open {browser.DisplayName}.";
            }
        }
        else if ((result.Status is "Browser sync" or "Stale quota")
                 && DateTimeOffset.UtcNow - browserSignInOpened >= TimeSpan.FromSeconds(70))
            status.Text = $"No new {provider} quota received. In {browser.DisplayName} Extensions, reload AIGauge Browser Companion and click its icon.";
        else if (result.Status is not ("Browser sync" or "Stale quota" or "Sign in")) status.Text = result.Detail;
    }

    private void UpdateConnectionLabels()
    {
        var browser = BrowserIntegration.Resolve(SelectedBrowser);
        var online = browser is not null && BrowserQuotaBridge.IsCompanionOnline(browser);
        var selectedAndSaved = browser?.Id == BrowserIntegration.Resolve(Saved.SignInBrowser)?.Id;
        foreach (var (provider, label) in connectionLabels)
        {
            if (provider != Provider.Codex && SelectedBrowser != SignInBrowser.Embedded
                && (provider != Provider.Mistral || !Saved.UseMistralApiKey))
            {
                label.Text = !online ? "Companion needed"
                    : selectedAndSaved ? ConnectionText(BrowserQuotaBridge.Read(provider, Saved)) : "Ready to connect";
            }
            else
            {
                label.Text = ConnectionText(checkedResults.GetValueOrDefault(provider) ?? latestResults.GetValueOrDefault(provider));
            }
        }
    }

    private static string ConnectionText(QuotaResult? result) => result?.Status switch
    {
        _ when result?.Quota is { Windows.Count: > 0 } quota => $"Connected · {quota.Windows[0].RemainingLabel} left",
        "No quota" => "Signed in",
        "Connect" or "Sign in" or "Redirect" => "Sign-in required",
        "Browser sync" => "Waiting for quota",
        "Stale quota" => "Quota out of date",
        null => "",
        _ => result.Status
    };

    private void ManageClaudeAccounts()
    {
        using var dialog = new ClaudeAccountsDialog(Icon!, client, Saved);
        if (dialog.ShowDialog(this) != DialogResult.OK) return;
        var removed = Saved.ClaudeAccounts.Select(account => account.Id.ToString("D"))
            .Except(dialog.Accounts.Select(account => account.Id.ToString("D"))).ToHashSet();
        SavePreferences(Saved with { ClaudeAccounts = dialog.Accounts,
            Schedules = Saved.Schedules.Where(entry => !removed.Contains(entry.Key)).ToDictionary() });
    }

    private void OpenSchedules()
    {
        var targets = new List<(string Key, string Name)>();
        if (SelectedBrowser == SignInBrowser.Embedded && Saved.ClaudeSession is not null)
            targets.Add(("claude", "Claude"));
        targets.AddRange(Saved.ClaudeAccounts.Select(account => (account.Id.ToString("D"), account.Name)));
        if (latestResults.GetValueOrDefault(Provider.Codex)?.Quota?.Codex?.SupportsWindowRefresh == true)
            targets.Add(("codex", "Codex"));
        if (targets.Count == 0)
        {
            status.Text = "Connect Claude inside AIGauge or a Codex account with a 5-hour window to schedule refreshes.";
            return;
        }
        using var dialog = new ScheduleDialog(Icon!, targets, Saved.Schedules);
        if (dialog.ShowDialog(this) == DialogResult.OK) SavePreferences(Saved with { Schedules = dialog.Schedules });
    }

    private async Task SaveMistralApiKey(Button button)
    {
        using var dialog = new Form { Text = "Mistral billing API key", Icon = Icon, FormBorderStyle = FormBorderStyle.FixedDialog,
            AutoScaleMode = AutoScaleMode.Dpi, StartPosition = FormStartPosition.CenterParent, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimizeBox = false, MaximizeBox = false };
        var input = new TextBox { Width = 390, UseSystemPasswordChar = true, MaxLength = 4096,
            PlaceholderText = "Leave blank to use MISTRAL_API_KEY", AccessibleName = "Mistral API key" };
        var save = new Button { Text = "Verify and save", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        actions.Controls.AddRange([save, cancel]);
        var body = new FlowLayoutPanel { AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.TopDown, Padding = new(12) };
        body.Controls.AddRange([input, actions]);
        dialog.Controls.Add(body);
        dialog.AcceptButton = save;
        dialog.CancelButton = cancel;
        if (dialog.ShowDialog(this) != DialogResult.OK) return;

        waitingForBrowser = null;
        var key = input.Text.Trim();
        var settings = Saved with { UseMistralApiKey = true, MistralApiKey = key.Length > 0 ? key : null };
        button.Enabled = false;
        try
        {
            var result = await client.Fetch(Provider.Mistral, settings, default);
            if (IsDisposed) return;
            if (!result.IsConnected) { status.Text = result.Detail; return; }
            if (!SavePreferences(settings)) return;
            checkedResults[Provider.Mistral] = result;
            status.Text = result.Quota is null ? result.Detail : "Mistral billing API connected.";
            UpdateConnectionLabels();
        }
        finally { if (!IsDisposed) button.Enabled = true; }
    }

    private async Task SignInToCodex(Button button)
    {
        waitingForBrowser = null;
        button.Enabled = false;
        status.Text = "Checking your existing ChatGPT sign-in…";
        try
        {
            var result = await client.Fetch(Provider.Codex, Saved, default);
            if (IsDisposed) return;
            checkedResults[Provider.Codex] = result;
            if (result.IsConnected)
            {
                status.Text = "Codex is connected through your existing ChatGPT sign-in.";
                return;
            }
            if (result.Status is not ("Connect" or "Sign in" or "Redirect" or "Denied"))
            {
                status.Text = result.Detail;
                return;
            }

            status.Text = "Opening ChatGPT sign-in. Complete it in your browser.";
            var error = await CodexLogin.Start();
            if (IsDisposed) return;
            if (error is not null)
            {
                status.Text = error;
                return;
            }
            result = await client.Fetch(Provider.Codex, Saved, default);
            if (!IsDisposed)
            {
                checkedResults[Provider.Codex] = result;
                status.Text = result.IsConnected ? "Codex connected through ChatGPT." : result.Detail;
            }
        }
        finally
        {
            if (!IsDisposed) { button.Enabled = true; UpdateConnectionLabels(); }
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) browserSignInTimer.Dispose();
        base.Dispose(disposing);
    }

    private void SaveSettings()
    {
        try
        {
            if (launchAtLogin.Enabled && LaunchAtLogin.Enabled != launchAtLogin.Checked)
                LaunchAtLogin.SetEnabled(launchAtLogin.Checked);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or SecurityException or InvalidOperationException)
        {
            status.Text = "Windows could not change launch at sign-in.";
            return;
        }
        if (SavePreferences(Saved with
        {
            ShowClaude = claude.Checked, ShowCodex = codex.Checked, ShowMistral = mistral.Checked,
            MenuClaude = menuClaude.Checked, MenuCodex = menuCodex.Checked, MenuMistral = menuMistral.Checked,
            ConfirmWindowRefresh = askBeforeRefresh.Checked, RefreshSeconds = (int)interval.Value,
            Display = display.SelectedIndex == 1 ? QuotaDisplay.FloatingBar : QuotaDisplay.SystemTray,
            SignInBrowser = SelectedBrowser
        })) DialogResult = DialogResult.OK;
    }

    private bool SavePreferences(Preferences updated)
    {
        try { PreferenceStore.Save(updated); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            status.Text = "Windows could not save your encrypted settings.";
            return false;
        }
        Saved = updated;
        return true;
    }
}
