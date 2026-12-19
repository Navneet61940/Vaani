# voicemic as Vaani's alternative speech-to-text engine (sidecar)

Status: built and wired, **off by default** (`stt.engine` = `whisper`). Accuracy of the engine is not proven by this repo; try it on your own voice.

## What it is
`stt.engine` = `whisper` (default, unchanged) | `voicemic`. Read at every utterance: a change in Settings > Speech applies to the next sentence.

- Vaani keeps capturing the microphone itself (NAudio, the selected device, RDP Remote Audio detection, NoSound faults, its own VAD).
- For each hands-free utterance Vaani streams 16 kHz mono 16-bit PCM (pre-roll first) to a local **sidecar** process over a loopback WebSocket:
  `ws://127.0.0.1:<port>/voice?rate=16000[&language=hi|en]`. Binary frames = audio; text commands `stop`, `pause`, `resume`, `ping`.
  Events back (JSON): `ready{load_ms}`, `speech_started`, `partial{committed,pending,text,language,pass_ms,lag_ms}`,
  `final{text,raw_text,language,start,end,reason}`, `speech_ended`, `error`, `paused`, `resumed`, `stopped{stats}`.
- Partial text is shown as the existing live caption (stage, under the avatar). The final text goes through exactly the same path as a Whisper
  result (wake decision, language packet, turn, permissions). Push-to-talk and Settings > Test speech send the whole recording through one session.
- No silent substitution: if voicemic is chosen and cannot run, the utterance fails with the typed reason; Whisper is not used instead.

## Files
| Part | Path |
|---|---|
| Sidecar (Python, plain `websockets`, based on voicemic's `examples/03_websocket_server.py`) | `tools/voicemic-sidecar/server.py` (copied next to the app as `voicemic-sidecar\server.py`) |
| Keywords (fixed by code) | `src/VAANI.Native/Stt/VoiceMic/VoiceMicKeywords.cs` |
| Protocol, session (client) | `VoiceMicProtocol.cs`, `VoiceMicSession.cs` |
| Child process manager | `VoiceMicSidecar.cs` |
| Engine (IWavTranscriber + streaming) | `VoiceMicTranscriber.cs` |
| Engine selection, availability, Settings status | `src/VAANI.Wiring/Voice/SttEngineSelector.cs` |
| Voice loop streaming hook | `VoiceConversationLoop.Streaming` (`IStreamingSpeechToText` in `VAANI.App/Interact/VoiceInterfaces.cs`) |
| Health / diagnostics | `src/VAANI.Wiring/Diagnostics/VoiceMicHealthProbe.cs` (`voicemic.json`) |

## Setup
voicemic is optional. Whisper.net stays the default and works without any of this. The Python parts and the model are NOT in this repository
(only the sidecar script, the vendored `voicemic-0.1.0` wheel and the setup scripts are); you supply them:

1. Python 3.9+ with a venv, then `pip install "tools/voicemic-sidecar/setup/voicemic-0.1.0-py3-none-any.whl[all]" websockets`.
2. The speech model: either `python -m voicemic download` (fetches the public Hugging Face model `udgamlabs/Shruti`, about 30 MB, once) or any
   compatible `.cact` file you already have. Put it at `%USERPROFILE%\.voicemic\shruti.cact` or point the setting `stt.voicemic.model` at it.
3. Set `stt.voicemic.python` to the venv's `python.exe` if it is not at `%USERPROFILE%\.voicemic\venv\Scripts\python.exe`, then choose
   `stt.engine = voicemic` in Settings > Speech and press Check engine.

Offline installer payload (optional): `installer/Build-Payload.py` packs a Python runtime, a site-packages zip, the model and the engine library from
YOUR OWN venv and cache into `{app}\voicemic-setup\payload`; `tools/voicemic-sidecar/setup/Setup-Voicemic.ps1` unpacks it for the current user with
no network and no administrator rights, and `verify_voicemic.py` runs an offline self-test. The result is written to
`%LOCALAPPDATA%\Vaani\logs\voicemic-setup-result.json` (`{"state":"ok|failed|skipped","step":...,"exit_code":..,"at":..,"source":...}`, no text, no
paths); Vaani's diagnostics report it as `voicemic.json` > `setup`. Without a payload the installer page is skipped and Whisper is used.

**First start after the setup:** when `stt.engine` was never set, it was never asked (`stt.voicemic.offered`), and the venv's python, the model and
the cached engine library exist for this user (`VoiceMicInstall.Check`), Vaani shows ONE note in the chat: "Use the live speech engine (voicemic) for
the microphone? [Yes] [Not now]". Yes = `stt.engine = voicemic`; Not now = nothing changes. The default engine stays `whisper`.

## Settings
| Key | Default |
|---|---|
| `stt.engine` | `whisper` |
| `stt.voicemic.python` | empty = `%USERPROFILE%\.voicemic\venv\Scripts\python.exe`, then `python.exe` on PATH (the Store stub is skipped) |
| `stt.voicemic.model` | `%USERPROFILE%\.voicemic\shruti.cact` |
| `stt.voicemic.script` | `voicemic-sidecar\server.py` next to the app, else `tools\voicemic-sidecar\server.py` above it |
| `stt.voicemic.threads` | 2 |
| `stt.voicemic.offered` | empty; `yes` after the one-time question was shown |

## Wake name and keywords
The engine is told to favour exactly: `Vaani`, `वाणी`, `Hi Vaani`, `wake up Vaani` (`VoiceMicKeywords`; a keyword must be non-empty and contain
no comma). App / command names are not added (each extra word biases the engine). The wake decision itself is made on the transcript text
by the same wake-name matching as for Whisper.

## Confidence policy (voicemic has no probability)
Every voicemic result carries the FIXED confidence **0.70** (`VoiceMicTranscriber.FixedConfidence`). The existing thresholds keep their meaning:
- 0.60 (`voice.minConfidence` default): normal spoken commands are acted on (0.70 >= 0.60). A user who raises `voice.minConfidence` above 0.70
  makes every voicemic act fail safe ("please say it again").
- 0.80 (`PermissionManager.VoiceSensitiveConfidence`): a spoken Level 3 / Level 4 act heard by voicemic ALWAYS waits for a typed yes.
- 0.85 (voice guard): a destructive verb heard by voicemic is ALWAYS refused (`NDG-VOICE-ASR`).
So voicemic alone can never authorise a sensitive or destructive action; tests `VoiceMicPolicyTests` lock the constant below 0.80.

## Process life
- Started on demand (listening starts = prewarm), `--host 127.0.0.1 --port 0`: the sidecar binds a free loopback port and prints one ready line
  `{"type":"ready","port":..,"load_ms":..}` after the model is loaded. Ready timeout 45 s (typed fault `ReadyTimeout`, the child is stopped).
- A crash while in use restarts it ONCE; a second crash is the typed fault `Crashed` (sticky until Settings > Check engine).
- Exit before ready reports the sidecar's own `fatal` line (missing model, refused keyword, missing package).
- Vaani kills only the process it started, with its whole tree (a venv `python.exe` is a launcher that starts the real interpreter): the child is
  in a Windows job object with KILL_ON_JOB_CLOSE held by Vaani, and the sidecar exits on its own when Vaani's process id ends (`--parent-pid`).
- Environment of the child: `CACTUS_TELEMETRY=0`, `HF_HUB_OFFLINE=1` (the cached Cactus engine library is used via `CACTUS_LIB_PATH`; nothing is
  downloaded at run time). Audio stays in RAM; nothing is written to disk; nothing leaves 127.0.0.1.

## Logs (no text, no audio)
`stt.sidecar` {event = start | ready | crash | restart | stop | fault}; `stt.call` with `engine = voicemic`, `audio_s`, `transcribe_ms` (wait
after the utterance ended), `final_ms`, `first_partial_ms`, `pass_ms`, `lag_ms`, `engine_rtf`, `language`, `confidence`. The recognised text is
written only in Support mode, exactly as for Whisper.

Re-run the live tests: `VAANI_VOICEMIC_LIVE_MODEL=1 VAANI_VOICEMIC_TAKES=<folder> dotnet test --filter VoiceMicLiveTests`.
`VAANI_VOICEMIC_LIVE=1` runs the real sidecar with voicemic's model-less fake engine (protocol + kill on dispose).
