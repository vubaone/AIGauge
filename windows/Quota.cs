using System.Globalization;
using System.Text.Json;

namespace AIGauge;

internal enum Provider { Claude, Codex, Mistral }

internal sealed record Budget(decimal Total, string Currency);
internal sealed record ResetGrant(string Title, int Count, DateTimeOffset? ExpiresAt);
internal sealed record ResetAllowance(long? Available, IReadOnlyList<ResetGrant> Grants);
internal sealed record CodexDetails(string? Plan, bool? Allowed, bool? LimitReached, string? Credits,
    bool Unlimited, bool SupportsWindowRefresh, bool HasRateLimit);

internal sealed record QuotaWindow(string Label, double UsedPercent, DateTimeOffset? ResetsAt,
    Budget? Budget = null)
{
    public double Remaining => Math.Clamp(100 - UsedPercent, 0, 100);

    public string RemainingLabel => Remaining switch
    {
        > 0 and < 1 => "<1%",
        > 99 and < 100 => ">99%",
        _ => $"{Remaining:0}%"
    };

    public string ResetLabel(DateTimeOffset now)
    {
        if (ResetsAt is not { } reset) return "";
        var remaining = reset - now;
        if (remaining <= TimeSpan.Zero) return "Resets now";
        return remaining.TotalHours >= 1
            ? $"Resets in {(long)remaining.TotalHours} hr {remaining.Minutes} min"
            : $"Resets in {remaining.Minutes} min";
    }
}

internal sealed record Quota(IReadOnlyList<QuotaWindow> Windows, DateTimeOffset CheckedAt,
    ResetAllowance? Resets = null, CodexDetails? Codex = null)
{
    public bool HasData => Windows.Count > 0 || Resets is not null || Codex is not null;
}

internal static class QuotaParser
{
    public static Quota Claude(JsonElement root, DateTimeOffset now)
    {
        var windows = new List<QuotaWindow>();
        foreach (var (field, label) in new[]
        {
            ("five_hour", "5h"), ("seven_day", "7d"), ("seven_day_opus", "Opus 7d"),
            ("seven_day_sonnet", "Sonnet 7d"), ("seven_day_oauth_apps", "OAuth apps 7d")
        })
        {
            var window = root.Property(field);
            if (Percentage(window.Property("utilization")) is { } used)
                windows.Add(new(label, used, Date(window.Property("resets_at"))));
        }
        return new(windows, now, ClaudeResets(root.Property("cedar_ember"), now));
    }

    private static ResetAllowance? ClaudeResets(JsonElement payload, DateTimeOffset now)
    {
        if (payload.Property("eligible").Boolean() != true) return null;

        var grants = new List<ResetGrant>();
        var observed = new HashSet<string>(StringComparer.Ordinal);
        foreach (var grant in payload.Property("grants").Items())
        {
            var count = grant.Property("resets_left").Integer();
            if (grant.Property("id").String() is not { Length: > 0 } id
                || count is not (> 0 and <= int.MaxValue)
                || Date(grant.Property("ends_at")) is not { } expiration || expiration <= now
                || grant.Property("paused").Boolean() == true || !observed.Add(id))
                continue;

            var clears = grant.Property("clears").Items().ToArray();
            var title = clears.Length != 1 ? "Usage limit reset"
                : clears[0].String() == "five_hour" ? "Session reset" : "Weekly reset";
            grants.Add(new(SafeText(grant.Property("label"), 100) ?? title,
                (int)count.Value, expiration));
        }
        return grants.Count == 0 ? null : new(grants.Sum(grant => (long)grant.Count),
            grants.OrderBy(grant => grant.ExpiresAt).ToArray());
    }

    public static Quota Codex(JsonElement root, DateTimeOffset now, JsonElement resetDetails = default)
    {
        var windows = new List<QuotaWindow>();
        var rateLimit = root.Property("rate_limit");
        foreach (var (window, label) in CodexWindows(rateLimit))
        {
            if (Percentage(window.Property("used_percent")) is not { } used) continue;

            var duration = window.Property("limit_window_seconds").Integer();
            var resetAt = window.Property("reset_at").Integer();
            var resetAfter = window.Property("reset_after_seconds").Integer();
            DateTimeOffset? reset = resetAt is > 0 and <= 253_402_300_799
                ? DateTimeOffset.FromUnixTimeSeconds(resetAt.Value)
                : resetAfter is >= 0 and <= int.MaxValue ? now.AddSeconds(resetAfter.Value) : null;
            windows.Add(new(DurationLabel(duration) ?? label, used, reset));
        }
        var credits = root.Property("credits");
        var unlimited = credits.Property("unlimited").Boolean() == true;
        var plan = SafeText(root.Property("plan_type"), 48);
        var allowed = rateLimit.Property("allowed").Boolean();
        var limitReached = rateLimit.Property("limit_reached").Boolean();
        var balance = credits.Property("has_credits").Boolean() == true || unlimited
            ? SafeText(credits.Property("balance"), 48) ?? "Unknown" : null;
        var details = plan is not null || rateLimit.ValueKind == JsonValueKind.Object || balance is not null
            ? new CodexDetails(plan, allowed, limitReached, balance, unlimited, CodexSupportsWindowRefresh(root),
                rateLimit.ValueKind == JsonValueKind.Object) : null;
        var grants = resetDetails.Property("credits").Items()
            .Where(grant => grant.ValueKind == JsonValueKind.Object
                && (grant.Property("status").ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
                    || grant.Property("status").String() == "available"))
            .Select(grant => new ResetGrant(SafeText(grant.Property("title"), 100) ?? "Full reset", 1,
                Date(grant.Property("expires_at"))))
            .OrderBy(grant => grant.ExpiresAt ?? DateTimeOffset.MaxValue).ToArray();
        var count = resetDetails.Property("available_count").Integer()
            ?? root.Property("rate_limit_reset_credits").Property("available_count").Integer();
        return new(windows, now, count is not null || grants.Length > 0
            ? new(count ?? grants.Length, grants) : null, details);
    }

    internal static bool CodexSupportsWindowRefresh(JsonElement root) => CodexWindows(root.Property("rate_limit"))
        .Any(entry => entry.Window.Property("limit_window_seconds").Integer() == 18000);

    private static (JsonElement Window, string Label)[] CodexWindows(JsonElement rateLimit) =>
        [(rateLimit.Property("primary_window"), "Primary"), (rateLimit.Property("secondary_window"), "Secondary")];

    public static Quota Mistral(JsonElement root, DateTimeOffset now, bool apiKey = false)
    {
        var budgets = apiKey ? root : root.Property("result").Property("data").Property("json");
        if (root.Property("error").ValueKind != JsonValueKind.Undefined || budgets.ValueKind != JsonValueKind.Object)
            throw new JsonException();

        // Match the dashboard's shared Vibe and Studio allowance.
        var allowance = Allowance(budgets.Property("vibe_budget"), "Vibe & Studio");
        if (apiKey && allowance is null) allowance = Allowance(budgets.Property("api_budget"), "API/Studio");
        return new(allowance is null ? [] : [allowance], now);
    }

    private static QuotaWindow? Allowance(JsonElement budget, string label)
    {
        var total = budget.Property("initial_budget");
        var currency = budget.Property("currency").String()?.ToUpperInvariant();
        if (Percentage(budget.Property("usage_percentage")) is not { } used
            || total.ValueKind != JsonValueKind.Number || !total.TryGetDecimal(out var amount) || amount <= 0
            || currency is null || currency.Length != 3 || !currency.All(char.IsAsciiLetterUpper))
            return null;

        return new(label, used, Date(budget.Property("reset_at")), new(amount, currency));
    }

    private static string? DurationLabel(long? seconds) => seconds switch
    {
        null or <= 0 => null,
        _ when seconds % 86400 == 0 => $"{seconds / 86400}d",
        _ when seconds % 3600 == 0 => $"{seconds / 3600}h",
        _ when seconds % 60 == 0 => $"{seconds / 60}m",
        _ => $"{seconds}s"
    };

    private static double? Percentage(JsonElement value) => value.ValueKind == JsonValueKind.Number
        && value.TryGetDouble(out var number) && double.IsFinite(number) && number >= 0 ? number : null;

    private static DateTimeOffset? Date(JsonElement value) => DateTimeOffset.TryParse(value.String(),
        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed) ? parsed : null;

    private static string? SafeText(JsonElement value, int maxLength) => value.String()?.Trim() is { Length: > 0 } text
        && text.Length <= maxLength && !text.Any(char.IsControl) ? text : null;
}

internal static class JsonFields
{
    public static JsonElement Property(this JsonElement value, string name) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(name, out var field) ? field : default;

    public static string? String(this JsonElement value) =>
        value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    public static long? Integer(this JsonElement value) =>
        value.ValueKind == JsonValueKind.Number && value.TryGetInt64(out var number) ? number : null;

    public static bool? Boolean(this JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null
    };

    public static IEnumerable<JsonElement> Items(this JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : Array.Empty<JsonElement>();
}
