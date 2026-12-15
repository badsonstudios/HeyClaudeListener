namespace HeyClaudeListener.Launch;

/// <summary>Strategy 4: bring Duet to the front and ask the user to tap the button (the chime already played).</summary>
public sealed class FocusOnlyLauncher(Action<string> toast) : IDuetLauncher
{
    public string Name => "Focus only";

    public Task<LaunchResult> TryLaunchAsync(CancellationToken ct)
    {
        var hwnd = DuetUi.FindDesktopWindow();
        if (hwnd == IntPtr.Zero) hwnd = DuetUi.FindBrowserWindows().FirstOrDefault();
        if (hwnd == IntPtr.Zero) return Task.FromResult(LaunchResult.Fail("no Claude window open"));

        DuetUi.BringToFront(hwnd);
        toast("Tap the voice button to start talking.");
        return Task.FromResult(new LaunchResult(true, false, "brought Claude to the front"));
    }
}
