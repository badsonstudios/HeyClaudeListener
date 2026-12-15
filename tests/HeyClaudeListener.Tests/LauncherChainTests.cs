using HeyClaudeListener.Launch;
using HeyClaudeListener.Settings;

namespace HeyClaudeListener.Tests;

public class LauncherChainTests
{
    private static string[] Names(AppSettings s) => LauncherChain.Build(s, _ => { }).Select(l => l.Name).ToArray();

    [Fact]
    public void Auto_without_click_point() =>
        Assert.Equal(["Desktop app", "Browser", "Focus only"], Names(new AppSettings()));

    [Fact]
    public void Auto_with_click_point() =>
        Assert.Equal(["Desktop app", "Browser", "Click point", "Focus only"],
            Names(new AppSettings { ClickPoint = new ClickPoint { RelX = 0.5, RelY = 0.9 } }));

    [Theory]
    [InlineData(LauncherMode.DesktopApp, new[] { "Desktop app", "Focus only" })]
    [InlineData(LauncherMode.Browser, new[] { "Browser", "Focus only" })]
    [InlineData(LauncherMode.ClickPoint, new[] { "Click point", "Focus only" })]
    [InlineData(LauncherMode.FocusOnly, new[] { "Focus only" })]
    public void Single_modes_fall_back_to_focus(LauncherMode mode, string[] expected) =>
        Assert.Equal(expected, Names(new AppSettings { Launcher = mode }));
}
