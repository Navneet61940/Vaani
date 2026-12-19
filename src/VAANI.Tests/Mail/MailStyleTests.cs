// The professional-mail skill (MailStyle): structure only, never new facts. Pure tests + the planner path that feeds the card and the send.
using VAANI.Core.Models;
using VAANI.Wiring.Mail;
using Xunit;

namespace VAANI.Tests.Mail;

public sealed class MailStyleTests
{
    private static readonly string[] None = Array.Empty<string>();

    [Fact]
    public void A_plain_sentence_gets_greeting_closing_and_signature_and_a_subject()
    {
        var (s, b) = MailStyle.Polish("", "Meeting kal 5 baje hai, please time par aana.", LanguageCode.Hinglish, "Rahul Sharma", "Alex (Work)", None);
        Assert.Equal("Hello Rahul,\r\n\r\nMeeting kal 5 baje hai, please time par aana.\r\n\r\nRegards,\r\nAlex", b);
        Assert.Equal("Meeting kal 5 baje hai, please time par", s);   // at most 8 words
    }

    [Fact]
    public void An_unknown_name_gets_a_plain_hello_and_an_address_only_sender_gets_no_signature_name()
    {
        var (_, b) = MailStyle.Polish("Update", "The report is ready.", LanguageCode.English, null, "alex@example.com", None);
        Assert.Equal("Hello,\r\n\r\nThe report is ready.\r\n\r\nRegards,", b);
        Assert.Null(MailStyle.FirstName("rahul@example.com"));
    }

    [Fact]
    public void A_mail_that_already_has_greeting_and_closing_is_left_alone_apart_from_blank_lines()
    {
        var mine = "Dear Mr. Sharma,\n\n\n\nThe invoice is attached.\n\nRegards,\nAlex";
        var (s, b) = MailStyle.Polish("INVOICE FOR NOVEMBER.", mine, LanguageCode.English, "Rahul Sharma", "Alex", new[] { "inv.pdf" });
        Assert.Equal("Dear Mr. Sharma,\r\n\r\nThe invoice is attached.\r\n\r\nRegards,\r\nAlex", b);
        Assert.Equal("Invoice for november", s);
    }

    [Fact]
    public void An_attachment_line_is_added_only_when_the_text_does_not_mention_one()
    {
        var (_, withLine) = MailStyle.Polish("Photos", "Here are the photos.", LanguageCode.English, null, "Alex", new[] { "a.png", "b.png" });
        Assert.Contains("Please find attached: a.png, b.png.", withLine);
        var (_, none) = MailStyle.Polish("Photos", "Please see the attached photos.", LanguageCode.English, null, "Alex", new[] { "a.png" });
        Assert.DoesNotContain("Please find attached", none);
    }

    [Fact]
    public void Nothing_is_invented_an_empty_body_stays_empty_and_the_words_are_untouched()
    {
        var (s, b) = MailStyle.Polish("Quick note", "", LanguageCode.English, "Rahul", "Alex", None);
        Assert.Equal("", b); Assert.Equal("Quick note", s);
        var said = "Payment 45,000 INR 12 December tak karna hai.";
        var (_, body) = MailStyle.Polish("Payment", said, LanguageCode.Hinglish, "Rahul", "Alex", None);
        Assert.Contains(said, body);
        Assert.DoesNotContain("tomorrow", body, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Hindi_gets_a_hindi_greeting_and_closing()
    {
        var (_, b) = MailStyle.Polish("बैठक", "कल बैठक पाँच बजे है।", LanguageCode.Hindi, "राहुल शर्मा", "Alex", None);
        Assert.StartsWith("नमस्ते राहुल,", b);
        Assert.Contains("सादर,", b);
    }

    [Fact]
    public void The_guide_fits_the_per_turn_notes_budget_and_rides_with_a_mail_sentence_only()
    {
        Assert.True(MailStyle.Guide.Length < 450);
        Assert.Contains(MailStyle.Guide, MailWiring.Hint("rahul ko mail bhej do ki meeting 5 baje hai")!);
        Assert.Null(MailWiring.Hint("aaj mausam kaisa hai"));
        Assert.DoesNotContain(MailStyle.Guide, MailWiring.Hint("screenshot le lo")!);
    }

    [Fact]
    public async Task The_card_and_the_sent_mail_carry_the_finished_text_after_the_yes()
    {
        using var rig = new MailRig();
        var o = await rig.Run("send_email", "rahul", LanguageCode.Hinglish, ("subject", ""), ("body", "Kal ki meeting 5 baje hai."));
        Assert.True(o.NeedsConfirmation);
        Assert.Contains("Hello Rahul,", o.Confirm!.PlainQuestion + o.Confirm.ActionSummary + o.SpokenReply);
        var res = await rig.Yes();
        Assert.Null(res.Outcome!.ActFailure);
        var sent = Assert.Single(rig.Port.Sent);
        Assert.Equal("Hello Rahul,\r\n\r\nKal ki meeting 5 baje hai.\r\n\r\nRegards,\r\nAlex", sent.Body);
        Assert.Equal("Kal ki meeting 5 baje hai", sent.Subject);
    }

    [Fact]
    public void A_name_only_signature_gets_the_closing_word_above_it_not_a_second_name()
    {
        var (_, b) = MailStyle.Polish("Meeting", "Hello Rahul,\n\nKal ki meeting 5 baje hai.\n\nAlex", LanguageCode.Hinglish, "Rahul", "Alex", None);
        Assert.Equal("Hello Rahul,\r\n\r\nKal ki meeting 5 baje hai.\r\n\r\nRegards,\r\nAlex", b);
    }
}
