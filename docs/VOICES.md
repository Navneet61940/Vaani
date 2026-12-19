# Voices

Vaani speaks with the voices that are already on your PC, and can optionally use one open-source Hindi female voice.

| Engine | Where it comes from | Licence | Network | Offered |
|---|---|---|---|---|
| Windows voice (default) | The voices installed in Windows (OneCore / SAPI) | Part of Windows | none | always |
| Piper voice (Hindi, female) | Optional download, see below | Piper program: MIT. Voice model: **CC BY-NC-SA 4.0 (non-commercial)** | none (runs locally) | only after you install it |

Settings > Voice shows the choice. Windows is selected until you pick Piper.

## Piper voice (Hindi, female)

* The engine is the Piper command line build `2023.11.14-2` from `rhasspy/piper` (MIT). It runs `piper.exe` once per sentence, entirely on this PC. No text is sent anywhere.
* The voice is `hi_IN-priyamvada-medium` from `rhasspy/piper-voices` (about 60 MB).

### Licence of the voice (please read)

The voice model is licensed **CC BY-NC-SA 4.0**. That means:

* **Non-commercial use only.** You may not use it in a product or service you sell or that earns money.
* Attribution is required (the model name `hi_IN-priyamvada-medium`, the `rhasspy/piper-voices` collection on Hugging Face).
* Anything you build from it must be shared under the same licence.

For this reason the voice is **never** committed to this repository, never bundled with Vaani and never part of the installer. You download it yourself, and the setup script prints this notice before it does.
The MIT licence of Vaani does not extend to the voice model. If you need a voice for commercial use, choose another voice whose licence allows it, or use the Windows voices.

### Install

```
setup\setup.cmd -WithPiperVoice
```

This downloads `piper_windows_amd64.zip` (about 22 MB) and the two voice files into the models folder, and checks their sizes:

```
<models>\piper\piper\piper.exe                      (the Piper program with its DLLs and espeak-ng-data)
<models>\piper\voices\hi_IN-priyamvada-medium.onnx
<models>\piper\voices\hi_IN-priyamvada-medium.onnx.json
```

`<models>` is `%LocalAppData%\Vaani\models`, or the folder named by the `VAANI_MODELS_DIR` environment variable. Nothing is downloaded unless you pass `-WithPiperVoice`.

Then open Settings > Voice and choose "Piper voice (Hindi, female)". If `piper.exe` or the voice files are missing, the choice stays disabled and Settings says "not installed"; Vaani keeps using the Windows voice. If Piper fails while speaking, Vaani says so once and the Windows voice speaks that sentence instead.

### What to expect

* It reads **Hindi (Devanagari) and Hinglish best**. The voice is a Hindi voice: English words inside a sentence are spoken with a Hindi accent, and long English-only text sounds noticeably less natural than the Windows English voices.
* Speech is generated sentence by sentence on the CPU (about 25 times faster than real time on an ordinary PC), so there is no wait for long answers.
* Pause, resume, "say it again" and Stop work as with the Windows voice: Stop ends the Piper process at once.
* The mouth animation of the avatar follows the loudness of the audio (Piper does not give mouth shapes).

### Remove

Delete the folder `<models>\piper` and set Settings > Voice back to Windows.

## Adding another voice

Another Piper voice only needs a different file name in `PiperLocator`; there is no plug-in system. Windows voices are picked up automatically: install a Hindi voice in Windows Settings > Time & language > Speech and Vaani will list it.
