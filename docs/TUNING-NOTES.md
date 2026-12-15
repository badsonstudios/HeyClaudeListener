# Wake-word tuning notes

Milestone 6 picks the default engine and sensitivity from real-mic tests. These are the synthetic numbers so far.

## 2026-12-14: Windows TTS voices, no mic

Setup: each phrase spoken by the 5 installed Windows voices (David/Zira Desktop, David, Mark, Zira) at two speeds = 10 samples. Near-miss text: "Hey there, how are you? Hey Ron, try on this jacket. The electron moved. Hey Tom, turn on the radio. They tried it again. Hey, turn it on." plus everyday sentences. Tool: `tests\HeyClaudeListener.Tests\EngineSweeps.cs` (manual).

Keyword spotter (sherpa-onnx gigaspeech 3.3M, Medium `#0.25 :1.5`):

| Phrase | Heard |
| --- | --- |
| Hey Claude | 10/10 |
| Hello Computer | 10/10 |
| Hey Siri | 9/10 |
| Wake up Tron | 9/10 |
| Hello Tron | 8/10 |
| **Hey Tron** | **3/10** |
| Okay Tron | 3/10 |
| Hey there Tron | 3/10 |

- No false triggers on the near-miss text at any setting tried.
- Lowering the threshold to 0.05 or raising boost to 3.0 didn't help "Hey Tron"; nor did listening for up to 8 alternative token spellings. The model has no `▁TRON` piece (spells it `▁T RO N`), and the short "hey"+"tron" seems to blur together.

Windows speech ("Hey Tron"):

| Sensitivity | Heard | False triggers (near-miss text, 5 voices) |
| --- | --- | --- |
| Low (0.85) | 7/10 | 0 |
| Medium (0.70) | 8/10 | 0 |
| High (0.55) | 10/10 | 2 |

**For now:** the user's settings use Windows speech, Medium, for "Hey Tron". Re-check both engines on their real voice and mic in milestone 6 (Test phrase in the Wake word dialog, then an hour of normal room noise for false triggers). If the keyword spotter is wanted, "Wake up Tron" or "Hello Tron" are much easier for it.

## 2026-12-14 evening: real mic, TV on (Windows speech, Medium, min confidence 0.70)

- The user's real "Hey Tron": 0.84, chat started in 2.4 s, resumed listening when the call ended.
- TV false triggers that fired, 20:35 to 21:00 (about 25 min): 0.93, 0.80, 0.79, 0.83, 0.89. Below the cut-off, not fired: 0.57, 0.70*, 0.67.
  (*0.70 sits right on the cut-off and didn't fire.)
- **Raising the threshold alone won't fix this:** TV hits scored as high as 0.93, above the user's real 0.84.
- Options to try next: keyword spotter (0 false triggers in the TTS tests, but weak on "Hey Tron"); a longer phrase ("Wake up Tron" got 9/10 on the spotter); require both engines to agree; turn on DebugSaveAudio for a session to hear what the TV said.
