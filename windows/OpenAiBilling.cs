using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIGauge;

internal sealed class OpenAiBilling : IDisposable
{
    internal const string Overview = "https://platform.openai.com/settings/organization/billing/overview";
    private static string ConnectedMarker => Path.Combine(PreferenceStore.DataDirectory, "openai-billing-connected");
    private BillingWindow? interactive;
    private BillingWindow? background;
    private long? lastStarted;
    private string? balance;
    public event Action? Changed;
    public string Title { get; private set; } = File.Exists(ConnectedMarker)
        ? "OpenAI API balance · Check billing…" : "OpenAI API balance · Connect…";

    public void Open(Icon icon)
    {
        if (interactive is { } current) { current.Activate(); return; }
        background?.CancelRead();
        var window = new BillingWindow(icon, background: false, Observe);
        interactive = window;
        lastStarted = Stopwatch.GetTimestamp();
        window.FormClosed += (_, _) => interactive = null;
        window.Shown += async (_, _) => await window.Read();
        window.Show();
    }

    public async Task RefreshOnMenuOpen(Icon icon)
    {
        if (!File.Exists(ConnectedMarker) || interactive is not null || background is not null
            || (lastStarted is { } last && Stopwatch.GetElapsedTime(last) < TimeSpan.FromSeconds(10))) return;

        lastStarted = Stopwatch.GetTimestamp();
        using var reader = new BillingWindow(icon, background: true, Observe);
        background = reader;
        if (balance is null) SetTitle("OpenAI API balance · Checking…");
        try
        {
            if (!await reader.Read() && interactive is null && File.Exists(ConnectedMarker))
                SetTitle(balance is null ? "OpenAI API balance · Unavailable" : $"OpenAI API balance · {balance} (last seen)");
        }
        finally { background = null; }
    }

    private void Observe(string? amount, bool signIn)
    {
        if (signIn)
        {
            balance = null;
            SetTitle("OpenAI API balance · Connect…");
        }
        else if (amount is not null)
        {
            balance = amount;
            SetTitle($"OpenAI API balance · {amount}");
        }
        try
        {
            if (signIn) File.Delete(ConnectedMarker);
            else if (amount is not null && !File.Exists(ConnectedMarker)) File.WriteAllBytes(ConnectedMarker, []);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private void SetTitle(string value)
    {
        if (Title == value) return;
        Title = value;
        Changed?.Invoke();
    }

    internal static bool IsOverview(Uri? url) => url is { Scheme: "https", Host: "platform.openai.com", Port: 443 }
        && url.AbsolutePath.TrimEnd('/') == "/settings/organization/billing/overview";

    internal static bool IsBalance(string? amount) => amount is { Length: > 0 and <= 32 } && Regex.IsMatch(amount,
        @"\A(?:[-−]?(?:US\$|USD|\$) *[-−]?[0-9]+(?:[., ][0-9]+)*|[-−]?[0-9]+(?:[., ][0-9]+)* *(?:US\$|USD|\$))\z",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    private static bool IsSignIn(Uri url) => url.Scheme == "https"
        && (url.Host is "auth.openai.com" or "auth0.openai.com" || (url.Host == "platform.openai.com"
            && (url.AbsolutePath == "/login" || url.AbsolutePath.StartsWith("/login/", StringComparison.Ordinal)
                || url.AbsolutePath.StartsWith("/auth/login", StringComparison.Ordinal))));

    public void Dispose()
    {
        background?.CancelRead();
        interactive?.Close();
    }

    private sealed class BillingWindow : Form
    {
        private readonly WebView2 web = new() { Dock = DockStyle.Fill };
        private readonly Label status = new() { Height = 24, Dock = DockStyle.Bottom, Text = "Opening billing overview…" };
        private readonly CancellationTokenSource lifetime = new();
        private readonly bool background;
        private readonly Action<string?, bool> observe;

        public BillingWindow(Icon icon, bool background, Action<string?, bool> observe)
        {
            this.background = background;
            this.observe = observe;
            Text = "OpenAI Platform Billing";
            Icon = icon;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new(900, 650);
            var reload = new Button { Text = "Open Billing Overview", Dock = DockStyle.Top, Height = 32 };
            reload.Click += (_, _) => web.CoreWebView2?.Navigate(Overview);
            Controls.Add(web);
            Controls.Add(reload);
            Controls.Add(status);
            FormClosed += (_, _) => CancelRead();
        }

        public void CancelRead() => lifetime.Cancel();

        public async Task<bool> Read()
        {
            var token = lifetime.Token;
            if (background) lifetime.CancelAfter(TimeSpan.FromSeconds(15));
            try
            {
                _ = Handle;
                var profile = Path.Combine(PreferenceStore.DataDirectory, "SignIn", "OpenAIPlatform");
                var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile);
                if (token.IsCancellationRequested) return false;
                await web.EnsureCoreWebView2Async(environment);
                if (token.IsCancellationRequested) return false;
                var core = web.CoreWebView2;
                core.Settings.AreHostObjectsAllowed = false;
                core.Settings.IsWebMessageEnabled = false;
                core.Settings.IsPasswordAutosaveEnabled = false;
                core.Settings.AreDevToolsEnabled = false;
                core.NavigationStarting += (_, args) =>
                {
                    if (!Uri.TryCreate(args.Uri, UriKind.Absolute, out var uri)) { args.Cancel = true; return; }
                    args.Cancel = uri.Scheme != "https" || (background && !IsOverview(uri));
                    if (IsSignIn(uri))
                    {
                        observe(null, true);
                        status.Text = "Sign in to OpenAI Platform and open Billing Overview.";
                    }
                    if (background && args.Cancel) CancelRead();
                };
                core.NewWindowRequested += (_, args) => args.Handled = background || !args.IsUserInitiated;
                core.Navigate(Overview);
                while (!token.IsCancellationRequested)
                {
                    if (IsOverview(web.Source))
                    {
                        var json = await core.ExecuteScriptAsync(BalanceScript);
                        if (token.IsCancellationRequested) return false;
                        var value = JsonSerializer.Deserialize<string?>(json);
                        if (IsBalance(value))
                        {
                            observe(value, false);
                            status.Text = $"API credit balance · {value}";
                            if (background) return true;
                        }
                    }
                    await Task.Delay(750, token);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or JsonException
                or WebView2RuntimeNotFoundException or UnauthorizedAccessException)
            {
                if (!token.IsCancellationRequested) status.Text = "The billing overview could not be read.";
            }
            return false;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed) { lifetime.Cancel(); lifetime.Dispose(); }
            base.Dispose(disposing);
        }
    }

    private const string BalanceScript = """
        (() => {
            if (location.origin !== 'https://platform.openai.com' ||
                location.pathname.replace(/\/$/, '') !== '/settings/organization/billing/overview') return null;
            const labels = new Set(['api credit balance', 'credit balance', 'số dư tín dụng api']);
            const amount = /^(?:[-−]?(?:US\$|USD|\$) *[-−]?[0-9]+(?:[., ][0-9]+)*|[-−]?[0-9]+(?:[., ][0-9]+)* *(?:US\$|USD|\$))$/i;
            const normalize = text => text.replace(/\s+/g, ' ').trim();
            const root = document.querySelector('main') ?? document.body;
            if (!root) return null;
            const walker = document.createTreeWalker(root, NodeFilter.SHOW_TEXT);
            while (walker.nextNode()) {
                const label = walker.currentNode;
                if (!labels.has(normalize(label.textContent).toLowerCase()) || !label.parentElement?.getClientRects().length) continue;
                let group = label.parentElement;
                for (let depth = 0; group && group !== root && depth < 5; depth++, group = group.parentElement) {
                    const matches = (group.innerText ?? '').split('\n').map(normalize).filter(text => amount.test(text));
                    if (matches.length > 1) break;
                    if (matches.length === 1) return matches[0];
                }
            }
            return null;
        })();
        """;
}
