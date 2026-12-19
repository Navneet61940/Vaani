# Vaani

Vaani is a voice-first AI assistant for Windows. You talk or type in English, Hindi or Hinglish; she understands the
sentence, answers, and does everyday work on your computer (open apps, read documents, search, remind, write mail,
control the screen) after asking before anything important. She always says she is an AI.

## Brains

Vaani works with a small local brain and with the cloud model you choose.

| Brain | What it is | Where you set it |
|---|---|---|
| Self brain | A small Qwen GGUF run by a local `llama-server` on this PC. It triages every sentence and answers small ones. | `setup\setup.cmd` downloads it |
| OpenRouter | Any model on openrouter.ai, including free ones (free models need your consent because prompts may be logged). | Settings > Brain |
| Gemini | Google AI Studio key. | Settings > Brain |
| Claude | Anthropic API key. | Settings > Brain |
| OpenAI | OpenAI API key. | Settings > Brain |

Order of use: the self brain triages and answers small things; bigger work goes to the enabled cloud brains in the order
OpenRouter, Gemini, Claude, OpenAI, and if one fails the next one is tried. A private-looking sentence never leaves the PC.
Keys are stored with Windows DPAPI, never in the settings file or the logs.

## Voice

- Speech to text: Whisper (whisper.net) or the optional voicemic sidecar (`docs/VOICEMIC_STT.md`).
- Speech output: the Windows OneCore / SAPI voices that are already on your PC. An optional offline Hindi female voice
  (Piper) can be installed with `setup\setup.cmd -WithPiperVoice`; read the licence notice in `docs/VOICES.md` first.
- Voice activity detection: Silero VAD (MIT).

## Install and set up

Requirements: Windows 10/11 x64, .NET 9 SDK to build.

```
setup\setup.cmd                      rem Whisper model + self brain (llama-server + small GGUF)
setup\setup.cmd -WithPiperVoice      rem also the optional Hindi female voice
```

Then build and start:

```
dotnet build Vaani.sln -c Release
src\VAANI.App\bin\Release\net9.0-windows\Vaani.exe
```

Open Settings > Brain, paste a key for OpenRouter, Gemini, Claude or OpenAI, choose a model, switch it on.
Models and data go to `%LocalAppData%\Vaani` (override with `VAANI_DATA_DIR` and `VAANI_MODELS_DIR`).

## Repository layout

| Path | Contents |
|---|---|
| `src/` | The application (`VAANI.*` projects) and `VAANI.Tests` |
| `setup/` | One-command setup for models and the self brain |
| `installer/` | Installer build scripts |
| `tools/` | Packaging helpers and the voicemic sidecar |
| `docs/` | User guides, diagnostics, voices, models, avatar |

## Testing

```
dotnet test src\VAANI.Tests\VAANI.Tests.csproj
```

## Licence

MIT, see `LICENSE`. Third-party components keep their own licences (Silero VAD MIT, Whisper MIT, Piper MIT; the optional
Piper Hindi voice is CC BY-NC-SA 4.0 and is never bundled).
