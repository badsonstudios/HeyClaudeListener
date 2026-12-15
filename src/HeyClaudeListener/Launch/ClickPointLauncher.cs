using System.Diagnostics;
using FlaUI.Core.Input;
using HeyClaudeListener.Settings;

namespace HeyClaudeListener.Launch;

/// <summary>
/// Strategy 3: click where the user taught the voice button to be, relative to the window. Survives a renamed button,
/// breaks if the layout moves. Uses a real mouse click.
/// </summary>
public sealed class ClickPointLauncher(Func<ClickPoint?> point) : IDuetLauncher
{
    public string Name => "Click point";

    public async Task<LaunchResult> TryLaunchAsync(CancellationToken ct)
    {
        if (point() is not { } cp) return LaunchResult.Fail("no click point taught");

        IntPtr hwnd = Process.GetProcessesByName(cp.ProcessName)
            .Select(p => { using (p) return p.MainWindowHandle; })
            .FirstOrDefault(h => h != IntPtr.Zero);
        if (hwnd == IntPtr.Zero) return LaunchResult.Fail($"{cp.ProcessName} isn't running");

        DuetUi.BringToFront(hwnd);
        await Task.Delay(300, ct).ConfigureAwait(false); // let it repaint after restore
        if (!DuetUi.GetWindowRect(hwnd, out var r) || r.Width < 50 || r.Height < 50)
            return LaunchResult.Fail("window has no usable size");

        var target = new Point(r.Left + (int)(cp.RelX * r.Width), r.Top + (int)(cp.RelY * r.Height));
        var saved = Mouse.Position;
        Mouse.Click(target);
        Mouse.Position = saved;

        var root = DuetUi.FromHandle(hwnd);
        bool started = root is not null && await LaunchVerify.WaitForCall(root, ct).ConfigureAwait(false);
        return new LaunchResult(true, started, $"clicked {target.X},{target.Y}");
    }

    /// <summary>Record the mouse position as a click point relative to the window under it.</summary>
    public static ClickPoint? Capture(out string message)
    {
        var pos = Cursor.Position;
        var (hwnd, proc) = DuetUi.WindowAt(pos);
        if (hwnd == IntPtr.Zero || !DuetUi.GetWindowRect(hwnd, out var r) || r.Width == 0 || r.Height == 0)
        {
            message = "No window under the mouse.";
            return null;
        }
        var cp = new ClickPoint
        {
            ProcessName = proc,
            RelX = Math.Round((double)(pos.X - r.Left) / r.Width, 4),
            RelY = Math.Round((double)(pos.Y - r.Top) / r.Height, 4),
        };
        message = $"Saved: {proc} at {cp.RelX:P0} across, {cp.RelY:P0} down.";
        return cp;
    }
}
