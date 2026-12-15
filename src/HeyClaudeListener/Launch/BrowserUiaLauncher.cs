using System.Diagnostics;

namespace HeyClaudeListener.Launch;

/// <summary>
/// Strategy 2: Duet in a browser tab (claude.ai/messages). Uses a browser window whose active tab title mentions
/// Claude; if there isn't one, opens the URL in the default browser and waits for it.
/// Not tested in the spike (the user uses the desktop app); same button names assumed.
/// </summary>
public sealed class BrowserUiaLauncher(Func<string> url, bool openIfMissing) : IDuetLauncher
{
    public string Name => "Browser";

    public async Task<LaunchResult> TryLaunchAsync(CancellationToken ct)
    {
        var windows = DuetUi.FindBrowserWindows();
        if (windows.Count == 0)
        {
            // In Auto mode, don't pop a browser open when the desktop app is there (it just wasn't on Duet).
            if (!openIfMissing && DuetUi.FindDesktopWindow() != IntPtr.Zero)
                return LaunchResult.Fail("no Claude browser tab (desktop app is running, so not opening one)");

            try { Process.Start(new ProcessStartInfo(url()) { UseShellExecute = true }); }
            catch (Exception ex) { return LaunchResult.Fail("couldn't open the browser: " + ex.Message); }

            var sw = Stopwatch.StartNew();
            while (windows.Count == 0 && sw.Elapsed < TimeSpan.FromSeconds(15))
            {
                await Task.Delay(500, ct).ConfigureAwait(false);
                windows = DuetUi.FindBrowserWindows();
            }
            if (windows.Count == 0) return LaunchResult.Fail("browser didn't show a Claude tab within 15 s");
        }

        foreach (var hwnd in windows)
        {
            DuetUi.BringToFront(hwnd);
            var root = DuetUi.FromHandle(hwnd);
            if (root is null) continue;
            var button = await DuetUi.WaitForButton(root, DuetUi.TalkButton, TimeSpan.FromSeconds(6), ct).ConfigureAwait(false);
            if (button is null) continue;
            if (DuetUi.Invoke(button) is { } err) return LaunchResult.Fail("Invoke failed: " + err);
            bool started = await LaunchVerify.WaitForCall(root, ct).ConfigureAwait(false);
            return new LaunchResult(true, started, $"browser \"{DuetUi.WindowTitle(hwnd)}\"");
        }
        return LaunchResult.Fail($"no \"{DuetUi.TalkButton}\" button in any Claude browser tab");
    }
}
