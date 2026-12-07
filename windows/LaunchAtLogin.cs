using Microsoft.Win32;

namespace AIGauge;

internal static class LaunchAtLogin
{
    private const string RegistryPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private static string? Command => Environment.ProcessPath is { } path
        && Path.GetFileName(path).Equals("AIGauge.exe", StringComparison.OrdinalIgnoreCase) ? $"\"{path}\"" : null;

    public static bool Enabled
    {
        get
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath);
            return Command is { } command && string.Equals(key?.GetValue("AIGauge") as string, command, StringComparison.OrdinalIgnoreCase);
        }
    }

    public static void SetEnabled(bool enabled)
    {
        if (!enabled)
        {
            using var key = Registry.CurrentUser.OpenSubKey(RegistryPath, writable: true);
            key?.DeleteValue("AIGauge", throwOnMissingValue: false);
            return;
        }
        var command = Command ?? throw new InvalidOperationException("Run the published executable to enable launch at sign-in.");
        using var run = Registry.CurrentUser.CreateSubKey(RegistryPath);
        run.SetValue("AIGauge", command, RegistryValueKind.String);
    }
}
