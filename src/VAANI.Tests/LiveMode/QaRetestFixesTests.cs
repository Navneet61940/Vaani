using VAANI.Brain.SelfBrain;
using VAANI.Native.Screen;
using Xunit;

namespace VAANI.Tests.LiveMode;

// Owner QA 2026-12-18 (examiner re-test): HARD-04 shortened folder path, DOC-11 missing file, Live Mode Calculator names.
public sealed class QaRetestFixesTests
{
    [Theory]
    [InlineData(@"E:\Projects\Vaani_Hard_Exam\messy_inbox ko organize karo", @"E:\Projects\Vaani_Hard_Exam", @"E:\Projects\Vaani_Hard_Exam\messy_inbox")]
    [InlineData(@"organize E:\Projects\Vaani_Hard_Exam\messy_inbox.", @"E:\Projects\Vaani_Hard_Exam", @"E:\Projects\Vaani_Hard_Exam\messy_inbox")]
    [InlineData(@"Downloads folder organize karo", "Downloads", "Downloads")]
    [InlineData(@"E:\a\b ko chhanto", @"E:\a\b", @"E:\a\b")]
    public void A_shortened_folder_path_is_restored_from_what_the_person_wrote(string text, string modelFolder, string expected) =>
        Assert.Equal(expected, TriagePlanner.FullPathFromText(text, modelFolder));

    [Fact]
    public void A_full_path_of_a_file_that_is_not_there_is_reported_but_a_real_file_or_a_bare_name_is_not()
    {
        var real = Path.Combine(Path.GetTempPath(), "vaani_qa_real_" + Guid.NewGuid().ToString("N") + ".pdf");
        File.WriteAllText(real, "x");
        try
        {
            Assert.Null(TriagePlanner.MissingFilePath($"summarise {real}"));
            var gone = Path.Combine(Path.GetTempPath(), "nonexistent_report_999.pdf");
            Assert.Equal(gone, TriagePlanner.MissingFilePath($"is pdf ko summarise karo {gone}"));
            Assert.Null(TriagePlanner.MissingFilePath("nonexistent_report_999.pdf summarise karo"));   // a bare name cannot be judged
            Assert.Null(TriagePlanner.MissingFilePath("kya haal hai"));
        }
        finally { File.Delete(real); }
    }

    [Theory]
    [InlineData("stop live mode", true)] [InlineData("स्टॉप लाइव मोड", true)] [InlineData("लाइव मोड बंद करो", true)] [InlineData("Live mode band karo", true)]
    [InlineData("open notepad", false)] [InlineData("type hello from Vaani", false)]
    public void The_stop_phrase_is_known_in_latin_and_devanagari(string text, bool stop) =>
        Assert.Equal(stop, VAANI.Wiring.LiveMode.LiveController.IsStopLivePhrase(text));
}