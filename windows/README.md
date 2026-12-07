# AIGauge for Windows

AIGauge shows **remaining quota** for Claude, Codex and Mistral as colored
numbers in the Windows system tray. Click an icon to see available windows,
reset times, **Refresh usage now** and **Settings**. If Windows places the icons in
the tray overflow, drag them out of the `^` menu to keep them visible.
[Windows taskbar settings](https://support.microsoft.com/en-us/windows/experience/personalization/customize-the-taskbar-in-windows)

Choose **Settings → Quota display → Floating bar** to show the bar above the
taskbar. Choose the providers in the tray and dropdown independently. The
default auto-check interval is one minute, and zero turns off periodic checks.

## Connect your accounts

| Provider | Setup |
| --- | --- |
| **Claude** | Choose **Sign in to Claude** in Settings. In the AIGauge window, finish signing in and choose **Use this account**. In Edge or Chrome, finish signing in and the browser companion reads your quota. **Accounts** adds independently signed-in Claude accounts in separate AIGauge browser profiles. |
| **Codex** | **Check ChatGPT sign-in** reads quota from the existing Codex login. When needed, AIGauge starts browser sign-in using the Windows CLI bundled with Codex Desktop or the Windows Codex CLI on `PATH`. Sign-in started by AIGauge uses the Codex login file. [Codex authentication](https://learn.chatgpt.com/docs/auth) |
| **Mistral** | Choose **Sign in to Mistral** and sign in to the dashboard in the selected browser. In the AIGauge window, choose **Use this account**. **API key** is an optional billing API connection for a verified key or `MISTRAL_API_KEY`. Both sources prefer the shared Vibe & Studio allowance. API-key mode also supports API-only accounts. |

### Use Edge or Chrome

1. In AIGauge Settings, set **Sign-in browser** to **Microsoft Edge**,
   **Google Chrome**, or **Default browser** when your default is Edge or Chrome.
2. If Settings shows **Companion needed**, use a provider sign-in button or
   **Set up companion**. Click **Copy folder path** and **Open Extensions**.
   In the browser's Extensions page, turn on **Developer mode**, choose **Load
   unpacked** and paste the folder shown by AIGauge.
   The app extracts it from the executable into your Windows user profile. If you
   installed the old unpacked companion, remove that browser entry before loading
   the new folder once. [Microsoft Edge setup](https://learn.microsoft.com/en-us/microsoft-edge/extensions/developer-guide/native-messaging)
3. AIGauge continues your requested sign-in after the companion connects.
   Finish signing in to the provider in the browser profile where the companion
   was installed. Settings displays the connected provider and remaining quota.
   Keep the browser running for automatic updates. Its companion toolbar button
   checks quota immediately, and **Reload** in Extensions applies companion updates.
   If Settings shows **Quota out of date**, click the companion toolbar button
   to check again. If quota still fails to arrive, reload the companion in Extensions.

External browser mode shares only the quota windows, reset times, Mistral budget,
and connection status with AIGauge. The companion uses browser authentication
for the provider requests. If Claude has multiple organizations, open Claude and
select the organization once per browsing session. **In AIGauge** uses its own
WebView2 login and works without the companion.

Claude shows the 5-hour window when available and falls back to a weekly
window. Codex shows the primary window, which may be weekly depending on the
account. The details menu shows the windows, reset times, available reset grants
for Claude and Codex, and the shared Mistral budget. For API billing, open
**OpenAI API balance** in the Codex section and sign in to the Platform billing
overview. AIGauge reads the visible balance from that WebView2 profile.

**Refresh usage now** re-reads the available allowances. A browser companion
handles a queued usage check on its next poll, or immediately from its toolbar
button. **Start 5-hour window** sends a small prompt for a Claude account signed
in inside AIGauge or for Codex when the live usage response reports a 5-hour
window. **Schedule** enables the same prompt at chosen local times. Missed times
coalesce to one catch-up, and uncertain sends are recorded to avoid repeats.

AIGauge uses a separate WebView2 profile for each website sign-in under
`%LOCALAPPDATA%\AIGauge\SignIn`. It saves the attached Claude and Mistral
sessions and any saved Mistral API key in `preferences.dat`, encrypted for the
current Windows user with DPAPI. Repeat sign-in from Settings if a session
expires. **Launch at sign-in** registers the current executable for this
Windows user.

## Build and run

With the .NET 8 SDK or newer and Windows Desktop 8 targeting pack installed,
run from the repo root:

```powershell
dotnet run --project windows/AIGauge.Windows.csproj -c Release
```

To build the x64 Windows app, quit any running copy of AIGauge and use the
Windows publish profile from the repo root:

```powershell
dotnet publish windows/AIGauge.Windows.csproj -c Release -p:PublishProfile=Windows-x64
```

This profile writes one file every time, `dist/AIGauge.exe`. Run it with the
**.NET 8 Desktop Runtime**. Sign-in inside AIGauge uses the **Microsoft Edge
WebView2 Runtime**.

Run the regression checks without signing in to any provider:

```powershell
dotnet run --project windows/tests/AIGauge.Windows.Tests.csproj -c Release
node windows/tests/browser-companion.test.cjs
```
