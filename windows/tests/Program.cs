using System.Buffers.Binary;
using System.Net;
using System.Text;
using System.Text.Json;
using AIGauge;

var now = DateTimeOffset.Parse("2026-12-01T00:00:00Z");
Check(WindowSchedule.TryNormalize("6:0, 10:00, 06:00", out var schedule) && schedule == "06:00, 10:00"
    && WindowSchedule.MostRecent(schedule, now.AddHours(11), TimeZoneInfo.Utc) == now.AddHours(10)
    && WindowSchedule.MostRecent(schedule, now.AddHours(4), TimeZoneInfo.Utc) == now.AddDays(-1).AddHours(10),
    "Daily schedules normalize times and coalesce missed occurrences");
Check(!WindowSchedule.TryNormalize("26:00", out _), "Invalid schedule hours are rejected");
Check(OpenAiBilling.IsOverview(new Uri(OpenAiBilling.Overview)) && !OpenAiBilling.IsOverview(new Uri("http://platform.openai.com/settings/organization/billing/overview"))
    && OpenAiBilling.IsBalance("$15.23") && !OpenAiBilling.IsBalance("Session ID fixture"), "OpenAI billing accepts only the platform overview and a USD balance");
Check(QuotaClient.ClaudeRefreshReset("event: message_limit\ndata: {\"message_limit\":{\"windows\":{\"5h\":{\"resets_at\":1796090400}}}}\n\n") is not null,
    "The Claude refresh reads the reset timestamp from the message_limit event");
Check(new Preferences().Display == QuotaDisplay.SystemTray, "System tray is the default quota display");
Check(QuotaTrayIcon.Caption(new(Provider.Claude, "100%", "5h", 100)) == "100"
    && QuotaTrayIcon.Caption(new(Provider.Codex, "<1%", "7d", 0.5)) == "<1"
    && QuotaTrayIcon.Caption(new(Provider.Mistral, "Sign-in required", "", null)) == "–",
    "Tray captions fit the icon and distinguish unavailable quota from zero");
foreach (var size in new[] { 16, 24, 32 })
{
    using var number = QuotaTrayIcon.DrawIcon("100", QuotaBar.Accent(Provider.Claude), size);
    using var bitmap = number.ToBitmap();
    Check(bitmap.Width == size && bitmap.Height == size && bitmap.GetPixel(0, 0).A == 0
        && Enumerable.Range(0, size).Any(x => bitmap.GetPixel(x, size / 2).A > 0),
        "Tray icon sizes render visible numbers on a transparent background");
}
Check(CodexLogin.DescribeFailure(1, "Unsupported argument.").Contains("does not support sign-in", StringComparison.Ordinal),
    "A limited Codex launcher gets a specific error");
Check(CodexLogin.DescribeFailure(2, "auth callback state=fixture-private-value").Contains("exit 2", StringComparison.Ordinal)
    && !CodexLogin.DescribeFailure(2, "auth callback state=fixture-private-value").Contains("fixture-private-value", StringComparison.Ordinal),
    "Codex errors report the exit code without surfacing CLI output or callback state");

using (var json = JsonDocument.Parse("""
    {"five_hour":null,"seven_day":{"utilization":23,"resets_at":"2026-12-03T04:30:00Z"},
     "seven_day_opus":{"utilization":"unknown"},"seven_day_sonnet":{"utilization":100.5}}
    """))
{
    var windows = QuotaParser.Claude(json.RootElement, now).Windows;
    Check(windows.Count == 2 && windows[0].Label == "7d", "Claude falls back to a valid weekly window");
    Check(windows[0].Remaining == 77 && windows[0].ResetsAt == now.AddDays(2).AddHours(4.5), "Claude weekly remaining quota and reset");
    Check(windows[1].Remaining == 0, "Over-limit Claude quota clamps to zero");
}

using (var json = JsonDocument.Parse("""
    {"five_hour":{"utilization":20},"cedar_ember":{"eligible":true,"grants":[
      {"id":"fixture-a","resets_left":2,"ends_at":"2026-12-05T00:00:00Z","clears":["five_hour"]},
      {"id":"fixture-a","resets_left":1,"ends_at":"2026-12-04T00:00:00Z"},
      {"id":"fixture-b","resets_left":1,"ends_at":"2026-12-03T00:00:00Z","clears":["seven_day"]},
      {"id":"fixture-expired","resets_left":3,"ends_at":"2026-11-30T00:00:00Z"},
      {"id":"fixture-paused","resets_left":5,"ends_at":"2026-12-02T00:00:00Z","paused":true}]}}
    """))
{
    var resets = QuotaParser.Claude(json.RootElement, now).Resets;
    Check(resets?.Available == 3 && resets.Grants.Select(grant => grant.Title).SequenceEqual(["Weekly reset", "Session reset"]),
        "Claude filters invalid grants, deduplicates IDs and sorts by expiration");
}

const string codexResponse = """
    {"rate_limit":{"primary_window":{"used_percent":11,"limit_window_seconds":604800,"reset_after_seconds":900},
      "secondary_window":{"used_percent":99.8,"limit_window_seconds":18000}}}
    """;
using (var json = JsonDocument.Parse(codexResponse))
{
    var windows = QuotaParser.Codex(json.RootElement, now).Windows;
    Check(windows[0].Label == "7d" && windows[0].Remaining == 89 && windows[0].ResetsAt == now.AddMinutes(15), "Codex weekly primary quota");
    Check(windows[1].RemainingLabel == "<1%", "A small remaining quota is distinguishable from exhaustion");
}

using (var usage = JsonDocument.Parse("""{"plan_type":"plus","rate_limit":{"limit_reached":true},"rate_limit_reset_credits":{"available_count":3}}"""))
using (var detail = JsonDocument.Parse("""{"available_count":2,"credits":[{"status":"expired"},{"status":"available","expires_at":"2026-12-05T00:00:00Z"}]}"""))
{
    var fallback = QuotaParser.Codex(usage.RootElement, now);
    var detailed = QuotaParser.Codex(usage.RootElement, now, detail.RootElement);
    Check(fallback.Resets?.Available == 3 && detailed.Resets?.Available == 2 && detailed.Resets.Grants.Count == 1
        && detailed.Codex is { Plan: "plus", LimitReached: true, SupportsWindowRefresh: false },
        "Codex uses its summary when enrichment is absent and includes only available reset credits");
}

const string mistralResponse = """
    {"result":{"data":{"json":{"vibe_budget":{"usage_percentage":64,"initial_budget":75,"currency":"eur"},
     "api_budget":{"usage_percentage":0,"initial_budget":30,"currency":"USD"}}}}}
    """;
using (var json = JsonDocument.Parse(mistralResponse))
{
    var window = QuotaParser.Mistral(json.RootElement, now).Windows.Single();
    Check(window.Label == "Vibe & Studio" && window.Remaining == 36 && window.Budget == new Budget(75, "EUR"),
        "Mistral prefers the shared budget without adding the API budget");
}

using (var json = JsonDocument.Parse("""
    {"result":{"data":{"json":{"vibe_budget":null,
     "api_budget":{"usage_percentage":0,"initial_budget":30,"currency":"USD"}}}}}
    """))
{
    Check(QuotaParser.Mistral(json.RootElement, now).Windows.Count == 0,
        "Dashboard mode reports no quota when only an API budget is available");
}

var claudePreferences = BrowserSession.Claude(new Preferences { ShowMistral = false, RefreshSeconds = 300 },
    [("lastActiveOrg", "00000000-0000-0000-0000-000000000001"), ("sessionKey", "fixture-session")])
    ?? throw new InvalidOperationException("Claude browser session was rejected");
var preferences = BrowserSession.Mistral(claudePreferences,
    [("ory_session_fixture", "fixture-ory"), ("csrftoken", "fixture-csrf"), ("analytics_fixture", "fixture-tracking"),
     ("ory_session_fixture", "fixture-other-path")])
    ?? throw new InvalidOperationException("Mistral browser session was rejected");
Check(preferences.MistralSession == "ory_session_fixture=fixture-ory; csrftoken=fixture-csrf",
    "Mistral sessions keep the most specific matching cookie and omit unrelated cookies");
Check(BrowserSession.Mistral(preferences, [("csrftoken", "fixture-csrf")]) is null,
    "A CSRF cookie alone does not establish a Mistral session");
var encrypted = PreferenceStore.Encode(preferences);
Check(!Encoding.UTF8.GetString(encrypted).Contains("fixture-session", StringComparison.Ordinal)
    && JsonSerializer.Serialize(PreferenceStore.Decode(encrypted)) == JsonSerializer.Serialize(preferences), "DPAPI settings round trip");

var fixturePath = Path.Combine(AppContext.BaseDirectory, $"codex-{Guid.NewGuid():N}.tmp");
try
{
    await File.WriteAllTextAsync(fixturePath, """
        {"tokens":{"access_token":"fixture-codex","account_id":"fixture-account"}}
        """);
    using var client = new QuotaClient(new FixtureHandler(request =>
    {
        Check(request.Method == HttpMethod.Get, "Quota checks use GET");
        return request.RequestUri?.AbsoluteUri switch
        {
            "https://claude.ai/api/organizations/00000000-0000-0000-0000-000000000001/usage?cedar_ember=1&skip_spend=1"
                => new(HttpStatusCode.BadRequest),
            "https://claude.ai/api/organizations/00000000-0000-0000-0000-000000000001/usage"
                when request.Headers.GetValues("Cookie").Single() == "sessionKey=fixture-session"
                    => Reply("""{"five_hour":{"utilization":8}}"""),
            "https://chatgpt.com/backend-api/wham/usage"
                when request.Headers.Authorization?.Parameter == "fixture-codex"
                && request.Headers.GetValues("chatgpt-account-id").Single() == "fixture-account"
                    => Reply(codexResponse),
            QuotaClient.MistralUsage when request.Headers.Authorization is null
                && request.Headers.GetValues("Cookie").Single() == preferences.MistralSession
                && request.Headers.GetValues("x-trpc-source").Single() == "nextjs-react"
                    => Reply(mistralResponse),
            QuotaClient.MistralApiUsage when request.Headers.Authorization?.Parameter == "fixture-billing-key"
                && !request.Headers.Contains("Cookie")
                    => Reply("""{"api_budget":{"usage_percentage":25,"initial_budget":10,"currency":"EUR"}}"""),
            _ => throw new InvalidOperationException("Unexpected provider request")
        };
    }), fixturePath);

    var claude = await client.Fetch(Provider.Claude, preferences, default);
    var codex = await client.Fetch(Provider.Codex, preferences, default);
    var mistral = await client.Fetch(Provider.Mistral, preferences, default);
    Check(claude.Quota?.Windows.Single().Remaining == 92, "Claude falls back when the reset query is unsupported");
    Check(codex.Quota?.Windows[0].Remaining == 89, "Authenticated Codex request");
    Check(mistral.Quota?.Windows.Single().Remaining == 36, "Authenticated Mistral dashboard request");
    var keyResult = await client.Fetch(Provider.Mistral, preferences with { UseMistralApiKey = true, MistralApiKey = "fixture-billing-key" }, default);
    Check(keyResult.Quota?.Windows.Single().Label == "API/Studio", "Mistral API mode can fall back to an API-only budget");
    Check((await client.Fetch(Provider.Claude, preferences with { ClaudeSession = "invalid;cookie" }, default)).Status == "Connect",
        "Malformed Claude credentials never reach the network");
    Check((await client.Fetch(Provider.Mistral, preferences with { MistralSession = "csrftoken=fixture-csrf" }, default)).Status == "Connect",
        "A signed-out Mistral session does not reach the network");

    using var expired = new QuotaClient(new FixtureHandler(_ => new(HttpStatusCode.Unauthorized)), fixturePath);
    var expiredSession = await expired.Fetch(Provider.Mistral, preferences, default);
    Check(expiredSession.Quota is null && expiredSession.Status == "Sign in", "Expired sessions ask the user to sign in again");

    using var weeklyOnly = new QuotaClient(new FixtureHandler(request =>
    {
        Check(request.Method == HttpMethod.Get, "Weekly-only Codex never sends a prompt");
        return Reply("""{"rate_limit":{"primary_window":{"limit_window_seconds":604800}}}""");
    }), fixturePath);
    Check(!(await weeklyOnly.RefreshWindow(Provider.Codex, preferences, default)).Attempted,
        "Codex refresh verifies the live 5-hour capability before posting");

    var didEnrich = false;
    var codexPromptSent = false;
    using var legacyClient = new QuotaClient(new FixtureHandler(request =>
    {
        Check(request.Headers.Authorization?.Parameter == "fixture-codex"
            && request.Headers.GetValues("chatgpt-account-id").Single() == "fixture-account",
            "Codex enrichment and the 5-hour prompt reuse the verified account");
        switch (request.RequestUri?.AbsoluteUri)
        {
            case QuotaClient.CodexResetCredits when request.Method == HttpMethod.Get:
                didEnrich = true;
                return new(HttpStatusCode.NotFound);
            case "https://chatgpt.com/backend-api/wham/usage" when request.Method == HttpMethod.Get:
                return Reply("""{"rate_limit":{"primary_window":{"used_percent":8,"limit_window_seconds":18000}},"rate_limit_reset_credits":{"available_count":2}}""");
            case "https://chatgpt.com/backend-api/codex/responses" when request.Method == HttpMethod.Post:
                codexPromptSent = true;
                return Reply("{}");
            default:
                throw new InvalidOperationException("Unexpected Codex request");
        }
    }), fixturePath);
    Check((await legacyClient.Fetch(Provider.Codex, preferences, default)).Quota?.Resets?.Available == 2 && didEnrich,
        "Codex retains its reset summary when the optional endpoint returns an error");
    Check((await legacyClient.RefreshWindow(Provider.Codex, preferences, default)).Attempted && codexPromptSent,
        "Codex sends the prompt when live usage confirms a 5-hour window");

    const string conversation = "https://claude.ai/api/organizations/00000000-0000-0000-0000-000000000001/chat_conversations";
    const string temporaryId = "00000000-0000-4000-8000-000000000002";
    var temporaryCreated = false;
    using var claudeRefresh = new QuotaClient(new FixtureHandler(request =>
    {
        Check(request.Method == HttpMethod.Post && request.Headers.GetValues("Cookie").Single() == "sessionKey=fixture-session",
            "Claude uses the selected account for both refresh calls");
        if (request.RequestUri?.AbsoluteUri == conversation)
        {
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            temporaryCreated = body.RootElement.GetProperty("is_temporary").GetBoolean();
            return Reply("{\"uuid\":\"" + temporaryId + "\"}");
        }
        if (temporaryCreated && request.RequestUri?.AbsoluteUri == $"{conversation}/{temporaryId}/completion")
            return new(HttpStatusCode.OK) { Content = new StringContent("event: message_limit\ndata: {\"message_limit\":{\"windows\":{\"5h\":{\"resets_at\":1796090400}}}}\n\n") };
        throw new InvalidOperationException("Unexpected Claude refresh request");
    }), fixturePath);
    var claudeWindow = await claudeRefresh.RefreshWindow(Provider.Claude, preferences, default);
    Check(claudeWindow.Attempted && claudeWindow.Message.StartsWith("Claude window refreshed", StringComparison.Ordinal),
        "Claude sends the refresh in a temporary conversation and reports the new reset time");
}
finally
{
    File.Delete(fixturePath);
}

var bridgeDirectory = Path.Combine(AppContext.BaseDirectory, $"browser-bridge-{Guid.NewGuid():N}");
try
{
    var edgePreferences = preferences with { SignInBrowser = SignInBrowser.Edge, ShowMistral = true };
    var edgeMessage = new
    {
        action = "quota", browser = "edge",
        claude = new { status = "ok", usage = new { five_hour = new { utilization = 20 }, ignored = "fixture-private-data" } },
        mistral = new { status = "signin" }
    };
    using (var reply = SendBrowserMessage(edgeMessage, "chrome", edgePreferences, bridgeDirectory, now))
        Check(!reply.RootElement.GetProperty("active").GetBoolean() && !Directory.Exists(bridgeDirectory),
            "An unselected browser cannot update quota");
    using (var replied = SendBrowserMessage(new { action = "settings", browser = "edge" }, "edge", edgePreferences, bridgeDirectory, now))
    {
        var observed = DateTimeOffset.UtcNow;
        Check(replied.RootElement.GetProperty("active").GetBoolean() && BrowserQuotaBridge.IsCompanionOnline(bridgeDirectory, "edge", observed),
            "An active browser handshake is visible to the sign-in UI");
        Check(!BrowserQuotaBridge.IsCompanionOnline(bridgeDirectory, "edge", observed.AddMinutes(4))
            && !BrowserQuotaBridge.IsCompanionOnline(bridgeDirectory, "chrome", observed),
            "Expired handshakes and other browsers do not unlock sign-in");
    }
    Check(BrowserQuotaBridge.RequestRefresh(bridgeDirectory, "edge"), "Sign-in can queue a quota check");
    using (var reply = SendBrowserMessage(new { action = "settings", browser = "edge" }, "edge", edgePreferences, bridgeDirectory, DateTimeOffset.UtcNow))
        Check(reply.RootElement.GetProperty("refreshRequest").ValueKind == JsonValueKind.Number
            && reply.RootElement.GetProperty("refreshMinutes").GetInt32() == 5,
            "Edge receives the queued check as well as the compatibility interval");
    using (var reply = SendBrowserMessage(new { action = "settings", browser = "edge" }, "edge", edgePreferences, bridgeDirectory, DateTimeOffset.UtcNow.AddMinutes(3)))
        Check(reply.RootElement.GetProperty("refreshRequest").ValueKind == JsonValueKind.Null, "Old queued checks expire");
    using (var reply = SendBrowserMessage(edgeMessage, "edge", edgePreferences, bridgeDirectory, now))
        Check(reply.RootElement.GetProperty("active").GetBoolean() && reply.RootElement.GetProperty("mistral").GetBoolean(),
            "The selected browser receives the enabled provider flags");

    var savedBrowserQuota = File.ReadAllText(Path.Combine(bridgeDirectory, "edge.json"));
    var snapshot = JsonSerializer.Deserialize<BrowserQuotaBridge.BrowserQuotaSnapshot>(savedBrowserQuota);
    Check(snapshot?.Claude?.Quota?.Windows.Single().Remaining == 80 && snapshot.Mistral?.Status == "Sign in"
        && !savedBrowserQuota.Contains("fixture-private-data", StringComparison.Ordinal),
        "Native messaging keeps only normalized quota data and status");

    var extension = Path.Combine(bridgeDirectory, "extension");
    BrowserIntegration.ExtractCompanion(extension);
    var manifestPath = Path.Combine(extension, "manifest.json");
    var workerPath = Path.Combine(extension, "background.js");
    using var manifest = JsonDocument.Parse(File.ReadAllBytes(manifestPath));
    Check(manifest.RootElement.GetProperty("background").GetProperty("service_worker").GetString() == "background.js"
        && File.ReadAllText(workerPath).Contains(BrowserIntegration.HostName, StringComparison.Ordinal),
        "Both companion files can be extracted from the app assembly");
    var manifestTimestamp = File.GetLastWriteTimeUtc(manifestPath);
    File.WriteAllText(workerPath, "fixture-old-embedded-worker");
    BrowserIntegration.ExtractCompanion(extension);
    Check(File.GetLastWriteTimeUtc(manifestPath) == manifestTimestamp
        && File.ReadAllText(workerPath).Contains(BrowserIntegration.HostName, StringComparison.Ordinal),
        "Extraction updates the worker and leaves unchanged companion files in place");
}
finally
{
    if (Directory.Exists(bridgeDirectory))
    {
        var extension = Path.Combine(bridgeDirectory, "extension");
        if (Directory.Exists(extension))
        {
            File.Delete(Path.Combine(extension, "manifest.json"));
            File.Delete(Path.Combine(extension, "background.js"));
            Directory.Delete(extension);
        }
        File.Delete(Path.Combine(bridgeDirectory, "edge.json"));
        File.Delete(Path.Combine(bridgeDirectory, "edge.connected"));
        File.Delete(Path.Combine(bridgeDirectory, "edge.refresh"));
        Directory.Delete(bridgeDirectory);
    }
}

Console.WriteLine("Windows quota and credential checks passed.");

static JsonDocument SendBrowserMessage(object message, string browser, Preferences preferences, string directory,
    DateTimeOffset now)
{
    var json = JsonSerializer.SerializeToUtf8Bytes(message);
    var bytes = new byte[4 + json.Length];
    BinaryPrimitives.WriteInt32LittleEndian(bytes, json.Length);
    json.CopyTo(bytes.AsSpan(4));
    using var input = new MemoryStream(bytes);
    using var output = new MemoryStream();
    BrowserQuotaBridge.Exchange(input, output, browser, preferences, directory, now);
    var result = output.ToArray();
    Check(BinaryPrimitives.ReadInt32LittleEndian(result) == result.Length - 4, "Native message framing");
    return JsonDocument.Parse(result.AsMemory(4));
}

static HttpResponseMessage Reply(string json) => new(HttpStatusCode.OK)
{
    Content = new StringContent(json, Encoding.UTF8, "application/json")
};

static void Check(bool passed, string description)
{
    if (!passed) throw new InvalidOperationException(description);
}

internal sealed class FixtureHandler(Func<HttpRequestMessage, HttpResponseMessage> send) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        => Task.FromResult(send(request));
}
