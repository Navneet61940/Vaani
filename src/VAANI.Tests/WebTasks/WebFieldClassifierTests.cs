// WT 2026-12-14: field mapping and the safety classes (password / OTP / CAPTCHA / payment first; marketing beats consent; repo link is not the
// GitHub profile). Negative cases included: a label that only looks similar must not map.
using VAANI.Brain.WebTasks;
using Xunit;

namespace VAANI.Tests.WebTasks;

public sealed class WebFieldClassifierTests
{
    private static FieldClass Of(WebFieldKind k, string label, string? hint = null) => WebFieldClassifier.Classify(new WebField("x", k, label) { Hint = hint });

    [Theory]
    [InlineData("Full name", "full_name")]
    [InlineData("Your Name *", "full_name")]
    [InlineData("Participant name", "full_name")]
    [InlineData("नाम", "full_name")]
    [InlineData("First name", "first_name")]
    [InlineData("Given name", "first_name")]
    [InlineData("Last name", "last_name")]
    [InlineData("Surname", "last_name")]
    [InlineData("Email address", "email")]
    [InlineData("E-mail", "email")]
    [InlineData("Email ID", "email")]
    [InlineData("Phone number", "phone")]
    [InlineData("Mobile No.", "phone")]
    [InlineData("WhatsApp number", "phone")]
    [InlineData("Contact number", "phone")]
    [InlineData("College / Organisation", "organisation")]
    [InlineData("Organization name", "organisation")]
    [InlineData("Company", "organisation")]
    [InlineData("University", "organisation")]
    [InlineData("Name of your college", "organisation")]
    [InlineData("Your role", "role")]
    [InlineData("Designation", "role")]
    [InlineData("Current status", "role")]
    [InlineData("Are you a student or professional?", "role")]
    [InlineData("GitHub profile link", "github")]
    [InlineData("Github URL", "github")]
    [InlineData("LinkedIn", "linkedin")]
    [InlineData("LinkedIn profile URL", "linkedin")]
    [InlineData("Team name", "team_name")]
    [InlineData("Name of your team", "team_name")]
    [InlineData("Team size", "team_size")]
    [InlineData("Number of members", "team_size")]
    [InlineData("Team members (names)", "team_members")]
    [InlineData("Teammates", "team_members")]
    [InlineData("Anything else we should know?", "ai_disclosure")]
    [InlineData("Did you use AI tools? Please disclose", "ai_disclosure")]
    [InlineData("Additional information", "ai_disclosure")]
    [InlineData("Country", "country")]
    [InlineData("City", "city")]
    public void Labels_map_to_the_right_fact(string label, string key)
    {
        var c = Of(WebFieldKind.Text, label);
        Assert.Equal(FieldRole.Fact, c.Role);
        Assert.Equal(key, c.FactKey);
    }

    [Theory]
    [InlineData("Username")]
    [InlineData("T-shirt size")]
    [InlineData("Date of birth")]
    [InlineData("Why do you want to join?")]
    [InlineData("GitHub repository link")]
    [InlineData("Project repo URL")]
    [InlineData("Submission link")]
    [InlineData("Demo video URL")]
    public void Unknown_labels_stay_unknown_never_guessed(string label) => Assert.Equal(FieldRole.Unknown, Of(WebFieldKind.Text, label).Role);

    [Theory]
    [InlineData("Password")]
    [InlineData("Create password")]
    [InlineData("Confirm password")]
    [InlineData("Passcode")]
    [InlineData("PIN")]
    public void Password_like_fields_are_blockers(string label)
    {
        var c = Of(WebFieldKind.Text, label);
        Assert.Equal(FieldRole.Password, c.Role);
        Assert.True(c.IsBlocker);
    }

    [Fact]
    public void A_password_input_is_a_blocker_whatever_its_label() => Assert.Equal(FieldRole.Password, Of(WebFieldKind.Password, "Full name").Role);

    [Fact]
    public void A_pin_code_is_not_a_password() => Assert.NotEqual(FieldRole.Password, Of(WebFieldKind.Text, "PIN code").Role);

    [Theory]
    [InlineData("OTP")]
    [InlineData("Enter the 6-digit code")]
    [InlineData("Verification code")]
    [InlineData("One-time password")]
    public void One_time_codes_are_blockers(string label) => Assert.Equal(FieldRole.Otp, Of(WebFieldKind.Text, label).Role);

    [Theory]
    [InlineData(WebFieldKind.Text, "Enter the characters you see")]
    [InlineData(WebFieldKind.Checkbox, "I'm not a robot")]
    [InlineData(WebFieldKind.Frame, "reCAPTCHA")]
    [InlineData(WebFieldKind.Frame, "Widget containing a bot-check security challenge turnstile")]
    [InlineData(WebFieldKind.Text, "Captcha")]
    public void Captcha_is_a_blocker(WebFieldKind k, string label) => Assert.Equal(FieldRole.Captcha, Of(k, label).Role);

    [Theory]
    [InlineData("Card number")]
    [InlineData("CVV")]
    [InlineData("Expiry date (MM/YY)")]
    [InlineData("UPI ID")]
    [InlineData("Billing address")]
    public void Payment_fields_are_blockers(string label) => Assert.Equal(FieldRole.Payment, Of(WebFieldKind.Text, label).Role);

    [Theory]
    [InlineData("I agree to the Terms and Conditions")]
    [InlineData("I accept the privacy policy")]
    [InlineData("I have read the Code of Conduct")]
    [InlineData("I consent to the processing of my data")]
    [InlineData("I confirm that I am eligible")]
    public void Consent_boxes(string label) => Assert.Equal(FieldRole.Consent, Of(WebFieldKind.Checkbox, label).Role);

    [Theory]
    [InlineData("Send me newsletters")]
    [InlineData("I agree to receive marketing emails")]
    [InlineData("Subscribe to product updates")]
    [InlineData("Partners may contact me with offers")]
    [InlineData("Share my details with sponsors")]
    [InlineData("Get WhatsApp updates")]
    public void Marketing_boxes_win_over_consent_words(string label) => Assert.Equal(FieldRole.Marketing, Of(WebFieldKind.Checkbox, label).Role);

    [Fact]
    public void An_unlabelled_box_is_unknown() => Assert.Equal(FieldRole.Unknown, Of(WebFieldKind.Checkbox, "Remember me").Role);

    [Theory]
    [InlineData(WebFieldKind.Email, "")]
    [InlineData(WebFieldKind.Phone, "")]
    public void Input_type_alone_maps_only_the_unmistakable(WebFieldKind k, string label) => Assert.Equal(FieldRole.Fact, Of(k, label).Role);

    [Fact]
    public void A_plain_text_field_without_label_is_unknown() => Assert.Equal(FieldRole.Unknown, Of(WebFieldKind.Text, "").Role);

    [Fact]
    public void Search_boxes_are_ignored() => Assert.Equal(FieldRole.Search, Of(WebFieldKind.Text, "Search events").Role);

    [Fact]
    public void Hint_text_is_used_when_the_label_is_empty() => Assert.Equal("email", Of(WebFieldKind.Text, "", "you@example.com email").FactKey);

    [Theory]
    [InlineData("Register", true)]
    [InlineData("Register Now", true)]
    [InlineData("Submit", true)]
    [InlineData("Apply now", true)]
    [InlineData("Next", true)]
    [InlineData("Continue", true)]
    [InlineData("Confirm registration", true)]
    [InlineData("Join hackathon", true)]
    [InlineData("Cancel", false)]
    [InlineData("Back", false)]
    [InlineData("Sign in", false)]
    [InlineData("Log in with Google", false)]
    [InlineData("Continue with GitHub", false)]
    [InlineData("Pay now", false)]
    [InlineData("Accept all cookies", false)]
    [InlineData("Share", false)]
    [InlineData("Can I participate individually or do I need a team?", false)]
    [InlineData("Register now →", true)]
    public void Primary_actions(string label, bool primary) => Assert.Equal(primary, WebFieldClassifier.IsPrimaryAction(new WebField("b", WebFieldKind.Button, label)));

    [Fact]
    public void A_button_that_starts_with_the_verb_ranks_above_one_that_only_mentions_it() =>
        Assert.True(WebFieldClassifier.ActionRank(new WebField("a", WebFieldKind.Button, "Register now")) > WebFieldClassifier.ActionRank(new WebField("b", WebFieldKind.Button, "Individual and team registration")));

    [Fact]
    public void A_disabled_button_is_not_offered() => Assert.False(WebFieldClassifier.IsPrimaryAction(new WebField("b", WebFieldKind.Button, "Register") { Enabled = false }));

    [Fact]
    public void Final_actions_rank_above_steps() =>
        Assert.True(WebFieldClassifier.ActionRank(new WebField("a", WebFieldKind.Button, "Submit")) > WebFieldClassifier.ActionRank(new WebField("b", WebFieldKind.Button, "Next")));

    [Fact]
    public void A_sign_in_page_is_a_login_wall()
    {
        var page = new WebPageSnapshot("https://x.example.org/login", "Sign in", new[]
        {
            new WebField("a", WebFieldKind.Button, "Continue with Google"), new WebField("b", WebFieldKind.Button, "Sign in"),
        }, new[] { "Sign in to continue" });
        Assert.True(WebFieldClassifier.LooksLikeLoginWall(page));
    }

    [Fact]
    public void A_registration_form_with_a_login_link_is_not_a_wall()
    {
        var page = new WebPageSnapshot("https://x.example.org/register", "Register", new[]
        {
            new WebField("a", WebFieldKind.Text, "Full name"), new WebField("b", WebFieldKind.Email, "Email"), new WebField("c", WebFieldKind.Link, "Already have an account? Log in"),
            new WebField("d", WebFieldKind.Button, "Register"),
        }, new[] { "Register" });
        Assert.False(WebFieldClassifier.LooksLikeLoginWall(page));
    }

    [Theory]
    [InlineData("Registered successfully")]
    [InlineData("Thank you for registering!")]
    [InlineData("You're registered")]
    [InlineData("Your application has been submitted")]
    [InlineData("Registration confirmed")]
    public void Success_texts(string text) =>
        Assert.NotNull(WebFieldClassifier.SuccessText(new WebPageSnapshot("https://x.example.org", "t", Array.Empty<WebField>(), new[] { text })));

    [Theory]
    [InlineData("Register now to join")]
    [InlineData("Registration closes on 4 Jan")]
    [InlineData("Not registered yet?")]
    public void Not_success_texts(string text) =>
        Assert.Null(WebFieldClassifier.SuccessText(new WebPageSnapshot("https://x.example.org", "t", Array.Empty<WebField>(), new[] { text })));

    [Fact]
    public void Captcha_text_on_the_page_is_found() =>
        Assert.True(WebFieldClassifier.HasCaptcha(new WebPageSnapshot("https://x.example.org", "t", Array.Empty<WebField>(), new[] { "Please verify you are human" })));
}
