using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace AIGauge;

internal sealed class QuotaTrayIcon : IDisposable
{
    private readonly NotifyIcon tray;
    private Icon? icon;
    private string? caption;
    private int size;
    private Color color;

    public QuotaTrayIcon(QuotaMenu menu)
    {
        tray = new NotifyIcon { ContextMenuStrip = menu };
        tray.MouseClick += (_, e) =>
        {
            if (e.Button == MouseButtons.Left) menu.ShowAt(Cursor.Position);
        };
    }

    public void Show(BarTile tile)
    {
        var label = Caption(tile);
        var targetSize = Math.Max(16, SystemInformation.SmallIconSize.Width);
        var foreground = tile.Color ?? QuotaBar.Accent(tile.Provider);
        if (label != caption || targetSize != size || foreground != color)
        {
            var replacement = DrawIcon(label, foreground, targetSize);
            tray.Icon = replacement;
            icon?.Dispose();
            icon = replacement;
            caption = label;
            size = targetSize;
            color = foreground;
        }

        var name = tile.Name ?? tile.Provider.ToString();
        tray.Text = tile.Percent is null ? $"{name} · {tile.Value}"
            : $"{name} · {tile.Value} left · {tile.Window}";
        tray.Visible = true;
    }

    public void Hide() => tray.Visible = false;

    internal static string Caption(BarTile tile) => tile.Percent is null ? "–" : tile.Value.TrimEnd('%');

    internal static Icon DrawIcon(string label, Color foreground, int size)
    {
        using var bitmap = new Bitmap(size, size, PixelFormat.Format32bppArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        using (var path = new GraphicsPath())
        using (var family = new FontFamily("Segoe UI"))
        {
            graphics.Clear(Color.Transparent);
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            path.AddString(label, family, (int)FontStyle.Bold, size * 0.9f, PointF.Empty, StringFormat.GenericTypographic);

            var bounds = path.GetBounds();
            var scale = Math.Min(1, size * 0.85f / bounds.Width);
            using var placement = new Matrix(scale, 0, 0, 1,
                (size - bounds.Width * scale) / 2 - bounds.Left * scale, (size - bounds.Height) / 2 - bounds.Top);
            path.Transform(placement);

            using var outline = new Pen(Color.FromArgb(235, 21, 24, 29), size * 0.09f) { LineJoin = LineJoin.Round };
            using var fill = new SolidBrush(foreground);
            graphics.DrawPath(outline, path);
            graphics.FillPath(fill, path);
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var borrowed = Icon.FromHandle(handle);
            return (Icon)borrowed.Clone();
        }
        finally { DestroyIcon(handle); }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr icon);

    public void Dispose()
    {
        tray.Dispose();
        icon?.Dispose();
    }
}
