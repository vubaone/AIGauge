namespace AIGauge;

internal sealed class ScheduleDialog : Form
{
    private readonly IReadOnlyDictionary<string, WindowSchedule> current;
    private readonly Dictionary<string, TextBox> entries = [];
    private readonly Label status = new() { AutoSize = true };
    public IReadOnlyDictionary<string, WindowSchedule> Schedules { get; private set; }

    public ScheduleDialog(Icon icon, IEnumerable<(string Key, string Name)> targets, IReadOnlyDictionary<string, WindowSchedule> current)
    {
        this.current = current;
        Schedules = current;
        Text = "Schedule 5-hour window refreshes";
        Icon = icon;
        StartPosition = FormStartPosition.CenterParent;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        AutoScaleMode = AutoScaleMode.Dpi;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        MinimizeBox = MaximizeBox = false;

        var layout = new TableLayoutPanel { ColumnCount = 2, AutoSize = true, Padding = new(12) };
        var help = new Label { AutoSize = true, MaximumSize = new(430, 0),
            Text = "Scheduled refreshes send a small prompt and spend tokens. Enter local times such as 06:00, 10:00. Leave a row blank to turn it off." };
        layout.Controls.Add(help, 0, 0);
        layout.SetColumnSpan(help, 2);
        var row = 1;
        foreach (var (key, name) in targets)
        {
            var input = new TextBox { Width = 250, MaxLength = 150, AccessibleName = name,
                Text = current.GetValueOrDefault(key)?.Times ?? "" };
            entries.Add(key, input);
            layout.Controls.Add(new Label { AutoSize = true, Text = name }, 0, row);
            layout.Controls.Add(input, 1, row++);
        }
        layout.Controls.Add(status, 0, row++);
        layout.SetColumnSpan(status, 2);
        var save = new Button { Text = "Save", AutoSize = true, Enabled = entries.Count > 0 };
        var cancel = new Button { Text = "Cancel", AutoSize = true, DialogResult = DialogResult.Cancel };
        save.Click += (_, _) => Save();
        AcceptButton = save;
        CancelButton = cancel;
        var actions = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false };
        actions.Controls.AddRange([save, cancel]);
        layout.Controls.Add(actions, 0, row);
        layout.SetColumnSpan(actions, 2);
        Controls.Add(layout);
    }

    private void Save()
    {
        var schedules = new Dictionary<string, WindowSchedule>(current);
        var now = DateTimeOffset.Now;
        foreach (var (key, entry) in entries)
        {
            if (string.IsNullOrWhiteSpace(entry.Text)) { schedules.Remove(key); continue; }
            if (!WindowSchedule.TryNormalize(entry.Text, out var normalized))
            {
                status.Text = "Enter valid 24-hour times, separated by commas.";
                entry.Focus();
                return;
            }
            if (schedules.GetValueOrDefault(key)?.Times != normalized)
                schedules[key] = new(normalized, WindowSchedule.MostRecent(normalized, now, TimeZoneInfo.Local) ?? now);
        }
        Schedules = schedules;
        DialogResult = DialogResult.OK;
    }
}
