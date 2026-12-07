using System.Runtime.InteropServices;

namespace AIGauge;

internal sealed class QuotaMenu : ContextMenuStrip
{
    private readonly NativeWindow activationWindow = new();

    public QuotaMenu() => ShowImageMargin = false;

    public void ShowAt(Point screenPosition)
    {
        if (Visible) Close();
        if (activationWindow.Handle == IntPtr.Zero)
            activationWindow.CreateHandle(new CreateParams());

        // Match NotifyIcon's right-click path so WinForms sees the next loss of activation.
        SetForegroundWindow(activationWindow.Handle);
        Show(screenPosition, ToolStripDropDownDirection.AboveLeft);
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetForegroundWindow(IntPtr window);

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing) activationWindow.DestroyHandle();
    }
}
