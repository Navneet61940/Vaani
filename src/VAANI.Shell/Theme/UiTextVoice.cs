using System.Collections.Generic;

namespace VAANI.Shell.Theme;

/// <summary>
/// Voice-honesty texts (mic caption, fault notices, preflight, Settings > Speech) in English, Hindi (Devanagari) and Hinglish (Roman Hindi).
/// UiText is a partial class so this file can merge its keys without touching the big table: C# runs every static field initializer of every
/// part first, then this static constructor.
/// </summary>
public static partial class UiText
{
    static UiText()
    {
        // ---- VX-b mic/notice keys ----
        Add("mic.hearing", "Listening... (hearing you)", "सुन रही हूँ... (आपकी आवाज़ आ रही है)", "Sun rahi hoon... (aapki awaaz aa rahi hai)");
        Add("mic.transcribing", "Transcribing...", "आवाज़ को शब्दों में बदल रही हूँ...", "Awaaz ko shabdon mein badal rahi hoon...");
        Add("mic.nosound", "I cannot hear anything: check that the right microphone ({0}) is selected",
            "मुझे कुछ सुनाई नहीं दे रहा: जाँचें कि सही माइक ({0}) चुना गया है",
            "Mujhe kuch sunai nahi de raha: check karein ki sahi mic ({0}) chuna gaya hai");
        Add("mic.nosound.nodevice", "I cannot hear anything: check that the right microphone is selected",
            "मुझे कुछ सुनाई नहीं दे रहा: जाँचें कि सही माइक चुना गया है",
            "Mujhe kuch sunai nahi de raha: check karein ki sahi mic chuna gaya hai");
        Add("mic.notice.dismiss", "Dismiss this notice", "यह सूचना हटाएँ", "Yeh notice hata dein");
        Add("voice.cannot.stt", "Speech-to-text is not installed: {0}", "बोली को लिखित शब्दों में बदलने वाला मॉडल इंस्टॉल नहीं है: {0}", "Speech-to-text install nahi hai: {0}");
        Add("voice.note", "Voice: {0} {1}", "आवाज़: {0} {1}", "Awaaz: {0} {1}");

        AddFault("MicUnavailable", "The microphone is not available.",
            "माइक उपलब्ध नहीं है।", "Mic available nahi hai.",
            "Check that a microphone is connected, that no other app is using it, and that it is chosen in Settings > Speech. You can keep typing.",
            "जाँचें कि माइक जुड़ा है, कोई दूसरा ऐप उसे इस्तेमाल नहीं कर रहा, और सेटिंग्स > भाषण में वही चुना गया है। आप लिखकर बात जारी रख सकते हैं।",
            "Check karein ki mic juda hai, koi doosra app use nahi kar raha, aur Settings > Speech mein wahi chuna gaya hai. Aap likhkar baat jaari rakh sakte hain.");
        AddFault("MicStartFailed", "The microphone could not be started.",
            "माइक शुरू नहीं हो सका।", "Mic shuru nahi ho saka.",
            "Check that a microphone is connected, that no other app is using it, and that it is chosen in Settings > Speech. You can keep typing.",
            "जाँचें कि माइक जुड़ा है, कोई दूसरा ऐप उसे इस्तेमाल नहीं कर रहा, और सेटिंग्स > भाषण में वही चुना गया है। आप लिखकर बात जारी रख सकते हैं।",
            "Check karein ki mic juda hai, koi doosra app use nahi kar raha, aur Settings > Speech mein wahi chuna gaya hai. Aap likhkar baat jaari rakh sakte hain.");
        AddFault("SttFailed", "I could not turn what you said into text.",
            "आपकी बात मैं शब्दों में नहीं बदल सकी।", "Aapki baat main shabdon mein nahi badal saki.",
            "I am still listening, but until this is fixed your words cannot become text. If no speech model is installed: put a Whisper ggml model on this PC and set its path in Settings > Speech; you can keep typing.",
            "मैं अब भी सुन रही हूँ, पर जब तक यह ठीक नहीं होता आपकी बात शब्द नहीं बन पाएगी। अगर कोई स्पीच मॉडल इंस्टॉल नहीं है: इस पीसी पर Whisper ggml मॉडल रखें और सेटिंग्स > भाषण में उसका पाथ डालें; आप लिखकर बात कर सकते हैं।",
            "Main ab bhi sun rahi hoon, par jab tak yeh theek nahi hota aapki baat shabd nahi ban payegi. Agar koi speech model install nahi hai: is PC par Whisper ggml model rakhein aur Settings > Speech mein uska path daalein; aap likhkar baat kar sakte hain.");
        AddFault("SttNotInstalled", "Speech-to-text is not installed.",
            "बोली को शब्दों में बदलने वाला मॉडल इंस्टॉल नहीं है।", "Speech-to-text install nahi hai.",
            "Put a Whisper ggml model on this PC and set its path in Settings > Speech; you can keep typing.",
            "इस पीसी पर Whisper ggml मॉडल रखें और सेटिंग्स > भाषण में उसका पाथ डालें; आप लिखकर बात कर सकते हैं।",
            "Is PC par Whisper ggml model rakhein aur Settings > Speech mein uska path daalein; aap likhkar baat kar sakte hain.");
        AddFault("SttEmpty", "I heard sound but could not make out words.",
            "मुझे आवाज़ आई पर शब्द समझ नहीं आए।", "Mujhe awaaz aayi par shabd samajh nahi aaye.",
            "Speak closer to the microphone, or type instead.",
            "माइक के पास आकर बोलें, या लिखकर बताएँ।",
            "Mic ke paas aakar bolein, ya likhkar bata dein.");
        AddFault("NoSound", "I cannot hear anything.",
            "मुझे कुछ सुनाई नहीं दे रहा।", "Mujhe kuch sunai nahi de raha.",
            "Check that the right microphone is selected in Settings > Speech and that it is not muted. You can keep typing.",
            "जाँचें कि सेटिंग्स > भाषण में सही माइक चुना गया है और वह म्यूट नहीं है। आप लिखकर बात कर सकते हैं।",
            "Check karein ki Settings > Speech mein sahi mic chuna gaya hai aur woh mute nahi hai. Aap likhkar baat kar sakte hain.");
        AddFault("TtsUnavailable", "I cannot speak.",
            "मैं बोल नहीं सकती।", "Main bol nahi sakti.",
            "My answers are shown as text.",
            "मेरे जवाब लिखे हुए दिखाए जाएँगे।",
            "Mere jawab likhe hue dikhaye jayenge.");
        AddFault("TtsFailed", "The speech engine failed while I was speaking.",
            "बोलते समय स्पीच इंजन रुक गया।", "Bolte samay speech engine ruk gaya.",
            "My answers are shown as text.",
            "मेरे जवाब लिखे हुए दिखाए जाएँगे।",
            "Mere jawab likhe hue dikhaye jayenge.");
        AddFault("TurnFailed", "I could not finish that turn.",
            "मैं वह बात पूरी नहीं कर सकी।", "Main woh baat poori nahi kar saki.",
            "Try again, or type it.",
            "फिर से कोशिश करें, या लिखकर बताएँ।",
            "Dobara koshish karein, ya likhkar bata dein.");
        AddFault("WakeUnavailable", "I could not use the wake word.",
            "मैं जागने वाला शब्द इस्तेमाल नहीं कर सकी।", "Main jagne wala shabd use nahi kar saki.",
            "Say it again, or type it.",
            "फिर से बोलें, या लिखकर बताएँ।",
            "Dobara bolein, ya likhkar bata dein.");
        AddFault("HandsFreeUnavailable", "Hands-free listening is not available.",
            "बिना हाथ लगाए सुनना उपलब्ध नहीं है।", "Bina haath lagaye sunna available nahi hai.",
            "Use push-to-talk, or type.",
            "दबाकर-बोलें बटन इस्तेमाल करें, या लिखें।",
            "Push-to-talk use karein, ya likhein.");
        AddFault("unknown", "A voice problem happened.",
            "आवाज़ में एक समस्या आई।", "Awaaz mein ek problem aayi.",
            "Try again, or type.",
            "फिर से कोशिश करें, या लिखें।",
            "Dobara koshish karein, ya likhein.");
        Add("voice.fault.SttEmpty.hinglish",
            "Note: Hinglish is decoded as Hindi, so the words may be wrong or the confidence low.",
            "ध्यान दें: हिंग्लिश को हिंदी की तरह समझा जाता है, इसलिए शब्द गलत या भरोसा कम हो सकता है।",
            "Dhyan dein: Hinglish ko Hindi ki tarah decode kiya jaata hai, isliye shabd galat ya confidence kam ho sakta hai.");

        // ---- VX-c settings keys ----
        Add("settings.speech.model.label", "Speech-to-text model", "बोली-से-लिखावट मॉडल", "Speech-to-text model");
        Add("settings.speech.model.installed", "Speech-to-text model: installed ({0})", "स्पीच-टू-टेक्स्ट मॉडल: इंस्टॉल है ({0})", "Speech-to-text model: install hai ({0})");
        Add("settings.speech.model.missing", "Speech-to-text model: missing - {0}", "स्पीच-टू-टेक्स्ट मॉडल: नहीं मिला - {0}", "Speech-to-text model: nahi mila - {0}");
        Add("settings.speech.model.invalid", "Speech-to-text model: invalid: {0}", "स्पीच-टू-टेक्स्ट मॉडल: अमान्य: {0}", "Speech-to-text model: invalid: {0}");
        Add("settings.speech.model.runtime", "Speech-to-text model: runtime missing: {0}", "स्पीच-टू-टेक्स्ट मॉडल: रनटाइम नहीं मिला: {0}", "Speech-to-text model: runtime nahi mila: {0}");
        Add("settings.speech.model.unknown", "Speech-to-text model: not known yet - {0}", "स्पीच-टू-टेक्स्ट मॉडल: अभी पता नहीं - {0}", "Speech-to-text model: abhi pata nahi - {0}");
        Add("settings.speech.model.recommended",
            "Recommended model: ggml-large-v3-turbo-q5_0.bin, multilingual, about 574 MB, from https://huggingface.co/ggerganov/whisper.cpp (download it yourself; this app never downloads a model or opens a link)",
            "सुझाया गया मॉडल: ggml-large-v3-turbo-q5_0.bin, बहुभाषी, लगभग 574 MB, https://huggingface.co/ggerganov/whisper.cpp से (इसे आप खुद डाउनलोड करें; यह ऐप कभी मॉडल डाउनलोड नहीं करता और कोई लिंक नहीं खोलता)",
            "Suggested model: ggml-large-v3-turbo-q5_0.bin, multilingual, lagbhag 574 MB, https://huggingface.co/ggerganov/whisper.cpp se (ise aap khud download karein; yeh app kabhi model download nahi karta aur koi link nahi kholta)");
        Add("settings.speech.model.browse", "Browse...", "ढूँढें...", "Browse...");
        Add("settings.speech.model.filter", "Whisper ggml model (*.bin)|*.bin", "Whisper ggml मॉडल (*.bin)|*.bin", "Whisper ggml model (*.bin)|*.bin");
        Add("settings.speech.model.nopicker", "No file dialog is available: type the path instead.", "फ़ाइल चुनने की विंडो उपलब्ध नहीं: पाथ खुद लिखें।", "File dialog available nahi hai: path khud likhein.");
        Add("settings.speech.model.pickfail", "The file dialog failed ({0}): type the path instead.", "फ़ाइल चुनने की विंडो नहीं चली ({0}): पाथ खुद लिखें।", "File dialog nahi chala ({0}): path khud likhein.");

        Add("settings.speech.device.label", "Microphone", "माइक", "Mic");
        Add("settings.speech.device.default", "Default microphone", "डिफ़ॉल्ट माइक", "Default mic");
        Add("settings.speech.device.notfound", "Device {0} (not found)", "डिवाइस {0} (नहीं मिला)", "Device {0} (nahi mila)");
        Add("settings.speech.device.none", "No microphone was found on this PC. Connect one; then reopen Settings.",
            "इस पीसी पर कोई माइक नहीं मिला। एक जोड़ें, फिर सेटिंग्स दोबारा खोलें।", "Is PC par koi mic nahi mila. Ek jodein, phir Settings dobara kholein.");
        Add("settings.speech.device.readfail", "The microphone list could not be read: {0}", "माइक की सूची नहीं पढ़ी जा सकी: {0}", "Mic ki list nahi padhi ja saki: {0}");
        Add("settings.speech.device.savefail", "The microphone choice was not saved: {0}", "माइक का चुनाव सेव नहीं हुआ: {0}", "Mic ka chunav save nahi hua: {0}");

        Add("settings.speech.wake.label", "Always require the wake word \"Vaani\"", "हमेशा जागने वाला शब्द \"वाणी\" ज़रूरी रखें", "Hamesha wake word \"Vaani\" zaroori rakhein");
        Add("settings.speech.wake.help",
            "Off (default): while this window is in front you do not need to say \"Vaani\", just speak. When the window is not in front or is in the tray, the name is always required. Turn this on to require the name in every case.",
            "बंद (डिफ़ॉल्ट): जब यह विंडो सामने हो तब \"वाणी\" कहना ज़रूरी नहीं, बस बोलिए। विंडो सामने न हो या ट्रे में हो तो नाम हमेशा ज़रूरी है। हर स्थिति में नाम ज़रूरी करने के लिए इसे चालू करें।",
            "Off (default): jab yeh window saamne ho tab \"Vaani\" bolna zaroori nahi, bas boliye. Window saamne na ho ya tray mein ho to naam hamesha zaroori hai. Har haal mein naam zaroori karne ke liye ise on karein.");
        Add("settings.speech.wake.savefail", "The wake-word choice was not saved: {0}", "जागने वाले शब्द का चुनाव सेव नहीं हुआ: {0}", "Wake word ka chunav save nahi hua: {0}");

        Add("settings.speech.test.button", "Test speech", "आवाज़ जाँचें", "Speech test karein");
        Add("settings.speech.test.recording", "Recording 3 seconds: please speak now...", "3 सेकंड रिकॉर्ड हो रहा है: अब बोलिए...", "3 second record ho raha hai: ab boliye...");
        Add("settings.speech.test.heard", "Heard: {0}", "सुना: {0}", "Suna: {0}");
        Add("settings.speech.test.low", "Heard, but not sure (confidence {1}): \"{0}\". I would not act on this. Hinglish is decoded as Hindi, so say it again clearly, or type.",
            "सुना, पर पक्का नहीं (भरोसा {1}): \"{0}\"। इस पर मैं कोई काम नहीं करूँगी। हिंग्लिश को हिंदी की तरह समझा जाता है, इसलिए साफ़ दोबारा बोलें, या लिखें।",
            "Suna, par pakka nahi (confidence {1}): \"{0}\". Is par main koi kaam nahi karungi. Hinglish ko Hindi ki tarah decode kiya jaata hai, isliye saaf dobara bolein, ya likhein.");
        Add("settings.speech.test.nospeech", "The microphone recorded, but I could not make out any words.", "माइक ने रिकॉर्ड किया, पर मुझे कोई शब्द समझ नहीं आया।", "Mic ne record kiya, par mujhe koi shabd samajh nahi aaya.");
        Add("settings.speech.test.fail", "Speech test failed: {0}", "आवाज़ की जाँच नहीं हो सकी: {0}", "Speech test fail hua: {0}");

        // ---- speech recognition engine (Whisper / voicemic) ----
        Add("settings.stt.engine.title", "Speech recognition engine", "बोली पहचानने का इंजन", "Speech recognition engine");
        Add("settings.stt.engine.whisper", "Whisper (current): writes the whole sentence after you stop speaking",
            "Whisper (अभी वाला): आपके रुकने के बाद पूरा वाक्य लिखता है",
            "Whisper (abhi wala): aapke rukne ke baad poora sentence likhta hai");
        Add("settings.stt.engine.voicemic", "voicemic (live): words appear while you speak (needs the voicemic Python sidecar on this PC)",
            "voicemic (लाइव): बोलते-बोलते शब्द दिखते हैं (इस PC पर voicemic Python साइडकार चाहिए)",
            "voicemic (live): bolte-bolte shabd dikhte hain (is PC par voicemic Python sidecar chahiye)");
        Add("settings.stt.engine.note", "voicemic gives no confidence score: its text counts as 70% sure, so a sensitive or destructive action heard by voicemic always waits for your typed yes.",
            "voicemic कोई भरोसा-अंक नहीं देता: उसका लिखा 70% पक्का माना जाता है, इसलिए voicemic से सुना कोई संवेदनशील या मिटाने वाला काम हमेशा आपकी लिखी हुई हाँ का इंतज़ार करता है।",
            "voicemic koi confidence score nahi deta: uska likha 70% pakka maana jaata hai, isliye voicemic se suna koi sensitive ya delete karne wala kaam hamesha aapke typed yes ka intezaar karta hai.");
        Add("settings.stt.engine.status.ok", "Engine state: {0}", "इंजन की स्थिति: {0}", "Engine ki sthiti: {0}");
        Add("settings.stt.engine.status.fail", "This engine cannot run now: {0}", "यह इंजन अभी नहीं चल सकता: {0}", "Yeh engine abhi nahi chal sakta: {0}");
        Add("settings.stt.engine.status.unknown", "Engine state unknown: {0}", "इंजन की स्थिति पता नहीं: {0}", "Engine ki sthiti pata nahi: {0}");
        Add("settings.stt.engine.check", "Check engine", "इंजन जाँचें", "Engine check karein");
        // one-time question after the installer set voicemic up (stt.engine never chosen)
        Add("voicemic.question.text", "The live speech engine (voicemic) is set up on this PC: words appear while you speak, in Hindi, English and Hinglish, and your audio stays on this PC. Use the live speech engine (voicemic) for the microphone?",
            "लाइव स्पीच इंजन (voicemic) इस PC पर सेट है: बोलते-बोलते शब्द दिखते हैं, हिन्दी, अंग्रेज़ी और हिंग्लिश में, और आपकी आवाज़ इसी PC पर रहती है। क्या माइक के लिए लाइव स्पीच इंजन (voicemic) इस्तेमाल करें?",
            "Live speech engine (voicemic) is PC par set hai: bolte-bolte shabd dikhte hain, Hindi, English aur Hinglish mein, aur aapki awaaz isi PC par rehti hai. Kya mic ke liye live speech engine (voicemic) use karein?");
        Add("voicemic.btn.yes", "Yes, use voicemic", "हाँ, voicemic इस्तेमाल करें", "Haan, voicemic use karein");
        Add("voicemic.btn.notnow", "Not now", "अभी नहीं", "Abhi nahi");
        Add("voicemic.status.chosen", "voicemic is now the speech engine. {0}", "अब voicemic बोली पहचानने का इंजन है। {0}", "Ab voicemic speech engine hai. {0}");
        Add("voicemic.status.stays_whisper", "Nothing changed: Whisper stays the speech engine. You can switch any time in Settings > Speech.",
            "कुछ नहीं बदला: Whisper ही बोली पहचानने का इंजन रहेगा। सेटिंग्स > Speech में कभी भी बदल सकते हैं।",
            "Kuch nahi badla: Whisper hi speech engine rahega. Settings > Speech mein kabhi bhi badal sakte hain.");

        // ---- voice engine (Windows voice / Piper voice) ----
        Add("settings.voice.engine.title", "Voice engine", "आवाज़ का इंजन", "Awaaz ka engine");
        Add("settings.voice.engine.windows", "Windows voice (the voices installed in Windows; the default)",
            "Windows की आवाज़ (Windows में लगी आवाज़ें; डिफ़ॉल्ट)",
            "Windows ki awaaz (Windows mein lagi awaazein; default)");
        Add("settings.voice.engine.piper", "Piper voice (Hindi, female; optional, installed with setup/Setup-Vaani.ps1 -WithPiperVoice; non-commercial licence, see docs/VOICES.md)",
            "Piper आवाज़ (हिन्दी, महिला; वैकल्पिक, setup/Setup-Vaani.ps1 -WithPiperVoice से इंस्टॉल; गैर-व्यावसायिक लाइसेंस, docs/VOICES.md देखें)",
            "Piper awaaz (Hindi, female; optional, setup/Setup-Vaani.ps1 -WithPiperVoice se install; non-commercial licence, docs/VOICES.md dekhein)");
        Add("settings.voice.test", "Test voice", "आवाज़ जाँचें", "Awaaz test karein");
        Add("settings.voice.test.running", "Speaking a test line...", "जाँच की एक लाइन बोल रही हूँ...", "Test ki ek line bol rahi hoon...");
        Add("settings.voice.test.ok", "Spoken by: {0}. First sound after {1} ms (whole line {2} ms).", "बोलने वाला इंजन: {0}। पहली आवाज़ {1} ms बाद (पूरी लाइन {2} ms)।", "Bolne wala engine: {0}. Pehli awaaz {1} ms baad (poori line {2} ms).");
        Add("settings.voice.test.fail", "Not spoken: {0}", "नहीं बोला गया: {0}", "Nahi bola gaya: {0}");
        Add("settings.voice.test.line", "Hello, main Vaani hoon. Yeh meri awaaz ki jaanch hai.", "नमस्ते, मैं वाणी हूँ। यह मेरी आवाज़ की जाँच है।", "Hello, main Vaani hoon. Yeh meri awaaz ki jaanch hai.");
    }

    private static void Add(string key, string en, string hi, string hinglish)
    {
        Table[key] = (en, hi);
        HinglishTable[key] = hinglish;
    }

    private static void AddFault(string kind, string title, string titleHi, string titleHing, string advice, string adviceHi, string adviceHing)
    {
        Add("voice.fault." + kind + ".title", title, titleHi, titleHing);
        Add("voice.fault." + kind + ".advice", advice, adviceHi, adviceHing);
    }
}
