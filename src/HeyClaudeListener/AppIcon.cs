using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;

namespace HeyClaudeListener;

/// <summary>Draws the tray icons at runtime (a coloured rounded square with a mic), so no .ico files are needed.</summary>
internal static class AppIcon
{
    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DestroyIcon(IntPtr handle);

    public static Icon For(ListenerState state) => state switch
    {
        ListenerState.Listening => Create(Color.FromArgb(22, 163, 74), slash: false),     // green
        ListenerState.Launching => Create(Color.FromArgb(217, 119, 6), slash: false),     // amber
        ListenerState.InChat => Create(Color.FromArgb(37, 99, 235), slash: false),        // blue
        ListenerState.Paused => Create(Color.FromArgb(107, 114, 128), slash: true),       // grey, crossed out
        _ => Create(Color.FromArgb(220, 38, 38), slash: true),                            // red: no microphone / error
    };

    private static Icon Create(Color background, bool slash)
    {
        using var bmp = new Bitmap(32, 32);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(Color.Transparent);
            using var fill = new SolidBrush(background);
            using var path = RoundedRect(new Rectangle(1, 1, 30, 30), 7);
            g.FillPath(fill, path);

            // Microphone: capsule, cradle, stem.
            using var white = new SolidBrush(Color.White);
            using var capsule = RoundedRect(new Rectangle(12, 5, 8, 14), 4);
            g.FillPath(white, capsule);
            using var pen = new Pen(Color.White, 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
            g.DrawArc(pen, 8, 9, 16, 14, 0, 180);
            g.DrawLine(pen, 16, 23, 16, 27);
            if (slash)
            {
                using var bar = new Pen(Color.White, 3f) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(bar, 6, 6, 26, 26);
            }
        }

        IntPtr handle = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    private static GraphicsPath RoundedRect(Rectangle r, int radius)
    {
        int d = radius * 2;
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }
}
