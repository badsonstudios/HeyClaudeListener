# Spike results (milestone 0): UiaProbe

Date: 2026-12-14. Tool: `tools\UiaProbe` (FlaUI.UIA3 5.0.0, net11.0-windows).

Status: **desktop app: passed.** Invoke starts a Duet voice chat. Browser pass not done yet (optional).

## Claude desktop app

- Process `claude`, window title `Claude`, class `Chrome_WidgetWin_1` (Electron).
- Duet shows in the desktop app (open question 1: yes).
- UIA tree is available straight away: 420 elements, walked in about 300 ms. No extra step was needed to switch on Chromium accessibility.
- Composer buttons, bottom right of the Duet pane:

| Name | ControlType | AutomationId | Likely role |
| --- | --- | --- | --- |
| `Talk with Claude` | Button | `_r_1t0_` | **starts the voice chat** (to confirm with Invoke) |
| `Microphone` | Button | `_r_1a5_` | probably dictation into the text box, not a voice chat |

- **Invoke works.** `InvokePattern` is supported on `Talk with Claude`; `Invoke()` returned OK and the voice chat started. No real mouse click was needed.
- During a call the composer swaps to these buttons (names found while the call was live):

| Name | ControlType | Use in the app |
| --- | --- | --- |
| `End conversation` | Button | **chat-end detection:** in chat while it exists; resume listening when it's gone |
| `Mute microphone` | Button | secondary in-call signal |
| `Done talking` | Button | turn-taking (was disabled while Claude was speaking); ignore |

- `Talk with Claude` is gone from the tree during the call, so "End conversation present / Talk with Claude back" is a clean two-way signal.
- **AutomationIds are React `useId` values (`_r_…_`) and change between renders/restarts. Don't match on them.** Match on Name = `Talk with Claude` + ControlType Button. Class (`cds-reset group/btn …`) is Tailwind and also unstable.

## Browser

- Not tested yet. The test PC's browser was Firefox (class `MozillaWindowClass`), not Edge/Chrome as the plan assumed; Firefox also exposes UIA. Needs a tab on https://claude.ai/messages.

## Still open

- Browser pass with Firefox on claude.ai/messages (optional, since the desktop app works). The browser launcher will use the same button names and stays a fallback.
- The desktop app may hold several panes (channels, tasks, chats). The launcher must make sure the Duet pane is showing; if `Talk with Claude` isn't in the tree, fall through to the next strategy.

## Privacy note

The first run matched keywords against all elements and so listed message text. The probe now only lists button-like controls and redacts the names of every other element in its dumps; that first dump was deleted.

## Default launcher

Desktop app + UIA (strategy 1): find process `claude`, restore/focus the window, find Button Name = `Talk with Claude`, `Invoke()`. Falls back to browser, click point, then focus only. Chat-end watcher polls for Button `End conversation`.
