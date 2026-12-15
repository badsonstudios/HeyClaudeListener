# STARTUP: instructions for the local Claude Code session

You are building **Hey Claude listener, phase 1** on a Windows 11 PC.
Project folder: `C:\Projects\HeyClaudeListener`. If you were started somewhere else, work in that folder (create it if it doesn't exist).

## Read first

1. `docs\PHASE1-PLAN.md`: the full design. Follow it; it is the spec.
2. `docs\PHASE2-PLAN.md`: future work. Only build what phase 1 section 8 asks for (the network trigger). Don't build the Pi part.

If this file sits next to `PHASE1-PLAN.md` and `PHASE2-PLAN.md` instead of in a `docs\` folder, move those two into `C:\Projects\HeyClaudeListener\docs\` first and keep this file at the project root.

## Ground rules

- C# / .NET, WinForms tray app, same style as the author's DeskReminder tray app.
- Use the .NET SDK that's installed (`dotnet --list-sdks`). Prefer DeskReminder's version (net11.0-windows); fall back to net10.0-windows.
- **Ask the user before:** installing anything other than NuGet packages named in the plan (NAudio, org.k2fsa.sherpa.onnx, Microsoft.ML.Tokenizers, FlaUI.UIA3, System.Speech, Serilog and its file sink; Microsoft.ML.OnnxRuntime or NanoWakeWord only for the optional trained-model path), running anything as admin, adding firewall rules or URL ACLs, changing Windows settings, or creating/pushing to a GitHub repo.
- `git init` locally and commit after each milestone with a clear message. Don't push anywhere unless the user says so.
- Never record or save audio to disk except the opt-in debug feature in the plan, off by default.
- Don't automate anything in Claude Duet except finding and pressing the voice button (and reading its UIA tree for the spike). Don't type into Duet or read conversations.

## Work in this order

Follow the milestones in `docs\PHASE1-PLAN.md` section 9.

1. **Milestone 0, the spike, comes first.** Build `tools\UiaProbe`, run it with the user (they need to have Duet open in the Claude desktop app and/or a browser at https://claude.ai/messages), and write what you found to `docs\SPIKE-RESULTS.md`: window/process names, the voice button's Name / AutomationId / ControlType, whether Invoke worked. **Stop and report to the user** after the spike, before milestone 1, and say which launcher strategy you'll make the default.
2. Then milestones 1 to 5 and 7, committing after each. After each, build (`dotnet build`), run the tests, and tell the user in one or two lines what to try.
3. **The wake word must be whatever the user types in settings, working right after Save, with no training.** That's a hard requirement. Milestone 6 is tuning on their mic; only add the optional trained-model path if he asks for it.
4. Milestone 8 last.

## Model files

The default engine needs the sherpa-onnx English keyword-spotting model `sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01` (encoder/decoder/joiner ONNX, `tokens.txt`, `bpe.model`). Get it from the official sherpa-onnx GitHub releases (github.com/k2-fsa/sherpa-onnx, "kws-models" release), put it in `src\HeyClaudeListener\models\kws\`, and tell the user where it came from. Don't commit large model files to git; add a script `tools\get-models.ps1` that downloads them.

Before relying on the C# phrase tokenizer, compare its output with sherpa-onnx's own `text2token` for a few phrases (needs `pip install sherpa-onnx`; ask the user first). The System.Speech engine needs no files, so build it first and use it to test the whole loop.

The optional openWakeWord path needs `melspectrogram.onnx`, `embedding_model.onnx` and a trained phrase model from the openWakeWord project (CC BY-NC-SA 4.0 models; note that in the README).

## Definition of done (phase 1)

- Saying the wake word with Duet available starts a voice chat (or, if the button can't be pressed, brings Duet up with a chime and a toast).
- Listening pauses during the chat and resumes after.
- Tray menu works: pause/resume, test wake, wake word, sensitivity, mic, launcher, start with Windows, log folder, exit.
- Network trigger works when switched on (tested with curl from the PC itself).
- README explains install, settings, how to change the wake phrase, and tips for a phrase that doesn't false-trigger.
- `docs\SPIKE-RESULTS.md` and a short "known limits" section in the README (Duet updates can break the button press).
