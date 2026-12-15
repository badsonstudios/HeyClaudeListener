using System.Diagnostics;
using System.Runtime.InteropServices;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.UIA3;

namespace HeyClaudeListener.Launch;

/// <summary>
/// Finds Claude windows and Duet's buttons through UI Automation. Names come from the milestone 0 spike
/// (docs/SPIKE-RESULTS.md). AutomationIds are React-generated and change every run, so match on Name + ControlType.
/// Only buttons are read; conversation text is never touched.
/// </summary>
public static class DuetUi
{
    public const string TalkButton = "Talk with Claude";
    public const string EndButton = "End conversation";

    public static readonly string[] BrowserProcesses = ["firefox", "msedge", "chrome", "brave", "opera", "vivaldi"];

    private static readonly Lazy<UIA3Automation> LazyAutomation = new(() => new UIA3Automation());
    public static UIA3Automation Automation => LazyAutomation.Value;

    /// <summary>Top-level window of the Claude desktop app, or null.</summary>
    public static IntPtr FindDesktopWindow() =>
        Process.GetProcessesByName("claude")
               .Select(p => { using (p) return p.MainWindowHandle; })
               .FirstOrDefault(h => h != IntPtr.Zero);

    /// <summary>Browser windows whose active tab title mentions Claude.</summary>
    public static List<IntPtr> FindBrowserWindows()
    {
        var result = new List<IntPtr>();
        foreach (var name in BrowserProcesses)
        foreach (var p in Process.GetProcessesByName(name))
        {
            using (p)
            {
                // A browser can own several top-level windows; enumerate them all.
                foreach (var h in TopLevelWindows(p.Id))
                    if (WindowTitle(h).Contains("Claude", StringComparison.OrdinalIgnoreCase))
                        result.Add(h);
            }
        }
        return result;
    }

    public static AutomationElement? FromHandle(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return null;
        try { return Automation.FromHandle(hwnd); } catch { return null; }
    }

    /// <summary>First enabled Button with this exact name, or null.</summary>
    public static AutomationElement? FindButton(AutomationElement root, string name)
    {
        try
        {
            var cf = Automation.ConditionFactory;
            return root.FindFirstDescendant(cf.ByControlType(ControlType.Button).And(cf.ByName(name)));
        }
        catch { return null; }
    }

    /// <summary>Retries for a while: Chromium/Electron fill in their accessibility tree lazily.</summary>
    public static async Task<AutomationElement?> WaitForButton(AutomationElement root, string name, TimeSpan timeout, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (true)
        {
            var b = FindButton(root, name);
            if (b is not null) return b;
            if (sw.Elapsed >= timeout) return null;
            await Task.Delay(250, ct).ConfigureAwait(false);
        }
    }

    /// <summary>Invoke a button; returns an error message or null.</summary>
    public static string? Invoke(AutomationElement button)
    {
        try
        {
            if (!button.IsEnabled) return "button is disabled";
            if (button.Patterns.Invoke.TryGetPattern(out var invoke) && invoke is not null)
            {
                invoke.Invoke();
                return null;
            }
            return "button doesn't support Invoke";
        }
        catch (Exception ex) { return ex.Message; }
    }

    /// <summary>Call state in one window: true = End conversation showing, false = Talk with Claude showing, null = neither.</summary>
    public static bool? CallState(AutomationElement root)
    {
        if (FindButton(root, EndButton) is not null) return true;
        if (FindButton(root, TalkButton) is not null) return false;
        return null;
    }

    // ---- Window helpers -------------------------------------------------------------------

    public static void BringToFront(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        if (IsIconic(hwnd)) ShowWindow(hwnd, SW_RESTORE);
        // Windows only lets the foreground app hand over focus. Briefly share input state with the
        // foreground thread so SetForegroundWindow is allowed. (No synthetic keystrokes.)
        var fg = GetForegroundWindow();
        uint fgThread = fg == IntPtr.Zero ? 0 : GetWindowThreadProcessId(fg, out _);
        uint me = GetCurrentThreadId();
        bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
        try
        {
            BringWindowToTop(hwnd);
            SetForegroundWindow(hwnd);
        }
        finally
        {
            if (attached) AttachThreadInput(me, fgThread, false);
        }
    }

    public static bool GetWindowRect(IntPtr hwnd, out Rectangle rect)
    {
        rect = default;
        if (!GetWindowRectNative(hwnd, out var r)) return false;
        rect = Rectangle.FromLTRB(r.Left, r.Top, r.Right, r.Bottom);
        return true;
    }

    public static string WindowTitle(IntPtr hwnd)
    {
        int len = GetWindowTextLength(hwnd);
        if (len == 0) return "";
        var sb = new System.Text.StringBuilder(len + 1);
        GetWindowText(hwnd, sb, sb.Capacity);
        return sb.ToString();
    }

    public static List<IntPtr> TopLevelWindows(int processId)
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) =>
        {
            GetWindowThreadProcessId(h, out uint pid);
            if (pid == processId && IsWindowVisible(h)) list.Add(h);
            return true;
        }, IntPtr.Zero);
        return list;
    }

    /// <summary>Top-level window under a screen point and its process name.</summary>
    public static (IntPtr Hwnd, string Process) WindowAt(Point p)
    {
        var h = WindowFromPoint(new POINT { X = p.X, Y = p.Y });
        h = h == IntPtr.Zero ? h : GetAncestor(h, GA_ROOT);
        if (h == IntPtr.Zero) return (h, "");
        GetWindowThreadProcessId(h, out uint pid);
        try { using var proc = Process.GetProcessById((int)pid); return (h, proc.ProcessName); }
        catch { return (h, ""); }
    }

    private const int SW_RESTORE = 9;
    private const uint GA_ROOT = 2;

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern bool AttachThreadInput(uint idAttach, uint idAttachTo, bool attach);
    [DllImport("user32.dll")] private static extern bool BringWindowToTop(IntPtr hwnd);
    [DllImport("kernel32.dll")] private static extern uint GetCurrentThreadId();

    [StructLayout(LayoutKind.Sequential)] private struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] private struct POINT { public int X, Y; }
    private delegate bool EnumWindowsProc(IntPtr hwnd, IntPtr lParam);

    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(IntPtr hwnd, int cmd);
    [DllImport("user32.dll")] private static extern bool SetForegroundWindow(IntPtr hwnd);
    [DllImport("user32.dll", EntryPoint = "GetWindowRect")] private static extern bool GetWindowRectNative(IntPtr hwnd, out RECT rect);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr hwnd, System.Text.StringBuilder sb, int max);
    [DllImport("user32.dll")] private static extern int GetWindowTextLength(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc cb, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hwnd, out uint pid);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr hwnd);
    [DllImport("user32.dll")] private static extern IntPtr WindowFromPoint(POINT p);
    [DllImport("user32.dll")] private static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
}
