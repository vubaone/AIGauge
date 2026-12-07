namespace AIGauge;

internal static class Program
{
    internal const string InstanceName = @"Local\AIGauge.Windows";

    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && (args[0] == BrowserIntegration.ExtensionOrigin
            || args[0] == BrowserIntegration.ExtensionOrigin.TrimEnd('/')))
        {
            BrowserQuotaBridge.Run();
            return;
        }

        using var instance = new Mutex(true, InstanceName, out var firstInstance);
        if (!firstInstance) return;

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using var app = new GaugeApplication();
        Application.Run(app);
    }
}
