using HeyClaudeListener.Settings;

namespace HeyClaudeListener.Launch;

/// <summary>Which strategies run, in order, for a launcher mode. Focus-only is always the last resort.</summary>
public static class LauncherChain
{
    public static IReadOnlyList<IDuetLauncher> Build(AppSettings s, Action<string> toast)
    {
        var desktop = new DesktopUiaLauncher();
        var focus = new FocusOnlyLauncher(toast);
        var click = new ClickPointLauncher(() => s.ClickPoint);

        return s.Launcher switch
        {
            LauncherMode.DesktopApp => [desktop, focus],
            LauncherMode.Browser => [new BrowserUiaLauncher(() => s.BrowserUrl, openIfMissing: true), focus],
            LauncherMode.ClickPoint => [click, focus],
            LauncherMode.FocusOnly => [focus],
            _ => s.ClickPoint is null
                ? [desktop, new BrowserUiaLauncher(() => s.BrowserUrl, openIfMissing: false), focus]
                : [desktop, new BrowserUiaLauncher(() => s.BrowserUrl, openIfMissing: false), click, focus],
        };
    }
}
