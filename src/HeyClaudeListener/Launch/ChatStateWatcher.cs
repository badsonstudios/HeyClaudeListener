namespace HeyClaudeListener.Launch;

/// <summary>
/// Tells the controller whether a Duet voice chat is running, by looking for the "End conversation" button
/// in the Claude desktop app, then any Claude browser tab.
/// </summary>
public sealed class ChatStateWatcher : ICallStateProbe
{
    public bool? IsCallActive()
    {
        bool sawDuet = false;

        if (DuetUi.FromHandle(DuetUi.FindDesktopWindow()) is { } desktop)
        {
            var s = DuetUi.CallState(desktop);
            if (s == true) return true;
            sawDuet |= s == false;
        }

        foreach (var h in DuetUi.FindBrowserWindows())
        {
            if (DuetUi.FromHandle(h) is not { } root) continue;
            var s = DuetUi.CallState(root);
            if (s == true) return true;
            sawDuet |= s == false;
        }

        // false only when we can actually see Duet idle; otherwise we can't tell.
        return sawDuet ? false : null;
    }
}
