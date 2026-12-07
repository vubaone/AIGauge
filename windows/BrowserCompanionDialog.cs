namespace AIGauge;

internal sealed class BrowserCompanionDialog : Form
{
    public BrowserCompanionDialog(string browserName, Icon icon)
    {
        Text = $"Connect AIGauge to {browserName}";
        Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimizeBox = false;
        MaximizeBox = false;

        var path = new TextBox { Text = BrowserIntegration.ExtensionFolder, ReadOnly = true, Width = 440,
            AccessibleName = "AIGauge browser companion folder" };
        var copy = new Button { Text = "Copy folder path", AutoSize = true };
        copy.Click += (_, _) => { path.Focus(); path.SelectAll(); path.Copy(); };
        var open = new Button { Text = "Open Extensions", AutoSize = true, DialogResult = DialogResult.OK };
        var close = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        AcceptButton = open;
        CancelButton = close;

        var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        actions.Controls.AddRange([copy, open, close]);
        var body = new FlowLayoutPanel
        {
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.TopDown,
            WrapContents = false, Padding = new(12)
        };
        body.Controls.Add(new Label
        {
            AutoSize = true, MaximumSize = new(440, 0),
            Text = $"AIGauge is waiting for its companion in {browserName}. In Extensions, turn on Developer mode, then use Load unpacked and select this folder. If the companion is already listed, click Reload."
        });
        body.Controls.Add(path);
        body.Controls.Add(actions);
        Controls.Add(body);
    }
}
