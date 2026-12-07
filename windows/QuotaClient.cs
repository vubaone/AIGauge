using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;

namespace AIGauge;

internal sealed partial class QuotaClient : IDisposable
{
    internal const string ClaudeOrigin = "https://claude.ai";
    internal const string ClaudeSignIn = ClaudeOrigin + "/login";
    internal const string MistralDashboard = "https://admin.mistral.ai/subscription";
    internal const string MistralUsage = "https://admin.mistral.ai/api/local-trpc/billing.budget"
        + "?input=%7B%22json%22%3Anull%2C%22meta%22%3A%7B%22values%22%3A%5B%22undefined%22%5D%2C%22v%22%3A1%7D%7D";
    internal const string MistralApiUsage = "https://api.mistral.ai/v1/billing/budget";
    private const string CodexUsage = "https://chatgpt.com/backend-api/wham/usage";
    internal const string CodexResetCredits = "https://chatgpt.com/backend-api/wham/rate-limit-reset-credits";
    private const string ClaudeUsageWithResets = "/usage?cedar_ember=1&skip_spend=1";

    private readonly HttpClient http;
    private readonly string codexAuthPath;

    public QuotaClient() : this(new HttpClientHandler
    {
        AllowAutoRedirect = false,
        UseCookies = false,
        AutomaticDecompression = DecompressionMethods.All
    }, Path.Combine(Environment.GetEnvironmentVariable("CODEX_HOME") is { Length: > 0 } codexHome
        ? codexHome : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".codex"),
        "auth.json")) { }

    internal QuotaClient(HttpMessageHandler handler, string codexAuthPath)
    {
        this.codexAuthPath = codexAuthPath;
        http = new(handler)
        {
            Timeout = TimeSpan.FromSeconds(15),
            MaxResponseContentBufferSize = 1024 * 1024
        };
        http.DefaultRequestHeaders.Accept.ParseAdd("application/json");
        http.DefaultRequestHeaders.UserAgent.ParseAdd("AIGauge-Windows/1.0");
    }

    public async Task<QuotaResult> Fetch(Provider provider, Preferences preferences, CancellationToken cancellation)
    {
        try
        {
            return await FetchCore(provider, preferences, cancellation).ConfigureAwait(false);
        }
        catch (CredentialException ex) { return new("Connect", ex.Message); }
        catch (JsonException) { return new("Error", "The provider returned an unreadable quota response."); }
        catch (HttpRequestException) { return new("Offline", "Could not connect to the provider."); }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            return new("Timeout", "The provider took too long to respond.");
        }
    }

    private async Task<QuotaResult> FetchCore(Provider provider, Preferences preferences, CancellationToken cancellation,
        bool includeClaudeResets = true)
    {
        using var request = provider switch
        {
            Provider.Claude => ClaudeRequest(preferences, HttpMethod.Get, includeClaudeResets ? ClaudeUsageWithResets : "/usage"),
            Provider.Codex => await CodexRequest(HttpMethod.Get, CodexUsage, cancellation).ConfigureAwait(false),
            Provider.Mistral => MistralRequest(preferences),
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
        using var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            if (provider == Provider.Claude && includeClaudeResets && (int)response.StatusCode is 400 or 403 or 404 or 422)
                return await FetchCore(provider, preferences, cancellation, includeClaudeResets: false).ConfigureAwait(false);
            if (provider == Provider.Mistral && preferences.UseMistralApiKey)
            {
                if (response.StatusCode == HttpStatusCode.Unauthorized)
                    return new("Denied", "Replace the Mistral API key in Settings.");
                if (response.StatusCode == HttpStatusCode.Forbidden)
                    return new("Denied", "The Mistral API key needs permission to see organization inference usage.");
            }
            return HttpFailure(provider, response.StatusCode);
        }

        using var json = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false));
        if (json.RootElement.ValueKind != JsonValueKind.Object) throw new JsonException();

        var now = DateTimeOffset.Now;
        using var resetDetails = provider == Provider.Codex
            && json.RootElement.Property("rate_limit_reset_credits").ValueKind == JsonValueKind.Object
            ? await FetchCodexCredits(request, cancellation).ConfigureAwait(false) : null;
        var quota = provider switch
        {
            Provider.Claude => QuotaParser.Claude(json.RootElement, now),
            Provider.Codex => QuotaParser.Codex(json.RootElement, now, resetDetails?.RootElement ?? default),
            Provider.Mistral => QuotaParser.Mistral(json.RootElement, now, preferences.UseMistralApiKey),
            _ => throw new ArgumentOutOfRangeException(nameof(provider))
        };
        return quota.HasData ? new("", "", quota) : new("No quota", "The provider did not return an applicable quota window.");
    }

    private async Task<JsonDocument?> FetchCodexCredits(HttpRequestMessage usage, CancellationToken cancellation)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, CodexResetCredits);
            CopyCodexHeaders(usage, request);
            using var response = await http.SendAsync(request, cancellation).ConfigureAwait(false);
            return response.IsSuccessStatusCode
                ? JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellation).ConfigureAwait(false)) : null;
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException) { return null; }
        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested) { return null; }
    }

    private static void CopyCodexHeaders(HttpRequestMessage source, HttpRequestMessage target)
    {
        target.Headers.Authorization = source.Headers.Authorization;
        if (source.Headers.TryGetValues("chatgpt-account-id", out var account))
            target.Headers.Add("chatgpt-account-id", account);
    }

    private static HttpRequestMessage ClaudeRequest(Preferences preferences, HttpMethod method, string path)
    {
        if (!Guid.TryParse(preferences.ClaudeOrganization, out var organization)
            || !BrowserSession.IsCookieValue(preferences.ClaudeSession))
            throw new CredentialException("Sign in to Claude in Settings.");

        var request = new HttpRequestMessage(method, $"{ClaudeOrigin}/api/organizations/{organization:D}{path}");
        request.Headers.Add("Cookie", $"sessionKey={preferences.ClaudeSession}");
        request.Headers.Add("anthropic-client-platform", "web_claude_ai");
        request.Headers.Add("anthropic-client-version", "1.0.0");
        return request;
    }

    private async Task<HttpRequestMessage> CodexRequest(HttpMethod method, string url, CancellationToken cancellation)
    {
        try
        {
            await using var file = new FileStream(codexAuthPath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.Asynchronous);
            using var json = await JsonDocument.ParseAsync(file, cancellationToken: cancellation).ConfigureAwait(false);
            var tokens = json.RootElement.Property("tokens");
            var token = tokens.Property("access_token").String();
            if (!IsBearer(token))
                throw new CredentialException("Sign in with ChatGPT using Codex. A subscription login is needed.");

            var request = BearerRequest(method, url, token!);
            if (tokens.Property("account_id").String() is { } accountId && IsBearer(accountId))
                request.Headers.Add("chatgpt-account-id", accountId);
            return request;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new CredentialException("Sign in with ChatGPT using Codex and enable file-based credential storage.");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException)
        {
            throw new CredentialException("Could not read the Codex login. Check the credential store or sign in again.");
        }
    }

    private static HttpRequestMessage MistralRequest(Preferences preferences)
    {
        if (preferences.UseMistralApiKey)
        {
            var key = preferences.MistralApiKey ?? Environment.GetEnvironmentVariable("MISTRAL_API_KEY")?.Trim();
            if (!IsMistralApiKey(key)) throw new CredentialException("Add a Mistral API key in Settings.");
            return BearerRequest(HttpMethod.Get, MistralApiUsage, key!);
        }
        if (!BrowserSession.IsMistralSession(preferences.MistralSession))
            throw new CredentialException("Sign in to Mistral in Settings.");

        var request = new HttpRequestMessage(HttpMethod.Get, MistralUsage);
        request.Headers.Add("Cookie", preferences.MistralSession);
        request.Headers.Add("x-trpc-source", "nextjs-react");
        return request;
    }

    internal static bool IsMistralApiKey(string? value) => value is { Length: <= 4096 }
        && value != "vibe-cli-oidc" && IsBearer(value);

    private static HttpRequestMessage BearerRequest(HttpMethod method, string url, string token) => new(method, url)
    {
        Headers = { Authorization = new AuthenticationHeaderValue("Bearer", token) }
    };

    private static bool IsBearer(string? value) => value is { Length: > 0 and <= 16384 }
        && value.All(c => char.IsAsciiLetterOrDigit(c) || "-._~+/=".Contains(c));

    private static QuotaResult HttpFailure(Provider provider, HttpStatusCode status) => status switch
    {
        HttpStatusCode.Unauthorized => new("Sign in", provider switch
        {
            Provider.Codex => "Sign in again using Codex, then refresh.",
            _ => $"Sign in to {provider} again in Settings."
        }),
        HttpStatusCode.Forbidden => new("Denied", "The provider denied quota access. Check the signed-in account or session."),
        HttpStatusCode.TooManyRequests => new("Wait", "The provider rate-limited the quota check."),
        _ when (int)status is >= 300 and < 400 => new("Redirect", "The provider redirected the request. Check your sign-in."),
        _ => new("Error", $"The provider returned HTTP {(int)status}.")
    };

    public void Dispose() => http.Dispose();

    private sealed class CredentialException(string message) : Exception(message);
}

internal sealed record QuotaResult(string Status, string Detail, Quota? Quota = null)
{
    public bool IsConnected => Quota is not null || Status == "No quota";
}
