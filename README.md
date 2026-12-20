<div align="center">

<img src="docs/images/logo.png" alt="Vaani logo" width="110" />

# Vaani

**A voice-first AI assistant for Windows that talks and listens in English, Hindi and Hinglish, uses the AI you choose, and does everyday work on your PC after asking first.**

[![License: MIT](https://img.shields.io/badge/license-MIT-blue.svg)](LICENSE)
![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20(x64)-0078D6?logo=windows&logoColor=white)
![.NET](https://img.shields.io/badge/.NET-9-512BD4?logo=dotnet&logoColor=white)
![Brains](https://img.shields.io/badge/brains-local%20%2B%20OpenRouter%20%7C%20Gemini%20%7C%20Claude%20%7C%20OpenAI-8B5CF6)
![Tests](https://img.shields.io/badge/tests-10.5k%20passing-brightgreen)

<br/>

<img src="docs/images/vaani-ui.png" alt="Vaani: full window with the animated code-hologram avatar" width="900" />

<sub>The avatar here is the <b>Code hologram</b> style rendered from a locally supplied reference picture (see <a href="docs/AVATAR.md">docs/AVATAR.md</a>); without a reference the built-in figure is simpler.</sub>

</div>

---

## What is Vaani?

Vaani (वाणी, "voice") is a desktop assistant that you talk to like a person. Say or type a sentence in **English, Hindi or Hinglish**;
she works out what you mean (she does not match keywords), answers in the same language, and can do the task on your
computer. Anything that changes your machine, sends something out or costs money is **asked first**, and she always says
she is an AI.

She has **two kinds of brain** and uses them in order:

1. a small **self brain** that runs on your PC (llama.cpp + a small Qwen model): it reads every sentence, answers small things
   immediately and decides what needs a bigger model;
2. the **cloud model you choose**: OpenRouter (hundreds of models, some free), Google Gemini, Anthropic Claude, OpenAI, or any
   OpenAI-compatible endpoint (LM Studio, Ollama, vLLM, Groq, DeepSeek, Mistral ...). If one fails, the next one answers.

Private-looking sentences (passwords, medical, files, phone numbers ...) stay on the PC and never go to a cloud brain.

> **Platform:** Windows 10 / 11, 64-bit (x64), .NET 9, WPF desktop app. macOS and Linux are **not** supported.
> Speech, screen and microphone features use Windows APIs.

## What she can do

| | |
|---|---|
| **Talk and listen** | Wake word "Vaani", push-to-talk or typing. English, Hindi, Hinglish. Speech-to-text with Whisper running on your PC, voice activity detection with Silero VAD, echo gating so she does not hear herself. |
| **Answer and explain** | Answers directly with the self brain or hands the question to your chosen cloud brain. Shows *why she did something* and offers **Undo** where an action can be undone. |
| **Do things on the PC** | Open apps, folders and settings; read and summarise documents; take notes and reminders; write mail drafts; look at the screen and help with what is on it. Changing actions are off until you allow them, and every one asks first. |
| **Work in the background** | Long jobs run as rows in the **Work** panel, each with its own Stop button, while you keep chatting. **Stop all** (button or `Ctrl+.`) stops speaking, listening and work at once. |
| **Teach and explain (Live mode)** | Open a PDF and she explains it page by page by voice, with notes, and you can pause, go back, repeat or move on by voice. |
| **Remember** | A memory page for things you ask her to remember. |
| **Research** | Optional web research (off by default). |
| **Watch cameras** | Optional CCTV watch for IP cameras (person and known-face detection with small local ONNX models, alerts in chat). |
| **Skills and plugins** | Import skill packs and plugins; she shows what each one may do. |
| **Look the way you like** | Dark UI, English / Hindi / Hinglish screens, several avatar styles and looks (see below). |
| **Diagnose herself** | One-click diagnostics export with keys and personal text redacted. |

## The avatar

Vaani has a face. The avatar animates while she listens, thinks and speaks, and **her mouth follows the words** (real
viseme timing from the Windows voices, or the loudness of the audio for any other voice).

<table>
<tr>
<td width="50%" align="center"><img src="docs/images/vaani-avatar.png" alt="Code hologram avatar" width="360" /><br/><sub><b>Code hologram</b>: full body, glowing code skin, flowing hair, matrix rain, glowing eyes and smile. A slow camera push-in to head and shoulders happens while she speaks.</sub></td>
<td width="50%" valign="top">

**Avatar styles** (Settings, Look)

- **Code hologram**: a full-body light figure made of code, drawn on the CPU (about 10 ms per frame). The built-in figure is
  procedural; you can supply your own reference picture and a small landmark profile to match any look.
- **Photo portrait**: animates a portrait photo you provide (jaw, lips, blink, gaze, breathing, hair sway), with an
  optional *Hologram smoke* look.
- **3D scan**: loads a head scan (OBJ + textures) that you provide.
- **Built-in head**: works with nothing to install.

Photos, scans and reference images are **never bundled**; you drop your own into `%LocalAppData%\Vaani\models\avatar\`.
How: [`docs/AVATAR.md`](docs/AVATAR.md).

</td>
</tr>
</table>

## Brains: bring your own key

<img src="docs/images/vaani-brains.png" alt="Brains page with provider cards" width="900" />

| Brain | What it is | Where you set it |
|---|---|---|
| **Self brain** | Small Qwen GGUF run by a local `llama-server`; triage and small answers, works offline. | `setup\setup.cmd` downloads it |
| **OpenRouter** | One key, hundreds of models (Qwen, DeepSeek, Llama, Gemini, Claude, GPT ...), including free ones. | Brains page |
| **Google Gemini** | Google AI Studio key. | Brains page |
| **Anthropic Claude** | Anthropic API key. | Brains page |
| **OpenAI** | OpenAI API key. | Brains page |
| **Custom endpoint** | Any OpenAI-compatible server (local or hosted). Plain `http` is allowed only on this machine. | Brains page |

Each card has an on/off switch, a masked key box (with a "saved" indicator; the key is never shown again), a model box with
suggestions, a **Test** button (one real call, with the error explained: bad key, busy, offline, model not found, plus the
latency) and arrows for the **priority order**. Keys are stored with **Windows DPAPI** for your Windows user; they are not
in the settings file, not in logs and never in this repository.

Tip: choose a fast *instruct* model for daily use. "Thinking" (reasoning) models can take 20-60 seconds per answer; Vaani
marks them with a badge and warns when a test is slow.

## Quick start

Requirements: Windows 10/11 x64 and the [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) to build.

```bat
git clone https://github.com/Navneet61940/Vaani.git
cd Vaani

rem 1. models and the local self brain (Whisper model, Qwen GGUF, llama.cpp server)
setup\setup.cmd

rem 2. build
dotnet build Vaani.sln -c Release

rem 3. start
src\VAANI.Shell\bin\Release\net9.0-windows10.0.19041.0\Vaani.exe
```

Then open **Brains**, paste a key for OpenRouter, Gemini, Claude or OpenAI, pick a model, press **Test**, switch it on.
Say "Vaani" or press the microphone.

`setup\setup.cmd` options: `-WhisperModel small|large-turbo|none`, `-LlamaBackend cpu|vulkan|cuda`, `-WithVision`
(camera models), `-WithPiperVoice` (optional offline Hindi voice, see the licence note), `-SkipSelfBrain`, `-Force`.
Data and models live in `%LocalAppData%\Vaani` (override with `VAANI_DATA_DIR` and `VAANI_MODELS_DIR`). The setup script
never asks for or stores API keys.

<details>
<summary><b>More screenshots</b></summary>
<br/>
<b>A real conversation</b> (cloud brain via OpenRouter, built-in avatar figure)<br/>
<img src="docs/images/vaani-chat.png" alt="Conversation" width="900" /><br/><br/>
<b>Settings</b><br/>
<img src="docs/images/vaani-settings.png" alt="Settings" width="900" />
</details>

## Privacy and safety

- Local first: speech recognition and the self brain run on your PC. Audio is not uploaded.
- A cloud brain only sees what is needed for the answer, never sentences that look private.
- Free OpenRouter models may log prompts; Vaani asks for your consent before using them.
- Actions that change the computer are **off by default**, ask before each use, and can be stopped with **Stop all** or
  the kill switch.
- Secrets: Windows DPAPI per user, redacted from logs and diagnostics.
- See [`SECURITY.md`](SECURITY.md) to report a problem privately.

## Project layout

| Path | Contents |
|---|---|
| `src/VAANI.Shell` | The WPF app (chat, Brains, Settings, avatar surface) |
| `src/VAANI.Brain`, `src/VAANI.AI` | Gateway, providers, self brain, triage and planning |
| `src/VAANI.Native` | Whisper STT, microphone, Windows voices, Piper, llama-server process, camera |
| `src/VAANI.Render` | Avatar renderers (photo portrait, 3D scan, code hologram) |
| `src/VAANI.Wiring` | Composition: ties the parts together |
| `src/VAANI.Tests` | The test suite (10,500+ tests) |
| `setup/`, `installer/`, `tools/` | Model setup, installer scripts, helpers |
| `docs/` | User guides (EN / HI / Hinglish), avatar, voices, models, diagnostics |

```bat
dotnet test src\VAANI.Tests\VAANI.Tests.csproj
```

## Honest limits

- Early software: a personal-assistant core with many features, not a polished consumer product yet.
- Windows only. Installer scripts exist, but there is no signed release build yet.
- Free cloud models are often busy (HTTP 429) or slow; use a paid or faster model for steady use.
- Avatar quality depends on the picture you provide; the built-in figure is generic.
- The optional Piper Hindi female voice is licensed **CC BY-NC-SA 4.0 (non-commercial)**, is downloaded by you and never
  bundled; read [`docs/VOICES.md`](docs/VOICES.md) first.

## Contributing

Issues and pull requests are welcome, see [`CONTRIBUTING.md`](CONTRIBUTING.md). In short: tests with every fix, no secrets
or personal data, honest failures instead of silent fallbacks.

## Licence

[MIT](LICENSE). Third-party parts keep their own licences: Whisper (MIT), Silero VAD (MIT), llama.cpp (MIT), Piper (MIT);
the Qwen models and any model you download have their own terms.
