namespace AIGauge;

internal sealed class ClaudeAccountsDialog : Form
{
    private readonly Icon icon;
    private readonly QuotaClient client;
    private readonly Preferences preferences;
    private readonly List<ClaudeAccount> accounts;
    private readonly ListBox list = new() { Width = 390, Height = 125 };
    private readonly TextBox name = new() { Width = 185, MaxLength = 28, AccessibleName = "Account name" };
    public IReadOnlyList<ClaudeAccount> Accounts => accounts.ToArray();

    public ClaudeAccountsDialog(Icon icon, QuotaClient client, Preferences preferences)
    {
        this.icon = icon;
        this.client = client;
        this.preferences = preferences;
        accounts = preferences.ClaudeAccounts.ToList();
        Text = "Claude accounts";
        Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimizeBox = MaximizeBox = false;
        list.SelectedIndexChanged += (_, _) => name.Text = Selected?.Name ?? "";

        var actions = Row(name, Button("Rename", Rename), Button("Color…", ColorAccount));
        var accountActions = Row(Button("Add account…", () => Connect(null)), Button("Reconnect…", () =>
        {
            if (Selected is { } account) Connect(account);
        }), Button("Remove", Remove), Button("Up", () => MoveAccount(-1)), Button("Down", () => MoveAccount(1)));
        var save = new Button { Text = "Save", AutoSize = true, DialogResult = DialogResult.OK };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        AcceptButton = save;
        CancelButton = cancel;

        var body = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false, Padding = new(12) };
        body.Controls.AddRange([list, actions, accountActions, Row(save, cancel)]);
        Controls.Add(body);
        Reload(0);
    }

    private ClaudeAccount? Selected => list.SelectedIndex >= 0 ? accounts[list.SelectedIndex] : null;

    private void Connect(ClaudeAccount? account)
    {
        var id = account?.Id ?? Guid.NewGuid();
        var settings = account?.UseSession(preferences) ?? preferences with { ClaudeOrganization = null, ClaudeSession = null };
        using var dialog = new ProviderSignInDialog(Provider.Claude, settings, client, icon, id);
        if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Connected is not { ClaudeOrganization: { } organization, ClaudeSession: { } session }) return;

        if (account is null)
        {
            accounts.Add(new(id, $"Claude {accounts.Count + 2}", organization, session));
            Reload(accounts.Count - 1);
        }
        else
        {
            var index = accounts.IndexOf(account);
            accounts[index] = account with { Organization = organization, Session = session };
            Reload(index);
        }
    }

    private void Rename()
    {
        if (Selected is not { } account || string.IsNullOrWhiteSpace(name.Text)) return;
        var index = list.SelectedIndex;
        accounts[index] = account with { Name = name.Text.Trim() };
        Reload(index);
    }

    private void ColorAccount()
    {
        if (Selected is not { } account) return;
        using var picker = new ColorDialog { Color = account.Accent is { } color ? Color.FromArgb(color) : QuotaBar.Accent(Provider.Claude) };
        if (picker.ShowDialog(this) == DialogResult.OK) accounts[list.SelectedIndex] = account with { Accent = picker.Color.ToArgb() };
    }

    private void Remove()
    {
        var index = list.SelectedIndex;
        if (index < 0) return;
        accounts.RemoveAt(index);
        Reload(index);
    }

    private void MoveAccount(int direction)
    {
        var index = list.SelectedIndex;
        if (index < 0 || index + direction < 0 || index + direction >= accounts.Count) return;
        (accounts[index], accounts[index + direction]) = (accounts[index + direction], accounts[index]);
        Reload(index + direction);
    }

    private void Reload(int selected)
    {
        list.Items.Clear();
        list.Items.AddRange(accounts.Select(account => account.Name).Cast<object>().ToArray());
        if (accounts.Count > 0) list.SelectedIndex = Math.Min(selected, accounts.Count - 1);
    }

    private static FlowLayoutPanel Row(params Control[] controls)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        row.Controls.AddRange(controls);
        return row;
    }

    private static Button Button(string title, Action action)
    {
        var button = new Button { Text = title, AutoSize = true };
        button.Click += (_, _) => action();
        return button;
    }
}
