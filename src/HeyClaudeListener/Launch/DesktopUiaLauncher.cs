namespace HeyClaudeListener.Launch;

/// <summary>Strategy 1: Claude desktop app. Bring it up, find "Talk with Claude", Invoke it.</summary>
public sealed class DesktopUiaLauncher : IDuetLauncher
{
    public string Name => "Desktop app";

    public async Task<LaunchResult> TryLaunchAsync(CancellationToken ct)
    {
        var hwnd = DuetUi.FindDesktopWindow();
        if (hwnd == IntPtr.Zero) return LaunchResult.Fail("Claude desktop app isn't running");

        DuetUi.BringToFront(hwnd);
        var root = DuetUi.FromHandle(hwnd);
        if (root is null) return LaunchResult.Fail("couldn't open the window in UI Automation");

        var button = await DuetUi.WaitForButton(root, DuetUi.TalkButton, TimeSpan.FromSeconds(2), ct).ConfigureAwait(false);
        if (button is null) return LaunchResult.Fail($"no \"{DuetUi.TalkButton}\" button (is Duet showing?)");

        if (DuetUi.Invoke(button) is { } err) return LaunchResult.Fail("Invoke failed: " + err);
        bool started = await LaunchVerify.WaitForCall(root, ct).ConfigureAwait(false);
        return new LaunchResult(true, started, started ? "voice chat started" : "pressed; call not confirmed yet");
    }
}

internal static class LaunchVerify
{
    /// <summary>After pressing, wait up to 4 s for "End conversation" to appear.</summary>
    public static async Task<bool> WaitForCall(FlaUI.Core.AutomationElements.AutomationElement root, CancellationToken ct) =>
        await DuetUi.WaitForButton(root, DuetUi.EndButton, TimeSpan.FromSeconds(4), ct).ConfigureAwait(false) is not null;
}
