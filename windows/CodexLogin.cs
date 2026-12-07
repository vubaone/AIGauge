using System.ComponentModel;
using System.Diagnostics;

namespace AIGauge;

internal static class CodexLogin
{
    internal static async Task<string?> Start()
    {
        try
        {
            var executable = await FindDesktopCli() ?? FindOnPath("codex.exe");
            var shim = executable is null;
            if (shim && FindOnPath("codex.cmd") is null && FindOnPath("codex.bat") is null)
                return "Install the Codex CLI for Windows or Codex Desktop to sign in.";

            var help = await Run(CreateCommand(executable, "login --help"));
            if (help.ExitCode != 0)
                return "This Codex launcher does not support sign-in. Install the Windows Codex CLI or Codex Desktop.";

            var result = await Run(CreateCommand(executable, "login -c cli_auth_credentials_store=file"));
            return result.ExitCode == 0 ? null : DescribeFailure(result.ExitCode, result.Output);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return "Windows could not start the Codex sign-in program. Check your Codex installation.";
        }
    }

    private static ProcessStartInfo CreateCommand(string? executable, string arguments)
    {
        var system = Environment.SystemDirectory;
        var start = Silent(executable ?? Path.Combine(system, "cmd.exe"));
        start.Arguments = executable is null ? $"/d /c codex {arguments}" : arguments;
        start.WorkingDirectory = executable is null ? system
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return start;
    }

    internal static async Task<string?> FindDesktopCli()
    {
        var start = Silent(Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe"));
        start.ArgumentList.Add("-NoProfile");
        start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command");
        start.ArgumentList.Add("[Console]::OutputEncoding = [Text.Encoding]::UTF8; "
            + "Get-AppxPackage -Name OpenAI.Codex | Select-Object -First 1 -ExpandProperty InstallLocation");
        start.StandardOutputEncoding = System.Text.Encoding.UTF8;
        try
        {
            var result = await Run(start);
            var root = result.StandardOutput.Trim();
            if (result.ExitCode == 0 && Path.IsPathFullyQualified(root))
            {
                var executable = Path.Combine(root, @"app\resources\codex.exe");
                if (File.Exists(executable)) return executable;
            }
        }
        catch (Win32Exception) { }
        return null;
    }

    private static string? FindOnPath(string file)
    {
        foreach (var entry in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
        {
            var folder = entry.Trim().Trim('"');
            if (!Path.IsPathFullyQualified(folder)) continue;
            var fullPath = Path.Combine(folder, file);
            if (File.Exists(fullPath)) return fullPath;
        }
        return null;
    }

    private static ProcessStartInfo Silent(string executable) => new(executable)
    {
        UseShellExecute = false,
        CreateNoWindow = true,
        RedirectStandardOutput = true,
        RedirectStandardError = true
    };

    private static async Task<CommandResult> Run(ProcessStartInfo start)
    {
        using var process = Process.Start(start) ?? throw new InvalidOperationException();
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return new(process.ExitCode, await stdout, await stderr);
    }

    internal static string DescribeFailure(int exitCode, string output)
    {
        if (output.Contains("address already in use", StringComparison.OrdinalIgnoreCase)
            || output.Contains("os error 10048", StringComparison.OrdinalIgnoreCase))
            return "Another sign-in is using the Codex login port. Finish it, then retry.";
        if (output.Contains("Unsupported argument", StringComparison.OrdinalIgnoreCase))
            return "This Codex launcher does not support sign-in. Install the Windows Codex CLI or Codex Desktop.";
        return $"Codex sign-in ended before completion (exit {exitCode}). Try again and finish the browser sign-in.";
    }

    private sealed record CommandResult(int ExitCode, string StandardOutput, string StandardError)
    {
        public string Output => StandardOutput + "\n" + StandardError;
    }
}
