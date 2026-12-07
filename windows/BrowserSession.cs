namespace AIGauge;

internal static class BrowserSession
{
    internal static Preferences? Claude(Preferences preferences, IEnumerable<(string Name, string Value)> cookies)
    {
        var session = cookies.FirstOrDefault(c => c.Name == "sessionKey").Value;
        var org = cookies.FirstOrDefault(c => c.Name == "lastActiveOrg").Value;
        return Guid.TryParse(org, out var organization) && IsCookieValue(session)
            ? preferences with { ClaudeOrganization = organization.ToString("D"), ClaudeSession = session }
            : null;
    }

    internal static Preferences? Mistral(Preferences preferences, IEnumerable<(string Name, string Value)> cookies)
    {
        var session = string.Join("; ", cookies
            .Where(c => IsMistralCookieName(c.Name) && IsCookieValue(c.Value))
            .DistinctBy(c => c.Name)
            .Select(c => $"{c.Name}={c.Value}"));
        return IsMistralSession(session) ? preferences with { MistralSession = session } : null;
    }

    internal static bool IsCookieValue(string? value) => value is { Length: > 0 and <= 4096 }
        && value.All(c => c is >= '!' and <= '~' and not ('"' or ',' or ';' or '\\'));

    internal static bool IsMistralSession(string? header)
    {
        if (header is not { Length: > 0 and <= 32768 }) return false;

        var authenticated = false;
        foreach (var pair in header.Split("; ", StringSplitOptions.None))
        {
            var separator = pair.IndexOf('=');
            if (separator <= 0 || !IsMistralCookieName(pair[..separator]) || !IsCookieValue(pair[(separator + 1)..]))
                return false;
            authenticated |= pair.StartsWith("ory_session_", StringComparison.Ordinal);
        }
        return authenticated;
    }

    private static bool IsMistralCookieName(string name) => name.Length is > 0 and <= 256
        && name.All(c => char.IsAsciiLetterOrDigit(c) || c is '_' or '-')
        && (name.StartsWith("ory_session_", StringComparison.Ordinal)
            || name.StartsWith("csrf_token_", StringComparison.Ordinal)
            || name == "csrftoken");
}
