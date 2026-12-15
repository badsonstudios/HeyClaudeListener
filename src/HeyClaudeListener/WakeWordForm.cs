using HeyClaudeListener.Wake;

namespace HeyClaudeListener;

/// <summary>Type the wake phrase(s), test them on the live mic for 10 s, save. Works right after Save, no training.</summary>
internal sealed class WakeWordForm : Form
{
    private readonly TextBox _phrases;
    private readonly Label _message;
    private readonly Button _test;
    private readonly Button _save;
    private readonly Func<IReadOnlyList<string>, IWakeWordDetector> _makeDetector;
    private readonly Action<Action<float[]>?> _setTap;
    private IWakeWordDetector? _testDetector;
    private System.Windows.Forms.Timer? _testTimer;
    private DateTime _testStart;

    public IReadOnlyList<string> Result { get; private set; } = [];

    private const string Tick = "✓"; // ✓

    public WakeWordForm(IReadOnlyList<string> current, string engineName,
        Func<IReadOnlyList<string>, IWakeWordDetector> makeDetector, Action<Action<float[]>?> setTap)
    {
        _makeDetector = makeDetector;
        _setTap = setTap;

        Text = "Wake word";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        StartPosition = FormStartPosition.CenterScreen;
        AutoScaleMode = AutoScaleMode.Dpi;
        ClientSize = new Size(440, 300);
        Padding = new Padding(12);

        var intro = new Label
        {
            Text = $"Wake phrase, one per line (any of them works). 2 to 5 words; unusual words trigger less by accident.\nEngine: {engineName}.",
            Dock = DockStyle.Top, Height = 48,
        };
        _phrases = new TextBox
        {
            Multiline = true, AcceptsReturn = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Top, Height = 90,
            Text = string.Join(Environment.NewLine, current), Font = new Font(Font.FontFamily, 11f),
        };
        _phrases.TextChanged += (_, _) => CheckPhrases(showOk: false);
        _message = new Label { Dock = DockStyle.Fill, Padding = new Padding(0, 8, 0, 0) };

        _test = new Button { Text = "Test phrase", Width = 110 };
        _test.Click += (_, _) => StartTest();
        _save = new Button { Text = "Save", Width = 90, DialogResult = DialogResult.None };
        _save.Click += (_, _) => TrySave();
        var cancel = new Button { Text = "Cancel", Width = 90, DialogResult = DialogResult.Cancel };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 40, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([cancel, _save, _test]);

        Controls.Add(_message);
        Controls.Add(buttons);
        Controls.Add(_phrases);
        Controls.Add(intro);
        AcceptButton = _save;
        CancelButton = cancel;
        FormClosing += (_, _) => StopTest(null);
        CheckPhrases(showOk: false);
    }

    private List<string> Phrases() =>
        _phrases.Lines.Select(l => l.Trim()).Where(l => l.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).ToList();

    private bool CheckPhrases(bool showOk)
    {
        var (errors, warnings) = PhraseValidator.Check(Phrases());
        if (errors.Count > 0) { Show(string.Join("\n", errors), Color.Firebrick); return false; }
        if (warnings.Count > 0) { Show("Heads up: " + string.Join("\n", warnings), Color.DarkGoldenrod); return true; }
        Show(showOk ? "Looks good." : "", SystemColors.ControlText);
        return true;
    }

    private void Show(string text, Color color)
    {
        _message.ForeColor = color;
        _message.Text = text;
    }

    private bool TryBuild(out IWakeWordDetector? detector)
    {
        detector = null;
        try { detector = _makeDetector(Phrases()); return true; }
        catch (Exception ex) { Show(ex.Message, Color.Firebrick); return false; }
    }

    private void TrySave()
    {
        if (!CheckPhrases(showOk: false)) return;
        // Make sure the engine accepts every phrase before saving (e.g. the tokenizer can spell it).
        if (!TryBuild(out var check)) return;
        check?.Dispose();
        Result = Phrases();
        DialogResult = DialogResult.OK;
        Close();
    }

    private void StartTest()
    {
        if (_testDetector is not null || !CheckPhrases(showOk: false)) return;
        UseWaitCursor = true;
        if (!TryBuild(out var det)) { UseWaitCursor = false; return; }
        UseWaitCursor = false;

        _testDetector = det!;
        _testDetector.Detected += d => BeginInvoke(() =>
            StopTest($"Heard \"{d.Phrase}\" after {(DateTime.UtcNow - _testStart).TotalSeconds:F1} s (score {d.Score:F2}). {Tick}"));
        _testStart = DateTime.UtcNow;
        var local = _testDetector;
        _setTap(frame => local.Process(frame));
        _test.Enabled = false;
        Show("Listening for 10 s… say your phrase now. (Wake-ups are off while testing.)", SystemColors.ControlText);

        _testTimer = new System.Windows.Forms.Timer { Interval = 10_000 };
        _testTimer.Tick += (_, _) => StopTest("Not heard in 10 s. Try again a bit louder or closer, or set Sensitivity higher.");
        _testTimer.Start();
    }

    private void StopTest(string? result)
    {
        _testTimer?.Stop();
        _testTimer?.Dispose();
        _testTimer = null;
        if (_testDetector is null) return;
        _setTap(null);
        var d = _testDetector;
        _testDetector = null;
        Task.Run(d.Dispose);
        _test.Enabled = true;
        if (result is not null)
            Show(result, result.EndsWith(Tick) ? Color.ForestGreen : Color.DarkGoldenrod);
    }
}
