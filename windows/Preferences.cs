using System.Security.Cryptography;
using System.Text.Json;

namespace AIGauge;

internal enum QuotaDisplay { SystemTray, FloatingBar }

internal sealed record ClaudeAccount(Guid Id, string Name, string Organization, string Session, int? Accent = null)
{
    public Preferences UseSession(Preferences preferences) => preferences with
    {
        ClaudeOrganization = Organization,
        ClaudeSession = Session
    };
}

internal sealed record Preferences
{
    public const int DefaultRefreshSeconds = 60;

    public bool ShowClaude { get; init; } = true;
    public bool ShowCodex { get; init; } = true;
    public bool ShowMistral { get; init; } = true;
    public bool? MenuClaude { get; init; }
    public bool? MenuCodex { get; init; }
    public bool? MenuMistral { get; init; }
    public bool ConfirmWindowRefresh { get; init; } = true;
    public int RefreshSeconds { get; init; } = DefaultRefreshSeconds;
    public QuotaDisplay Display { get; init; }
    public SignInBrowser SignInBrowser { get; init; }
    public string? ClaudeOrganization { get; init; }
    public string? ClaudeSession { get; init; }
    public IReadOnlyList<ClaudeAccount> ClaudeAccounts { get; init; } = [];
    public string? MistralSession { get; init; }
    public bool UseMistralApiKey { get; init; }
    public string? MistralApiKey { get; init; }
    public IReadOnlyDictionary<string, WindowSchedule> Schedules { get; init; } = new Dictionary<string, WindowSchedule>();

    public bool Shows(Provider provider) => provider switch
    {
        Provider.Claude => ShowClaude,
        Provider.Codex => ShowCodex,
        Provider.Mistral => ShowMistral,
        _ => false
    };

    public bool ShowsInMenu(Provider provider) => (provider switch
    {
        Provider.Claude => MenuClaude,
        Provider.Codex => MenuCodex,
        Provider.Mistral => MenuMistral,
        _ => null
    }) ?? Shows(provider);

    public bool Monitors(Provider provider) => Shows(provider) || ShowsInMenu(provider);
}

internal static class PreferenceStore
{
    internal static readonly string DataDirectory = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AIGauge");
    internal static readonly string SessionStateDirectory = Path.Combine(DataDirectory, "BrowserQuota");
    private static readonly string PathName = Path.Combine(DataDirectory, "preferences.dat");

    public static Preferences Load(out bool unreadable)
    {
        unreadable = false;
        try
        {
            return Decode(File.ReadAllBytes(PathName));
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException or JsonException)
        {
            unreadable = true;
            return new();
        }
    }

    public static void Save(Preferences preferences)
    {
        Directory.CreateDirectory(DataDirectory);
        var temporary = PathName + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, Encode(preferences));
            File.Move(temporary, PathName, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary)) File.Delete(temporary);
        }
    }

    internal static byte[] Encode(Preferences preferences)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(preferences);
        try { return ProtectedData.Protect(json, null, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(json); }
    }

    internal static Preferences Decode(byte[] payload)
    {
        var json = ProtectedData.Unprotect(payload, null, DataProtectionScope.CurrentUser);
        try { return JsonSerializer.Deserialize<Preferences>(json) ?? throw new JsonException(); }
        finally { CryptographicOperations.ZeroMemory(json); }
    }
}
