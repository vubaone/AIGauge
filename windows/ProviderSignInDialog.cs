using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;

namespace AIGauge;

internal sealed class ProviderSignInDialog : Form
{
    private readonly Provider provider;
    private readonly QuotaClient client;
    private readonly Preferences preferences;
    private readonly Guid? profileId;
    private readonly WebView2 browser = new() { Dock = DockStyle.Fill };
    private readonly Label origin = new() { Dock = DockStyle.Fill, AutoEllipsis = true };
    private readonly Label status = new() { AutoSize = true, Text = "Opening sign-in…" };
    private readonly Button connect = new() { AutoSize = true, Enabled = false, Text = "Use this account" };
    private readonly CancellationTokenSource lifetime = new();

    public Preferences? Connected { get; private set; }
    public QuotaResult? VerifiedQuota { get; private set; }

    public ProviderSignInDialog(Provider provider, Preferences preferences, QuotaClient client, Icon icon, Guid? profileId = null)
    {
        this.provider = provider;
        this.preferences = preferences;
        this.client = client;
        this.profileId = profileId;
        Text = $"AIGauge · Sign in to {provider}";
        Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new(880, 630);
        MinimumSize = new(550, 430);
        MinimizeBox = false;

        var cancel = new Button { AutoSize = true, Text = "Cancel", DialogResult = DialogResult.Cancel };
        CancelButton = cancel;
        connect.Click += async (_, _) => await Connect();
        var buttons = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false };
        buttons.Controls.AddRange([connect, cancel]);

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new(8) };
        layout.RowStyles.Add(new(SizeType.Absolute, 24));
        layout.RowStyles.Add(new(SizeType.Percent, 100));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.RowStyles.Add(new(SizeType.AutoSize));
        layout.Controls.Add(origin, 0, 0);
        layout.Controls.Add(browser, 0, 1);
        layout.Controls.Add(status, 0, 2);
        layout.Controls.Add(buttons, 0, 3);
        Controls.Add(layout);
        FormClosed += (_, _) => lifetime.Cancel();
        Shown += async (_, _) => await OpenBrowser();
    }

    private string SignInPage => provider == Provider.Claude ? QuotaClient.ClaudeSignIn : QuotaClient.MistralDashboard;

    private async Task OpenBrowser()
    {
        var cancellation = lifetime.Token;
        try
        {
            var profile = Path.Combine(PreferenceStore.DataDirectory, "SignIn",
                profileId.HasValue ? $"{provider}-{profileId.Value:N}" : provider.ToString());
            var environment = await CoreWebView2Environment.CreateAsync(userDataFolder: profile);
            if (cancellation.IsCancellationRequested) return;
            await browser.EnsureCoreWebView2Async(environment);
            if (cancellation.IsCancellationRequested) return;

            var web = browser.CoreWebView2;
            web.Settings.AreHostObjectsAllowed = false;
            web.Settings.IsWebMessageEnabled = false;
            web.Settings.AreDevToolsEnabled = false;
            web.Settings.IsPasswordAutosaveEnabled = false;
            web.Settings.IsGeneralAutofillEnabled = false;
            web.NavigationStarting += (_, e) => e.Cancel = !IsHttps(e.Uri);
            web.SourceChanged += (_, _) =>
            {
                if (Uri.TryCreate(web.Source, UriKind.Absolute, out var source) && source.Scheme == Uri.UriSchemeHttps)
                    origin.Text = source.GetLeftPart(UriPartial.Authority);
            };
            web.NewWindowRequested += (_, e) =>
                e.Handled = !e.IsUserInitiated || !(IsHttps(e.Uri) || e.Uri == "about:blank");
            web.DownloadStarting += (_, e) => e.Cancel = true;
            web.Navigate(SignInPage);
            status.Text = "Sign in on the provider's page, then choose Use this account.";
            connect.Enabled = true;
        }
        catch (WebView2RuntimeNotFoundException)
        {
            if (!cancellation.IsCancellationRequested) status.Text = "Install the Microsoft Edge WebView2 Runtime to sign in.";
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            if (!cancellation.IsCancellationRequested) status.Text = "Windows could not open the sign-in browser. Close this window and try again.";
        }
    }

    private async Task Connect()
    {
        var cancellation = lifetime.Token;
        connect.Enabled = false;
        status.Text = "Checking your sign-in…";
        try
        {
            var url = provider == Provider.Claude ? QuotaClient.ClaudeOrigin : QuotaClient.MistralUsage;
            var cookies = await browser.CoreWebView2.CookieManager.GetCookiesAsync(url);
            if (cancellation.IsCancellationRequested) return;

            var values = cookies.OrderByDescending(c => c.Path.Length).ThenByDescending(c => c.Domain.Length)
                .Select(c => (c.Name, c.Value)).ToArray();
            var signedIn = provider == Provider.Claude
                ? BrowserSession.Claude(preferences, values)
                : BrowserSession.Mistral(preferences, values);
            if (signedIn is null)
            {
                status.Text = $"Finish signing in to {provider} before connecting.";
                return;
            }

            var result = await client.Fetch(provider, signedIn, cancellation);
            if (cancellation.IsCancellationRequested) return;
            if (!result.IsConnected)
            {
                status.Text = result.Detail;
                return;
            }

            Connected = signedIn;
            VerifiedQuota = result;
            DialogResult = DialogResult.OK;
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
        catch (Exception ex) when (ex is COMException or InvalidOperationException)
        {
            if (!cancellation.IsCancellationRequested) status.Text = "The sign-in browser is unavailable. Open it again and retry.";
        }
        finally
        {
            if (!cancellation.IsCancellationRequested) connect.Enabled = true;
        }
    }

    private static bool IsHttps(string url) => Uri.TryCreate(url, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps;

    protected override void Dispose(bool disposing)
    {
        if (disposing && !IsDisposed)
        {
            lifetime.Cancel();
            lifetime.Dispose();
        }
        base.Dispose(disposing);
    }
}
