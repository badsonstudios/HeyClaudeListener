# Hey Claude listener: phase 1 plan

As of 2026-12-14. Target folder: `C:\Projects\HeyClaudeListener`.

Phase 1 is a Windows tray app in C# that listens on the PC microphone for a wake word the user types in settings ("Hey Claude" by default, any phrase they want, no training). When it hears the wake word, it brings up Claude Duet and presses the button that starts a voice chat, so the user can talk back and forth hands free.

## 1. Goals and non-goals

Goals:
- Always-on, low-CPU wake-word listening on the PC mic, fully local.
- On the wake word: bring Duet to the front and start a voice chat in it.
- Wake word is any phrase the user types; it works as soon as they save it. Sensitivity and microphone are choosable from the tray.
- Start with Windows (optional, off by default).
- Accept a "wake" trigger over the local network so a phase 2 box can fire it.

Non-goals for phase 1:
- No speech-to-text, no talking to Claude's API. Duet does the conversation.
- No audio ever leaves the PC from this app.
- No phase 2 hardware.

## 2. The hard part: starting a Duet voice chat

Claude Duet has no link, URL parameter or keyboard shortcut that starts a voice chat.

- The Claude desktop app accepts `claude://` links, but only these: `claude://claude.ai/new`, `claude://claude.ai/chat/{id}`, `claude://claude.ai/project/{id}`, `claude://code/new`, `claude://cowork/new` ([support article](https://support.claude.com/en/articles/14729294-open-claude-desktop-with-a-link), checked 2026-12-14). None opens Duet or voice mode.
- No documented desktop shortcut for voice was found; there are open feature requests asking for one.
- Duet is reachable on the web at `https://claude.ai/messages`.

So the app has to **press Duet's voice button for them with Windows UI Automation (UIA)**.

**This is fragile.** Any Duet or Claude desktop update can rename, move or restyle the button and break step 2. The design treats this as a swappable "launcher" with fallbacks, and the first milestone is a spike that proves (or disproves) it before anything else is built.

### Launcher strategies, tried in order (configurable)

1. **Desktop app + UIA.** Find the Claude desktop window, make sure Duet is showing, find the voice/call button in the UIA tree by name / AutomationId / control type, and `Invoke` it.
2. **Browser + UIA.** Open or focus a browser window on `https://claude.ai/messages` (their signed-in browser profile) and find the same button in the browser's UIA tree. Chromium exposes web accessibility to UIA.
3. **Remembered click point.** the user "teaches" the button once from the tray (hover it, press a hotkey); the app stores its position relative to the window and clicks there. Breaks if layout changes, but survives renames.
4. **Bring-to-front only.** Focus Duet, play a chime and show a toast "Tap the voice button". Always works.

Each strategy reports success/failure to the log; a failure falls through to the next one.

**Already in a call:** before running any launcher, check whether a Duet voice chat is already going (Button `End conversation` present, see `docs\SPIKE-RESULTS.md`). If so, don't press anything; log it and go straight to `InChat`. (the user, 2026-12-14.)

### Spike (milestone 0) to answer first

A tiny console app (`tools/UiaProbe`) that:
- Lists top-level windows and finds the Claude desktop app window (process name and window title, both logged).
- Dumps its UIA tree (Name, AutomationId, ControlType, ClassName, BoundingRectangle) to a text file, a few levels deep, with Duet open.
- Does the same for a browser tab on `https://claude.ai/messages`.
- Searches for likely voice-button names (contains "voice", "call", "talk", "microphone", "speak", case-insensitive) and prints candidates.
- With `--invoke <index>`, invokes a candidate and logs what happened.

Questions the spike answers:
- Does the Claude desktop app show Duet at all, or only the browser? (Open question 1.)
- Is the voice button visible to UIA, and does it have a stable Name or AutomationId?
- Does Electron/Chromium need its accessibility tree switched on (it usually turns on when a UIA client asks)?
- Does Invoke work, or is a real mouse click needed?

If the spike fails on both desktop and browser, phase 1 still ships with strategies 3 and 4.

## 3. Wake-word engine

**The wake word is whatever the user types in settings.** Changing it from "Hey Claude" to any other phrase must work right away, with no training step.

**Choice: sherpa-onnx open-vocabulary keyword spotting**, with Windows System.Speech as a no-download fallback and openWakeWord as an optional high-accuracy path for a phrase they decides to train.

| Engine | Any typed phrase, no training? | Cost / license | Runs in C# | Verdict |
| --- | --- | --- | --- | --- |
| sherpa-onnx keyword spotting (KWS) | **Yes.** Keywords are given as text (tokenized), with a per-keyword boost and threshold; the model is never retrained | Apache 2.0, free, fully offline | Yes: NuGet `org.k2fsa.sherpa.onnx` 2.0.4 (Dec 2026), Windows x64 runtime; `KeywordSpotter.CreateStream(string keywords)` sets keywords at runtime | **Primary** |
| Windows System.Speech grammar | Yes, any phrase in a one-phrase grammar | Built into Windows, free | Yes (`System.Speech` NuGet, Windows only) | Fallback, nothing to download |
| openWakeWord (ONNX) | No: one model per phrase, trained from synthetic speech (about an hour) | Code Apache 2.0; models CC BY-NC-SA 4.0 | Yes, OnnxRuntime or NanoWakeWord (MIT) | Optional "trained phrase" path for best accuracy |
| Vosk with a restricted grammar | Only if every word is in the model's vocabulary; a name like "Claude" may come back as unknown | Apache 2.0; NuGet `Vosk` last updated 2022 | Yes | Not used |
| Picovoice Porcupine | Yes, typed in their Console | Free tier keys disabled after 2026-06-30; no non-commercial tier planned | Yes | Skip |

Sources: [sherpa-onnx keyword spotting](https://k2-fsa.github.io/sherpa/onnx/kws/index.html), [sherpa-onnx NuGet](https://www.nuget.org/packages/org.k2fsa.sherpa.onnx), [sherpa-onnx C# KeywordSpotter](https://raw.githubusercontent.com/k2-fsa/sherpa-onnx/master/scripts/dotnet/KeywordSpotter.cs), [Vosk NuGet](https://packages.nuget.org/packages/Vosk), [Vosk models](https://alphacephei.com/vosk/models), [openWakeWord README](https://github.com/dscripka/openWakeWord), [NanoWakeWord](https://www.nuget.org/packages/NanoWakeWord), [Porcupine NuGet](https://www.nuget.org/packages/Porcupine/), [Picovoice free tier ending](https://community.home-assistant.io/t/fyi-picovoice-confirmed-free-tier-accesskeys-will-stop-working-after-june-30-2026/1012744). Checked 2026-12-14.

### How a typed phrase becomes a wake word (sherpa-onnx)

- Model: the English KWS model `sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01` (encoder, decoder, joiner ONNX files + `tokens.txt` + `bpe.model`), downloaded once from the sherpa-onnx GitHub releases into `models\kws\`.
- sherpa-onnx wants keywords as model tokens, one line per keyword: `▁HE Y ▁CL A U DE :1.5 #0.25 @HEY_CLAUDE` (tokens, then `:boost`, `#threshold`, `@display name`). The exact token split comes from `bpe.model`; the line above is only an illustration.
- The app converts the user's text in C#: upper-case it (the gigaspeech BPE is upper-case), split with a SentencePiece tokenizer loaded from `bpe.model` (Microsoft.ML.Tokenizers can load SentencePiece models; if it can't load this one, port sherpa-onnx's `text2token` logic), and build the line.
- **Check the tokenizer against sherpa-onnx's own tool once:** run `sherpa-onnx-cli text2token` (Python, `pip install sherpa-onnx`) on a few phrases and compare. Ask the user before installing Python packages.
- Apply it with `spotter.CreateStream(keywordsLine)`. Changing the phrase in settings just creates a new stream; no restart.
- Validation in settings: phrase must be 2 to 5 words; warn on short or very common phrases ("hey", "okay") that will false-trigger. Show a "Test phrase" button: listen for 10 s and say whether it was heard and its score.
- Sensitivity maps to threshold (`#`) and boost (`:`). Starting values: Low = `#0.35 :1.0`, Medium = `#0.25 :1.5`, High = `#0.15 :2.0`. Tune on the user's mic.
- Several phrases at once are allowed (one per line), so "Hey Claude" and a backup phrase can both work.

### Detectors

- Build behind an `IWakeWordDetector` interface so engines are swappable from the tray.
- `SherpaKwsDetector` (default): 16 kHz float samples in, `IsReady`/`Decode`/`GetResult` loop, fires when `result.Keyword` is non-empty, then `Reset` the stream. 2 s cooldown.
- `SystemSpeechDetector`: one-phrase `GrammarBuilder` built from the same typed phrase, confidence threshold from sensitivity. Works with nothing downloaded, so it's also the day-one test before the KWS model is in place.
- `OpenWakeWordDetector` (optional): loads any `.onnx` in `models\oww\`; for a phrase the user chooses to train later for fewer false triggers. Pipeline: 80 ms frames → melspectrogram → embedding → classifier → score; threshold 0.5.
- Measure false triggers per hour on the real mic with each detector before calling milestone 6 done, and pick the default from that.

## 4. Audio capture and sharing the mic with Duet

- Capture with **NAudio** `WasapiCapture` in **shared mode** (never exclusive), so Duet and other apps can use the same mic at the same time.
- Convert to 16 kHz mono 16-bit with NAudio's resampler; feed 80 ms frames to the detector on a background thread.
- Mic choice: list active capture devices (`MMDeviceEnumerator`); default = Windows default communications device; follow default-device changes.
- **During a voice chat, pause detection.** When a launch succeeds, the app goes to `InChat` state: capture stops (or frames are dropped) so Duet's own audio and the user's speech can't re-trigger it.
- Leaving `InChat`:
  - Poll the UIA tree every 2 s for the "end call" button; when it disappears, resume.
  - Fallback: resume after a configurable idle timeout (default 10 min), or from the tray ("Resume listening"), or a global hotkey (default Ctrl+Alt+H, toggles pause).
- Device unplug / error: log it, show tray state "No microphone", retry every 5 s.

## 5. Privacy

- All audio is processed in memory on the PC. Nothing is written to disk and nothing is sent anywhere by this app.
- The network trigger (section 8) receives only a "wake" command, never audio.
- Optional debug feature, off by default: save the last 3 s of audio around a trigger to `%LOCALAPPDATA%\HeyClaudeListener\debug\` to tune false triggers. Tray shows a warning while it's on.
- Tray icon shows state at all times: listening, paused, in chat, error.

## 6. Tray app, settings and logging

Tray menu:
- Status line (Listening on <mic> / Paused / In chat / Error)
- Pause listening / Resume listening
- Test wake now (runs the launcher without the wake word)
- Wake word… (opens a small dialog: type the phrase, Test phrase button, Save)
- Engine ▸ Keyword spotter (default) / Windows speech / Trained model (lists `.onnx` files in `models\oww\`)
- Sensitivity ▸ Low / Medium / High (per-engine values from section 3, editable in the settings file)
- Microphone ▸ (device list)
- Launcher ▸ Auto / Desktop app / Browser / Click point / Focus only; "Teach click point…"
- Start with Windows (checkbox; HKCU `...\CurrentVersion\Run` entry)
- Open log folder
- Exit

Settings: JSON at `%LOCALAPPDATA%\HeyClaudeListener\settings.json` (wake phrase(s), engine, sensitivity, mic id, launcher order, click point, hotkey, idle timeout, network trigger port and token, chime on/off).

Feedback: short chime on wake (configurable), toast on launcher failure.

Logging: Serilog (or `Microsoft.Extensions.Logging` with a rolling file sink) to `%LOCALAPPDATA%\HeyClaudeListener\logs\`, 7 days kept. Log wake events with score, which launcher strategy ran and its result, state changes, device changes. Never log audio.

Single instance: named mutex; a second launch just shows the tray balloon.

## 7. Architecture and project layout

Stack: C#, WinForms tray app (same style as DeskReminder), match DeskReminder's .NET version (`net11.0-windows`; use `net10.0-windows` LTS if 11 isn't installed). NuGet: NAudio, org.k2fsa.sherpa.onnx, Microsoft.ML.Tokenizers (SentencePiece), FlaUI.UIA3 (UI Automation wrapper), System.Speech, Serilog; optional Microsoft.ML.OnnxRuntime or NanoWakeWord for the trained-model path.

Flow: Mic → `AudioCapture` → `IWakeWordDetector` → `WakeController` (state machine: Listening → Launching → InChat → Listening) → `IDuetLauncher` chain. `NetworkTrigger` and "Test wake now" also feed `WakeController`.

```
C:\Projects\HeyClaudeListener\
  README.md
  STARTUP.md
  docs\PHASE1-PLAN.md
  docs\PHASE2-PLAN.md
  HeyClaudeListener.sln
  src\HeyClaudeListener\            WinForms tray app
    Program.cs                       single instance, startup
    TrayApp.cs                       NotifyIcon, menus
    WakeController.cs                state machine
    Settings\AppSettings.cs          load/save JSON
    Audio\AudioCapture.cs            NAudio WASAPI shared, resample to 16 kHz
    Wake\IWakeWordDetector.cs
    Wake\SherpaKwsDetector.cs        typed phrase, default
    Wake\PhraseTokenizer.cs          phrase text to KWS tokens via bpe.model
    Wake\OpenWakeWordDetector.cs     optional trained-model path
    Wake\SystemSpeechDetector.cs
    Launch\IDuetLauncher.cs
    Launch\DesktopUiaLauncher.cs
    Launch\BrowserUiaLauncher.cs
    Launch\ClickPointLauncher.cs
    Launch\FocusOnlyLauncher.cs
    Launch\ChatStateWatcher.cs       detects end of voice chat
    Net\NetworkTrigger.cs            HTTP listener for phase 2
    models\kws\                      sherpa-onnx gigaspeech KWS model, tokens.txt, bpe.model
    models\oww\                      optional openWakeWord models
    assets\                          tray icons, chime.wav
  tools\UiaProbe\                    milestone 0 spike console app
  tests\HeyClaudeListener.Tests\     unit tests (state machine, settings, frame slicing)
```

## 8. Hook for phase 2: network trigger

- Off by default. When on, an `HttpListener` on `http://+:47811/wake` (port configurable).
- `POST /wake` with header `X-Wake-Token: <token>` → same path as a local wake. `GET /health` → status JSON (state, mic, version, current wake phrase(s) and sensitivity, so a phase 2 box can use the same phrase).
- Token: random 32-char string generated on first run, shown in settings so it can be copied to the box.
- Needs a URL ACL and a Windows Firewall rule limited to the local subnet. Those are admin steps: the app prints the exact `netsh` commands and the user runs them, or the build session asks before running them.
- If the PC is in `InChat`, the trigger is ignored and returns 409.

## 9. Milestones, in build order

0. **Spike: UiaProbe.** Prove whether UIA can find and press Duet's voice button in the desktop app and/or browser. Write findings to `docs\SPIKE-RESULTS.md`. Stop and report to the user before going on if both fail.
1. **Skeleton tray app.** Solution, tray icon, menu, settings file, logging, single instance, Start with Windows.
2. **Audio capture.** Mic list, WASAPI shared capture, 16 kHz resample, level meter in the log.
3. **Wake word from typed text.** System.Speech detector first (works with nothing downloaded), then the sherpa-onnx KWS detector with the phrase tokenizer, Wake word dialog with Test phrase, sensitivity, cooldown, chime.
4. **Launchers.** Desktop UIA, browser UIA (using the names found in the spike), click point with "Teach", focus-only; fallback chain; "Test wake now".
5. **In-chat pause.** State machine, chat-end detection, idle timeout, pause hotkey.
6. **Tuning.** Measure false triggers per hour and misses on the user's mic for their phrase with each engine; set sensitivity defaults; pick the default engine. Optional: add the openWakeWord trained-model path if he wants a phrase trained for best accuracy.
7. **Network trigger** for phase 2 (off by default).
8. **Polish.** Installer-free publish (`dotnet publish -c Release -r win-x64 --self-contained false`), README, tray icons.

## 10. Open questions

1. Does the user use Duet in the Claude desktop app, or only in a browser at claude.ai/messages? (Spike will show what's possible; their habit picks the default launcher.)
2. Which button starts the voice chat in Duet on Windows, and does a voice chat in Duet on desktop/web work the same as on the phone app? Spike to confirm.
3. Is a typed phrase accurate enough on their mic, or do they later want one phrase trained (openWakeWord) for fewer false triggers? Decide after milestone 6.
4. Should the app go in a GitHub repo? (Decided 2026-12-15: public repo.)
5. Chime on wake: wanted or not?
6. Default pause hotkey OK (Ctrl+Alt+H)?
