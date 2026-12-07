using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace AIGauge;

internal sealed record WindowRefreshResult(string Message, bool Attempted);

internal sealed partial class QuotaClient
{
    private const string CodexResponses = "https://chatgpt.com/backend-api/codex/responses";
    private const string ClaudeConversations = "/chat_conversations";

    public async Task<WindowRefreshResult> RefreshWindow(Provider provider, Preferences preferences,
        CancellationToken cancellation)
    {
        var attempted = false;
        try
        {
            using var request = provider switch
            {
                Provider.Codex => await PrepareCodexRefresh(cancellation).ConfigureAwait(false),
                Provider.Claude => await PrepareClaudeRefresh(preferences, cancellation).ConfigureAwait(false),
                _ => throw new ArgumentOutOfRangeException(nameof(provider))
            };
            attempted = true;
            using var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                // An uncertain response could have arrived after a message was accepted.
                var rejected = (int)response.StatusCode is >= 400 and < 500
                    && response.StatusCode != HttpStatusCode.RequestTimeout;
                return new(HttpFailure(provider, response.StatusCode).Detail, !rejected);
            }

            if (provider == Provider.Claude)
            {
                var body = await response.Content.ReadAsStringAsync(cancellation).ConfigureAwait(false);
                if (ClaudeRefreshReset(body) is { } reset)
                    return new($"Claude window refreshed. Resets {reset.ToLocalTime():g}.", true);
            }
            return new($"{provider} accepted the refresh message. Checking usage again…", true);
        }
        catch (CredentialException ex) { return new(ex.Message, false); }
        catch (JsonException) { return new("The provider returned an unreadable response.", attempted); }
        catch (HttpRequestException) { return new("Could not reach the provider for the window refresh.", attempted); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new("The provider took too long to confirm the window refresh.", attempted);
        }
    }

    private async Task<HttpRequestMessage> PrepareCodexRefresh(CancellationToken cancellation)
    {
        using var usage = await CodexRequest(HttpMethod.Get, CodexUsage, cancellation).ConfigureAwait(false);
        using var response = await http.SendAsync(usage, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new CredentialException(HttpFailure(Provider.Codex, response.StatusCode).Detail);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false));
        if (!QuotaParser.CodexSupportsWindowRefresh(json.RootElement))
            throw new CredentialException("Codex currently has no 5-hour window. No quota was spent.");

        var request = new HttpRequestMessage(HttpMethod.Post, CodexResponses);
        CopyCodexHeaders(usage, request);
        request.Content = JsonContent.Create(new
        {
            model = "gpt-5.2",
            instructions = "Reply with only the digit 2.",
            input = new[] { new { type = "message", role = "user", content = new[] { new { type = "input_text", text = "1+1=?" } } } },
            tools = Array.Empty<object>(),
            tool_choice = "auto",
            parallel_tool_calls = false,
            store = false,
            stream = true,
            include = Array.Empty<string>()
        });
        return request;
    }

    private async Task<HttpRequestMessage> PrepareClaudeRefresh(Preferences preferences, CancellationToken cancellation)
    {
        using var create = ClaudeRequest(preferences, HttpMethod.Post, ClaudeConversations);
        create.Content = JsonContent.Create(new
        {
            uuid = Guid.NewGuid(), name = "", include_conversation_preferences = true, is_temporary = true
        });
        using var response = await http.SendAsync(create, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new CredentialException(HttpFailure(Provider.Claude, response.StatusCode).Detail);
        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false));
        if (!Guid.TryParse(json.RootElement.Property("uuid").String(), out var conversation)) throw new JsonException();

        var request = ClaudeRequest(preferences, HttpMethod.Post, $"{ClaudeConversations}/{conversation:D}/completion");
        request.Content = JsonContent.Create(new
        {
            prompt = "1+1=?",
            parent_message_uuid = "00000000-0000-4000-8000-000000000000",
            timezone = TimeZoneInfo.Local.HasIanaId ? TimeZoneInfo.Local.Id
                : TimeZoneInfo.TryConvertWindowsIdToIanaId(TimeZoneInfo.Local.Id, out var iana) ? iana : "Etc/UTC",
            rendering_mode = "messages"
        });
        return request;
    }

    internal static DateTimeOffset? ClaudeRefreshReset(string events)
    {
        using var reader = new StringReader(events);
        var limit = false;
        while (reader.ReadLine() is { } line)
        {
            if (line.StartsWith("event:", StringComparison.Ordinal)) limit = line.AsSpan(6).Trim().SequenceEqual("message_limit");
            if (line.Length == 0) limit = false;
            if (!limit || !line.StartsWith("data:", StringComparison.Ordinal)) continue;
            try
            {
                using var response = JsonDocument.Parse(line[5..].TrimStart());
                var reset = response.RootElement.Property("message_limit").Property("windows").Property("5h").Property("resets_at").Integer();
                if (reset is > 0 and <= 253_402_300_799) return DateTimeOffset.FromUnixTimeSeconds(reset.Value);
            }
            catch (JsonException) { }
        }
        return null;
    }
}
