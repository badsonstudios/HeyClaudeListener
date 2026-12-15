// UiaProbe: milestone 0 spike for Hey Claude Listener.
// Finds the Claude desktop window and/or a browser tab on claude.ai, dumps their UI Automation
// trees to text files, lists likely voice-button candidates, and can Invoke (or click) one.
//
// Usage:
//   UiaProbe                       list windows, dump trees, list candidates (desktop + browser)
//   UiaProbe --target desktop      only the Claude desktop app
//   UiaProbe --target browser      only browser windows whose title mentions Claude
//   UiaProbe --depth 60            max tree depth for the dump (default 60)
//   UiaProbe --invoke 3            Invoke candidate #3 from the list
//   UiaProbe --click 3             real mouse click on candidate #3's centre instead
//   UiaProbe --all                 list every named button as a candidate, not just keyword matches
//
// Reads the UIA tree only. Never types into any window. Output goes to tools\UiaProbe\out\.

using System.Diagnostics;
using System.Text;
using FlaUI.Core;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Definitions;
using FlaUI.Core.Input;
using FlaUI.UIA3;

namespace UiaProbe;

internal static class Program
{
    private static readonly string[] Keywords = ["voice", "call", "talk", "microphone", "mic", "speak", "dictat", "audio", "listen"];
    private static readonly string[] BrowserProcesses = ["msedge", "chrome", "firefox", "brave", "opera", "vivaldi"];

    private static int Main(string[] args)
    {
        string target = Arg(args, "--target") ?? "all";
        int depth = int.TryParse(Arg(args, "--depth"), out var d) ? d : 60;
        int? invokeIndex = int.TryParse(Arg(args, "--invoke"), out var ii) ? ii : null;
        int? clickIndex = int.TryParse(Arg(args, "--click"), out var ci) ? ci : null;
        bool allButtons = args.Contains("--all");

        string outDir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "out");
        outDir = Path.GetFullPath(outDir);
        Directory.CreateDirectory(outDir);

        using var automation = new UIA3Automation();
        var desktop = automation.GetDesktop();

        // 1. Top-level windows.
        Console.WriteLine("== Top-level windows ==");
        var windows = new List<(AutomationElement El, string Proc, string Title, string Class)>();
        foreach (var w in desktop.FindAllChildren())
        {
            string proc = SafeProcName(w);
            string title = Safe(() => w.Name);
            string cls = Safe(() => w.ClassName);
            if (string.IsNullOrWhiteSpace(title)) continue;
            windows.Add((w, proc, title, cls));
            Console.WriteLine($"  [{proc}] \"{title}\" class={cls}");
        }

        var targets = new List<(string Label, AutomationElement El)>();
        if (target is "all" or "desktop")
        {
            foreach (var w in windows.Where(w => w.Proc.Equals("claude", StringComparison.OrdinalIgnoreCase)))
                targets.Add(($"desktop:{w.Proc}:{w.Title}", w.El));
        }
        if (target is "all" or "browser")
        {
            foreach (var w in windows.Where(w => BrowserProcesses.Contains(w.Proc.ToLowerInvariant())
                                               && w.Title.Contains("Claude", StringComparison.OrdinalIgnoreCase)))
                targets.Add(($"browser:{w.Proc}:{w.Title}", w.El));
        }

        if (targets.Count == 0)
        {
            Console.WriteLine("\nNo Claude desktop window or browser tab titled 'Claude' found.");
            return 1;
        }

        var candidates = new List<(string Target, AutomationElement El, string Desc)>();
        foreach (var (label, el) in targets)
        {
            Console.WriteLine($"\n== {label} ==");

            // Chromium/Electron build their accessibility tree lazily once a UIA client asks.
            // Touch the tree, wait, then walk it for real.
            _ = Safe(() => el.FindAllDescendants().Length.ToString());
            Thread.Sleep(1500);

            var sw = Stopwatch.StartNew();
            var sb = new StringBuilder();
            int count = 0;
            Dump(el, 0, depth, sb, ref count);
            string file = Path.Combine(outDir, Sanitize(label) + ".txt");
            File.WriteAllText(file, sb.ToString());
            Console.WriteLine($"  dumped {count} elements in {sw.ElapsedMilliseconds} ms -> {file}");

            AutomationElement[] all;
            try { all = el.FindAllDescendants(); }
            catch (Exception ex) { Console.WriteLine($"  FindAllDescendants failed: {ex.Message}"); continue; }

            foreach (var e in all)
            {
                string name = Safe(() => e.Name);
                string aid = Safe(() => e.AutomationId);
                ControlType ct = SafeCt(e);
                // Buttons only: conversation text must never be read or listed.
                if (!IsControl(ct)) continue;
                string hay = (name + " " + aid).ToLowerInvariant();
                bool keyword = Keywords.Any(hay.Contains);
                if (keyword || (allButtons && !string.IsNullOrWhiteSpace(name)))
                    candidates.Add((label, e, Describe(e)));
            }
        }

        Console.WriteLine("\n== Candidates ==");
        for (int i = 0; i < candidates.Count; i++)
            Console.WriteLine($"  #{i} [{candidates[i].Target.Split(':')[0]}] {candidates[i].Desc}");
        if (candidates.Count == 0) Console.WriteLine("  (none; try --all)");

        int? pick = invokeIndex ?? clickIndex;
        if (pick is int p)
        {
            if (p < 0 || p >= candidates.Count) { Console.WriteLine($"\nNo candidate #{p}."); return 2; }
            var el = candidates[p].El;
            Console.WriteLine($"\n== Acting on #{p}: {candidates[p].Desc} ==");
            var top = el;
            try { el.Focus(); } catch { /* not focusable is fine */ }

            if (invokeIndex is not null)
            {
                bool supported = Safe(() => el.Patterns.Invoke.IsSupported.ToString()) == "True";
                Console.WriteLine($"  InvokePattern supported: {supported}");
                if (supported)
                {
                    try { el.Patterns.Invoke.Pattern.Invoke(); Console.WriteLine("  Invoke() returned OK."); }
                    catch (Exception ex) { Console.WriteLine($"  Invoke() threw: {ex.Message}"); }
                }
                else Console.WriteLine("  Not invokable; try --click.");
            }
            else
            {
                var r = el.BoundingRectangle;
                var pt = new System.Drawing.Point(r.X + r.Width / 2, r.Y + r.Height / 2);
                Console.WriteLine($"  Clicking at {pt.X},{pt.Y}");
                Mouse.Click(pt);
            }

            Thread.Sleep(2000);
            Console.WriteLine($"  After 2 s: {Describe(el)}");
        }

        return 0;
    }

    private static void Dump(AutomationElement el, int level, int maxDepth, StringBuilder sb, ref int count)
    {
        count++;
        sb.Append(' ', level * 2).AppendLine(Describe(el));
        if (level >= maxDepth) return;
        AutomationElement[] kids;
        try { kids = el.FindAllChildren(); } catch { return; }
        foreach (var k in kids) Dump(k, level + 1, maxDepth, sb, ref count);
    }

    private static bool IsControl(ControlType ct) =>
        ct is ControlType.Button or ControlType.SplitButton or ControlType.MenuItem or ControlType.CheckBox;

    private static string Describe(AutomationElement e)
    {
        string name = Safe(() => e.Name);
        // Only controls keep their names; anything else (message text, list items, links) is redacted.
        if (!IsControl(SafeCt(e)) && SafeCt(e) != ControlType.Window && name.Length > 0)
            name = $"<redacted {name.Length} chars>";
        string aid = Safe(() => e.AutomationId);
        string cls = Safe(() => e.ClassName);
        string rect = Safe(() => e.BoundingRectangle.ToString());
        bool offscreen = Safe(() => e.IsOffscreen.ToString()) == "True";
        bool enabled = Safe(() => e.IsEnabled.ToString()) == "True";
        return $"{SafeCt(e)} name=\"{Trunc(name, 80)}\" aid=\"{aid}\" class=\"{Trunc(cls, 60)}\" rect={rect}"
               + (offscreen ? " OFFSCREEN" : "") + (enabled ? "" : " DISABLED");
    }

    private static ControlType SafeCt(AutomationElement e)
    {
        try { return e.ControlType; } catch { return ControlType.Unknown; }
    }

    private static string SafeProcName(AutomationElement w)
    {
        try { return Process.GetProcessById(w.Properties.ProcessId.Value).ProcessName; }
        catch { return "?"; }
    }

    private static string Safe(Func<string?> f)
    {
        try { return f() ?? ""; } catch { return ""; }
    }

    private static string Trunc(string s, int n) => s.Length <= n ? s.Replace("\n", " ") : s[..n].Replace("\n", " ") + "…";

    private static string Sanitize(string s)
    {
        var bad = Path.GetInvalidFileNameChars();
        var clean = new string(s.Select(c => bad.Contains(c) || c == ' ' ? '_' : c).ToArray());
        return clean.Length > 80 ? clean[..80] : clean;
    }

    private static string? Arg(string[] args, string name)
    {
        int i = Array.IndexOf(args, name);
        return i >= 0 && i + 1 < args.Length ? args[i + 1] : null;
    }
}
