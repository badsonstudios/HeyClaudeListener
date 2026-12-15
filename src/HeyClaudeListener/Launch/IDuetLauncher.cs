namespace HeyClaudeListener.Launch;

/// <summary>Result of one launcher strategy.</summary>
/// <param name="Success">The strategy did its job (pressed the button, or at least brought Duet up).</param>
/// <param name="CallStarted">True when a voice chat was actually started; false for "brought it up, the user taps".</param>
/// <param name="Detail">Short text for the log.</param>
public sealed record LaunchResult(bool Success, bool CallStarted, string Detail)
{
    public static LaunchResult Fail(string detail) => new(false, false, detail);
}

/// <summary>One way of starting a Duet voice chat (desktop UIA, browser UIA, click point, focus only).</summary>
public interface IDuetLauncher
{
    string Name { get; }
    Task<LaunchResult> TryLaunchAsync(CancellationToken ct);
}

/// <summary>Reports whether a Duet voice chat is running right now.</summary>
public interface ICallStateProbe
{
    /// <summary>true = in a call, false = Duet visible and not in a call, null = can't tell (Claude not running, etc.).</summary>
    bool? IsCallActive();
}
