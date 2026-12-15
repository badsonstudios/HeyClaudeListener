using HeyClaudeListener.Launch;
using Serilog;

namespace HeyClaudeListener;

public enum ListenerState { Listening, Paused, Launching, InChat, NoMicrophone }

public enum WakeSource { WakeWord, TestButton, Network }

public enum WakeOutcome
{
    /// <summary>A voice chat was started.</summary>
    Started,
    /// <summary>Duet was brought up but the button couldn't be pressed; the user taps it.</summary>
    BroughtUp,
    /// <summary>A call was already running, so nothing was pressed.</summary>
    AlreadyInCall,
    /// <summary>Busy launching or already in a chat started by this app.</summary>
    Busy,
    Paused,
    Cooldown,
    Failed,
}

/// <summary>
/// The state machine: Listening → Launching → InChat → Listening, plus Paused and NoMicrophone.
/// Thread-safe; wake events can come from the audio thread, the network listener or the UI.
/// </summary>
public sealed class WakeController
{
    /// <summary>After a launch that didn't confirm a call (focus only), wait this long for one to show up.</summary>
    public static readonly TimeSpan NoCallGrace = TimeSpan.FromSeconds(45);

    private readonly object _gate = new();
    private readonly Func<IReadOnlyList<IDuetLauncher>> _launchers;
    private readonly ICallStateProbe _probe;
    private readonly Func<DateTime> _now;
    private readonly ILogger _log;

    private ListenerState _state = ListenerState.Listening;
    private bool _micOk = true;
    private DateTime _lastWake = DateTime.MinValue;
    private DateTime _inChatSince;
    private bool _sawCall;

    public TimeSpan Cooldown { get; set; } = TimeSpan.FromSeconds(2);
    public TimeSpan IdleTimeout { get; set; } = TimeSpan.FromMinutes(10);

    /// <summary>Raised (on whatever thread made the change) when the state changes.</summary>
    public event Action<ListenerState>? StateChanged;

    /// <summary>Raised when every launcher failed, so the UI can toast.</summary>
    public event Action<string>? LaunchFailed;

    public WakeController(Func<IReadOnlyList<IDuetLauncher>> launchers, ICallStateProbe probe, ILogger? log = null, Func<DateTime>? now = null)
    {
        _launchers = launchers;
        _probe = probe;
        _log = log ?? Serilog.Core.Logger.None;
        _now = now ?? (() => DateTime.UtcNow);
    }

    public ListenerState State { get { lock (_gate) return _state; } }

    /// <summary>Audio should be fed to the detector only in this state.</summary>
    public bool ShouldDetect => State == ListenerState.Listening;

    public async Task<WakeOutcome> WakeAsync(WakeSource source, string detail = "", CancellationToken ct = default)
    {
        lock (_gate)
        {
            var now = _now();
            if (_state == ListenerState.Paused && source != WakeSource.TestButton)
                return Log(WakeOutcome.Paused);
            if (_state is ListenerState.Launching or ListenerState.InChat)
                return Log(WakeOutcome.Busy);
            if (source == WakeSource.WakeWord && now - _lastWake < Cooldown)
                return Log(WakeOutcome.Cooldown);
            _lastWake = now;
            SetState(ListenerState.Launching);
        }

        _log.Information("Wake from {Source} {Detail}", source, detail);

        // Don't press anything if a call is already going.
        bool? active = SafeProbe();
        if (active == true)
        {
            EnterChat(sawCall: true);
            return Log(WakeOutcome.AlreadyInCall);
        }

        foreach (var launcher in _launchers())
        {
            ct.ThrowIfCancellationRequested();
            LaunchResult r;
            try { r = await launcher.TryLaunchAsync(ct).ConfigureAwait(false); }
            catch (Exception ex) { r = LaunchResult.Fail(ex.Message); }

            _log.Information("Launcher {Launcher}: {Success} call={Call} {Detail}", launcher.Name, r.Success, r.CallStarted, r.Detail);
            if (r.Success)
            {
                EnterChat(sawCall: r.CallStarted);
                return Log(r.CallStarted ? WakeOutcome.Started : WakeOutcome.BroughtUp);
            }
        }

        lock (_gate) SetState(_micOk ? ListenerState.Listening : ListenerState.NoMicrophone);
        LaunchFailed?.Invoke("Couldn't bring up Claude Duet. Is the Claude app running?");
        return Log(WakeOutcome.Failed);

        WakeOutcome Log(WakeOutcome o)
        {
            _log.Information("Wake {Source} -> {Outcome}", source, o);
            return o;
        }
    }

    /// <summary>Call every couple of seconds. Detects the end of a chat, and a call the user started themselves.</summary>
    public void Tick()
    {
        ListenerState state;
        lock (_gate) state = _state;
        if (state is not (ListenerState.InChat or ListenerState.Listening)) return;

        bool? active = SafeProbe();
        lock (_gate)
        {
            var now = _now();
            if (_state == ListenerState.Listening)
            {
                if (active == true)
                {
                    _log.Information("Call already running (started by hand); pausing detection");
                    _inChatSince = now;
                    _sawCall = true;
                    SetState(ListenerState.InChat);
                }
                return;
            }

            if (_state != ListenerState.InChat) return;
            if (active == true) { _sawCall = true; return; }

            string? why = null;
            if (active == false && _sawCall) why = "call ended";
            else if (active == false && now - _inChatSince > NoCallGrace) why = "no call started";
            else if (active is null && now - _inChatSince > IdleTimeout) why = "idle timeout";

            if (why is not null)
            {
                _log.Information("Leaving chat: {Why}", why);
                SetState(_micOk ? ListenerState.Listening : ListenerState.NoMicrophone);
            }
        }
    }

    public void Pause()
    {
        lock (_gate) SetState(ListenerState.Paused);
    }

    public void Resume()
    {
        lock (_gate)
        {
            if (_state is ListenerState.Paused or ListenerState.InChat)
                SetState(_micOk ? ListenerState.Listening : ListenerState.NoMicrophone);
        }
    }

    public void TogglePause()
    {
        lock (_gate)
        {
            if (_state == ListenerState.Paused) SetState(_micOk ? ListenerState.Listening : ListenerState.NoMicrophone);
            else SetState(ListenerState.Paused);
        }
    }

    public void SetMicAvailable(bool ok)
    {
        lock (_gate)
        {
            if (_micOk == ok) return;
            _micOk = ok;
            if (!ok && _state == ListenerState.Listening) SetState(ListenerState.NoMicrophone);
            else if (ok && _state == ListenerState.NoMicrophone) SetState(ListenerState.Listening);
        }
    }

    private void EnterChat(bool sawCall)
    {
        lock (_gate)
        {
            _inChatSince = _now();
            _sawCall = sawCall;
            SetState(ListenerState.InChat);
        }
    }

    private bool? SafeProbe()
    {
        try { return _probe.IsCallActive(); }
        catch (Exception ex) { _log.Debug(ex, "Call-state probe failed"); return null; }
    }

    // Caller holds _gate.
    private void SetState(ListenerState s)
    {
        if (_state == s) return;
        _log.Information("State {From} -> {To}", _state, s);
        _state = s;
        StateChanged?.Invoke(s);
    }
}
