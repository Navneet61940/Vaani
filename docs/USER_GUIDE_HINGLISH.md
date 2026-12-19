# Vaani user guide (Hinglish, short)

Vaani Windows desktop saathi hai. Ye AI assistant hai aur khud bolti hai ki wo AI hai. Aap English, Hindi ya Hinglish mein bol ya likh sakte ho. Poora guide: `USER_GUIDE.md`.

**Sach (2026-12-12):** abhi ke build mein window khulti hai, par dimaag, mic aur work engine se uska jod abhi poora nahi hua. Jahan "not available yet" ya "not connected" likha dikhe, wo sach hai.

## Install
1. PowerShell mein Vaani project folder kholo aur chalao: `installer\Install-Vaani.ps1`
2. Sirf aapke user ke liye install hota hai (`%LOCALAPPDATA%\Programs\Vaani`), admin nahi chahiye, Start menu mein "Vaani" shortcut banta hai.
3. Package abhi code-signed nahi hai, isliye Windows warning de sakta hai.
4. Hatane ke liye: `installer\Uninstall-Vaani.ps1` (pehle Vaani band karo).

## Pehli baar
Welcome card batata hai ki Vaani AI hai, insaan nahi. "Got it, let us begin" dabao. Window mein Talk, Research, Screen, Memory, Settings hain. Abhi Research aur Memory "not connected" dikhate hain.

## Vaani se baat karna
- **Likhkar:** message box mein likho (**Ctrl+K** se box chuno), Send dabao.
- **Bolkar:** microphone button dabao. Agar voice pack nahi hai to Vaani saaf bata deti hai; tab likhkar kaam karo.
- Vaani bol rahi ho aur rokna ho to **Esc** dabao.
- Har jawab ke neeche "Why I did this" aur jahan ho sake "Undo this action" milta hai.

## Work panel aur Stop
Bhaari kaam peeche chalte hain aur daayen "Work" panel mein dikhte hain; har kaam ka apna **Stop** hai. **Stop all** (laal button, ya kahin se bhi **Ctrl+.**) bolna, sunna aur chalta hua saara kaam rokta hai.

## Permissions
- **Level 3** (computer mein badlaav wale kaam) default mein **band** hain. Settings mein "Allow level 3 actions" tick karoge tabhi chalenge.
- Andar ek "kill switch" hai, par uska alag button abhi nahi hai; abhi Stop all hi aapka control hai.

## Privacy
- Sab kuch default mein aapki machine par chalta hai. Bahar ke bade models (Settings, "Big brain providers") **sab OFF** hain; aap ON karoge tabhi use honge, aur ribbon dikhata hai ki kuch bahar gaya ya nahi.
- Private kaam kabhi bahar nahi jaata. API keys chat ya log mein nahi aati.

## Interim avatar (honest note)
Abhi ka chehra ek **interim avatar** hai: simple placeholder, bina lip-sync aur bina expressions ke. Asli chehre ke liye sahi rigged model chahiye; ye abhi ke liye hai.

## Speech model pack (Whisper)
Vaani models khud download nahi karti. Ek Whisper `ggml` file (jaise `ggml-small.bin`) apne computer par rakho aur setting **`stt.model.path`** mein uska poora path do. Path khaali ya file gaayab ho to Vaani "speech model not installed" kehti hai aur typed mode mein chalti hai. Abhi Settings screen mein iske liye field nahi hai.

## Dikkat aaye to
- "brain: checking" badalta nahi: is build mein window dimaag se juda nahi hai.
- Hotkey message: Ctrl+. ya Ctrl+Alt+O koi aur program use kar raha hai.
- Screen par Hindi nahi padhi jaati: Windows ka Hindi OCR language pack lagao.
