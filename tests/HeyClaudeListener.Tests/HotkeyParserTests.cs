namespace HeyClaudeListener.Tests;

public class HotkeyParserTests
{
    [Fact]
    public void Parses_default()
    {
        Assert.True(HotkeyParser.TryParse("Ctrl+Alt+H", out var mods, out var vk, out _));
        Assert.Equal(HotkeyParser.Ctrl | HotkeyParser.Alt, mods);
        Assert.Equal((uint)'H', vk);
    }

    [Theory]
    [InlineData("ctrl + shift + f9", HotkeyParser.Ctrl | HotkeyParser.Shift, 0x78u)]
    [InlineData("Win+Alt+1", HotkeyParser.Win | HotkeyParser.Alt, (uint)'1')]
    public void Parses_variants(string text, uint mods, uint vk)
    {
        Assert.True(HotkeyParser.TryParse(text, out var m, out var v, out _));
        Assert.Equal(mods, m);
        Assert.Equal(vk, v);
    }

    [Theory]
    [InlineData("H")]
    [InlineData("Ctrl+Banana")]
    [InlineData("Hyper+H")]
    public void Rejects_bad(string text) => Assert.False(HotkeyParser.TryParse(text, out _, out _, out _));
}
