using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace AIGauge;

internal enum SignInBrowser { Embedded, Default, Edge, Chrome }

internal sealed record BrowserIntegration(string Id, string Executable, string ExtensionsPage, string NativeHostRegistry)
{
    internal const string HostName = "one.vuba.aigauge";
    internal const string ExtensionOrigin = "chrome-extension://dfocpomialaemoibhbgdfldbhbnlcnam/";
    public string DisplayName => Id == "edge" ? "Edge" : "Chrome";
    internal static string ExtensionFolder => Path.Combine(PreferenceStore.SessionStateDirectory, "browser-extension");
    private static string HostManifestPath => Path.Combine(PreferenceStore.SessionStateDirectory, "native-host.json");
    private string HostRegistryPath => $@"{NativeHostRegistry}\{HostName}";

    private static readonly BrowserIntegration Edge = new("edge", "msedge.exe", "edge://extensions/",
        @"Software\Microsoft\Edge\NativeMessagingHosts");
    private static readonly BrowserIntegration Chrome = new("chrome", "chrome.exe", "chrome://extensions/",
        @"Software\Google\Chrome\NativeMessagingHosts");

    public static BrowserIntegration? Resolve(SignInBrowser browser) => browser switch
    {
        SignInBrowser.Edge => Edge,
        SignInBrowser.Chrome => Chrome,
        SignInBrowser.Default => ReadDefaultBrowser(),
        _ => null
    };

    private static BrowserIntegration? ReadDefaultBrowser()
    {
        const uint isProtocol = 0x1000;
        const uint executable = 2;
        var path = new StringBuilder(1024);
        var size = (uint)path.Capacity;
        if (AssocQueryStringW(isProtocol, executable, "https", null, path, ref size) != 0) return null;

        var resolved = path.ToString();
        return Path.GetFileName(resolved).ToLowerInvariant() switch
        {
            "msedge.exe" => Edge with { Executable = resolved },
            "chrome.exe" => Chrome with { Executable = resolved },
            _ => null
        };
    }

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int AssocQueryStringW(uint flags, uint associationString, string association,
        string? extra, StringBuilder value, ref uint size);

    public void RegisterCompanion()
    {
        PrepareCompanion();
        using var key = Registry.CurrentUser.CreateSubKey(HostRegistryPath);
        key.SetValue("", HostManifestPath, RegistryValueKind.String);
    }

    public void RefreshInstalledCompanion()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(HostRegistryPath);
            if (string.Equals(key?.GetValue("") as string, HostManifestPath, StringComparison.OrdinalIgnoreCase))
                PrepareCompanion();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or InvalidOperationException)
        {
            // Settings can retry setup and display the error if the local files are inaccessible.
        }
    }

    private static void PrepareCompanion()
    {
        if (Environment.ProcessPath is not { } executable || !Path.GetFileName(executable).Equals("AIGauge.exe", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Run AIGauge.exe from its published folder to set up the browser companion.");

        ExtractCompanion(ExtensionFolder);
        WriteIfChanged(HostManifestPath, JsonSerializer.SerializeToUtf8Bytes(new
        {
            name = HostName,
            description = "AIGauge browser quota companion",
            path = executable,
            type = "stdio",
            allowed_origins = new[] { ExtensionOrigin }
        }));
    }

    internal static void ExtractCompanion(string directory)
    {
        Directory.CreateDirectory(directory);
        foreach (var file in new[] { "manifest.json", "background.js" })
        {
            using var source = typeof(BrowserIntegration).Assembly.GetManifestResourceStream($"BrowserCompanion.{file}")
                ?? throw new InvalidOperationException("The browser companion is missing from this build.");
            using var bytes = new MemoryStream();
            source.CopyTo(bytes);
            WriteIfChanged(Path.Combine(directory, file), bytes.ToArray());
        }
    }

    private static void WriteIfChanged(string path, byte[] contents)
    {
        if (File.Exists(path))
        {
            using var current = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (current.Length == contents.Length)
            {
                var existing = new byte[contents.Length];
                current.ReadExactly(existing);
                if (existing.AsSpan().SequenceEqual(contents)) return;
            }
        }

        var temporary = path + $".{Guid.NewGuid():N}.tmp";
        try
        {
            File.WriteAllBytes(temporary, contents);
            File.Move(temporary, path, overwrite: true);
        }
        finally { File.Delete(temporary); }
    }

    public void Open(string url)
    {
        var start = new ProcessStartInfo { FileName = Executable, UseShellExecute = true };
        start.ArgumentList.Add(url);
        using var process = Process.Start(start);
    }
}
