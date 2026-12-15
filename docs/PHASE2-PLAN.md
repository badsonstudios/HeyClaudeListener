# Hey Claude listener: phase 2 plan (what we know is doable)

As of 2026-12-14. Phase 2 starts only after phase 1 works on the PC.

Phase 2 is a small always-on box (a Raspberry Pi with a USB microphone) that listens for the same wake word and tells the phase 1 PC app to start the Duet voice chat. The box cannot talk to Duet itself: Duet has no API, link or other outside way in, so the PC app stays the part that opens Duet and presses the voice button.

## What the box does

1. Listens on its own mic with sherpa-onnx keyword spotting, the same engine as the PC, so the box uses whatever phrase the user typed. sherpa-onnx has Python packages for Linux on Arm (pip `sherpa-onnx`); confirm on the Pi in step 2.
2. On the wake word, sends `POST http://<PC>:47811/wake` with header `X-Wake-Token: <token>` (the phase 1 network trigger, section 8 of the phase 1 plan).
3. Shows feedback: an LED or short beep for "heard you", a different blink if the PC didn't answer.
4. Pauses itself while the PC reports `InChat` (polls `GET /health`), so it doesn't re-trigger during a conversation.

## What we know works

- **Hardware:** Raspberry Pi 4, Pi 5 or Pi Zero 2 W, a USB mic (or a USB/HAT mic array for better pickup across the room), power supply, optional LED or small speaker. The English keyword-spotting model is about 3.3M parameters, small enough for real time on these boards (measure CPU on the Pi you pick).
- **Software:** Raspberry Pi OS Lite, Python 3, `sherpa-onnx`, `sounddevice` or `pyaudio`, `requests`. Run as a `systemd` service so it starts on boot. openWakeWord (with Speex noise suppression on Linux Arm64) stays an option if a trained phrase works better in a noisy room.
- **Same phrase as the PC:** the box asks the PC app for the current phrase and sensitivity (`GET /health` returns them), so changing the wake word in the PC tray changes it on the box too. The box uses the same KWS model files and `bpe.model` tokenizing (in Python, `sentencepiece` or sherpa-onnx's own `text2token`).
- **Network:** plain HTTP on the home LAN with the shared token. Both devices on the same network (home Wi-Fi or a small dedicated router).

## Limits to know up front

- **The PC has to be on, awake, signed in, and running the phase 1 app.** If the PC is asleep, nothing happens. Wake-on-LAN could wake it, but Duet still needs a signed-in desktop session, so this isn't a full fix.
- **The conversation still uses the PC's microphone and speakers**, because the voice chat runs in Duet on the PC. The box only starts it. If the user is across the room from the PC, he needs to be in earshot of the PC mic, or use a headset or a Bluetooth speakerphone paired to the PC.
- **Everything about the Duet button from phase 1 still applies:** a Duet update can break the button press, and the box can't fix that.

## Possible later, not proven

- A box that also acts as the PC's microphone and speaker (Pi Zero as a USB audio device, or a Bluetooth speakerphone) so the whole chat happens at the box. Needs its own spike.
- A phone-based version, if Claude Duet ever offers a link or shortcut that starts a voice chat on the phone.
- A direct box-to-Claude path, only if Anthropic ever offers an outside way into Duet.

## Build order (when phase 2 starts)

1. Turn on the phase 1 network trigger; test `curl -X POST -H "X-Wake-Token: ..." http://<PC>:47811/wake` from another machine.
2. Set up the Pi, mic, and a Python script with sherpa-onnx KWS and the user's phrase that calls the trigger.
3. Pull the phrase and sensitivity from the PC; tune threshold for the room; measure false triggers per hour.
4. LED/beep feedback, `InChat` pause, `systemd` service, reboot test.
5. Put the Pi code in the same repo under `box\`.

## Open questions

1. Where does the box sit compared to the PC, and is the PC mic in range of where the user talks?
2. Which Pi does the user have or want to buy (Zero 2 W is cheapest, Pi 5 is fastest)?
3. Is the home network steady enough, or should the box and PC be on a small dedicated router?
