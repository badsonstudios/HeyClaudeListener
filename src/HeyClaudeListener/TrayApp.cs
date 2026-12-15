using System.Diagnostics;
using HeyClaudeListener.Audio;
using HeyClaudeListener.Launch;
using HeyClaudeListener.Net;
using HeyClaudeListener.Settings;
using HeyClaudeListener.Wake;
using Serilog;

namespace HeyClaudeListener;

/// <summary>Lives in the tray: shows state, owns the menu, and wires audio → detector → controller → launchers.</summary>
internal sealed class TrayApp : ApplicationContext
{
    private const string AppName = "Hey Claude Listener";

    private readonly SettingsStore _store;
    private AppSettings _settings;
    private readonly WakeController _controller;
    private readonly NotifyIcon _tray;
    private readonly SynchronizationContext _ui;
    private readonly Dictionary<ListenerState, Icon> _icons = new();
    private readonly EventWaitHandle _showEvent;
    private readonly RegisteredWaitHandle _showWait;
    private readonly System.Windows.Forms.Timer _tick;
    private readonly AudioCapture _audio;
    private readonly GlobalHotkey _hotkey;

    private readonly ToolStripMenuItem _status = new() { Enabled = false };
    private readonly ToolStripMenuItem _pause = new();
    private readonly ToolStripMenuItem _engineMenu = new("Engine");
    private readonly ToolStripMenuItem _sensitivityMenu = new("Sensitivity");
    private readonly ToolStripMenuItem _micMenu = new("Microphone");
    private readonly ToolStripMenuItem _launcherMenu = new("Launcher");
    private readonly ToolStripMenuItem _startWithWindows = new("Start with Windows");
    private readonly ContextMenuStrip _menu;
    private ToolStripMenuItem _networkMenu = new("Network trigger");

    public TrayApp(SettingsStore store)
    {
        _store = store;
        _settings = store.Load();
        foreach (var s in Enum.GetValues<ListenerState>()) _icons[s] = AppIcon.For(s);

        var menu = _menu = new ContextMenuStrip();
        _ui =SynchronizationContext.Current ?? new WindowsFormsSynchronizationContext();

        _controller = new WakeController(BuildLaunchers, new ChatStateWatcher(), Log.Logger);
        ApplyControllerSettings();
        _controller.StateChanged += s => _ui.Post(_ => UpdateStatus(), null);
        _controller.LaunchFailed += msg => _ui.Post(_ => _tray?.ShowBalloonTip(6000, AppName,msg, ToolTipIcon.Warning), null);

        _pause.Click += (_, _) =>
        {
            if (_controller.State is ListenerState.Paused or ListenerState.InChat) _controller.Resume();
            else _controller.Pause();
        };
        _startWithWindows.Click += (_, _) => ToggleStartWithWindows();

        menu.Items.Add(_status);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_pause);
        menu.Items.Add("Test wake now", null, async (_, _) => await _controller.WakeAsync(WakeSource.TestButton, "tray"));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Wake word…", null, (_, _) => OpenWakeWordDialog());
        menu.Items.Add(_engineMenu);
        menu.Items.Add(_sensitivityMenu);
        menu.Items.Add(_micMenu);
        menu.Items.Add(_launcherMenu);
        menu.Items.Add(_networkMenu);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(_startWithWindows);
        menu.Items.Add("Open log folder", null, (_, _) => OpenPath(_store.LogFolder));
        menu.Items.Add("Edit settings file", null, (_, _) => OpenPath(_store.SettingsPath));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitThread());
        menu.Opening += (_, _) => RefreshMenus();

        _tray = new NotifyIcon
        {
            Icon = _icons[ListenerState.Listening],
            ContextMenuStrip = menu,
            Visible = true,
        };

        // A second copy of the app signals this event.
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, Program.ShowEventName);
        _showWait = ThreadPool.RegisterWaitForSingleObject(_showEvent,
            (_, _) => _ui.Post(_ => _tray.ShowBalloonTip(4000, AppName,"Already running. " + StatusText(), ToolTipIcon.Info), null),
            null, Timeout.Infinite, executeOnlyOnce: false);

        _audio = new AudioCapture(Log.Logger);
        _audio.AvailabilityChanged += ok => _controller.SetMicAvailable(ok);
        _audio.FrameReady += OnFrame;
        _audio.KeepRing = _settings.DebugSaveAudio;
        _audio.Start(_settings.MicrophoneId);
        RebuildDetector();

        _hotkey = new GlobalHotkey();
        _hotkey.Pressed += () =>
        {
            _controller.TogglePause();
            _tray.ShowBalloonTip(1500, AppName, StatusText(), ToolTipIcon.None);
        };
        if (_hotkey.Set(_settings.PauseHotkey) is { } hkError)
        {
            Log.Warning("Pause hotkey not set: {Error}", hkError);
            _tray.ShowBalloonTip(6000, AppName, $"Pause hotkey not set: {hkError}", ToolTipIcon.Warning);
        }

        ApplyNetworkTrigger(announce: false);

        _tick = new System.Windows.Forms.Timer { Interval = 2000 };
        _tick.Tick += (_, _) => OnTick();
        _tick.Start();

        UpdateStatus();
        if (_store.LoadError is not null)
            _tray.ShowBalloonTip(10000, AppName + ": settings file has an error",
                $"Running on defaults until it's fixed. {_store.LoadError}", ToolTipIcon.Warning);
    }

    private IReadOnlyList<IDuetLauncher> BuildLaunchers() =>
        LauncherChain.Build(_settings, msg => _ui.Post(_ => _tray.ShowBalloonTip(5000, AppName, msg, ToolTipIcon.Info), null));

    // ---- Network trigger (phase 2 hook) -----------------------------------------------------

    private NetworkTrigger? _net;

    private void ApplyNetworkTrigger(bool announce)
    {
        _net?.Dispose();
        _net = null;
        if (!_settings.NetworkTrigger.Enabled) return;

        var net = new NetworkTrigger(Log.Logger, () => _settings.NetworkTrigger.Token,
            ct => _controller.WakeAsync(WakeSource.Network, "network", ct), HealthInfo);
        try
        {
            net.Start(_settings.NetworkTrigger.Port);
            _net = net;
            if (announce)
                _tray.ShowBalloonTip(8000, AppName,
                    net.LocalOnly
                        ? $"Network trigger on, but only for this PC ({net.Prefix}). To allow the local network, run the setup commands as admin (Network trigger ▸ Show setup commands)."
                        : $"Network trigger listening on {net.Prefix}",
                    net.LocalOnly ? ToolTipIcon.Warning : ToolTipIcon.Info);
        }
        catch (Exception ex)
        {
            net.Dispose();
            Log.Error(ex, "Network trigger failed to start");
            _tray.ShowBalloonTip(8000, AppName, "Network trigger failed: " + ex.Message, ToolTipIcon.Error);
        }
    }

    private object HealthInfo() => new
    {
        app = AppName,
        version = typeof(TrayApp).Assembly.GetName().Version?.ToString(),
        state = _controller.State.ToString(),
        microphone = _audio.ActiveDeviceName,
        wakePhrases = _settings.WakePhrases,
        engine = EffectiveEngine().Engine.ToString(),
        sensitivity = _settings.Sensitivity.ToString(),
    };

    private ToolStripMenuItem BuildNetworkMenu()
    {
        var nt = _settings.NetworkTrigger;
        var menu = new ToolStripMenuItem("Network trigger");
        string where = _net is null ? "off" : _net.LocalOnly ? $"this PC only, port {nt.Port}" : $"local network, port {nt.Port}";
        menu.DropDownItems.Add(new ToolStripMenuItem($"Enabled ({where})", null, (_, _) =>
        {
            nt.Enabled = !nt.Enabled;
            SaveSettings();
            ApplyNetworkTrigger(announce: true);
        }) { Checked = nt.Enabled });
        menu.DropDownItems.Add("Copy wake token", null, (_, _) =>
        {
            Clipboard.SetText(nt.Token);
            _tray.ShowBalloonTip(3000, AppName, "Wake token copied. Send it as the X-Wake-Token header.", ToolTipIcon.Info);
        });
        menu.DropDownItems.Add("Show setup commands…", null, (_, _) =>
        {
            string cmds = NetworkTrigger.SetupCommands(nt.Port);
            Clipboard.SetText(cmds);
            MessageBox.Show(
                "To let other devices on your network (the phase 2 box) reach this PC, run these once in an admin terminal. " +
                "They're on your clipboard now.\n\n" + cmds +
                $"\n\nTest from this PC:\ncurl -X POST -d \"\" -H \"X-Wake-Token: <token>\" http://localhost:{nt.Port}/wake\ncurl http://localhost:{nt.Port}/health",
                "Network trigger setup", MessageBoxButtons.OK, MessageBoxIcon.Information);
        });
        return menu;
    }

    private int _tickCount;

    /// <summary>Every 2 s: watch the call state. While just listening, only every 6 s (UIA queries aren't free).</summary>
    private void OnTick()
    {
        var state = _controller.State;
        if (state == ListenerState.Listening && _tickCount++ % 3 != 0) return;
        if (state is not (ListenerState.Listening or ListenerState.InChat)) return;
        Task.Run(() =>
        {
            try { _controller.Tick(); }
            catch (Exception ex) { Log.Debug(ex, "Tick failed"); }
        });
    }

    private void TeachClickPoint()
    {
        var r = MessageBox.Show(
            "Open Claude Duet, then put the mouse pointer over the voice button and leave it there.\n\n" +
            "Click OK, then move the pointer onto the button. The spot is saved 5 seconds after you click OK.",
            "Teach click point", MessageBoxButtons.OKCancel, MessageBoxIcon.Information);
        if (r != DialogResult.OK) return;

        var timer = new System.Windows.Forms.Timer { Interval = 5000 };
        timer.Tick += (_, _) =>
        {
            timer.Stop();
            timer.Dispose();
            var cp = ClickPointLauncher.Capture(out string msg);
            if (cp is not null)
            {
                _settings.ClickPoint = cp;
                SaveSettings();
                Log.Information("Click point taught: {Proc} {X:F3},{Y:F3}", cp.ProcessName, cp.RelX, cp.RelY);
            }
            _tray.ShowBalloonTip(5000, "Teach click point", msg, cp is null ? ToolTipIcon.Warning : ToolTipIcon.Info);
        };
        timer.Start();
    }

    // ---- Wake-word detection -------------------------------------------------------------

    private readonly object _detectLock = new();
    private IWakeWordDetector? _detector;
    private Action<float[]>? _tap; // "Test phrase" in the wake word dialog
    private int _rebuildGeneration;

    private static string ModelsDir => Path.Combine(AppContext.BaseDirectory, "models");

    /// <summary>Audio worker thread. Frames are dropped unless we're listening (or a phrase test is running).</summary>
    private void OnFrame(float[] frame)
    {
        lock (_detectLock)
        {
            if (_tap is not null) { _tap(frame); return; }
            if (!_controller.ShouldDetect || _detector is null) return;
            try { _detector.Process(frame); }
            catch (Exception ex) { Log.Error(ex, "Detector failed on a frame"); }
        }
    }

    private void SetTap(Action<float[]>? tap)
    {
        lock (_detectLock) _tap = tap;
    }

    /// <summary>Which engine will actually run, after falling back for missing files.</summary>
    private (WakeEngine Engine, string? Note) EffectiveEngine()
    {
        var e = _settings.Engine;
        if (e == WakeEngine.TrainedModel)
            return (SherpaKwsDetector.ModelPresent(Path.Combine(ModelsDir, SherpaKwsDetector.ModelFolderName)) ? WakeEngine.KeywordSpotter : WakeEngine.WindowsSpeech,
                    "The trained-model engine isn't built yet (optional, phase 1 milestone 6); using the keyword spotter.");
        if (e == WakeEngine.KeywordSpotter && !SherpaKwsDetector.ModelPresent(Path.Combine(ModelsDir, SherpaKwsDetector.ModelFolderName)))
            return (WakeEngine.WindowsSpeech, "Keyword spotter model not found (run tools\\get-models.ps1); using Windows speech.");
        return (e, null);
    }

    /// <summary>Builds a detector for the given phrases with the current engine and sensitivity. Slow-ish (loads models).</summary>
    private IWakeWordDetector MakeDetector(IReadOnlyList<string> phrases)
    {
        var (engine, _) = EffectiveEngine();
        var settings = _settings;
        IWakeWordDetector d = engine == WakeEngine.KeywordSpotter
            ? new SherpaKwsDetector(Path.Combine(ModelsDir, SherpaKwsDetector.ModelFolderName), s => settings.KwsSensitivity[s], Log.Logger)
            : new SystemSpeechDetector(s => settings.SpeechConfidence[s], Log.Logger);
        try { d.Configure(phrases, settings.Sensitivity); }
        catch { d.Dispose(); throw; }
        return d;
    }

    /// <summary>Swap in a detector for the current settings, off the UI thread.</summary>
    private void RebuildDetector()
    {
        int gen = Interlocked.Increment(ref _rebuildGeneration);
        var (_, note) = EffectiveEngine();
        if (note is not null)
        {
            Log.Warning(note);
            _tray.ShowBalloonTip(6000, AppName,note, ToolTipIcon.Info);
        }
        var phrases = _settings.WakePhrases.ToList();

        Task.Run(() =>
        {
            IWakeWordDetector? fresh = null;
            try
            {
                fresh = MakeDetector(phrases);
                fresh.Detected += OnDetected;
            }
            catch (Exception ex)
            {
                Log.Error(ex, "Couldn't start the wake-word engine");
                _ui.Post(_ => _tray.ShowBalloonTip(8000, AppName + ": wake word engine failed", ex.Message, ToolTipIcon.Error), null);
            }

            IWakeWordDetector? old;
            lock (_detectLock)
            {
                if (gen != Volatile.Read(ref _rebuildGeneration)) { fresh?.Dispose(); return; } // a newer rebuild won
                old = _detector;
                _detector = fresh;
            }
            old?.Dispose();
            _ui.Post(_ => UpdateStatus(), null);
        });
    }

    /// <summary>Audio thread: a wake phrase was heard.</summary>
    private void OnDetected(WakeDetection d)
    {
        Log.Information("Heard {Phrase} ({Engine}, score {Score:F2})", d.Phrase, d.Engine, d.Score);
        if (_controller.State != ListenerState.Listening) return;

        if (_settings.Chime) Chime.Play();
        if (_settings.DebugSaveAudio) SaveDebugAudio(d);
        // Off the audio thread: launchers do UI Automation calls that can take a second.
        _ = Task.Run(() => _controller.WakeAsync(WakeSource.WakeWord, $"\"{d.Phrase}\" score {d.Score:F2}"));
    }

    private void SaveDebugAudio(WakeDetection d)
    {
        try
        {
            Directory.CreateDirectory(_store.DebugFolder);
            string file = Path.Combine(_store.DebugFolder, $"wake-{DateTime.Now:yyyyMMdd-HHmmss}.wav");
            File.WriteAllBytes(file, WavFile.Encode(_audio.SnapshotLastSeconds(), AudioCapture.SampleRate));
            Log.Information("Debug audio saved to {File}", file);
        }
        catch (Exception ex)
        {
            Log.Warning("Couldn't save debug audio: {Error}", ex.Message);
        }
    }

    private void ApplyControllerSettings()
    {
        _controller.Cooldown = TimeSpan.FromSeconds(_settings.CooldownSeconds);
        _controller.IdleTimeout = TimeSpan.FromMinutes(_settings.IdleTimeoutMinutes);
    }

    private void SaveSettings()
    {
        try { _store.Save(_settings); }
        catch (Exception ex) { Log.Error(ex, "Couldn't save settings"); }
        ApplyControllerSettings();
    }

    private string StatusText() => (_settings.DebugSaveAudio ? "⚠ DEBUG AUDIO SAVING ON · " : "") + _controller.State switch
    {
        ListenerState.Listening => $"Listening for \"{string.Join("\" / \"", _settings.WakePhrases)}\"",
        ListenerState.Paused => "Paused",
        ListenerState.Launching => "Starting a voice chat…",
        ListenerState.InChat => "In chat (listening paused)",
        ListenerState.NoMicrophone => "No microphone",
        _ => _controller.State.ToString(),
    };

    private void UpdateStatus()
    {
        var state = _controller.State;
        _tray.Icon = _icons[state];
        string text = AppName + ": " + StatusText();
        _tray.Text = text.Length > 127 ? text[..127] : text;
        _status.Text = StatusText();
        string hk = string.IsNullOrWhiteSpace(_settings.PauseHotkey) ? "" : $"\t{_settings.PauseHotkey}";
        _pause.Text = (state is ListenerState.Paused or ListenerState.InChat ? "Resume listening" : "Pause listening") + hk;
    }

    private void RefreshMenus()
    {
        UpdateStatus();
        _startWithWindows.Checked = StartupRegistration.IsEnabled;

        FillRadio(_engineMenu, [
            ("Keyword spotter", WakeEngine.KeywordSpotter),
            ("Windows speech", WakeEngine.WindowsSpeech),
            ("Trained model", WakeEngine.TrainedModel)],
            _settings.Engine, v => { _settings.Engine = v; SaveSettings(); RebuildDetector(); });

        FillRadio(_sensitivityMenu, [("Low", Sensitivity.Low), ("Medium", Sensitivity.Medium), ("High", Sensitivity.High)],
            _settings.Sensitivity, v => { _settings.Sensitivity = v; SaveSettings(); RebuildDetector(); });

        FillRadio(_launcherMenu, [
            ("Auto", LauncherMode.Auto),
            ("Desktop app", LauncherMode.DesktopApp),
            ("Browser", LauncherMode.Browser),
            ("Click point", LauncherMode.ClickPoint),
            ("Focus only", LauncherMode.FocusOnly)],
            _settings.Launcher, v => { _settings.Launcher = v; SaveSettings(); });
        _launcherMenu.DropDownItems.Add(new ToolStripSeparator());
        _launcherMenu.DropDownItems.Add(new ToolStripMenuItem(
            _settings.ClickPoint is null ? "Teach click point…" : "Teach click point again…", null, (_, _) => TeachClickPoint()));

        int netIndex = _menu.Items.IndexOf(_networkMenu);
        _menu.Items.Remove(_networkMenu);
        _networkMenu.Dispose();
        _networkMenu = BuildNetworkMenu();
        _menu.Items.Insert(netIndex, _networkMenu);

        _micMenu.DropDownItems.Clear();
        _micMenu.DropDownItems.Add(new ToolStripMenuItem("Windows default (communications)", null, (_, _) => SetMic(null))
            { Checked = _settings.MicrophoneId is null });
        try
        {
            var mics = AudioCapture.ListMicrophones();
            if (mics.Count > 0) _micMenu.DropDownItems.Add(new ToolStripSeparator());
            foreach (var m in mics)
            {
                var id = m.Id;
                _micMenu.DropDownItems.Add(new ToolStripMenuItem(m.Name, null, (_, _) => SetMic(id)) { Checked = id == _settings.MicrophoneId });
            }
        }
        catch (Exception ex)
        {
            Log.Warning("Couldn't list microphones: {Error}", ex.Message);
        }
    }

    private void SetMic(string? id)
    {
        _settings.MicrophoneId = id;
        SaveSettings();
        _audio.Start(id);
    }

    private static void FillRadio<T>(ToolStripMenuItem parent, (string Label, T Value)[] items, T current, Action<T> set)
        where T : struct, Enum
    {
        parent.DropDownItems.Clear();
        foreach (var (label, value) in items)
        {
            var v = value;
            parent.DropDownItems.Add(new ToolStripMenuItem(label, null, (_, _) => set(v)) { Checked = v.Equals(current) });
        }
    }

    private WakeWordForm? _wakeForm;

    private void OpenWakeWordDialog()
    {
        if (_wakeForm is { IsDisposed: false }) { _wakeForm.Activate(); return; }
        var (engine, _) = EffectiveEngine();
        string engineName = engine == WakeEngine.KeywordSpotter ? "Keyword spotter" : "Windows speech";
        using var form = new WakeWordForm(_settings.WakePhrases, engineName, MakeDetector, SetTap) { Icon = _icons[ListenerState.Listening] };
        _wakeForm = form;
        try
        {
            if (form.ShowDialog() != DialogResult.OK) return;
            _settings.WakePhrases = form.Result.ToList();
            SaveSettings();
            Log.Information("Wake phrase(s) set to {Phrases}", _settings.WakePhrases);
            RebuildDetector();
            UpdateStatus();
        }
        finally
        {
            SetTap(null);
            _wakeForm = null;
        }
    }

    private void ToggleStartWithWindows()
    {
        try { StartupRegistration.Set(!StartupRegistration.IsEnabled); }
        catch (Exception ex)
        {
            MessageBox.Show($"Couldn't change the startup setting.\n\n{ex.Message}", AppName,MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }
    }

    private static void OpenPath(string path)
    {
        try { Process.Start(new ProcessStartInfo(path) { UseShellExecute = true }); }
        catch { Process.Start("notepad.exe", $"\"{path}\""); }
    }

    protected override void ExitThreadCore()
    {
        _tick.Stop();
        _net?.Dispose();
        _hotkey.Dispose();
        _audio.Dispose();
        lock (_detectLock) { _detector?.Dispose(); _detector = null; _tap = null; }
        _showWait.Unregister(null);
        _showEvent.Dispose();
        _tray.Visible = false;
        _tray.Dispose();
        foreach (var i in _icons.Values) i.Dispose();
        base.ExitThreadCore();
    }
}
