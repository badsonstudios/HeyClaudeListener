using System.Runtime.InteropServices;

namespace HeyClaudeListener;

/// <summary>A system-wide hotkey via RegisterHotKey, delivered to a hidden message window on the UI thread.</summary>
internal sealed class GlobalHotkey : NativeWindow, IDisposable
{
    private const int WM_HOTKEY = 0x0312;
    private const int Id = 0x4843; // "HC"
    private bool _registered;

    public event Action? Pressed;

    public GlobalHotkey() => CreateHandle(new CreateParams());

    /// <summary>Registers (or clears, for empty text) the hotkey. Returns an error message or null.</summary>
    public string? Set(string text)
    {
        Clear();
        if (string.IsNullOrWhiteSpace(text)) return null;
        if (!HotkeyParser.TryParse(text, out uint mods, out uint vk, out string? error)) return error;
        if (!RegisterHotKey(Handle, Id, mods | MOD_NOREPEAT, vk))
            return $"{text} is already used by another app.";
        _registered = true;
        return null;
    }

    private void Clear()
    {
        if (_registered) UnregisterHotKey(Handle, Id);
        _registered = false;
    }

    protected override void WndProc(ref Message m)
    {
        if (m.Msg == WM_HOTKEY && (int)m.WParam == Id) Pressed?.Invoke();
        base.WndProc(ref m);
    }

    public void Dispose()
    {
        Clear();
        DestroyHandle();
    }

    private const uint MOD_NOREPEAT = 0x4000;
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hwnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hwnd, int id);
}

/// <summary>Parses "Ctrl+Alt+H" style text into RegisterHotKey modifiers and a virtual key.</summary>
public static class HotkeyParser
{
    public const uint Alt = 0x1, Ctrl = 0x2, Shift = 0x4, Win = 0x8;

    public static bool TryParse(string text, out uint mods, out uint vk, out string? error)
    {
        mods = 0; vk = 0; error = null;
        var parts = text.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length < 2) { error = "Use at least one modifier, like Ctrl+Alt+H."; return false; }

        foreach (var p in parts[..^1])
        {
            switch (p.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= Ctrl; break;
                case "alt": mods |= Alt; break;
                case "shift": mods |= Shift; break;
                case "win" or "windows": mods |= Win; break;
                default: error = $"Unknown modifier \"{p}\"."; return false;
            }
        }

        string key = parts[^1];
        if (key.Length == 1 && char.IsAsciiLetterOrDigit(key[0])) vk = char.ToUpperInvariant(key[0]);
        else if (Enum.TryParse<Keys>(key, ignoreCase: true, out var k) && k != Keys.None) vk = (uint)k;
        else { error = $"Unknown key \"{key}\"."; return false; }
        return true;
    }
}
