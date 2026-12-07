namespace AIGauge;

internal sealed partial class GaugeApplication : ApplicationContext
{
    private readonly QuotaBar bar = new();
    private readonly QuotaClient client = new();
    private readonly OpenAiBilling billing = new();
    private readonly QuotaMenu menu = new();
    private readonly NotifyIcon tray;
    private readonly Dictionary<Provider, QuotaTrayIcon> quotaIcons;
    private readonly Dictionary<Guid, QuotaTrayIcon> claudeIcons = [];
    private readonly Icon icon;
    private readonly System.Windows.Forms.Timer timer = new();
    private readonly System.Windows.Forms.Timer browserTimer = new() { Interval = 5000 };
    private readonly Dictionary<Provider, QuotaResult> results = [];
    private readonly Dictionary<Guid, QuotaResult> claudeResults = [];
    private Preferences preferences;
    private bool unreadablePreferences;
    private bool settingsOpen;
    private bool barHidden;
    private bool closing;
    private CancellationTokenSource? refresh;
    private ToolStripItem? billingItem;

    public GaugeApplication()
    {
        preferences = PreferenceStore.Load(out unreadablePreferences);
        BrowserIntegration.Resolve(preferences.SignInBrowser)?.RefreshInstalledCompanion();
        using var resource = typeof(GaugeApplication).Assembly.GetManifestResourceStream("AIGauge.ico")!;
        icon = new(resource);
        tray = new() { Icon = icon, Text = "AIGauge", ContextMenuStrip = menu };
        quotaIcons = Enum.GetValues<Provider>().ToDictionary(provider => provider, _ => new QuotaTrayIcon(menu));
        tray.MouseDoubleClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowBar(); };
        menu.Opening += (_, e) =>
        {
            BuildMenu();
            e.Cancel = false;
            if (billingItem is not null) _ = billing.RefreshOnMenuOpen(icon);
        };
        billing.Changed += () =>
        {
            if (!closing && billingItem is not null) billingItem.Text = billing.Title;
        };
        bar.MouseUp += (_, e) =>
        {
            if (e.Button is MouseButtons.Left or MouseButtons.Right)
                menu.ShowAt(bar.PointToScreen(new Point(e.X, 0)));
        };
        timer.Tick += (_, _) => _ = Refresh();
        browserTimer.Tick += (_, _) => ReadBrowserQuotas();
        scheduleTimer.Tick += (_, _) => EvaluateSchedules();
        scheduleTimer.Start();
        UpdateDisplay();
        StartTimer();
        _ = Refresh();
    }

    private void StartTimer()
    {
        timer.Stop();
        if (preferences.RefreshSeconds > 0)
        {
            timer.Interval = Math.Clamp(preferences.RefreshSeconds, 1, 3600) * 1000;
            timer.Start();
        }
        browserTimer.Enabled = preferences.SignInBrowser != SignInBrowser.Embedded;
    }

    private async Task Refresh()
    {
        if (refresh is not null || closing) return;

        using var batch = new CancellationTokenSource();
        refresh = batch;
        var settings = preferences;
        try
        {
            var providers = Enum.GetValues<Provider>().Where(settings.Monitors);
            if (settings.SignInBrowser != SignInBrowser.Embedded)
            {
                ReadBrowserQuotas();
                providers = providers.Where(provider => provider == Provider.Codex
                    || (provider == Provider.Mistral && settings.UseMistralApiKey));
            }
            var reads = providers.Select(provider => RefreshProvider(provider, settings, batch.Token));
            if (settings.Monitors(Provider.Claude))
                reads = reads.Concat(settings.ClaudeAccounts.Select(account => RefreshClaudeAccount(account, settings, batch.Token)));
            await Task.WhenAll(reads);
        }
        catch (OperationCanceledException) when (batch.IsCancellationRequested) { }
        finally
        {
            if (ReferenceEquals(refresh, batch)) refresh = null;
        }
        if (!closing && !batch.IsCancellationRequested) EvaluateSchedules();
    }

    private void ReadBrowserQuotas()
    {
        var changed = false;
        foreach (var provider in new[] { Provider.Claude, Provider.Mistral }.Where(preferences.Monitors))
        {
            if (provider == Provider.Mistral && preferences.UseMistralApiKey) continue;
            var incoming = BrowserQuotaBridge.Read(provider, preferences);
            var previous = results.GetValueOrDefault(provider);
            if (previous is not null && previous.Quota?.CheckedAt == incoming.Quota?.CheckedAt && previous.Status == incoming.Status
                && previous.Detail == incoming.Detail) continue;

            results[provider] = incoming;
            changed = true;
        }
        if (changed) UpdateDisplay();
    }

    private async Task RefreshProvider(Provider provider, Preferences settings, CancellationToken cancellation)
    {
        var result = await client.Fetch(provider, settings, cancellation);
        if (cancellation.IsCancellationRequested) return;

        results[provider] = result;
        if (provider == Provider.Codex && result.Quota?.Codex is { HasRateLimit: true, SupportsWindowRefresh: false }
            && !settingsOpen && preferences.Schedules.ContainsKey("codex"))
            SetSchedule("codex", null);
        UpdateDisplay();
    }

    private async Task RefreshClaudeAccount(ClaudeAccount account, Preferences settings, CancellationToken cancellation)
    {
        var result = await client.Fetch(Provider.Claude, account.UseSession(settings), cancellation);
        if (cancellation.IsCancellationRequested) return;
        claudeResults[account.Id] = result;
        UpdateDisplay();
    }

    private void UpdateDisplay()
    {
        var tiles = Enum.GetValues<Provider>().Where(preferences.Shows)
            .Select(provider => Tile(provider, results.GetValueOrDefault(provider))).ToArray();
        var accounts = preferences.ShowClaude ? preferences.ClaudeAccounts : [];
        var accountTiles = accounts.Select(account => (account.Id, Tile(Provider.Claude, claudeResults.GetValueOrDefault(account.Id),
            account.Name, account.Accent is { } color ? Color.FromArgb(color) : null))).ToArray();
        var useTray = preferences.Display != QuotaDisplay.FloatingBar;
        if (useTray)
        {
            foreach (var tile in tiles) quotaIcons[tile.Provider].Show(tile);
        }
        foreach (var (provider, trayIcon) in quotaIcons)
            if (!useTray || !preferences.Shows(provider)) trayIcon.Hide();
        foreach (var accountId in claudeIcons.Keys.Except(accounts.Select(account => account.Id)).ToArray())
        {
            claudeIcons[accountId].Dispose();
            claudeIcons.Remove(accountId);
        }
        foreach (var (id, tile) in accountTiles)
        {
            if (useTray)
            {
                if (!claudeIcons.TryGetValue(id, out var trayIcon)) claudeIcons[id] = trayIcon = new(menu);
                trayIcon.Show(tile);
            }
            else if (claudeIcons.TryGetValue(id, out var trayIcon)) trayIcon.Hide();
        }

        tray.Visible = !useTray || tiles.Length == 0;
        if (useTray || barHidden || tiles.Length == 0) bar.Hide();
        else
        {
            bar.SetTiles(tiles.Where(tile => tile.Provider == Provider.Claude)
                .Concat(accountTiles.Select(entry => entry.Item2)).Concat(tiles.Where(tile => tile.Provider != Provider.Claude)).ToArray());
            if (!bar.Visible) bar.Show();
        }
    }

    private static BarTile Tile(Provider provider, QuotaResult? result, string? name = null, Color? accent = null)
    {
        var window = result?.Quota?.Windows.FirstOrDefault();
        return window is null ? new(provider, result?.Status ?? "Checking…", "", null, name, accent)
            : new(provider, window.RemainingLabel, window.Budget is null ? window.Label : "Month", window.Remaining, name, accent);
    }

    private void ShowBar()
    {
        barHidden = false;
        UpdateDisplay();
        if (!bar.Visible) OpenSettings();
    }

    private void BuildMenu()
    {
        billingItem = null;
        foreach (var item in menu.Items.Cast<ToolStripItem>().ToArray()) item.Dispose();
        menu.Items.Clear();
        menu.Items.Add(new ToolStripLabel("Quota remaining"));

        foreach (var provider in Enum.GetValues<Provider>().Where(preferences.ShowsInMenu))
        {
            AddQuotaSection(provider.ToString(), results.GetValueOrDefault(provider));
            AddWindowRefreshItem(provider.ToString().ToLowerInvariant());
            if (provider == Provider.Codex) billingItem = menu.Items.Add(billing.Title, null, (_, _) => billing.Open(icon));
            if (provider == Provider.Claude)
                foreach (var account in preferences.ClaudeAccounts)
                {
                    AddQuotaSection(account.Name, claudeResults.GetValueOrDefault(account.Id));
                    AddWindowRefreshItem(account.Id.ToString("D"));
                }
        }

        menu.Items.Add(new ToolStripSeparator());
        if (lastWindowAction is { } action) menu.Items.Add(new ToolStripLabel(action));
        var refreshItem = menu.Items.Add(refresh is null ? "Refresh usage now" : "Refreshing…", null, (_, _) =>
        {
            if (BrowserIntegration.Resolve(preferences.SignInBrowser) is { } browser)
                BrowserQuotaBridge.RequestRefresh(browser);
            _ = Refresh();
        });
        refreshItem.Enabled = refresh is null && Enum.GetValues<Provider>().Any(preferences.Monitors);
        menu.Items.Add("Settings…", null, (_, _) => OpenSettings());
        if (preferences.Display == QuotaDisplay.FloatingBar)
        {
            if (bar.Visible)
                menu.Items.Add("Hide bar", null, (_, _) => { barHidden = true; UpdateDisplay(); });
            else
                menu.Items.Add("Show bar", null, (_, _) => ShowBar());
        }
        menu.Items.Add("Quit AIGauge", null, (_, _) => ExitThread());
    }

    private void AddQuotaSection(string title, QuotaResult? result)
    {
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(new ToolStripLabel(title));
        if (result?.Quota is not { } quota)
        {
            menu.Items.Add(new ToolStripLabel(result?.Detail ?? "Checking…"));
            return;
        }
        foreach (var window in quota.Windows)
        {
            var line = $"{window.Label} · {window.RemainingLabel} left · {window.UsedPercent:N1}% used";
            menu.Items.Add(new ToolStripLabel(line));
            if (window.Budget is { } budget)
            {
                var left = budget.Total * ((decimal)window.Remaining / 100);
                var used = (double)budget.Total * (window.UsedPercent / 100);
                if (double.IsFinite(used))
                    menu.Items.Add(new ToolStripLabel($"{used:N2} / {budget.Total:N2} {budget.Currency} used · {left:N2} left"));
            }
            if (window.ResetsAt is { } reset)
                menu.Items.Add(new ToolStripLabel($"{window.ResetLabel(DateTimeOffset.Now)} · {reset.ToLocalTime():g}"));
        }
        if (quota.Codex is { } codex)
        {
            if (codex.Plan is { } plan) menu.Items.Add(new ToolStripLabel($"Plan · {plan}"));
            if (codex.LimitReached == true) menu.Items.Add(new ToolStripLabel("Limit reached"));
            else if (codex.Allowed == false) menu.Items.Add(new ToolStripLabel("Usage is unavailable on this account"));
            if (codex.Credits is { } credits)
                menu.Items.Add(new ToolStripLabel($"Credits · {credits}" + (codex.Unlimited ? " (unlimited)" : "")));
        }
        if (quota.Resets is { } resets)
        {
            if (resets.Available is { } count) menu.Items.Add(new ToolStripLabel($"Limit resets available · {count}"));
            foreach (var grant in resets.Grants.Take(3))
            {
                var quantity = grant.Count > 1 ? $"{grant.Count} × " : "";
                var expiry = grant.ExpiresAt?.ToLocalTime().ToString("d") ?? "unknown";
                menu.Items.Add(new ToolStripLabel($"{quantity}{grant.Title} · Expires {expiry}"));
            }
            if (resets.Grants.Count > 3) menu.Items.Add(new ToolStripLabel($"{resets.Grants.Count - 3} more reset grants"));
        }
        menu.Items.Add(new ToolStripLabel($"Checked {quota.CheckedAt:t}"));
    }

    private void OpenSettings()
    {
        if (settingsOpen) return;
        using var dialog = new SettingsDialog(preferences, unreadablePreferences, icon, client, results);
        settingsOpen = true;
        DialogResult choice;
        try { choice = dialog.ShowDialog(); }
        finally { settingsOpen = false; }
        if (closing) return;

        if (choice == DialogResult.OK || dialog.Saved != preferences)
        {
            if (dialog.Saved.Display != preferences.Display) barHidden = false;
            if ((dialog.Saved with { Display = preferences.Display }) != preferences)
            {
                results.Clear();
                claudeResults.Clear();
            }
            preferences = dialog.Saved;
            unreadablePreferences = false;
            UpdateDisplay();
            StartTimer();
        }
        refresh?.Cancel();
        refresh = null;
        _ = Refresh();
    }

    protected override void ExitThreadCore()
    {
        closing = true;
        timer.Stop();
        browserTimer.Stop();
        scheduleTimer.Stop();
        windowLifetime.Cancel();
        refresh?.Cancel();
        tray.Visible = false;
        foreach (var trayIcon in quotaIcons.Values) trayIcon.Hide();
        foreach (var trayIcon in claudeIcons.Values) trayIcon.Hide();
        bar.Close();
        base.ExitThreadCore();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            closing = true;
            refresh?.Cancel();
            tray.Dispose();
            foreach (var trayIcon in quotaIcons.Values) trayIcon.Dispose();
            foreach (var trayIcon in claudeIcons.Values) trayIcon.Dispose();
            menu.Dispose();
            bar.Dispose();
            timer.Dispose();
            browserTimer.Dispose();
            scheduleTimer.Dispose();
            windowLifetime.Cancel();
            windowLifetime.Dispose();
            billing.Dispose();
            client.Dispose();
            icon.Dispose();
        }
        base.Dispose(disposing);
    }
}
