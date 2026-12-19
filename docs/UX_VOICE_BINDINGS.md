# Voice honesty: view-model bindings for UX (VX lead, 2026-12-13)

Finding: the mic said "Listening..." forever while no speech-to-text model was installed and every voice fault was dropped.
VX changes the view-models only. UX owns the XAML (`src/VAANI.Shell/Views/**`): please bind the properties below.
All text is already localised (English / Hindi / Hinglish) through `UiText`; do not hard-code strings in XAML.
Every property raises `PropertyChanged`; all are updated on the UI thread.

## Mic button (`MicViewModel`, reached as `MainViewModel.Mic`)

| Property | Type | Meaning / binding |
|---|---|---|
| `MicStatusText` | string | The button caption and its tooltip. Always the truth: "Mic off", "Listening...", "Listening... (hearing you)", "Transcribing...", "Heard: <text>", "I cannot hear anything: check that the right microphone (<device>) is selected", or "Mic off - <reason>". Replaces `Label` for new bindings (`Label` stays and returns the same text). |
| `MicLevel` | double 0..1 | Live input level (RMS, about 15 updates per second) while listening; 0 when off. Bind to a small level bar / ring on the mic button. A flat 0 means no sound reaches the app. |
| `IsHearingSpeech` | bool | True while speech is detected (for a stronger level colour). |
| `IsTranscribing` | bool | True while speech-to-text runs (can take seconds: show a busy indicator). |
| `MicNotice` | string | Plain-words notice shown NEAR the mic button: the exact fault reason + recovery advice ("Put a Whisper ggml model on this PC and set its path in Settings > Speech; you can keep typing."). Empty = hide. |
| `MicNoticeIsProblem` | bool | True when `MicNotice` is a problem (use the warning style); false for a neutral hint. |
| `CanListen` | bool | False when speech-to-text / the microphone cannot work (preflight). Bind the mic button's and push-to-talk's `IsEnabled`. |
| `CannotListenReason` | string | Tooltip for the disabled mic / push-to-talk button ("Speech-to-text is not installed: ..."). Empty when `CanListen`. |
| `DismissNoticeCommand` | ICommand | Optional "x" on the notice. |

The same fault also appears once as a system note in the conversation (`ConversationViewModel`, a turn with `IsSystemNote = true`); notes of the same fault kind are rate-limited to one per 30 s, the mic caption never is.

## Settings > Speech (`SettingsViewModel`)

| Property | Type | Meaning |
|---|---|---|
| `SttModelStatusText` | string | "Speech-to-text model: installed (<file>)" / "missing" / "invalid: <reason>" / "runtime missing: <reason>". |
| `SttModelIsReady` | bool | Green/red style for the line above. |
| `SttRecommendedModelText` | string | Recommended model, text only (no download link is opened by the app): ggml-large-v3-turbo-q5_0.bin, multilingual, about 574 MB, from https://huggingface.co/ggerganov/whisper.cpp |
| `SttModelPath` | string (two-way) | Existing path box (`stt.model.path`). |
| `BrowseSttModelCommand` | ICommand | "Browse..." button: opens a file picker (*.bin) and fills `SttModelPath`. |
| `InputDevices` | IReadOnlyList<string> | Microphone picker items ("Default microphone" first). |
| `SelectedInputDevice` | string (two-way) | Saved to `voice.input.device`. |
| `InputDevicesNote` | string | Why the list is empty, if it is. |
| `WakeWordRequired` | bool (two-way) | Setting `voice.wakeWord.required`. Default OFF. |
| `WakeWordHelpText` | string | Explains the default: in the focused window you do not need to say "Vaani"; when the window is not focused or is in the tray the name is always required. |
| `TestSpeechCommand` | ICommand | "Test speech" button: records 3 s from the chosen microphone and transcribes it locally. |
| `TestSpeechIsRunning` | bool | Busy indicator / disable the button. |
| `TestSpeechResultText` | string | The heard text, or the typed failure. |
| `TestSpeechIsProblem` | bool | Warning style for the result. |

Labels for these controls use the UiText keys `settings.speech.model.*`, `settings.speech.device.*`, `settings.speech.wake.*`, `settings.speech.test.*` (defined in `src/VAANI.Shell/Theme/UiTextVoice.cs`).

Sub-agents append the final key list / any additional property here when they finish (section "Changes after implementation").

## Changes after implementation

## Wiring contract (VX-a)
CONTRACT-A PUBLISHED

Source: `src/VAANI.Wiring/Voice/VoiceStatus.cs` (namespace `VAANI.Wiring.Voice`). Reached as `IVaaniRuntime.VoiceStatus` (default member, null for runtimes whose voice channel does not report status; `VaaniRuntime` returns its channel as `IVoiceStatusSource`).

- `VoiceListenPhase { Off, Listening, HearingSpeech, Transcribing, Heard, NoSound }`; `IVoiceStatusSource.Phase(phase, text)`: text = heard text for `Heard`, device name for `NoSound` ("the default microphone" when the device is unknown), else null.
- `VoiceLevel(Rms 0..1, IsSpeech, At)`: at most 15 per second while hands-free listening; `Rms` is the loudest block since the previous event.
- `SttAvailability(Kind, Reason, ModelPath)` with `Kind` = `Installed | NotConfigured | ModelMissing | ModelInvalid | RuntimeMissing | NoTranscriber`; `Reason` is the exact English cause; `IsAvailable` only for `Installed`. `IVoiceStatusSource.SpeechToText` is cheap (cached on path + file length + last write time), `RecheckSpeechToText()` forgets the cache.
- `VoiceFaultKind` gained (appended): `NoSound`, `SttEmpty`, `SttNotInstalled`. `IVoiceStatusSource.Fault` carries EVERY fault kind with its exact `PlainReason`.
- `StartListening()` on the channel returns false and never listens when speech-to-text is not available: it raises `Fault(SttNotInstalled, "Speech-to-text is not installed: <reason>")` and lists `speech_to_text` in `Unavailable`.
- `SetWindowActive(bool)`: the shell calls it when the window is activated / deactivated / minimised to tray (false = wake word always required). Setting `voice.wakeWord.required` (`VaaniRuntimeFactory.WakeWordRequiredSettingKey`, default off) is read at every `StartListening()`.

### VX-b (mic / notice view-models) - implemented
- `MicViewModel` has exactly the properties of the table above (`MicStatusText`, `MicLevel`, `IsHearingSpeech`, `IsTranscribing`, `MicNotice`, `MicNoticeIsProblem`, `CanListen`, `CannotListenReason`, `DismissNoticeCommand`); `Label` returns the same text. Added: `MicViewModel.RefreshLanguage()` is now public; `MicViewModel(TimeProvider? time = null)`; `MainViewModel(..., TimeProvider? time = null)` (last optional parameter).
- `TurnViewModel.IsSystemNote` (new): a voice problem is added to `Conversation.Turns` as a turn with `IsSystemNote = true` and `IsUser = false`. Render it neutral / muted / centred (it is neither the person's words nor an answer). Texts are already localised.
- **Window activation hook (UX must call it):** `MainViewModel.OnWindowActiveChanged(bool active)` from the main window's `Activated` (true), `Deactivated` (false), `StateChanged` (false when minimised) and when it is hidden to / shown from the tray. It tells the voice loop whether the wake word is required, and re-checks speech-to-text when the window comes back while the mic is blocked.
- `MainViewModel.RecheckSpeech()`: Settings (VX-c) calls it after `stt.model.path` is saved; it re-runs the speech-to-text preflight and updates `CanListen`.
- When the microphone itself is unavailable (host still starting, no device) `CanListen` stays true on purpose, so a click re-checks; the reason shows in `MicStatusText` / `StatusLine`. `CanListen=false` is only for a missing speech-to-text model.
- New UiText keys (src/VAANI.Shell/Theme/UiTextVoice.cs): `mic.hearing`, `mic.transcribing`, `mic.nosound`, `mic.nosound.nodevice`, `mic.notice.dismiss` (tooltip for an "x" on the notice), `voice.cannot.stt`, `voice.note`, `voice.fault.<Kind>.title|advice` for every fault kind plus `unknown`, `voice.fault.SttEmpty.hinglish`.
VX-B DONE

### VX-a final contract notes (no name changes against CONTRACT-A)
- `ISttAvailability` is implemented for Whisper by `VAANI.Wiring.Voice.WhisperSttAvailability` (adapter over `VAANI.Native.Stt.WhisperNetTranscriber.Probe()`): VAANI.Native cannot reference VAANI.Wiring, so `WhisperNetTranscriber` has its own `SttProbe` type and does not implement `ISttAvailability` directly.
- Real finding: the app built its microphone as `new NAudioMicrophoneInput()` with NO speech engine attached, so even with a model installed every transcription failed. `VaaniRuntimeFactory.BuildVoice` now attaches a `WhisperNetTranscriber` (model path = setting `stt.model.path`) to that microphone and uses its probe for the preflight. A host-supplied microphone that is not the NAudio one is not probed (`SpeechToText` then reports `Installed` with Reason "not probed: ...").
- `RuntimeMissing` is typed: Whisper.net 1.9.1 is referenced but no `Whisper.net.Runtime` package ships `whisper.dll`; the probe looks for `whisper.dll` in `RuntimeOptions.LibraryPath`, the app folder and `runtimes\**`. On this machine it reports RuntimeMissing (a model alone is not enough).
- `NoSound` phase text = the device name, or "the default microphone" when unknown. `SttEmpty` is also raised for engine markers like `[BLANK_AUDIO]`, `(music)` and for the engine's "no speech recognised" result.
- `VoiceLoopChannel` extras (not on the interface): `SetWakeWordRequired(bool)`, `FaultHandlerErrors`. The setting `voice.wakeWord.required` is re-read at every `StartListening()`; `SetWindowActive(bool)` applies at once.
- `VoiceConversationLoop`: `Level`, `ListenPhase` events, `InputDeviceName`, `SetRequireWakeWord`, `SetWindowActive`, `EffectiveRequireWakeWord`; `StopListening()` now cancels a running speech-to-text call (no turn, outcome Cancelled, phase Off).

VX-A DONE

### VX-c (Settings > Speech) additions
- Properties exactly as the table above, plus `SpeechSettingStatus` (string: why the microphone / wake-word choice was not saved; empty = fine) and event `SpeechModelSaved` (wired in `MainViewModel` to `RecheckSpeech`).
- `BrowseSttModelCommand` fills `SttModelPath` AND saves it at once (then re-checks the model). `SettingsViewModel(.., IFilePicker? filePicker)`; default `WpfFilePicker` (Composition).
- `SelectedInputDevice` is the device NAME shown in `InputDevices` (identical names get " (<index>)"); a stored device that is gone shows as "Device N (not found)". `voice.input.device` stores the index, empty = default.
- `WakeWordRequired` stores `on`/`off` in `voice.wakeWord.required`. UiText keys: `settings.speech.model.*`, `.device.*`, `.wake.*`, `.test.*` (labels: `model.label`, `model.browse`, `device.label`, `wake.label`, `test.button`).
- `ISettingsPort` gained default members `GetSttModelStatusAsync`, `ListInputDevicesAsync`, `TestSpeechAsync`; `SettingsDetails` gained `InputDevice`, `WakeWordRequired`.
VX-C DONE
