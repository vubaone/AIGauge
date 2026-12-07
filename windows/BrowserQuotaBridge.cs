using System.Buffers.Binary;
using System.Text.Json;

namespace AIGauge;

internal static class BrowserQuotaBridge
{
    private const int MaxMessageSize = 64 * 1024;
    internal static void Run()
    {
        using var input = Console.OpenStandardInput();
        using var output = Console.OpenStandardOutput();
        try
        {
            var preferences = PreferenceStore.Load(out _);
            Mutex.TryOpenExisting(Program.InstanceName, out var app);
            using var runningApp = app;
            var browser = runningApp is not null ? BrowserIntegration.Resolve(preferences.SignInBrowser)?.Id : null;
            Exchange(input, output, browser, preferences, PreferenceStore.SessionStateDirectory, DateTimeOffset.Now);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
    }

    internal static void Exchange(Stream input, Stream output, string? browser, Preferences preferences,
        string directory, DateTimeOffset now)
    {
        Span<byte> header = stackalloc byte[4];
        input.ReadExactly(header);
        var size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size is <= 0 or > MaxMessageSize) return;

        var payload = new byte[size];
        input.ReadExactly(payload);
        using var json = JsonDocument.Parse(payload);
        var message = json.RootElement;
        var enabled = browser is not null && browser == message.Property("browser").String();
        var action = message.Property("action").String();
        if (enabled && action == "settings")
        {
            Directory.CreateDirectory(directory);
            WriteAtomically(Path.Combine(directory, browser! + ".connected"), []);
        }
        if (enabled && action == "quota")
        {
            var snapshot = new BrowserQuotaSnapshot(now,
                preferences.Monitors(Provider.Claude) ? Parse(Provider.Claude, message.Property("claude"), now) : null,
                preferences.Monitors(Provider.Mistral) && !preferences.UseMistralApiKey ? Parse(Provider.Mistral, message.Property("mistral"), now) : null);
            WriteSnapshot(directory, browser!, snapshot);
        }

        var response = JsonSerializer.SerializeToUtf8Bytes(new
        {
            active = enabled,
            claude = enabled && preferences.Monitors(Provider.Claude),
            mistral = enabled && preferences.Monitors(Provider.Mistral) && !preferences.UseMistralApiKey,
            refreshMinutes = Math.Clamp(preferences.RefreshSeconds / 60, 1, 60),
            refreshSeconds = Math.Clamp(preferences.RefreshSeconds, 0, 3600),
            refreshRequest = enabled ? ReadRefreshRequest(Path.Combine(directory, browser! + ".refresh"), now) : null
        });
        BinaryPrimitives.WriteInt32LittleEndian(header, response.Length);
        output.Write(header);
        output.Write(response);
        output.Flush();
    }

    private static long? ReadRefreshRequest(string path, DateTimeOffset now)
    {
        var request = File.GetLastWriteTimeUtc(path);
        var age = now.UtcDateTime - request;
        return age >= TimeSpan.Zero && age < TimeSpan.FromMinutes(2)
            ? new DateTimeOffset(request).ToUnixTimeMilliseconds() : null;
    }

    public static bool RequestRefresh(BrowserIntegration browser)
        => RequestRefresh(PreferenceStore.SessionStateDirectory, browser.Id);

    internal static bool RequestRefresh(string directory, string browser)
    {
        try
        {
            Directory.CreateDirectory(directory);
            WriteAtomically(Path.Combine(directory, browser + ".refresh"), []);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    internal static bool IsCompanionOnline(BrowserIntegration browser) => IsCompanionOnline(
        PreferenceStore.SessionStateDirectory, browser.Id, DateTimeOffset.UtcNow);

    internal static bool IsCompanionOnline(string directory, string browser, DateTimeOffset now)
    {
        try
        {
            var timestamp = File.GetLastWriteTimeUtc(Path.Combine(directory, browser + ".connected"));
            var age = now.UtcDateTime - timestamp;
            return age >= TimeSpan.Zero && age < TimeSpan.FromMinutes(3);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return false; }
    }

    public static QuotaResult Read(Provider provider, Preferences preferences)
    {
        try
        {
            var browser = BrowserIntegration.Resolve(preferences.SignInBrowser);
            if (browser is null) return new("Choose browser", "Choose Edge or Chrome in Settings to use the browser companion.");
            var path = Path.Combine(PreferenceStore.SessionStateDirectory, browser.Id + ".json");
            using var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            var snapshot = JsonSerializer.Deserialize<BrowserQuotaSnapshot>(file);
            var maximumAge = preferences.RefreshSeconds <= 0 ? TimeSpan.MaxValue
                : TimeSpan.FromSeconds(Math.Max(300, 2 * Math.Clamp(preferences.RefreshSeconds, 30, 3600) + 60));
            var quota = provider == Provider.Claude ? snapshot?.Claude : snapshot?.Mistral;
            if (snapshot is not null && quota is not null)
            {
                if (DateTimeOffset.Now - snapshot.CheckedAt <= maximumAge) return quota;
                return new("Stale quota", $"{provider} quota is out of date. Click the AIGauge companion icon in {browser.DisplayName} to check now.");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { }
        return new("Browser sync", "Waiting for the browser companion. Use Set up companion, then click its icon in the browser.");
    }

    private static QuotaResult? Parse(Provider provider, JsonElement payload, DateTimeOffset now)
    {
        var status = payload.Property("status").String();
        if (status == "ok")
        {
            try
            {
                var data = payload.Property("usage");
                var quota = provider == Provider.Claude ? QuotaParser.Claude(data, now) : QuotaParser.Mistral(data, now);
                return quota.HasData ? new("", "", quota)
                    : new("No quota", "The provider did not return an applicable quota window.");
            }
            catch (JsonException) { status = "error"; }
        }
        return status switch
        {
            "signin" => new("Sign in", $"Sign in to {provider} in the selected browser."),
            "org" => new("Choose org", "Open Claude in your browser and select the organization to monitor."),
            "wait" => new("Wait", "The provider rate-limited the quota check."),
            "offline" => new("Offline", "The browser could not connect to the provider."),
            "error" => new("Error", "The browser received an unreadable quota response."),
            _ => null
        };
    }

    private static void WriteSnapshot(string directory, string browser, BrowserQuotaSnapshot snapshot)
    {
        Directory.CreateDirectory(directory);
        WriteAtomically(Path.Combine(directory, browser + ".json"), JsonSerializer.SerializeToUtf8Bytes(snapshot));
    }

    private static void WriteAtomically(string path, byte[] bytes)
    {
        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    internal sealed record BrowserQuotaSnapshot(DateTimeOffset CheckedAt, QuotaResult? Claude, QuotaResult? Mistral);
}
