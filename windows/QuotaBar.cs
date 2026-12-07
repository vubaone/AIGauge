namespace AIGauge;

internal sealed class QuotaBar : Form
{
    private static readonly Color Background = Color.FromArgb(24, 27, 33);
    private static readonly Color Secondary = Color.FromArgb(169, 177, 189);
    private static readonly Color Track = Color.FromArgb(57, 64, 75);
    private readonly Font titleFont = new("Segoe UI", 8.5f, FontStyle.Bold);
    private readonly Font valueFont = new("Segoe UI", 10f, FontStyle.Bold);
    private IReadOnlyList<BarTile> tiles = [];

    public QuotaBar()
    {
        Text = "AIGauge";
        FormBorderStyle = FormBorderStyle.None;
        StartPosition = FormStartPosition.Manual;
        ShowInTaskbar = false;
        TopMost = true;
        BackColor = Background;
        Cursor = Cursors.Hand;
        DoubleBuffered = true;
        AccessibleRole = AccessibleRole.StatusBar;
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            const int toolWindow = 0x00000080;
            const int noActivate = 0x08000000;
            var parameters = base.CreateParams;
            parameters.ExStyle |= toolWindow | noActivate;
            return parameters;
        }
    }

    public void SetTiles(IReadOnlyList<BarTile> updated)
    {
        tiles = updated;
        AccessibleName = "AIGauge quota remaining. " + string.Join(", ", tiles.Select(tile => $"{tile.Name ?? tile.Provider.ToString()}: {tile.Value}"));
        PositionBar();
        Invalidate();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        PositionBar();
    }

    protected override void OnDpiChanged(DpiChangedEventArgs e)
    {
        base.OnDpiChanged(e);
        PositionBar();
    }

    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        const int settingsChanged = 0x001A;
        const int displayChanged = 0x007E;
        if (m.Msg is settingsChanged or displayChanged) PositionBar();
    }

    private void PositionBar()
    {
        if (Screen.PrimaryScreen is not { } display) return;

        var area = display.WorkingArea;
        var width = Px(Math.Max(1, tiles.Count) * 108 + 12);
        var height = Px(53);
        SetBounds(Math.Max(area.Left, area.Right - width - Px(12)),
            Math.Max(area.Top, area.Bottom - height - Px(12)), width, height);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        var graphics = e.Graphics;
        using var border = new Pen(Track);
        graphics.DrawRectangle(border, 0, 0, Width - 1, Height - 1);

        for (int index = 0; index < tiles.Count; index++)
        {
            var tile = tiles[index];
            var left = Px(14 + index * 108);
            var width = Px(92);
            var accent = tile.Color ?? Accent(tile.Provider);
            TextRenderer.DrawText(graphics, tile.Name ?? tile.Provider.ToString(), titleFont,
                new Rectangle(left, Px(7), width, Px(16)), accent, TextFormatFlags.NoPadding | TextFormatFlags.EndEllipsis);
            TextRenderer.DrawText(graphics, tile.Value, valueFont, new Point(left, Px(23)),
                tile.Percent.HasValue ? Color.White : Secondary, TextFormatFlags.NoPadding);
            TextRenderer.DrawText(graphics, tile.Window, titleFont, new Rectangle(left, Px(24), width, Px(16)),
                Secondary, TextFormatFlags.Right | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);

            var track = new Rectangle(left, Px(43), width, Px(3));
            using var trackBrush = new SolidBrush(Track);
            graphics.FillRectangle(trackBrush, track);
            if (tile.Percent is > 0)
            {
                var fill = Math.Max(1, (int)Math.Round(width * tile.Percent.Value / 100));
                using var fillBrush = new SolidBrush(accent);
                graphics.FillRectangle(fillBrush, new Rectangle(left, track.Top, fill, track.Height));
            }
        }
    }

    internal static Color Accent(Provider provider) => provider switch
    {
        Provider.Claude => Color.FromArgb(249, 164, 128),
        Provider.Codex => Color.FromArgb(137, 217, 185),
        _ => Color.FromArgb(249, 206, 105)
    };

    private int Px(int dip) => (int)Math.Round(dip * DeviceDpi / 96.0);

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            titleFont.Dispose();
            valueFont.Dispose();
        }
        base.Dispose(disposing);
    }
}

internal sealed record BarTile(Provider Provider, string Value, string Window, double? Percent,
    string? Name = null, Color? Color = null);
