# Vaani user guide (English)

Vaani is a Windows desktop companion. It is an AI assistant, and it says so. You talk or type to it in English, Hindi (Devanagari) or Hinglish (Hindi in Roman letters).

**Honest status note (2026-12-12).** This guide describes the app as it is in the code. In the current published build (`artifacts/Vaani-1.0.0-win-x64`), the window opens and renders, but the parts that connect it to the brain, the microphone and the work engine were still being wired by the developers. Where a screen says "not available yet" or "not connected", that is the truth, not a bug in this guide. Each section below says what depends on that wiring. Short versions of this guide: `USER_GUIDE_HI.md` (Hindi), `USER_GUIDE_HINGLISH.md` (Hinglish).

## 1. Install
1. Get the published folder (`artifacts\Vaani-1.0.0-win-x64`, or the zip `Vaani-1.0.0-win-x64.zip` with its `.sha256` file to check the download).
2. Open PowerShell in the Vaani project folder and run: `installer\Install-Vaani.ps1`
   - It installs for your user only (`%LOCALAPPDATA%\Programs\Vaani`). No administrator rights needed. It adds a Start-menu shortcut named "Vaani" and an uninstall entry.
   - It never touches your data folder. It refuses to overwrite a folder that is not a Vaani install.
   - To try it without changing your profile: `installer\Install-Vaani.ps1 -TargetRoot C:\Temp\VaaniTest` (no shortcut or registry entry is made).
3. The package is **not code-signed** (no certificate yet), so Windows SmartScreen may warn you.
4. To remove: `installer\Uninstall-Vaani.ps1` (close Vaani first; add `-RemoveData` only if you also want your data deleted).

Your data lives under `%LOCALAPPDATA%\Vaani` (database `vaani.db`, reports, documents). The first-run marker is `%LOCALAPPDATA%\Vaani\first-run-done.txt`; delete it to see the welcome card again.

## 2. First run
On first start you see a welcome card: "Hello, I am Vaani." It tells you that Vaani is an AI assistant, not a person, that it tells you what it is doing and why, and that you can press **Stop all** at any time. Press "Got it, let us begin" to close it.

The main window has a left rail (Talk, Research, Screen, Memory, Settings), a status ribbon on top, the Talk area in the middle and a Work panel on the right.
- Today **Research** and **Memory** show "not connected to this window yet". Nothing runs in the background for them.
- The ribbon shows which brain answered ("self" for the small local brain, or a big-brain provider name), whether anything left your machine, and the budget text.

## 3. Talking to Vaani
- **Typing:** click the message box (or press **Ctrl+K**), type in any of the three languages, press Send.
- **Voice:** press the microphone button ("Mic off" / listening / heard). If speech input is not installed, the app says: "speech input is not installed - type instead, or install the voice pack". Typing always works.
- **Language:** the chip in the top right (default "Auto") shows the language. Auto detects English, Hindi and Hinglish; you can force one in Settings.
- **Stop her speaking:** press **Esc** while the Vaani window is focused.
- Under each reply you may see **Why I did this** (the reason Vaani acted, tied to what you said) and **Undo this action** where an action can be undone.
- Vaani answers small things itself (time, opening things, what is on screen, notes). It hands only heavy work (long code, long research writing) to a bigger model, and only if you switched a provider on (section 6).

## 4. The Work panel and Stop
Heavy jobs run in the background as rows in the **Work** panel. Each row shows a title, a plain-sentence progress line and the elapsed time, and has its own **Stop** button. Chatting continues while a job runs. When it ends, the row shows a result summary and "took ...".
- **Stop all** (red button in the ribbon, or **Ctrl+.** from anywhere in Windows): stops speaking, listening and all running work.
- Honest limit today: in the published build the Stop all button is connected to the window's work list and speech, but the safety "kill switch" behind it is not yet connected end to end (see section 5).

## 5. Permissions
- **Level 3 actions** (things that change your computer) are **off by default**. Settings, Permissions, tick "Allow level 3 actions" to allow them. Stored as the setting `permissions.level3`; an unreadable or empty setting means off. Each action still shows why it was done.
- **Kill switch:** the app has an internal kill switch that makes every action refuse. There is no visible kill-switch toggle yet; Stop all is the control you have. This is a known gap.
- Sensitive actions (sending, deleting, spending, sending data out) ask first. Vaani never claims to be a human and never deceives other people on your behalf.
- Hotkeys: **Ctrl+Alt+O** toggles the Screen Lens overlay, **Ctrl+.** is Stop all. If another program already uses a hotkey, Vaani tells you it could not register it.

## 6. Privacy
- Everything runs on your machine by default. The "big brain" providers are in Settings, "Big brain providers"; **every provider is OFF by default**. A provider is used only if you switch it on, and the ribbon then shows when a request left your machine.
- Work you mark private is never sent out, even if a provider is on.
- API keys are never typed into chat or logs. They are stored with Windows data protection (DPAPI) in the app's secret store, and you enter them yourself.
- Every outside call is logged with provider, tokens and cost, and a monthly cap stops spending. Price and cap values are set by you in Settings.
- Screen reading: password fields are redacted and some windows are refused by policy.

## 7. The interim avatar (please read)
The face you see is an **interim avatar**: a simple placeholder with no lip-sync and no facial expressions. The supplied 3D model has no face rig (no mouth shapes, no blinking). In the published window it even says "avatar renderer not attached", because the 3D renderer is not yet hosted in the window. A proper rigged character is an owner decision. Nothing here pretends otherwise.

## 8. Installing the speech model pack (Whisper)
Vaani does not download models. For voice input you put a Whisper `ggml` model file on your computer (for example `ggml-small.bin`) and point the setting **`stt.model.path`** at its full path, for example `D:\Models\whisper\ggml-small.bin`.
- If the setting is empty or the file is missing, Vaani says "speech model not installed" and stays typed-only.
- Honest limit: the Settings screen has no field for this yet; the setting is read from Vaani's settings store (`vaani.db`). A settings field is on the to-do list. Hinglish speech is recognised as Hindi, best effort.
- Semantic search similarly needs an ONNX embedding model set in `embeddings.model.path`; without it, Vaani says so.

## 9. Troubleshooting
| Symptom | What it means / what to do |
|---|---|
| "brain: checking", "privacy: checking" never changes | The window is not connected to the brain in this build; it is a known gap, not your settings |
| Mic says speech input is not installed | Section 8; type instead |
| Hotkey message at the top of Screen | Another program owns Ctrl+. or Ctrl+Alt+O; close it or use the buttons |
| Hindi text on screen is not read | Install the Windows Hindi OCR language pack |
| Windows warns on install | The build is unsigned |
| Welcome card shows again | It returns only if `%LOCALAPPDATA%\Vaani\first-run-done.txt` is missing |
| Check the app starts at all | In PowerShell: `Vaani.exe --selftest C:\Temp\vaani.png` writes a picture of the window and exits 0 (about 0.9 s here) |
