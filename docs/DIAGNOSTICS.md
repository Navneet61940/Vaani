# Vaani - logging and diagnostics (contract, 2026-12-13)

Why: when something fails on a user's PC (inaccurate speech-to-text, slow answers) the user presses **Export diagnostics** and sends ONE zip. Everything needed to
investigate must be inside; nothing secret may be inside.

Project: `src/VAANI.Diagnostics` (net9.0, BCL only, no UI). Contract types: `src/VAANI.Diagnostics/Contracts.cs` (do not change a
signature without updating this file).

## 1. Logger
- `VaaniLog` static facade -> `IVaaniLog Current` (AsyncLocal override for tests via `VaaniLog.Capture(sink)`; default `NullVaaniLog`,
  so tests and tools write nothing unless they ask). The Shell calls `VaaniLog.Configure(...)` at start-up.
- Production writer: `RollingJsonLogWriter : IVaaniLog, IDisposable` (DX-a). Files `<root>\logs\vaani-<yyyyMMdd-HHmmss>-<pid>.jsonl`,
  JSON lines, one event per line, UTF-8. Retention: at most 10 files x 5 MB (rolls at 5 MB), files older than 14 days deleted.
  Writes on a background task through a bounded channel (capacity 10,000, drop-oldest + a `log.dropped` counter line). Never throws,
  never blocks the caller; a disk error disables writing and is reported once by the Health check.
- Line shape: `{"t":"<UTC ISO-8601 ms>","lt":"<local ISO with offset>","lvl":"info","ev":"stt.call","turn":"t-5f3a9c21","pid":1234,"th":7,"f":{...},"err":{...}}`
  (`turn` only inside a turn scope; `err` = type, redacted message, HResult, redacted stack).
- Data root: env `VAANI_DATA_DIR` when set, else `%LOCALAPPDATA%\Vaani` (`DiagnosticsPaths`). The same override is honoured by
  `VaaniPaths.Default()` (App) so an installer proof never touches the real profile.

## 2. Redaction (before anything is written: log lines, probe JSON, README, every zip entry)
`LogRedaction.Apply(string)` (DX-a) = built-in rules, then every extra redactor added with `LogRedaction.AddRedactor(Func<string,string>)`
(the Shell adds `VAANI.Security.SecretRedactor.Redact`; VAANI.Security is Windows-only, so it is plugged in, not referenced).
Built-in rules (each has a name used by the self-check): `jwt` (eyJ...x.y.z), `cf_authorization` (CF_Authorization=...), `cf_access_token`
(cf-access-token / cf-access-jwt-assertion header values), `cookie` (Cookie / Set-Cookie values), `bearer` (Bearer / Basic values),
`authorization` header, `api_key` (sk-, ghp_, AIza, xox?-, mnx_ ..., apikey= / api_key= / key= / token= query and assignment forms),
`private_key` (PEM), `email` (partially masked: `a***@k***.co.in`), `user_path` (`C:\Users\<name>\...` -> `%USERPROFILE%\...`; also the
user name alone when it appears as a path segment). Field VALUES of keys named like a secret (`token`, `jwt`, `cookie`, `secret`,
`password`, `key`, `authorization`) are replaced by `<set>` / `<empty>` regardless of content.
`LogRedaction.Scan(string)` returns the rule names that still match (used by the zip self-check). Never returns the matched value.

## 3. Default content = metadata only
Never in default mode: conversation text, transcripts, replies, prompts, audio, file contents, request/response bodies.
Allowed: event names, timings, sizes, counts, confidence, model/voice/device names, host names (no path/query), HTTP status, error
types and redacted messages, enum states.

## 4. Support mode
`SupportMode` (Contracts.cs): OFF by default, max 24 h, setting `diagnostics.supportMode.untilUtc`. Settings shows a red
"Support mode ON" chip while on. While ON:
- `VaaniLog.SupportText("stt.text", fields, {"recognised": ...})` writes the recognised text next to the turn (DX-a instruments it);
- `IVoiceTakeStore.Save(pcm16k, turnId)` keeps the last 20 voice takes as 16 kHz mono WAV in `<root>\logs\voice-takes\`.
The export dialog states exactly what is inside and ASKS before including voice takes and support text (both default unticked).

## 5. Events (instrumentation, DX-a; additive, minimal edits; names are stable, fields metadata only)
| event | where | fields |
|---|---|---|
| app.start / app.stop | Shell App | version, build (git sha if known), exe path (redacted), os, args kinds (not values), uptime_ms on stop |
| app.previous_crash | Shell App | marker time, type |
| crash.unhandled | AppDomain / TaskScheduler.UnobservedTaskException / Dispatcher | source, err; writes `logs\crash.marker` |
| voice.device | voice build | device name, index, default flag, remote_audio flag |
| voice.mic_error | mic open / start | failure kind, reason |
| voice.vad | loop | start/stop, speech_ms, rms peak |
| stt.call | loop around transcribe | model file name, language, audio_s, transcribe_ms, rtf, confidence, threads, result_chars, outcome |
| voice.fault | every VoiceFault | kind, reason |
| gateway.attempt | attempt sink | provider, kind, called, success, error code, latency_ms, tokens (never text) |
| gateway.http | HttpClientTransport | host only, method, status, ttfb_ms, total_ms, retries, error class |
| tts.speak | TTS | voice, chars (count only), first_audio_ms, total_ms |
| safety.* | permissions / kill switch / E-STOP | event, level, source (no content) |
| settings.changed | settings writes | key name; secret keys -> value `<set>`/`<empty>` |
| perf.ui_stall | Shell (DispatcherTimer heartbeat) | stall_ms (> 200 ms) |
| perf.memory | every 5 min | working set MB, private MB, GC heap MB |
| turn.summary | end of each turn | turn, kind, outcome, stage ms: heard, stt, planning, brain, tool, tts, total_ms |
| diag.export / diag.health | exporter | entries, bytes, outcome |


## 6. Probes (IDiagnosticProbe) and zip entries
| probe Name | area | entry | content |
|---|---|---|---|
| system | DX-a (Diagnostics, BCL + P/Invoke) | system.json | OS build/edition, CPU name + cores, RAM total/free, GPU names (registry), .NET version, DPI, session type incl. RDP flag (SM_REMOTESESSION), power plan, uptime, culture |
| diagnostics | DX-a (Diagnostics) | diagnostics.json | log folder state, file count + size, writer state (disabled / dropped), support mode |
| version | DX-a | version.json | Vaani version, informational version / build, install folder (redacted), data root (redacted) |
| audio | DX-a (in Wiring, uses Native) | audio.json | capture + render devices, default flags, "Remote Audio" detection, 2-second silent level probe (RMS/peak only, no audio kept) |
| speech | DX-a (Wiring) | speech.json | model file name, size, sha256 prefix (16 hex), whisper native runtime found, threads setting |
| voices | DX-a (Wiring) | voices.json | installed Windows voices (OneCore + SAPI), Hindi present |
| network | DX-a (Diagnostics) | network.json | DNS, TCP 443, TLS (protocol, cert subject/issuer/expiry) to the brain provider hosts, system proxy settings |
| settings | DX-a (Wiring) | settings.json | every settings key; secret-like keys and DPAPI secret names as `<set>`/`<empty>` |
| audit | DX-a (Wiring) | audit.json | audit-chain verification result (ok, rows checked, first broken row id) - NOT the entries |
Also in the zip: `logs/*.jsonl` (redacted again on export), optional `support/voice-takes/*.wav`, `health.json`, `README.txt`
(contents + redaction guarantees, EN + Hinglish), `manifest.json` (name, size, sha256 of every entry).

## 7. Export and self-check
`IDiagnosticsService` (DX-a: `DiagnosticsService`). Settings > Diagnostics > Export diagnostics... and CLI
`Vaani.exe --diagnostics <out.zip> [--include-voice-takes] [--include-support-text]` (exit 0 ok, 3 = self-check blocked, 1 = error; prints
the zip path, entry count and size). After the zip is built, `ZipRedactionCheck` reads every text entry back and runs `LogRedaction.Scan`;
any hit -> the zip is deleted, `ExportResult.Blocked` lists entry + rule + line, the UI / CLI shows them loudly.
`Vaani.exe --health-check` prints the same list as Settings > Diagnostics > Health check (exit 0 all green, 2 amber, 3 red).

## 8. Health check items (TitleKey / FixKey are UiText keys, EN / HI / Hinglish in Shell `Theme/UiTextDiagnostics.cs`, DX-c)
Key scheme: `health.<id>.title`, `health.<id>.fix`. Ids (DX-a/DX-b must not return others without adding them here):
`logs` (log folder writable), `mic` (a capture device exists), `mic_remote` (RDP Remote Audio: tip "Record from this computer"),
`mic_level` (silent probe level plausible), `stt_model` (Whisper model present), `stt_runtime` (whisper native runtime found),
`voices` (a TTS voice exists), `voices_hindi` (a Hindi voice exists), `disk` (free space on the data drive), `memory`,
`power_plan` (power saver -> amber), `dns`, `tls`, `proxy`,
`brain` (a brain answered or why not), `audit` (chain intact),
`support_mode` (amber while ON),
`voicemic_python`, `voicemic_model`, `voicemic_sidecar`, `voicemic_setup` (probe `voicemic`, entry `voicemic.json`: the optional voicemic speech-to-text
engine, see `docs/VOICEMIC_STT.md`; all green "not used" while `stt.engine` = whisper; red when voicemic is chosen and python / the model /
the sidecar script is missing or python cannot import voicemic; the sidecar item shows pid, model load time, RAM, crashes, restarts, fault;
`voicemic_setup` = the installer's / Start Menu setup result from `logs\voicemic-setup-result.json`, state only: ok / failed / skipped + step +
exit code + time, plus whether venv / model / cached engine library exist; amber (red when voicemic is chosen) only for a failed setup while the
install is incomplete).
Extra id from the export itself: `probe_error` (amber; a probe threw or timed out; the Detail names the probe). Its TitleKey is
`health.probe_error.title`, FixKey `health.probe_error.fix`.

Every key DX-c must translate (EN / HI / Hinglish), one `.title` per id and a `.fix` for every id that can be amber or red:
`health.logs.title/.fix`, `health.mic.title/.fix`, `health.mic_remote.title/.fix`, `health.mic_level.title/.fix`,
`health.stt_model.title/.fix`, `health.stt_runtime.title/.fix`, `health.voices.title/.fix`, `health.voices_hindi.title/.fix`,
`health.disk.title/.fix`, `health.memory.title/.fix`, `health.power_plan.title/.fix`, `health.dns.title/.fix`, `health.tls.title/.fix`,
`health.proxy.title/.fix`, `health.brain.title/.fix`, `health.audit.title/.fix`, `health.support_mode.title/.fix`, `health.probe_error.title/.fix`,
`health.voicemic_python.title/.fix`, `health.voicemic_model.title/.fix`, `health.voicemic_sidecar.title/.fix`, `health.voicemic_setup.title/.fix`.
Log events of the voicemic engine (never audio, never text): `stt.sidecar` {event = start | ready | crash | restart | stop | fault, pid,
load_ms, startup_ms, exit_code, kind} and, per transcription, `stt.call` with `engine = voicemic`, `audio_s`, `transcribe_ms` (wait after the
utterance ended), `final_ms`, `first_partial_ms`, `pass_ms` / `pass_ms_max`, `lag_ms` / `lag_ms_max`, `engine_rtf`, `language`, `confidence` (0.70).

## 9. Implementation notes (DX-a)
- Extra probe `diagnostics` (entry `diagnostics.json`): log folder writable check, number and size of log files, writer state (disabled / last
  error / dropped lines), support-mode state. Health ids `logs` and `support_mode` come from it.
- `turn.summary` numbers: `heard_ms` = length of the speech (not waiting time); `stt_ms` = the transcriber call; `planning_ms` = planner / language
  model calls (Ears, Planner, Language roles); `brain_ms` = the big-brain call (Screen / Scaffold roles and the escalated work runner);
  `tool_ms` = executing the action (may overlap `brain_ms` when a tool itself calls the brain); `tts_ms` = time to first audio of speaking;
  `total_ms` = wall time of the whole turn scope INCLUDING the speaking time. Marks after the turn ended are ignored.
- The audit probe reports only `chain_intact` and the row count: the audit service does not expose the id of the first broken row, so
  `first_broken_row_id` is null.
- `VAANI_DATA_DIR` moves the whole data root (database, logs, voice takes, crash marker) for both `VaaniPaths.Default()` and `DiagnosticsPaths`;
  a blank value is ignored.
- Crash marker: written for fatal AppDomain / dispatcher exceptions only; unobserved task exceptions are logged but do not write a marker.
