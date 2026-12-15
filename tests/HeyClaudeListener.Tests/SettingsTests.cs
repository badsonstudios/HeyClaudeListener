using HeyClaudeListener.Settings;

namespace HeyClaudeListener.Tests;

public sealed class SettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "hcl-tests-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        try { Directory.Delete(_dir, recursive: true); } catch { }
    }

    [Fact]
    public void First_load_creates_file_with_defaults_and_token()
    {
        var store = new SettingsStore(_dir);
        var s = store.Load();

        Assert.True(File.Exists(store.SettingsPath));
        Assert.Equal(["Activate Tron"], s.WakePhrases);
        Assert.Equal(32, s.NetworkTrigger.Token.Length);
        Assert.False(s.NetworkTrigger.Enabled);
        Assert.False(s.DebugSaveAudio);
    }

    [Fact]
    public void Token_is_stable_across_loads()
    {
        var store = new SettingsStore(_dir);
        string t1 = store.Load().NetworkTrigger.Token;
        string t2 = store.Load().NetworkTrigger.Token;
        Assert.Equal(t1, t2);
    }

    [Fact]
    public void Round_trips_changes()
    {
        var store = new SettingsStore(_dir);
        var s = store.Load();
        s.WakePhrases = ["Okay Computer", "Hey Claude"];
        s.Sensitivity = Sensitivity.High;
        s.Launcher = LauncherMode.FocusOnly;
        store.Save(s);

        var back = store.Load();
        Assert.Equal(["Okay Computer", "Hey Claude"], back.WakePhrases);
        Assert.Equal(Sensitivity.High, back.Sensitivity);
        Assert.Equal(LauncherMode.FocusOnly, back.Launcher);
        Assert.Contains("\"High\"", File.ReadAllText(store.SettingsPath)); // enums stored as text
    }

    [Fact]
    public void Partial_hand_edited_file_gets_filled_in()
    {
        Directory.CreateDirectory(_dir);
        var store = new SettingsStore(_dir);
        File.WriteAllText(store.SettingsPath, """
            {
              // hand edited
              "wakePhrases": ["  hey buddy  ", "", "HEY BUDDY"],
              "idleTimeoutMinutes": 0,
            }
            """);

        var s = store.Load();
        Assert.Null(store.LoadError);
        Assert.Equal(["hey buddy"], s.WakePhrases);
        Assert.Equal(1, s.IdleTimeoutMinutes);
        Assert.Equal(3, s.KwsSensitivity.Count);
        Assert.Equal(32, s.NetworkTrigger.Token.Length);
        Assert.Equal(s.NetworkTrigger.Token, store.Load().NetworkTrigger.Token);
    }

    [Fact]
    public void Broken_file_is_not_overwritten()
    {
        Directory.CreateDirectory(_dir);
        var store = new SettingsStore(_dir);
        File.WriteAllText(store.SettingsPath, "{ this is not json");

        var s = store.Load();
        Assert.NotNull(store.LoadError);
        Assert.Equal(["Activate Tron"], s.WakePhrases);
        Assert.Equal("{ this is not json", File.ReadAllText(store.SettingsPath));
    }
}
