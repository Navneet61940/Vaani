// Owner 2026-12-15 ("Rahul aaya" instead of "someone came"): the people Vaani knows by face.
//   cctv_enroll  target <name> (arg photo?: a picture path; default = the last photo she showed: an alert, a CCTV snapshot or a webcam photo):
//                Level 2 raised to Level 3 for every real request (asks first): exactly ONE face must be in the photo; its SFace feature (never the
//                photo) is added to that name in <data>\cctv\people.dat (DPAPI). "is photo mein Rahul hai, yaad rakho".
//   cctv_forget  target <name>: Level 2 raised to Level 3 (asks): removes every feature of that person.
//   cctv_people  Level 1: the names she knows (and how many photos each).
using System.Runtime.CompilerServices;
using VAANI.Brain.Actions;
using VAANI.Brain.Conversation;
using VAANI.Core.Language;
using VAANI.Core.Models;
using VAANI.Wiring.Actions;
using VAANI.Wiring.Documents;
using static VAANI.Wiring.Cctv.CctvText;

namespace VAANI.Wiring.Cctv;

public sealed class CctvEnrollHandler(CctvServices? services) : CctvHandlerBase(services, "cctv_enroll"), IRequestRiskHandler
{
    private readonly ConditionalWeakTable<ActionRequest, string> _photo = new();

    private string? PhotoOf(ActionRequest r)
    {
        if (_photo.TryGetValue(r, out var p)) return p;
        var given = Arg(r, "photo").Trim('"', '\'');
        var photo = given.Length > 0 ? given : S?.LastPhoto;
        if (photo is not null) _photo.AddOrUpdate(r, photo);
        return photo;
    }

    public override string Describe(ActionRequest r) => $"remember the face in the photo '{PhotoOf(r)}' as '{(r.Target ?? "").Trim()}' (only face numbers, encrypted on this PC)";

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        var l = VaaniLanguage.OrDefault(language);
        var name = (r.Target ?? "").Trim();
        var photo = PhotoOf(r);
        if (S?.Vision is null || name.Length == 0 || photo is null || !File.Exists(photo)) return new ActionRisk(PermissionTier.Level1Read, false, null, "say what is missing to remember a face");
        return new ActionRisk(PermissionTier.Level3Execute, false, L(l,
            $"Shall I remember the face in {Path.GetFileName(photo)} as \"{name}\"? I keep only its face numbers, encrypted on this PC.",
            $"क्या मैं {Path.GetFileName(photo)} वाला चेहरा \"{name}\" नाम से याद रखूँ? सिर्फ़ चेहरे के अंक रखूँगी, इसी PC पर encrypted।",
            $"Kya main {Path.GetFileName(photo)} wala chehra \"{name}\" naam se yaad rakhun? Sirf chehre ke number rakhungi, isi PC par encrypted."), Describe(r));
    }

    protected override async Task<ActionHandlerResult> RunCoreAsync(ActionRequest r, LanguageCode l, CancellationToken ct)
    {
        var name = (r.Target ?? "").Trim();
        if (S!.Vision is not { } vision) return new(false, "no vision", L(l, "Face recognition is not connected.", "चेहरा पहचान जुड़ी नहीं है।", "Chehra pehchaan judi nahi hai."));
        if (name.Length == 0) return new(false, "no name", L(l, "Whose face is it? Tell me the name.", "यह किसका चेहरा है? नाम बताइए।", "Yeh kiska chehra hai? Naam bataiye."));
        var photo = PhotoOf(r);
        if (photo is null) return new(false, "no photo", L(l, "Which photo? Give me its path, or let me take a CCTV picture first.", "कौन सी फ़ोटो? उसका path दीजिए, या पहले CCTV की तस्वीर लेने दीजिए।",
            "Kaunsi photo? Uska path dijiye, ya pehle CCTV ki picture lene dijiye."));
        if (DocumentReadHandler.Refusal(photo, null) is { } why) return new(false, "refused: " + why, L(l, $"I cannot use that photo: {why}.", $"यह फ़ोटो इस्तेमाल नहीं कर सकती: {why}।", $"Yeh photo use nahi kar sakti: {why}."));
        if (vision.Models is null) return new(false, "no models", L(l, $"I cannot recognise faces: {vision.Problem}.", $"मैं चेहरे नहीं पहचान सकती: {vision.Problem}।", $"Main chehre nahi pehchaan sakti: {vision.Problem}."));
        var (feature, faces, problem) = await vision.OneFaceAsync(await File.ReadAllBytesAsync(photo, ct).ConfigureAwait(false), ct).ConfigureAwait(false);
        if (problem is not null) return new(false, problem, problem);
        if (feature is null)
            return new(false, faces + " faces", faces == 0
                ? L(l, $"I see no face in {Path.GetFileName(photo)}; use a photo where the face is clear and in front.", $"{Path.GetFileName(photo)} में मुझे कोई चेहरा नहीं दिखा; साफ़, सामने वाला चेहरा हो ऐसी फ़ोटो दीजिए।",
                    $"{Path.GetFileName(photo)} mein mujhe koi chehra nahi dikha; saaf, saamne wala chehra ho aisi photo dijiye.")
                : L(l, $"I see {faces} faces in {Path.GetFileName(photo)}; give me a photo with only {name}.", $"{Path.GetFileName(photo)} में {faces} चेहरे हैं; सिर्फ़ {name} वाली फ़ोटो दीजिए।",
                    $"{Path.GetFileName(photo)} mein {faces} chehre hain; sirf {name} wali photo dijiye."));
        var already = vision.People.Match(feature) is { } m && !string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase) ? m.Name : null;
        vision.People.Enroll(name, feature, S.Time.GetUtcNow());
        var n = vision.People.FeatureCount(name);
        var warn = already is null ? "" : L(l, $" Note: this face also looks like {already}.", $" ध्यान दें: यह चेहरा {already} जैसा भी लगता है।", $" Dhyan dein: yeh chehra {already} jaisa bhi lagta hai.");
        return new(true, "enrolled " + name, L(l, $"I will remember {name} by face now ({n} photo(s)). Only face numbers are kept, encrypted on this PC.{warn}",
            $"अब मैं {name} को चेहरे से पहचानूँगी ({n} फ़ोटो)। सिर्फ़ चेहरे के अंक रखे हैं, इसी PC पर encrypted।{warn}",
            $"Ab main {name} ko chehre se pehchanungi ({n} photo). Sirf chehre ke number rakhe hain, isi PC par encrypted.{warn}"));
    }
}

public sealed class CctvForgetHandler(CctvServices? services) : CctvHandlerBase(services, "cctv_forget"), IRequestRiskHandler
{
    public override string Describe(ActionRequest r) => $"forget the face of '{(r.Target ?? "").Trim()}'";

    public ActionRisk RiskOf(ActionRequest r, LanguageCode language)
    {
        var l = VaaniLanguage.OrDefault(language);
        var name = (r.Target ?? "").Trim();
        if (S?.Vision is null || !S.Vision.People.Names.Contains(name, StringComparer.OrdinalIgnoreCase)) return new ActionRisk(PermissionTier.Level1Read, false, null, Describe(r));
        return new ActionRisk(PermissionTier.Level3Execute, false, L(l, $"Shall I forget {name}'s face?", $"क्या मैं {name} का चेहरा भूल जाऊँ?", $"Kya main {name} ka chehra bhool jaun?"), Describe(r));
    }

    protected override Task<ActionHandlerResult> RunCoreAsync(ActionRequest r, LanguageCode l, CancellationToken ct)
    {
        var name = (r.Target ?? "").Trim();
        if (S!.Vision is not { } v || !v.People.Forget(name))
            return Task.FromResult(new ActionHandlerResult(false, "unknown person", L(l, $"I do not know a face called \"{name}\".", $"\"{name}\" नाम का कोई चेहरा मुझे याद नहीं है।", $"\"{name}\" naam ka koi chehra mujhe yaad nahi hai.")));
        return Task.FromResult(new ActionHandlerResult(true, "forgot " + name, L(l, $"I forgot {name}'s face; nothing of it is kept.", $"मैंने {name} का चेहरा भुला दिया; उसका कुछ भी नहीं रखा।",
            $"Maine {name} ka chehra bhula diya; uska kuch bhi nahi rakha.")));
    }
}

public sealed class CctvPeopleHandler(CctvServices? services) : CctvHandlerBase(services, "cctv_people")
{
    public override string Describe(ActionRequest r) => "say whose faces I know";

    protected override Task<ActionHandlerResult> RunCoreAsync(ActionRequest r, LanguageCode l, CancellationToken ct)
    {
        var names = S!.Vision?.People.Names ?? Array.Empty<string>();
        var models = S.Vision?.Models is null ? " " + L(l, $"(Face recognition is not ready: {S.Vision?.Problem ?? "not connected"}.)", $"(चेहरा पहचान तैयार नहीं: {S.Vision?.Problem ?? "जुड़ी नहीं"}।)",
            $"(Chehra pehchaan tayyar nahi: {S.Vision?.Problem ?? "judi nahi"}.)") : "";
        if (names.Count == 0)
            return Task.FromResult(new ActionHandlerResult(true, "none", L(l, "I do not know anyone by face yet. Show me a photo and say for example \"this is Rahul, remember him\".",
                "अभी मैं किसी को चेहरे से नहीं पहचानती। फ़ोटो दिखाकर कहिए, जैसे \"इस फ़ोटो में राहुल है, याद रखो\"।",
                "Abhi main kisi ko chehre se nahi pehchanti. Photo dikha kar kahiye, jaise \"is photo mein Rahul hai, yaad rakho\".") + models));
        var list = string.Join(", ", names.Select(n => $"{n} ({S.Vision!.People.FeatureCount(n)})"));
        return Task.FromResult(new ActionHandlerResult(true, names.Count + " people", L(l, $"I know these faces (photos each): {list}.", $"मुझे ये चेहरे याद हैं (हर एक की फ़ोटो): {list}।",
            $"Mujhe yeh chehre yaad hain (har ek ki photo): {list}.") + models));
    }
}
