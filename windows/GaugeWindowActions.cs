using System.Security.Cryptography;

namespace AIGauge;

internal sealed partial class GaugeApplication
{
    private readonly System.Windows.Forms.Timer scheduleTimer = new() { Interval = 30000 };
    private readonly CancellationTokenSource windowLifetime = new();
    private readonly HashSet<string> windowOperations = new(StringComparer.Ordinal);
    private string? lastWindowAction;

    private sealed record WindowTarget(Provider Provider, Preferences Settings, string Name)
    {
        public int EstimatedTokens => Provider == Provider.Claude ? 2 : 24;
    }

    private WindowTarget? WindowRefreshTarget(string key)
    {
        if (key == "codex" && results.GetValueOrDefault(Provider.Codex)?.Quota?.Codex?.SupportsWindowRefresh == true)
            return new(Provider.Codex, preferences, "Codex");
        if (key == "claude" && preferences.SignInBrowser == SignInBrowser.Embedded && preferences.ClaudeSession is not null)
            return new(Provider.Claude, preferences, "Claude");
        if (Guid.TryParse(key, out var id) && preferences.ClaudeAccounts.FirstOrDefault(account => account.Id == id) is { } account)
            return new(Provider.Claude, account.UseSession(preferences), account.Name);
        return null;
    }

    private void AddWindowRefreshItem(string key)
    {
        if (WindowRefreshTarget(key) is not { } target) return;
        var item = menu.Items.Add($"Start 5-hour window (~{target.EstimatedTokens} tokens)", null,
            async (_, _) => await RequestWindowRefresh(key));
        item.Enabled = !windowOperations.Contains(key);
    }

    private async Task RequestWindowRefresh(string key)
    {
        if (WindowRefreshTarget(key) is not { } target || windowOperations.Contains(key)) return;
        if (preferences.ConfirmWindowRefresh && MessageBox.Show(
            $"Start the {target.Name} window by sending a small prompt (~{target.EstimatedTokens} tokens)?",
            "Start 5-hour window", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
            return;
        await RunWindowRefresh(key, target);
    }

    private void EvaluateSchedules()
    {
        if (closing || settingsOpen) return;
        var now = DateTimeOffset.Now;
        foreach (var (key, schedule) in preferences.Schedules.ToArray())
        {
            if (windowOperations.Contains(key) || WindowRefreshTarget(key) is not { } target
                || !preferences.Monitors(target.Provider)
                || WindowSchedule.MostRecent(schedule.Times, now, TimeZoneInfo.Local) is not { } last
                || schedule.LastFired.AddSeconds(1) >= last) continue;

            // Reserve the occurrence before sending so a restart or an uncertain response cannot resend it.
            var reserved = schedule with { LastFired = last };
            if (!SetSchedule(key, reserved)) continue;
            _ = RunWindowRefresh(key, target, (schedule, reserved));
        }
    }

    private async Task RunWindowRefresh(string key, WindowTarget target,
        (WindowSchedule Previous, WindowSchedule Reserved)? schedule = null)
    {
        if (!windowOperations.Add(key)) return;
        var cancellation = windowLifetime.Token;
        lastWindowAction = $"Starting the {target.Name} window…";
        try
        {
            var result = await client.RefreshWindow(target.Provider, target.Settings, cancellation);
            lastWindowAction = result.Message;
            if (!result.Attempted && schedule is { } reservation && !settingsOpen
                && preferences.Schedules.GetValueOrDefault(key) == reservation.Reserved)
                SetSchedule(key, reservation.Previous);
            if (result.Attempted)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(1500), cancellation);
                await Refresh();
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        finally { windowOperations.Remove(key); }
    }

    private bool SetSchedule(string key, WindowSchedule? schedule)
    {
        var schedules = new Dictionary<string, WindowSchedule>(preferences.Schedules);
        if (schedule is null) schedules.Remove(key);
        else schedules[key] = schedule;
        var updated = preferences with { Schedules = schedules };
        try { PreferenceStore.Save(updated); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            lastWindowAction = "AIGauge could not save the schedule.";
            return false;
        }
        preferences = updated;
        return true;
    }
}
