# Hey Claude Listener

A Windows tray app that listens on your microphone for a wake phrase you type in (default **"Activate Tron"**) and, when it hears it, brings up **Claude Duet** in the Claude desktop app and starts a voice chat, so you can talk to Claude hands-free.

Unofficial hobby project; not made by or affiliated with Anthropic. It works by pressing Duet's voice button through Windows UI Automation, so a Claude app update can break it (see [Known limits](#known-limits)).

**Status:** phase 1 milestones 0–5 and 7 done (wake word, launcher, in-chat pause, network trigger). Tuning (6) and polish (8) in progress. Phase 2 (a Raspberry Pi box that triggers the PC) is only planned: [docs/PHASE2-PLAN.md](docs/PHASE2-PLAN.md).

## How it works

```
Mic (WASAPI, shared) → 16 kHz frames → wake-word engine → state machine → launcher → Duet "Talk with Claude"
                                                             ↑ pauses while a call is running, resumes when it ends
```

- **Wake word from typed text, no training.** Two engines:
  - **Keyword spotter** (default): [sherpa-onnx](https://github.com/k2-fsa/sherpa-onnx) open-vocabulary keyword spotting. The phrase is turned into model tokens in C# from the model's own `bpe.model`.
  - **Windows speech**: the built-in recogniser with a one-phrase grammar. Nothing to download, but more easily fooled by a TV.
- **Launchers**, tried in order: desktop app via UI Automation → browser tab via UI Automation → a click point you teach → just bring Claude to the front with a chime and a toast.
- **Won't press the button if a call is already running**, and stops listening during a call (so Claude's own voice can't re-trigger it). Resumes when the call ends.
- **Network trigger** (off by default): `POST /wake` with a token, for a phase 2 box.

## Requirements

- Windows 10/11 x64, the .NET 11 SDK (or change `TargetFramework` to `net10.0-windows`).
- The Claude desktop app with Duet.
- A microphone.

## Build and run

```powershell
git clone <this repo>
cd HeyClaudeListener
powershell -ExecutionPolicy Bypass -File tools\get-models.ps1   # downloads the keyword-spotting model (~20 MB)
dotnet build -c Release
dotnet test
src\HeyClaudeListener\bin\Release\net11.0-windows\win-x64\HeyClaudeListener.exe
```

Without the model the app falls back to Windows speech. The icon appears in the tray (it may be under the **^** overflow arrow): green = listening, blue = in a chat, grey = paused, red = no microphone.

## Settings

Right-click the tray icon:

- **Pause / Resume listening** (also **Ctrl+Alt+H** anywhere)
- **Test wake now**: runs the launcher without the wake word
- **Wake word…**: type one phrase per line, **Test phrase** listens for 10 s, **Save** applies it at once
- **Engine**, **Sensitivity** (Low / Medium / High), **Microphone**, **Launcher** (+ **Teach click point…**)
- **Network trigger**: enable, copy token, show setup commands
- **Start with Windows**, **Open log folder**, **Edit settings file**

Settings live in `%LOCALAPPDATA%\HeyClaudeListener\settings.json`; logs (7 days) in `...\logs\`.

## Choosing a wake phrase

The phrase is whatever you type; it works right after Save. What helps:

- **3–5 syllables or more, unusual words.** "Activate Tron", "Tron, are you there", "Calling Tron".
- **Avoid "hey", "okay", "hello" on their own** and words TV hosts say all the time. "Hey Tron" was triggered by a TV 5 times in 25 minutes with Windows speech.
- **Prefer the keyword spotter if a TV or radio is on.** In tests it had zero false triggers on near-miss speech; Windows speech fires on similar-sounding TV dialogue with high confidence.
- Use **Test phrase** a few times. If it misses, raise Sensitivity; if it false-triggers, lower it or pick a longer phrase.

Measurements: [docs/TUNING-NOTES.md](docs/TUNING-NOTES.md).

## Network trigger (phase 2 hook)

Off by default. When on:

```bash
curl http://localhost:47811/health
curl -X POST -d "" -H "X-Wake-Token: <token>" http://localhost:47811/wake
```

`/wake` returns 200 (started), 409 (already in a chat), 423 (paused), 401 (bad token). The empty body (`-d ""`) is needed: Windows' HTTP server rejects a POST without a length. Without admin setup it only listens on `localhost`; **Network trigger ▸ Show setup commands** gives the one-time `netsh` URL ACL and firewall rule (local subnet only) to run as admin.

## Privacy

- Audio is processed in memory on the PC. Nothing is recorded or sent anywhere.
- Optional debug setting (`DebugSaveAudio`, off by default) saves the 3 s before a trigger as a WAV in `%LOCALAPPDATA%\HeyClaudeListener\debug\` for tuning; the tray status shows a warning while it's on.
- The app only reads button names in the Claude window and presses the voice button. It never reads conversations or types into Claude.

## Known limits

- **Claude updates can break the button press.** The app finds the button by its accessible name (`Talk with Claude`, `End conversation`). If those change, it falls back to the click point or focus-only. Use `tools\UiaProbe` to see the new names.
- The Duet pane has to be showing in the Claude window; the app doesn't navigate to it.
- The browser launcher (claude.ai/messages) hasn't been tested yet.
- The keyword spotter hears some short phrases poorly (e.g. "Hey Tron": 3/10 in tests).

## Project layout

```
src/HeyClaudeListener/     tray app (Audio, Wake, Launch, Net, Settings)
tests/                     xUnit tests, incl. text-to-speech engine checks
tools/UiaProbe/            UI Automation probe used for the milestone 0 spike
tools/get-models.ps1       model download
docs/                      plans, spike results, tuning notes
STARTUP.md                 build instructions written for a Claude Code session
```

## Third-party

- Keyword-spotting model `sherpa-onnx-kws-zipformer-gigaspeech-3.3M-2024-01-01`, from the [sherpa-onnx releases](https://github.com/k2-fsa/sherpa-onnx/releases/tag/kws-models) (Apache 2.0). Not committed; downloaded by `tools/get-models.ps1`.
- NuGet: sherpa-onnx (Apache 2.0), NAudio (MIT), FlaUI (MIT), Serilog (Apache 2.0), System.Speech (MIT).
- The optional openWakeWord path (not built) would use models under CC BY-NC-SA 4.0 (non-commercial).

## License

MIT, see [LICENSE](LICENSE). The downloaded model and NuGet packages keep their own licences (above).
