using System;
using System.Collections.Generic;
using System.Windows.Markup;

namespace VAANI.Shell.Theme;

public enum UiLanguage { English, Hindi, Hinglish }

/// <summary>
/// UI chrome strings in English and Hindi (Devanagari). Set <see cref="Language"/> once before a window is created
/// (command line --lang hi); XAML reads it with {th:Loc key}. A key missing in Hindi falls back to English and a missing key
/// is shown as "[key]" so it is visible, never silently blank. Text the engine produces is never translated here.
/// </summary>
public static partial class UiText
{
    private static UiLanguage _language = UiLanguage.English;
    [ThreadStatic] private static UiLanguage? _threadOverride;

    /// <summary>The UI language. Setting it raises <see cref="LanguageChanged"/> so bound strings (<see cref="LocalizedText"/>) refresh at once.</summary>
    public static UiLanguage Language
    {
        get => _threadOverride ?? _language;
        set { if (_language == value) return; _language = value; RaiseLanguageChanged(); }
    }

    public static event Action? LanguageChanged;

    /// <summary>Number of LanguageChanged handlers that threw. One stale or broken subscriber must never break a language switch for the rest.</summary>
    public static int HandlerFaultCount => System.Threading.Volatile.Read(ref _handlerFaults);
    private static int _handlerFaults;

    private static void RaiseLanguageChanged()
    {
        var handlers = LanguageChanged;
        if (handlers is null) return;
        foreach (var h in handlers.GetInvocationList())
        {
            try { ((Action)h)(); }
            catch (Exception ex)
            {
                System.Threading.Interlocked.Increment(ref _handlerFaults);
                System.Diagnostics.Trace.WriteLine("UiText.LanguageChanged handler failed: " + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }

    /// <summary>Makes <paramref name="language"/> the UI language for the CURRENT THREAD only until disposed (tests: no cross-test leakage).</summary>
    public static IDisposable OverrideForCurrentThread(UiLanguage language)
    {
        var prev = _threadOverride; _threadOverride = language;
        return new Restore(() => _threadOverride = prev);
    }

    private sealed class Restore : IDisposable
    {
        private Action? _a; public Restore(Action a) => _a = a;
        public void Dispose() { _a?.Invoke(); _a = null; }
    }

    private static readonly Dictionary<string, (string En, string Hi)> Table = new()
    {
        ["rail.talk"] = ("Talk", "बातचीत"),
        ["rail.research"] = ("Research", "खोज"),
        ["rail.screen"] = ("Screen", "स्क्रीन"),
        ["rail.memory"] = ("Memory", "याददाश्त"),
        ["rail.settings"] = ("Settings", "सेटिंग्स"),
        ["work.title"] = ("Work", "काम"),
        ["work.empty"] = ("Nothing is running right now.", "अभी कुछ नहीं चल रहा।"),
        ["work.stop"] = ("Stop", "रोकें"),
        ["work.took"] = ("took ", "लगा समय: "),
        ["send"] = ("Send", "भेजें"),
        ["attach"] = ("Attach a file or folder", "फ़ाइल या फ़ोल्डर जोड़ें"),
        ["attach.file"] = ("Attach a file…", "फ़ाइल चुनें…"),
        ["attach.folder"] = ("Attach a folder…", "फ़ोल्डर चुनें…"),
        ["stopall"] = ("Stop all", "सब रोकें"),
        ["presence.collapse"] = ("Collapse", "छोटा करें"),
        ["presence.expand"] = ("Show Vaani", "वाणी दिखाएँ"),
        ["presence.tip"] = ("Collapse or show the presence (Ctrl+Shift+P)", "उपस्थिति छोटी या बड़ी करें (Ctrl+Shift+P)"),
        ["empty.title"] = ("Say something", "कुछ बोलिए"),
        ["empty.sub"] = ("in Hindi, English or Hinglish", "हिंदी, अंग्रेज़ी या हिंग्लिश में"),
        ["empty.hint"] = ("Type below, or press the microphone. Ctrl+K jumps to the message box.", "नीचे लिखिए, या माइक दबाइए। Ctrl+K से संदेश बॉक्स पर पहुँचें।"),
        ["input.placeholder"] = ("Type here, or press the microphone", "यहाँ लिखिए, या माइक दबाइए"),
        ["turn.you"] = ("You", "आप"),
        ["turn.vaani"] = ("Vaani", "वाणी"),
        ["turn.done"] = ("Done", "हो गया"),
        ["turn.undo"] = ("Undo", "वापस करें"),
        ["turn.why"] = ("why", "क्यों"),
        ["turn.copy"] = ("Copy", "कॉपी करें"),
        ["turn.copied"] = ("Copied the whole text.", "पूरा टेक्स्ट कॉपी हो गया।"),
        ["turn.copy.failed"] = ("Could not copy (the clipboard is busy).", "कॉपी नहीं हो पाया (क्लिपबोर्ड व्यस्त है)।"),
        ["turn.noted"] = ("noted", "नोट किया"),
        ["turn.working"] = ("Working", "काम जारी"),
        ["ribbon.brain.self"] = ("brain: self", "दिमाग़: अपना"),
        ["ribbon.brain.big"] = ("brain: big", "दिमाग़: बड़ा"),
        ["ribbon.brain.na"] = ("brain: not available yet", "दिमाग़: अभी उपलब्ध नहीं"),
        ["ribbon.provider.na"] = ("provider: not available yet", "प्रदाता: अभी उपलब्ध नहीं"),
        ["ribbon.provider.off"] = ("provider: off", "प्रदाता: बंद"),
        ["ribbon.provider"] = ("provider: {0}", "प्रदाता: {0}"),
        ["ribbon.privacy.na"] = ("privacy: not available yet", "गोपनीयता: अभी उपलब्ध नहीं"),
        ["ribbon.privacy.local"] = ("privacy: stays on your machine", "गोपनीयता: आपकी मशीन पर ही"),
        ["ribbon.privacy.left"] = ("privacy: this request left your machine", "गोपनीयता: यह अनुरोध आपकी मशीन से बाहर गया"),
        ["research.title"] = ("Research", "खोज"),
        ["research.sub"] = ("Finished background work from this session, with what it found.", "इस सत्र का पूरा हुआ काम और उसके नतीजे।"),
        ["research.empty.title"] = ("No research yet", "अभी कोई खोज नहीं"),
        ["research.empty.sub"] = ("Ask her to look something up. When the work finishes, its result appears here.", "उनसे कुछ खोजने को कहिए। काम पूरा होते ही नतीजा यहाँ दिखेगा।"),
        ["research.limit"] = ("Only this session is listed. A saved research library is not connected yet.", "सिर्फ़ यही सत्र दिखता है। सहेजी हुई खोज की लाइब्रेरी अभी जुड़ी नहीं है।"),
        ["memory.title"] = ("Memory", "याददाश्त"),
        ["memory.sub"] = ("What she has noted for you.", "उसने आपके लिए जो नोट किया है।"),
        ["memory.empty.title"] = ("Nothing noted yet", "अभी कुछ नोट नहीं हुआ"),
        ["memory.empty.sub"] = ("Tell her something to remember. It shows up here and as a small 'noted' chip in Talk.", "उसे कुछ याद रखने को कहिए। वह यहाँ और बातचीत में छोटे 'नोट किया' चिप में दिखेगा।"),
        ["memory.limit"] = ("Saved notes are listed, newest first. Keys, passwords and codes are never stored in a note.", "सहेजे गए नोट नए से पुराने क्रम में दिखते हैं। कुंजी, पासवर्ड और कोड नोट में कभी सहेजे नहीं जाते।"),
        ["memory.search"] = ("Search notes", "नोट खोजें"),
        ["memory.nomatch"] = ("No note matches this search.", "इस खोज से कोई नोट नहीं मिला।"),
        ["memory.edit"] = ("Edit", "बदलें"),
        ["memory.delete"] = ("Delete", "मिटाएँ"),
        ["memory.save"] = ("Save", "सहेजें"),
        ["memory.cannot"] = ("This line is only from this session; it is not a saved note.", "यह पंक्ति सिर्फ़ इस सत्र की है; सहेजा हुआ नोट नहीं।"),
        ["memory.empty.note"] = ("A note cannot be empty. Delete it instead.", "नोट खाली नहीं हो सकता। चाहें तो उसे मिटा दें।"),
        ["memory.gone"] = ("That note no longer exists.", "वह नोट अब मौजूद नहीं है।"),
        ["memory.unavailable"] = ("The saved notes could not be read: {0}", "सहेजे गए नोट पढ़े नहीं जा सके: {0}"),
        ["sample.badge"] = ("SAMPLE DATA - screenshot mode", "नमूना डेटा - स्क्रीनशॉट मोड"),
         ["settings.title"] = ("Settings", "सेटिंग्स"),
        ["settings.providers.title"] = ("Big brain providers", "बड़े दिमाग़ वाले प्रदाता"),
        ["settings.providers.help"] = ("Everything runs on this machine by default. A provider is used only when you switch it on, and the ribbon then shows when a request left your machine.", "सब कुछ डिफ़ॉल्ट रूप से इसी मशीन पर चलता है। प्रदाता तभी इस्तेमाल होता है जब आप उसे चालू करें, और रिबन दिखाता है कि कब कोई अनुरोध आपकी मशीन से बाहर गया।"),
        ["settings.providers.none"] = ("No outside providers are connected.", "कोई बाहरी प्रदाता जुड़ा नहीं है।"),
        ["settings.provider.use"] = ("Use {0}", "{0} इस्तेमाल करें"),
        ["settings.provider.note"] = ("Off by default. Turning it on may send requests off this machine.", "डिफ़ॉल्ट रूप से बंद। चालू करने पर अनुरोध इस मशीन से बाहर जा सकते हैं।"),
        ["settings.provider.price"] = ("Price per 1M tokens: in {0} / out {1}", "प्रति 10 लाख टोकन कीमत: इनपुट {0} / आउटपुट {1}"),
        ["settings.provider.price.unset"] = ("Price not set. A monthly cap cannot be enforced without one.", "कीमत तय नहीं है। कीमत के बिना मासिक सीमा लागू नहीं हो सकती।"),
        ["settings.provider.key.set"] = ("Key saved (encrypted for this Windows user)", "कुंजी सहेजी गई (इस Windows उपयोगकर्ता के लिए एन्क्रिप्टेड)"),
        ["settings.provider.key.unset"] = ("No key saved yet", "अभी कोई कुंजी सहेजी नहीं गई"),
        ["settings.provider.key.label"] = ("API key (never shown again)", "API कुंजी (दोबारा नहीं दिखेगी)"),
        ["settings.provider.key.save"] = ("Save key", "कुंजी सहेजें"),
        ["settings.provider.key.saved"] = ("Key saved. It is stored encrypted and is never shown again.", "कुंजी सहेज ली गई। वह एन्क्रिप्ट होकर रहती है और दोबारा नहीं दिखती।"),
        ["settings.provider.key.empty"] = ("Type or paste the key first.", "पहले कुंजी लिखिए या पेस्ट कीजिए।"),
        ["settings.provider.model"] = ("Model id", "मॉडल आईडी"),
        ["settings.provider.price.in"] = ("Price in (per 1M)", "इनपुट कीमत (प्रति 10 लाख)"),
        ["settings.provider.price.out"] = ("Price out (per 1M)", "आउटपुट कीमत (प्रति 10 लाख)"),
        ["settings.provider.terms.save"] = ("Save model and price", "मॉडल और कीमत सहेजें"),
        ["settings.provider.terms.saved"] = ("Model and price saved.", "मॉडल और कीमत सहेज ली गई।"),
        ["settings.provider.terms.bad"] = ("The price must be a number, zero or more.", "कीमत एक संख्या होनी चाहिए, शून्य या उससे ज़्यादा।"),
        ["settings.cap.title"] = ("Monthly spending cap", "मासिक ख़र्च सीमा"),
        ["settings.cap.value"] = ("Monthly cap: {0}", "मासिक सीमा: {0}"),
        ["settings.cap.none"] = ("No monthly cap is set", "कोई मासिक सीमा तय नहीं है"),
        ["settings.cap.spent"] = ("Spent this month: {0}", "इस महीने का ख़र्च: {0}"),
        ["settings.cap.save"] = ("Save cap", "सीमा सहेजें"),
        ["settings.cap.saved"] = ("Monthly cap saved.", "मासिक सीमा सहेज ली गई।"),
        ["settings.cap.bad"] = ("The cap must be a number, zero or more (leave empty for no cap).", "सीमा एक संख्या होनी चाहिए (सीमा हटाने के लिए खाली छोड़ें)।"),
        ["settings.cap.label"] = ("Cap (empty = none)", "सीमा (खाली = कोई नहीं)"),
        ["settings.language.title"] = ("Reply language", "जवाब की भाषा"),
        ["settings.language.help"] = ("She listens and replies in this language. Hinglish is the default.", "वह इसी भाषा में सुनती और जवाब देती है। हिंग्लिश पहले से चुनी होती है।"),
        ["settings.language.hinglish"] = ("Hinglish", "हिंग्लिश (Hinglish)"),
        ["settings.language.hi"] = ("Hindi", "हिन्दी (Hindi)"),
        ["settings.language.en"] = ("English", "अंग्रेज़ी (English)"),
        ["settings.ui.title"] = ("Display language", "स्क्रीन की भाषा"),
        ["settings.ui.help"] = ("The language of the menus and labels. It changes at once and is remembered.", "मेनू और लेबल की भाषा। यह तुरंत बदलती है और याद रखी जाती है।"),
        ["settings.ui.en"] = ("English", "अंग्रेज़ी (English)"),
        ["settings.ui.hi"] = ("Hindi (हिन्दी)", "हिन्दी (Hindi)"),
        ["settings.ui.hinglish"] = ("Hinglish", "हिंग्लिश (Hinglish)"),
        ["settings.tray.label"] = ("Closing the window keeps Vaani running in the tray (off by default). Quit from the tray menu.", "विंडो बंद करने पर वाणी ट्रे में चलती रहे (डिफ़ॉल्ट रूप से बंद)। बाहर निकलने के लिए ट्रे मेनू का उपयोग करें।"),
        ["settings.level3.title"] = ("Permissions", "अनुमतियाँ"),
        ["settings.level3.label"] = ("Allow level 3 actions: things that change your computer. Off by default; each action still shows why it was done.", "लेवल 3 कार्यों की अनुमति दें: जो आपके कंप्यूटर में बदलाव करते हैं। डिफ़ॉल्ट रूप से बंद; हर कार्य फिर भी बताता है कि क्यों किया गया।"),
        ["settings.level3.failed"] = ("Level 3 could not be applied: {0}", "लेवल 3 लागू नहीं हो सका: {0}"),
        ["settings.speech.title"] = ("Speech", "आवाज़"),
        ["settings.speech.help"] = ("Speech runs on this machine. The model files are chosen here; nothing is downloaded for you.", "आवाज़ इसी मशीन पर चलती है। मॉडल फ़ाइलें यहाँ चुनी जाती हैं; आपके लिए कुछ डाउनलोड नहीं होता।"),
        ["settings.speech.stt.path"] = ("Whisper speech-to-text model file (stt.model.path)", "Whisper बोली-से-लिखाई मॉडल फ़ाइल (stt.model.path)"),
        ["settings.speech.embed.path"] = ("Embeddings model file (embeddings.model.path)", "एम्बेडिंग मॉडल फ़ाइल (embeddings.model.path)"),
        ["settings.speech.path.save"] = ("Save paths", "पथ सहेजें"),
        ["settings.speech.path.saved"] = ("Paths saved. Engines read them the next time they start.", "पथ सहेज लिए गए। इंजन अगली बार शुरू होने पर इन्हें पढ़ेंगे।"),
        ["settings.speech.path.bad"] = ("That file does not exist: {0}", "वह फ़ाइल मौजूद नहीं है: {0}"),
        ["settings.speech.engine.stt"] = ("Speech-to-text", "बोली से लिखाई"),
        ["settings.speech.engine.tts"] = ("Text-to-speech", "लिखे से बोली"),
        ["settings.speech.engine.mic"] = ("Microphone", "माइक्रोफ़ोन"),
        ["settings.speech.engine.ready"] = ("ready", "तैयार"),
        ["settings.speech.engine.na"] = ("not available yet: {0}", "अभी उपलब्ध नहीं: {0}"),
        ["settings.speech.status.unknown"] = ("Engine status is not connected yet.", "इंजन की स्थिति अभी जुड़ी नहीं है।"),
        ["settings.speech.voices"] = ("Installed voices", "इंस्टॉल की गई आवाज़ें"),
        ["settings.speech.voices.none"] = ("not available yet: no voices were reported", "अभी उपलब्ध नहीं: कोई आवाज़ नहीं मिली"),
        ["settings.avatar.title"] = ("Avatar", "अवतार"),
        ["settings.avatar.capability"] = ("Her face is a simple placeholder until a VRM model is loaded.", "जब तक कोई VRM मॉडल लोड नहीं होता, उसका चेहरा एक सादा प्लेसहोल्डर है।"),
        ["settings.about.title"] = ("About", "परिचय"),
        ["settings.about.text"] = ("Vaani is an AI assistant, not a person. It runs on this machine; a bigger model is used only when you switch a provider on.", "वाणी एक AI सहायक है, इंसान नहीं। यह इसी मशीन पर चलती है; बड़ा मॉडल तभी इस्तेमाल होता है जब आप कोई प्रदाता चालू करें।"),
        ["settings.about.interim"] = ("interim avatar", "अंतरिम अवतार"),
        ["settings.saved.fail"] = ("settings were not saved - {0}", "सेटिंग्स सहेजी नहीं गईं - {0}"),
        ["settings.secret.fail"] = ("The key was not saved - {0}", "कुंजी सहेजी नहीं गई - {0}"),
        ["settings.automation.ui"] = ("Display language", "स्क्रीन की भाषा"),
        ["settings.automation.language"] = ("Language", "भाषा"),
        ["settings.automation.level3"] = ("Allow level 3 actions", "लेवल 3 कार्यों की अनुमति"),
        ["settings.automation.about"] = ("About Vaani", "वाणी के बारे में"),
        ["settings.automation.stt"] = ("Whisper model file", "Whisper मॉडल फ़ाइल"),
        ["settings.automation.embed"] = ("Embeddings model file", "एम्बेडिंग मॉडल फ़ाइल"),
        ["settings.automation.key"] = ("API key for {0}", "{0} के लिए API कुंजी"),
        ["settings.automation.model"] = ("Model id for {0}", "{0} का मॉडल आईडी"),
        ["settings.automation.pricein"] = ("Input price for {0}", "{0} की इनपुट कीमत"),
        ["settings.automation.priceout"] = ("Output price for {0}", "{0} की आउटपुट कीमत"),
        ["settings.automation.cap"] = ("Monthly cap", "मासिक सीमा"),
        ["screen.title"] = ("Screen Lens", "स्क्रीन लेंस"),
        ["screen.help"] = ("When on, she can point at things on your screen and explain them. The highlights are drawn by a separate see-through window; nothing is clicked for you.", "चालू होने पर वह आपकी स्क्रीन पर चीज़ों की ओर इशारा करके समझा सकती है। हाइलाइट एक अलग पारदर्शी विंडो में बनते हैं; आपके लिए कुछ भी क्लिक नहीं होता।"),
        ["screen.on"] = ("Screen Lens is on", "स्क्रीन लेंस चालू है"),
        ["screen.off"] = ("Screen Lens is off", "स्क्रीन लेंस बंद है"),
        ["screen.switch"] = ("Screen Lens on or off", "स्क्रीन लेंस चालू या बंद"),
        ["screen.last"] = ("Last explanation", "पिछली व्याख्या"),
        ["screen.last.name"] = ("Last screen explanation", "स्क्रीन की पिछली व्याख्या"),
        ["settings.provider.model.bad"] = ("The model id must be one word of printable characters, no spaces or line breaks, at most 128 characters.", "मॉडल आईडी एक शब्द होना चाहिए: छापने योग्य अक्षर, बिना खाली जगह या नई पंक्ति के, ज़्यादा से ज़्यादा 128 अक्षर।"),
        ["mic.off"] = ("Mic off", "माइक बंद"),
        ["mic.off.why"] = ("Mic off - {0}", "माइक बंद - {0}"),
        ["mic.listening"] = ("Listening...", "सुन रही हूँ..."),
        ["mic.heard"] = ("Heard", "सुना"),
        ["mic.heard.words"] = ("Heard: {0}", "सुना: {0}"),
        ["avatar.diag"] = ("Avatar details (for support)", "अवतार का ब्यौरा (सहायता के लिए)"),
        ["settings.avatar.model.title"] = ("Avatar model", "अवतार मॉडल"),
        ["settings.avatar.model.help"] = ("Pick a VRM file (.vrm) for her look. Leave it empty to use the first .vrm in your Vaani avatar folder, or the built-in clay bust when there is none.", "उसके रूप के लिए एक VRM फ़ाइल (.vrm) चुनें। खाली छोड़ने पर आपके वाणी अवतार फ़ोल्डर की पहली .vrm इस्तेमाल होगी, और कोई न हो तो बनी-बनाई मिट्टी की प्रतिमा।"),
        ["settings.avatar.model.path"] = ("VRM model file (avatar.model.path)", "VRM मॉडल फ़ाइल (avatar.model.path)"),
        ["settings.avatar.model.browse"] = ("Browse...", "खोजें..."),
        ["settings.avatar.model.clear"] = ("Clear", "हटाएँ"),
        ["settings.avatar.model.apply"] = ("Apply", "लागू करें"),
        ["settings.avatar.model.loaded"] = ("Loaded: {0}", "लोड हुआ: {0}"),
        ["settings.avatar.model.licence"] = ("Licence: {0}", "लाइसेंस: {0}"),
        ["settings.avatar.model.author"] = ("Author: {0}", "रचयिता: {0}"),
        ["settings.avatar.model.none"] = ("No VRM model is loaded. The built-in clay bust is shown.", "कोई VRM मॉडल लोड नहीं है। बनी-बनाई मिट्टी की प्रतिमा दिख रही है।"),
        ["settings.avatar.model.fail"] = ("This avatar file cannot be used: {0}", "यह अवतार फ़ाइल इस्तेमाल नहीं हो सकती: {0}"),
        ["settings.avatar.model.bad"] = ("That path cannot be used: {0}", "यह पथ इस्तेमाल नहीं हो सकता: {0}"),
        ["settings.avatar.model.saved"] = ("Avatar model saved.", "अवतार मॉडल सहेजा गया।"),
        ["settings.avatar.model.cleared"] = ("Avatar model cleared.", "अवतार मॉडल हटा दिया गया।"),
        ["settings.avatar.latency.label"] = ("Lip-sync timing in ms (-125 to +45, 0 = as spoken)", "होंठ-सिंक का समय, मिलीसेकंड में (-125 से +45, 0 = जैसा बोला गया)"),
        ["settings.avatar.latency.bad"] = ("Enter a whole number from -125 to +45.", "-125 से +45 के बीच पूरी संख्या लिखिए।"),
        ["settings.avatar.quality.label"] = ("Hologram quality", "होलोग्राम की गुणवत्ता"),
        ["settings.avatar.quality.low"] = ("Low", "कम"),
        ["settings.avatar.quality.medium"] = ("Medium", "मध्यम"),
        ["settings.avatar.quality.high"] = ("High", "उच्च"),
        ["settings.avatar.reduce"] = ("Reduce motion (calmer hologram: less flicker and rain)", "गति कम करें (शांत होलोग्राम: कम झिलमिल और कोड-बारिश)"),
        ["settings.avatar.automation.path"] = ("Avatar model file", "अवतार मॉडल फ़ाइल"),
        ["settings.avatar.automation.latency"] = ("Lip-sync timing in milliseconds", "होंठ-सिंक का समय मिलीसेकंड में"),
        ["settings.avatar.automation.quality"] = ("Hologram quality", "होलोग्राम की गुणवत्ता"),
        ["settings.avatar.automation.reduce"] = ("Reduce motion", "गति कम करें"),
        ["about.avatar.portrait"] = ("Avatar: {0} (your own picture, animated)", "अवतार: {0} (आपकी अपनी तस्वीर, चलती हुई)"),
        ["avatar.diag.portrait"] = ("model: {0}", "मॉडल: {0}"),
        ["settings.avatar.style.photo"] = ("Photo portrait", "फ़ोटो पोर्ट्रेट"),
        ["settings.avatar.style.scan"] = ("3D scan", "3D स्कैन"),
        ["settings.avatar.style.builtin"] = ("Built-in", "बना-बनाया"),
        ["settings.avatar.style.code"] = ("Code hologram", "कोड होलोग्राम"),
        ["settings.avatar.framing.auto"] = ("Auto (close-up while she speaks)", "अपने-आप (बोलते समय क्लोज़-अप)"),
        ["settings.avatar.framing.full"] = ("Full body", "पूरा शरीर"),
        ["settings.avatar.framing.bust"] = ("Head and shoulders", "सिर और कंधे"),
        ["settings.avatar.framing.codeonly"] = ("The framing applies to the Code hologram only.", "यह फ़्रेमिंग केवल कोड होलोग्राम पर लागू होती है।"),
        ["settings.avatar.automation.framing"] = ("Code hologram framing", "कोड होलोग्राम की फ़्रेमिंग"),
        ["settings.avatar.automation.style"] = ("Avatar style", "अवतार की शैली"),
        ["settings.avatar.look.hologram"] = ("Hologram smoke", "होलोग्राम धुआँ"),
        ["settings.avatar.look.natural"] = ("Natural", "प्राकृतिक"),
        ["settings.avatar.look.photoonly"] = ("The look applies to the photo portrait only.", "यह रूप केवल फ़ोटो पोर्ट्रेट पर लागू होता है।"),
        ["settings.avatar.automation.look"] = ("Avatar look", "अवतार का रूप"),
        ["about.avatar.vrm"] = ("Avatar: {0} (VRM) - {1}", "अवतार: {0} (VRM) - {1}"),
        ["about.avatar.licence.unknown"] = ("licence not stated by the model", "मॉडल ने लाइसेंस नहीं बताया"),
        ["about.avatar.clay"] = ("Avatar: built-in clay bust (no VRM model loaded)", "अवतार: बनी-बनाई मिट्टी की प्रतिमा (कोई VRM मॉडल लोड नहीं)"),
        ["avatar.diag.model"] = ("model: {0} (VRM)", "मॉडल: {0} (VRM)"),
        ["avatar.diag.clay"] = ("model: built-in clay bust", "मॉडल: बनी-बनाई मिट्टी की प्रतिमा"),
        ["avatar.diag.lipsync.real"] = ("lip-sync: viseme timeline", "होंठ-सिंक: विसीम समय-रेखा"),
        ["avatar.diag.lipsync.approx"] = ("lip-sync: approximate (no viseme data)", "होंठ-सिंक: अनुमानित (विसीम डेटा नहीं)"),
        ["avatar.diag.lipsync.idle"] = ("lip-sync: waiting for the first spoken reply", "होंठ-सिंक: पहले बोले गए जवाब का इंतज़ार"),
        ["avatar.diag.gaps"] = ("expressions missing in this model: {0}", "इस मॉडल में ये भाव नहीं हैं: {0}"),
        ["avatar.diag.failure"] = ("model not used: {0}", "मॉडल इस्तेमाल नहीं हुआ: {0}"),
    };

    /// <summary>Hinglish (Roman Hindi) text for the keys that have it; every other key shows its English text in Hinglish mode.</summary>
    private static readonly Dictionary<string, string> HinglishTable = new()
    {
        ["settings.title"] = "Settings",
        ["settings.providers.title"] = "Bade dimaag wale providers",
        ["settings.providers.help"] = "Sab kuch default mein isi machine par chalta hai. Provider tabhi use hota hai jab aap use on karein, aur ribbon dikhata hai ki kab koi request aapki machine se bahar gayi.",
        ["settings.providers.none"] = "Koi bahari provider juda nahi hai.",
        ["settings.provider.use"] = "{0} use karein",
        ["settings.provider.note"] = "Default mein off. On karne par requests is machine se bahar ja sakti hain.",
        ["settings.provider.price"] = "Per 10 lakh token price: input {0} / output {1}",
        ["settings.provider.price.unset"] = "Price set nahi hai. Price ke bina monthly cap lagu nahi ho sakta.",
        ["settings.provider.key.set"] = "Key save hai (is Windows user ke liye encrypted)",
        ["settings.provider.key.unset"] = "Abhi koi key save nahi hai",
        ["settings.provider.key.label"] = "API key (dobara nahi dikhegi)",
        ["settings.provider.key.save"] = "Key save karein",
        ["settings.provider.key.saved"] = "Key save ho gayi. Woh encrypted rehti hai aur dobara nahi dikhti.",
        ["settings.provider.key.empty"] = "Pehle key likhein ya paste karein.",
        ["settings.provider.model"] = "Model id",
        ["settings.provider.price.in"] = "Input price (per 10 lakh)",
        ["settings.provider.price.out"] = "Output price (per 10 lakh)",
        ["settings.provider.terms.save"] = "Model aur price save karein",
        ["settings.provider.terms.saved"] = "Model aur price save ho gaye.",
        ["settings.provider.terms.bad"] = "Price ek number hona chahiye, zero ya usse zyada.",
        ["settings.cap.title"] = "Monthly kharch limit",
        ["settings.cap.value"] = "Monthly cap: {0}",
        ["settings.cap.none"] = "Koi monthly cap set nahi hai",
        ["settings.cap.spent"] = "Is mahine ka kharch: {0}",
        ["settings.cap.save"] = "Cap save karein",
        ["settings.cap.saved"] = "Monthly cap save ho gaya.",
        ["settings.cap.bad"] = "Cap ek number hona chahiye (cap hatane ke liye khali chhodein).",
        ["settings.cap.label"] = "Cap (khali = koi nahi)",
        ["settings.language.title"] = "Jawab ki bhasha",
        ["settings.language.help"] = "Woh isi bhasha mein sunti aur jawab deti hai. Hinglish pehle se chuni hoti hai.",
        ["settings.language.hinglish"] = "Hinglish",
        ["settings.language.hi"] = "Hindi",
        ["settings.language.en"] = "English",
        ["settings.ui.title"] = "Screen ki bhasha",
        ["settings.ui.help"] = "Menu aur labels ki bhasha. Yeh turant badalti hai aur yaad rakhi jaati hai.",
        ["settings.ui.en"] = "English",
        ["settings.ui.hi"] = "Hindi (हिन्दी)",
        ["settings.ui.hinglish"] = "Hinglish",
        ["settings.tray.label"] = "Window band karne par Vaani tray mein chalti rahe (default mein off). Band karne ke liye tray menu se Quit karein.",
        ["settings.level3.title"] = "Permissions",
        ["settings.level3.label"] = "Level 3 actions ki permission dein: jo aapke computer mein badlav karte hain. Default mein off; har action phir bhi batata hai ki kyun kiya gaya.",
        ["settings.level3.failed"] = "Level 3 lagu nahi ho saka: {0}",
        ["settings.speech.title"] = "Awaaz",
        ["settings.speech.help"] = "Awaaz isi machine par chalti hai. Model files yahan chuni jaati hain; aapke liye kuch download nahi hota.",
        ["settings.speech.stt.path"] = "Whisper speech-to-text model file (stt.model.path)",
        ["settings.speech.embed.path"] = "Embeddings model file (embeddings.model.path)",
        ["settings.speech.path.save"] = "Paths save karein",
        ["settings.speech.path.saved"] = "Paths save ho gaye. Engines agli baar start hone par inhe padhenge.",
        ["settings.speech.path.bad"] = "Woh file maujood nahi hai: {0}",
        ["settings.speech.engine.stt"] = "Speech-to-text",
        ["settings.speech.engine.tts"] = "Text-to-speech",
        ["settings.speech.engine.mic"] = "Microphone",
        ["settings.speech.engine.ready"] = "ready",
        ["settings.speech.engine.na"] = "abhi available nahi: {0}",
        ["settings.speech.status.unknown"] = "Engine ki sthiti abhi juddi nahi hai.",
        ["settings.speech.voices"] = "Install ki hui awaazein",
        ["settings.speech.voices.none"] = "abhi available nahi: koi awaaz nahi mili",
        ["settings.avatar.title"] = "Avatar",
        ["settings.avatar.capability"] = "Jab tak koi VRM model load nahi hota, uska chehra ek simple placeholder hai.",
        ["settings.about.title"] = "Parichay",
        ["settings.about.text"] = "Vaani ek AI assistant hai, insaan nahi. Yeh isi machine par chalti hai; bada model tabhi use hota hai jab aap koi provider on karein.",
        ["settings.about.interim"] = "interim avatar",
        ["settings.saved.fail"] = "settings save nahi hui - {0}",
        ["settings.secret.fail"] = "Key save nahi hui - {0}",
        ["settings.automation.ui"] = "Screen ki bhasha",
        ["settings.automation.language"] = "Bhasha",
        ["settings.automation.level3"] = "Level 3 actions ki permission",
        ["settings.automation.about"] = "Vaani ke baare mein",
        ["settings.automation.stt"] = "Whisper model file",
        ["settings.automation.embed"] = "Embeddings model file",
        ["settings.automation.key"] = "{0} ke liye API key",
        ["settings.automation.model"] = "{0} ka model id",
        ["settings.automation.pricein"] = "{0} ki input price",
        ["settings.automation.priceout"] = "{0} ki output price",
        ["settings.automation.cap"] = "Monthly cap",
        ["screen.title"] = "Screen Lens",
        ["screen.help"] = "On hone par woh aapki screen par cheezon ki taraf ishara karke samjha sakti hai. Highlights ek alag transparent window mein bante hain; aapke liye kuch bhi click nahi hota.",
        ["screen.on"] = "Screen Lens on hai",
        ["screen.off"] = "Screen Lens off hai",
        ["screen.switch"] = "Screen Lens on ya off",
        ["screen.last"] = "Pichhli vyakhya",
        ["screen.last.name"] = "Screen ki pichhli vyakhya",
        // Wave 7 (EXD-15): the main window (rail, work panel, input, ribbon, research, memory) in Hinglish too.
        ["rail.talk"] = "Baat-cheet",
        ["rail.research"] = "Khoj",
        ["rail.screen"] = "Screen",
        ["rail.memory"] = "Yaaddaasht",
        ["rail.settings"] = "Settings",
        ["work.title"] = "Kaam",
        ["work.empty"] = "Abhi kuch nahi chal raha.",
        ["work.stop"] = "Rokein",
        ["work.took"] = "laga samay: ",
        ["send"] = "Bhejein",
        ["attach"] = "File ya folder jodein",
        ["attach.file"] = "File chunein…",
        ["attach.folder"] = "Folder chunein…",
        ["stopall"] = "Sab rokein",
        ["presence.collapse"] = "Chhota karein",
        ["presence.expand"] = "Vaani dikhayein",
        ["presence.tip"] = "Presence chhota ya bada karein (Ctrl+Shift+P)",
        ["empty.title"] = "Kuch boliye",
        ["empty.sub"] = "Hindi, English ya Hinglish mein",
        ["empty.hint"] = "Neeche likhiye, ya mic dabaiye. Ctrl+K se message box par pahunchein.",
        ["input.placeholder"] = "Yahan likhiye, ya mic dabaiye",
        ["turn.you"] = "Aap",
        ["turn.vaani"] = "Vaani",
        ["turn.done"] = "Ho gaya",
        ["turn.undo"] = "Wapas karein",
        ["turn.why"] = "kyun",
        ["turn.copy"] = "Copy karein",
        ["turn.copied"] = "Poora text copy ho gaya.",
        ["turn.copy.failed"] = "Copy nahi ho paya (clipboard busy hai).",
        ["turn.noted"] = "note kiya",
        ["turn.working"] = "Kaam jaari",
        ["ribbon.brain.self"] = "dimaag: apna",
        ["ribbon.brain.big"] = "dimaag: bada",
        ["ribbon.brain.na"] = "dimaag: abhi available nahi",
        ["ribbon.provider.na"] = "provider: abhi available nahi",
        ["ribbon.provider.off"] = "provider: off",
        ["ribbon.provider"] = "provider: {0}",
        ["ribbon.privacy.na"] = "privacy: abhi available nahi",
        ["ribbon.privacy.local"] = "privacy: aapki machine par hi",
        ["ribbon.privacy.left"] = "privacy: yeh request aapki machine se bahar gayi",
        ["research.title"] = "Khoj",
        ["research.sub"] = "Is session ka poora hua kaam aur uske nateeje.",
        ["research.empty.title"] = "Abhi koi khoj nahi",
        ["research.empty.sub"] = "Unse kuch khojne ko kahiye. Kaam poora hote hi nateeja yahan dikhega.",
        ["research.limit"] = "Sirf yahi session dikhta hai. Saheji hui khoj ki library abhi juddi nahi hai.",
        ["memory.search"] = "Note khojiye",
        ["memory.nomatch"] = "Is khoj se koi note nahi mila.",
        ["memory.edit"] = "Badliye",
        ["memory.delete"] = "Mitaiye",
        ["memory.save"] = "Save kijiye",
        ["memory.cannot"] = "Yeh line sirf is session ki hai; saheja hua note nahi hai.",
        ["memory.empty.note"] = "Note khali nahi ho sakta. Chahein to use mita dijiye.",
        ["memory.gone"] = "Woh note ab maujood nahi hai.",
        ["memory.title"] = "Yaaddaasht",
        ["memory.sub"] = "Usne aapke liye jo note kiya hai.",
        ["memory.empty.title"] = "Abhi kuch note nahi hua",
        ["memory.empty.sub"] = "Usse kuch yaad rakhne ko kahiye. Woh yahan aur baat-cheet mein chhote 'note kiya' chip mein dikhega.",
        ["memory.limit"] = "Save kiye gaye notes naye se purane kram mein dikhte hain. Key, password aur code note mein kabhi save nahi hote.",
        ["memory.unavailable"] = "Save kiye gaye notes padhe nahi ja sake: {0}",
        ["sample.badge"] = "NAMUNA DATA - screenshot mode",
        ["settings.provider.model.bad"] = "Model id ek shabd hona chahiye: chhapne layak akshar, bina space ya nayi line ke, zyada se zyada 128 akshar.",
        ["mic.off"] = "Mic band",
        ["mic.off.why"] = "Mic band - {0}",
        ["mic.listening"] = "Sun rahi hoon...",
        ["mic.heard"] = "Suna",
        ["mic.heard.words"] = "Suna: {0}",
        ["avatar.diag"] = "Avatar ka byora (support ke liye)",
        ["settings.avatar.model.title"] = "Avatar model",
        ["settings.avatar.model.help"] = "Uske look ke liye ek VRM file (.vrm) chunein. Khali chhodne par aapke Vaani avatar folder ki pehli .vrm use hogi, aur koi na ho to built-in clay bust.",
        ["settings.avatar.model.path"] = "VRM model file (avatar.model.path)",
        ["settings.avatar.model.browse"] = "Dhundhein...",
        ["settings.avatar.model.clear"] = "Hatayein",
        ["settings.avatar.model.apply"] = "Lagu karein",
        ["settings.avatar.model.loaded"] = "Load hua: {0}",
        ["settings.avatar.model.licence"] = "Licence: {0}",
        ["settings.avatar.model.author"] = "Rachayita: {0}",
        ["settings.avatar.model.none"] = "Koi VRM model load nahi hai. Built-in clay bust dikh raha hai.",
        ["settings.avatar.model.fail"] = "Yeh avatar file use nahi ho sakti: {0}",
        ["settings.avatar.model.bad"] = "Yeh path use nahi ho sakta: {0}",
        ["settings.avatar.model.saved"] = "Avatar model save ho gaya.",
        ["settings.avatar.model.cleared"] = "Avatar model hata diya gaya.",
        ["settings.avatar.latency.label"] = "Lip-sync timing ms mein (-125 se +45, 0 = jaise bola gaya)",
        ["settings.avatar.latency.bad"] = "-125 se +45 ke beech poori sankhya likhiye.",
        ["settings.avatar.quality.label"] = "Hologram quality",
        ["settings.avatar.quality.low"] = "Low",
        ["settings.avatar.quality.medium"] = "Medium",
        ["settings.avatar.quality.high"] = "High",
        ["settings.avatar.reduce"] = "Motion kam karein (shaant hologram: kam jhilmil aur code-barish)",
        ["settings.avatar.automation.path"] = "Avatar model file",
        ["settings.avatar.automation.latency"] = "Lip-sync timing milliseconds mein",
        ["settings.avatar.automation.quality"] = "Hologram quality",
        ["settings.avatar.automation.reduce"] = "Motion kam karein",
        ["about.avatar.portrait"] = "Avatar: {0} (aapki apni tasveer, chalti hui)",
        ["avatar.diag.portrait"] = "model: {0}",
        ["settings.avatar.style.photo"] = "Photo portrait",
        ["settings.avatar.style.scan"] = "3D scan",
        ["settings.avatar.style.builtin"] = "Built-in",
        ["settings.avatar.style.code"] = "Code hologram",
        ["settings.avatar.framing.auto"] = "Auto (speaking mein close-up)",
        ["settings.avatar.framing.full"] = "Poora shareer",
        ["settings.avatar.framing.bust"] = "Sir aur kandhe",
        ["settings.avatar.framing.codeonly"] = "Yeh framing sirf Code hologram par lagu hoti hai.",
        ["settings.avatar.automation.framing"] = "Code hologram framing",
        ["settings.avatar.automation.style"] = "Avatar style",
        ["settings.avatar.look.hologram"] = "Hologram smoke",
        ["settings.avatar.look.natural"] = "Natural",
        ["settings.avatar.look.photoonly"] = "Yeh look sirf photo portrait par lagu hota hai.",
        ["settings.avatar.automation.look"] = "Avatar look",
        ["about.avatar.vrm"] = "Avatar: {0} (VRM) - {1}",
        ["about.avatar.licence.unknown"] = "model ne licence nahi bataya",
        ["about.avatar.clay"] = "Avatar: built-in clay bust (koi VRM model load nahi)",
        ["avatar.diag.model"] = "model: {0} (VRM)",
        ["avatar.diag.clay"] = "model: built-in clay bust",
        ["avatar.diag.lipsync.real"] = "lip-sync: viseme timeline",
        ["avatar.diag.lipsync.approx"] = "lip-sync: approximate (no viseme data)",
        ["avatar.diag.lipsync.idle"] = "lip-sync: pehle bole gaye jawab ka intezaar",
        ["avatar.diag.gaps"] = "is model mein yeh expressions nahi hain: {0}",
        ["avatar.diag.failure"] = "model use nahi hua: {0}",
    };

    // ---- Per-owner extension tables (UiTextStage.cs, UiTextShell.cs, UiTextViews.cs): merged lazily on the first lookup ----
    private static volatile bool _extensionsMerged;
    private static readonly object MergeLock = new();

    /// <summary>The extension tables as (source file, entries). Tests use this to check for duplicate keys and missing translations.</summary>
    public static IReadOnlyList<(string Source, IReadOnlyList<(string Key, string En, string Hi, string Hinglish)> Entries)> ExtensionTables =>
        new (string, IReadOnlyList<(string, string, string, string)>)[]
        {
            ("UiTextStage.cs", StageEntries),
            ("UiTextShell.cs", ShellEntries),
            ("UiTextViews.cs", ViewsEntries),
            ("UiTextDiagnostics.cs", DiagnosticsEntries),
            ("UiTextBrain.cs", BrainEntries),
            ("UiTextSettingsHub.cs", SettingsHubEntries),
            ("UiTextPreview.cs", PreviewEntries),
            ("UiTextAvatarChooser.cs", AvatarChooserEntries),
            ("UiTextBrains.cs", BrainsPageEntries),
        };// a property, not a field: partial-file static initialisers have no defined order

    /// <summary>Merges the extension tables into <see cref="Table"/> once. A key that also exists in the main table is overridden by the extension text; a key in two extension tables is a unit-test failure (never a runtime error).</summary>
    private static void EnsureExtensionsMerged()
    {
        if (_extensionsMerged) return;
        lock (MergeLock)
        {
            if (_extensionsMerged) return;
            foreach (var (_, entries) in ExtensionTables)
                foreach (var (key, en, hi, hing) in entries)
                {
                    Table[key] = (en, hi);
                    HinglishTable[key] = hing;
                }
            _extensionsMerged = true;
        }
    }

    public static string Get(string key)
    {
        EnsureExtensionsMerged();
        if (!Table.TryGetValue(key, out var v)) return "[" + key + "]";
        return Pick(key, v, Language);
    }

    /// <summary>The string in an explicit language (Hinglish and Hindi fall back to English when a key has no text there).</summary>
    public static string Get(string key, UiLanguage language)
    {
        EnsureExtensionsMerged();
        return Table.TryGetValue(key, out var v) ? Pick(key, v, language) : "[" + key + "]";
    }

    private static string Pick(string key, (string En, string Hi) v, UiLanguage language) => language switch
    {
        UiLanguage.Hindi when !string.IsNullOrEmpty(v.Hi) => v.Hi,
        UiLanguage.Hinglish when HinglishTable.TryGetValue(key, out var h) && !string.IsNullOrEmpty(h) => h,
        _ => v.En,
    };

    public static string Format(string key, UiLanguage language, params object[] args) => string.Format(Get(key, language), args);

    /// <summary>The Hinglish (Roman Hindi) text of a key, or "" when it has none.</summary>
    public static string HinglishText(string key) { EnsureExtensionsMerged(); return HinglishTable.TryGetValue(key, out var h) ? h : ""; }

    public static string Format(string key, params object[] args) => string.Format(Get(key), args);

    public static bool Has(string key) { EnsureExtensionsMerged(); return Table.ContainsKey(key); }

    public static IReadOnlyCollection<string> Keys { get { EnsureExtensionsMerged(); return Table.Keys; } }

    public static string Hindi(string key) { EnsureExtensionsMerged(); return Table.TryGetValue(key, out var v) ? v.Hi : ""; }

    public static UiLanguage? Parse(string? code) => code?.Trim().ToLowerInvariant() switch
    {
        "en" or "english" => UiLanguage.English,
        "hi" or "hindi" => UiLanguage.Hindi,
        "hinglish" or "hi-latn" or "hl" => UiLanguage.Hinglish,
        _ => null,
    };
}

/// <summary>{th:Loc rail.talk}: the string for the current <see cref="UiText.Language"/>, read when the XAML loads.</summary>
[MarkupExtensionReturnType(typeof(string))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension() { }
    public LocExtension(string key) { Key = key; }
    public string Key { get; set; } = "";
    public override object ProvideValue(IServiceProvider serviceProvider) => UiText.Get(Key);
}

/// <summary>
/// Bindable strings that follow <see cref="UiText.Language"/> live: <c>{Binding [settings.title], Source={x:Static th:LocalizedText.Instance}}</c>.
/// A language change raises Item[] so every bound label redraws without recreating the view.
/// </summary>
public sealed class LocalizedText : System.ComponentModel.INotifyPropertyChanged
{
    public static LocalizedText Instance { get; } = new();
    private LocalizedText() => UiText.LanguageChanged += () => PropertyChanged?.Invoke(this, new System.ComponentModel.PropertyChangedEventArgs("Item[]"));
    public event System.ComponentModel.PropertyChangedEventHandler? PropertyChanged;
    public string this[string key] => UiText.Get(key);
}

/// <summary>{th:LiveLoc settings.title}: like Loc but a one-way binding to <see cref="LocalizedText"/>, so the text follows a language switch while the view is open.</summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class LiveLocExtension : MarkupExtension
{
    public LiveLocExtension() { }
    public LiveLocExtension(string key) { Key = key; }
    public string Key { get; set; } = "";
    public override object ProvideValue(IServiceProvider serviceProvider) =>
        new System.Windows.Data.Binding("[" + Key + "]") { Source = LocalizedText.Instance, Mode = System.Windows.Data.BindingMode.OneWay }.ProvideValue(serviceProvider);
}
