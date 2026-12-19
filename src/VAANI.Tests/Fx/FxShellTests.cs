// FX 2026-12-14: the OpenRouter card (item D) and the markdown bubble (E5) in the REAL WPF views: automation ids / names, the model picker filters
// and choice through the view-model, the key box never bound, the language chip following the runtime (E1), Vaani opening her own Settings page (E2),
// and the PNG renders of the card and the bubble (docs\ui\fx-2026-12-14; written only when VAANI_FX_PNG_DIR is set).
using System.Security;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VAANI.Shell.Ports;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;
using VAANI.Tests.Shell;
using VAANI.Tests.Shell.Views;
using VAANI.Wiring;
using Xunit;

namespace VAANI.Tests.FxWave;

internal sealed class OrPort : ISettingsPort
{
    public readonly Dictionary<string, string> Store = new(StringComparer.OrdinalIgnoreCase);
    public readonly List<string> Calls = new();
    public OpenRouterModelList List = new(OpenRouterModels.Parse(FxShellTests.ModelsJson), OpenRouterListSource.Live, DateTimeOffset.Now);
    public string Model = OpenRouterModels.DefaultModel;
    public bool KeySaved, BrainOn, Free, RefuseBrain;
    public OpenRouterTestResult Test = new(true, 812, null, OpenRouterModels.DefaultModel);
    public int SecretLength;

    public IReadOnlyList<string> ProviderNames { get; } = new[] { "OpenAI", "OpenRouter" };
    public Task<PortResult<ShellSettings>> LoadAsync(CancellationToken ct) =>
        Task.FromResult(PortResult<ShellSettings>.Ok(new ShellSettings(new Dictionary<string, bool> { ["OpenAI"] = false, ["OpenRouter"] = false }, UserLanguage.Hinglish, false)));
    public Task<PortResult> SaveAsync(ShellSettings settings, CancellationToken ct) => Task.FromResult(PortResult.Ok());
    public Task<PortResult<string>> ReadSettingAsync(string key, CancellationToken ct) => Task.FromResult(PortResult<string>.Ok(Store.TryGetValue(key, out var v) ? v : ""));
    public Task<PortResult> SaveSettingAsync(string key, string value, CancellationToken ct) { Store[key] = value; Calls.Add("save:" + key); return Task.FromResult(PortResult.Ok()); }
    public Task<PortResult<OpenRouterCardState>> LoadOpenRouterAsync(bool refreshList, CancellationToken ct)
    { Calls.Add("load:" + refreshList); return Task.FromResult(PortResult<OpenRouterCardState>.Ok(new OpenRouterCardState(List, Model, KeySaved, BrainOn, true) { FreeConsent = Free })); }
    public Task<PortResult> SaveOpenRouterKeyAsync(SecureString key, CancellationToken ct) { SecretLength = key.Length; KeySaved = true; Calls.Add("key"); return Task.FromResult(PortResult.Ok()); }
    public Task<PortResult> RemoveOpenRouterKeyAsync(CancellationToken ct) { KeySaved = false; Calls.Add("remove"); return Task.FromResult(PortResult.Ok()); }
    public Task<PortResult> SetOpenRouterModelAsync(string modelId, CancellationToken ct) { Model = modelId; Calls.Add("model:" + modelId); return Task.FromResult(PortResult.Ok()); }
    public Task<PortResult> SetOpenRouterBrainAsync(bool on, CancellationToken ct)
    { Calls.Add("brain:" + on); if (RefuseBrain) return Task.FromResult(new PortResult(false, "save an OpenRouter key first")); BrainOn = on; return Task.FromResult(PortResult.Ok()); }
    public Task<PortResult> SetOpenRouterFreeConsentAsync(bool on, CancellationToken ct) { Free = on; Calls.Add("free:" + on); return Task.FromResult(PortResult.Ok()); }
    public Task<PortResult<OpenRouterTestResult>> TestOpenRouterModelAsync(string modelId, CancellationToken ct) { Calls.Add("test:" + modelId); return Task.FromResult(PortResult<OpenRouterTestResult>.Ok(Test)); }
}

public class FxShellTests
{
    internal const string ModelsJson = "{\"data\":["
        + "{\"id\":\"qwen/qwen4-35b-a3b\",\"name\":\"Qwen: Qwen4 35B A3B\",\"pricing\":{\"prompt\":\"0.000000024\",\"completion\":\"0.000000144\"},\"context_length\":262144,\"supported_parameters\":[\"tools\",\"response_format\"]},"
        + "{\"id\":\"meta/muse-ember-1.1:free\",\"name\":\"Meta: Muse Ember 1.1 (free)\",\"pricing\":{\"prompt\":\"0\",\"completion\":\"0\"},\"context_length\":131072,\"supported_parameters\":[\"reasoning\"]},"
        + "{\"id\":\"openai/gpt-4o-mini\",\"name\":\"OpenAI: GPT-4o-mini\",\"pricing\":{\"prompt\":\"0.00000015\",\"completion\":\"0.0000006\"},\"context_length\":128000,\"supported_parameters\":[\"tools\",\"response_format\"]},"
        + "{\"id\":\"anthropic/claude-3.5-haiku\",\"name\":\"Anthropic: Claude 3.5 Haiku\",\"pricing\":{\"prompt\":\"0.0000008\",\"completion\":\"0.000004\"},\"context_length\":200000,\"supported_parameters\":[\"tools\"]},"
        + "{\"id\":\"deepseek/deepseek-v4-flash\",\"name\":\"DeepSeek: V4 Flash\",\"pricing\":{\"prompt\":\"0.0000002\",\"completion\":\"0.0000008\"},\"context_length\":163840,\"supported_parameters\":[\"reasoning\",\"tools\"]},"
        + "{\"id\":\"mistralai/mistral-large\",\"name\":\"Mistral Large\",\"pricing\":{\"prompt\":\"0.000002\",\"completion\":\"0.000006\"},\"context_length\":128000,\"supported_parameters\":[\"tools\",\"response_format\"]}"
        + "]}";

    private static string? PngDir => Environment.GetEnvironmentVariable("VAANI_FX_PNG_DIR");

    private static void SavePng(FrameworkElement el, string name)
    {
        if (PngDir is not { Length: > 0 } dir) return;
        Directory.CreateDirectory(dir);
        var w = (int)Math.Ceiling(el.ActualWidth); var h = (int)Math.Ceiling(el.ActualHeight);
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        // draw through a VisualBrush so the element lands at (0,0) whatever its offset or the clip of its scroll viewer, on the page background
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(0x0B, 0x14, 0x42)), null, new Rect(0, 0, w, h));
            dc.DrawRectangle(new VisualBrush(el) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, new Rect(0, 0, w, h));
        }
        rtb.Render(dv);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(Path.Combine(dir, name));
        enc.Save(fs);
    }

    private static T Ancestor<T>(DependencyObject from, string? name) where T : FrameworkElement
    {
        for (var cur = VisualTreeHelper.GetParent(from); cur is not null; cur = VisualTreeHelper.GetParent(cur))
            if (cur is T t && (name is null || t.Name == name)) return t;
        throw new InvalidOperationException("no ancestor " + typeof(T).Name + " " + name);
    }

    private static SettingsViewModel Vm(OrPort port)
    {
        var vm = new SettingsViewModel(port, null, applyUiLanguage: _ => { });
        vm.LoadAsync().GetAwaiter().GetResult();
        vm.OpenRouter.LoadAsync().GetAwaiter().GetResult();   // the cards load when first shown; the tests load them up front
        vm.News.LoadAsync().GetAwaiter().GetResult();
        return vm;
    }

    [Fact]
    public void The_openrouter_card_loads_once_when_shown_not_on_every_navigation()
    {
        var port = new OrPort();
        var vm = new SettingsViewModel(port, null, applyUiLanguage: _ => { });
        vm.LoadAsync().GetAwaiter().GetResult();
        for (var i = 0; i < 3; i++) { vm.Page.Navigate("listen"); vm.Page.Navigate("brain"); }
        Assert.Single(port.Calls, c => c == "load:False");
    }

    // ---------------------------------------------------------------- the view-model

    [Fact]
    public void The_card_loads_the_list_the_model_and_the_key_state()
    {
        var port = new OrPort { KeySaved = true };
        var vm = Vm(port).OpenRouter;
        Assert.True(vm.IsAvailable);
        Assert.Equal(6, vm.Rows.Count);
        Assert.Equal(OpenRouterModels.DefaultModel, vm.Rows[0].Id);
        Assert.True(vm.Rows[0].IsCurrent);
        Assert.True(vm.KeySaved);
        Assert.Contains("6", vm.ListStatus);
    }

    [Theory]
    [InlineData("free", 1)] [InlineData("cheap", 4)] [InlineData("long", 6)] [InlineData("json", 3)] [InlineData("tools", 5)]
    public void Filters_narrow_the_rows(string filter, int rows)
    {
        var vm = Vm(new OrPort()).OpenRouter;
        switch (filter)
        {
            case "free": vm.FilterFree = true; break;
            case "cheap": vm.FilterCheap = true; break;
            case "long": vm.FilterLongContext = true; break;
            case "json": vm.FilterJson = true; break;
            default: vm.FilterTools = true; break;
        }
        Assert.Equal(rows, vm.Rows.Count);
    }

    [Fact]
    public void Search_and_sort_work_together()
    {
        var vm = Vm(new OrPort()).OpenRouter;
        vm.SearchText = "deepseek";
        Assert.Equal("deepseek/deepseek-v4-flash", Assert.Single(vm.Rows).Id);
        Assert.True(vm.Rows[0].Thinking);
        Assert.NotEmpty(vm.Rows[0].ThinkingText);
        vm.SearchText = "";
        vm.SortPrice = true;
        Assert.Equal("meta/muse-ember-1.1:free", vm.Rows[0].Id);
        Assert.False(vm.SortRecommended);
        vm.SortName = true;
        Assert.Equal("anthropic/claude-3.5-haiku", vm.Rows[0].Id);
    }

    [Fact]
    public async Task Choosing_a_model_writes_it_and_marks_the_row()
    {
        var port = new OrPort();
        var vm = Vm(port).OpenRouter;
        vm.Rows.Single(r => r.Id == "openai/gpt-4o-mini").UseCommand.Execute(null);
        await Task.Delay(50);
        Assert.Contains("model:openai/gpt-4o-mini", port.Calls);
        Assert.Equal("openai/gpt-4o-mini", vm.SelectedModel);
        Assert.True(vm.Rows.Single(r => r.Id == "openai/gpt-4o-mini").IsCurrent);
        Assert.False(vm.Rows.Single(r => r.Id == OpenRouterModels.DefaultModel).IsCurrent);
    }

    [Fact]
    public async Task A_free_model_shows_the_privacy_note_and_needs_consent()
    {
        var port = new OrPort();
        var vm = Vm(port).OpenRouter;
        Assert.False(vm.IsFreeSelected);
        await vm.UseAsync("meta/muse-ember-1.1:free");
        Assert.True(vm.IsFreeSelected);
        vm.FreeConsent = true;
        await Task.Delay(50);
        Assert.Contains("free:True", port.Calls);
    }

    [Fact]
    public async Task The_key_goes_to_the_port_as_a_secure_string_and_can_be_removed()
    {
        var port = new OrPort();
        var vm = Vm(port).OpenRouter;
        var s = new SecureString(); foreach (var c in "sk-or-FAKE-1") s.AppendChar(c);
        await vm.SaveKeyAsync(s);
        Assert.Equal(12, port.SecretLength);
        Assert.True(vm.KeySaved);
        Assert.DoesNotContain("FAKE", vm.KeyStatus);
        await vm.RemoveKeyAsync();
        Assert.False(vm.KeySaved);
        Assert.False(vm.BrainOn);
    }

    [Fact]
    public async Task A_refused_brain_switch_goes_back_and_says_why()
    {
        var port = new OrPort { RefuseBrain = true };
        var vm = Vm(port).OpenRouter;
        vm.BrainOn = true;
        await Task.Delay(50);
        Assert.False(vm.BrainOn);
        Assert.Contains("save an OpenRouter key first", vm.BrainStatus);
    }

    [Theory]
    [InlineData(true, "812")]
    [InlineData(false, "HTTP 429")]
    public async Task Test_this_model_shows_latency_or_the_plain_error(bool ok, string expected)
    {
        var port = new OrPort { Test = ok ? new OpenRouterTestResult(true, 812, null, OpenRouterModels.DefaultModel) : new OpenRouterTestResult(false, 300, "HTTP 429 (too many requests)", OpenRouterModels.DefaultModel) };
        var vm = Vm(port).OpenRouter;
        await vm.TestAsync();
        Assert.Equal(ok, vm.TestOk);
        Assert.Contains(expected, vm.TestResultText);
        Assert.Contains("test:" + OpenRouterModels.DefaultModel, port.Calls);
    }

    [Fact]
    public async Task The_news_card_reads_and_saves_the_feeds_and_city()
    {
        var port = new OrPort();
        var vm = Vm(port);
        Assert.Equal(VAANI.Wiring.Research.PublicDataLookup.DefaultFeeds.Count, vm.News.FeedCount);
        vm.News.FeedsText = "https://a.example.com/rss";
        vm.News.CityText = "Jaipur";
        await vm.News.SaveAsync();
        Assert.Equal("https://a.example.com/rss", port.Store[VAANI.Wiring.Research.PublicDataLookup.FeedsSettingKey]);
        Assert.Equal("Jaipur", port.Store[VAANI.Wiring.Research.PublicDataLookup.CitySettingKey]);
        Assert.Contains("1", vm.News.Status);
    }

    [Fact]
    public void Without_a_connected_port_the_card_says_not_connected()
    {
        var vm = new OpenRouterSettingsViewModel(new VAANI.Shell.UnavailableSettingsPort());
        vm.LoadAsync().GetAwaiter().GetResult();
        Assert.False(vm.IsAvailable);
        Assert.Contains("not", vm.ListStatus);
    }

    [Theory]
    [InlineData("qwen/qwen4-35b-a3b", "$0.024")]
    [InlineData("meta/muse-ember-1.1:free", "free")]
    public void Row_prices_read_naturally(string id, string expected)
    {
        using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
        var m = OpenRouterModels.Parse(ModelsJson).Single(x => x.Id == id);
        Assert.Contains(expected, OpenRouterModelRowViewModel.Price(m));
    }

    [Fact]
    public void The_openrouter_and_news_cards_are_in_brain_and_internet()
    {
        Assert.Equal("brain", SettingsCatalog.Find("openrouter").Category);
        Assert.Equal("brain", SettingsCatalog.Find("news_feeds").Category);
        Assert.True(SettingsCatalog.Find("openrouter").Simple);
    }

    // ---------------------------------------------------------------- E1 / E2 in the shell

    [Fact]
    public void Vaani_opening_her_listen_page_shows_settings_with_that_category()
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            Assert.True(vm.OpenSettingsCategory("listen"));
            Assert.Equal("Settings", vm.CurrentSection);
            Assert.Equal("listen", vm.Settings.Page.Category);
            Assert.False(vm.OpenSettingsCategory("registry"));
        });
    }

    private sealed class LangPort : IConversationPort, ILanguageSettingSource
    {
        public event Action<ConversationTurn>? TurnArrived { add { } remove { } }
        public event Action<UserLanguage>? LanguageSettingChanged;
        public void Fire(UserLanguage l) => LanguageSettingChanged?.Invoke(l);
        public Task<PortResult<IReadOnlyList<ConversationTurn>>> SendAsync(SendRequest request, CancellationToken ct) =>
            Task.FromResult(PortResult<IReadOnlyList<ConversationTurn>>.Ok(Array.Empty<ConversationTurn>()));
        public Task<PortResult> UndoAsync(string undoToken, CancellationToken ct) => Task.FromResult(PortResult.Ok());
    }

    [Theory]
    [InlineData(UserLanguage.Hindi, "HI")]
    [InlineData(UserLanguage.English, "EN")]
    [InlineData(UserLanguage.Hinglish, "Hinglish")]
    public void The_language_chip_follows_a_change_vaani_made_herself(UserLanguage lang, string label)
    {
        var chip = new LanguageChipViewModel();
        if (lang == UserLanguage.Hinglish) chip.SetOverride(UserLanguage.English);
        var port = new LangPort();
        _ = new ConversationViewModel(port, new VAANI.Shell.UnavailableVoicePort(), new MicViewModel(), chip, a => a());
        port.Fire(lang);
        Assert.Equal(lang, chip.Override);
        Assert.Equal(label, chip.Label);
    }

    // ---------------------------------------------------------------- the real views + PNG

    [Fact]
    public void The_openrouter_card_renders_with_automation_on_every_control()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.Hinglish);
            var port = new OrPort { KeySaved = true };
            var vm = Vm(port);
            vm.Page.Navigate("brain");
            vm.Page.IsSimple = true;
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 2600);
            view.Height = 2600; ViewTestHost.Settle(w);
            var card = ViewTestHost.Named<FrameworkElement>(view, "OpenRouterCard");
            Assert.True(card.IsVisible);
            var missing = ViewTestHost.Descendants<Control>(card)
                .Where(c => c is ButtonBase or TextBox or PasswordBox && c.IsVisible && c is not (RepeatButton or Thumb or ScrollBar)
                    && !(c is FrameworkElement { TemplatedParent: TextBoxBase or ScrollViewer or PasswordBox }))
                .Select(c => UIElementAutomationPeer.CreatePeerForElement(c))
                .Where(p => p is null || string.IsNullOrWhiteSpace(p.GetAutomationId()) || string.IsNullOrWhiteSpace(p.GetName()))
                .Select(p => p?.GetType().Name ?? "?").ToList();
            Assert.True(missing.Count == 0, "without automation id / name: " + string.Join(", ", missing));
            Assert.Equal(6, ViewTestHost.Descendants<Button>(card).Count(b => b.Content is string s && (s == UiText.Get("hub.or.use") || s == UiText.Get("hub.or.inuse"))));
            // the key box is never bound to anything
            var box = ViewTestHost.Named<PasswordBox>(view, "OpenRouterKeyBox");
            Assert.Equal("", box.Password);
            SavePng(card, "openrouter-card-hinglish.png");
            w.Close();
        });
    }

    [Fact]
    public void The_openrouter_card_with_a_free_model_and_english_renders()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.English);
            var port = new OrPort { KeySaved = true, BrainOn = true, Model = OpenRouterModels.FreeModel };
            var vm = Vm(port);
            vm.OpenRouter.FilterCheap = true;
            vm.Page.Navigate("brain");
            var view = new SettingsView(); var w = ViewTestHost.Show(view, vm, 1280, 2600);
            view.Height = 2600; ViewTestHost.Settle(w);
            Assert.True(ViewTestHost.Named<FrameworkElement>(view, "OpenRouterFreeNote").IsVisible);
            SavePng(ViewTestHost.Named<FrameworkElement>(view, "OpenRouterCard"), "openrouter-card-free-english.png");
            w.Close();
        });
    }

    internal static readonly string Report = "## Solar energy par report\n\nSolar energy **saaf** aur sasti urja hai jo suraj se milti hai.\n\n### 1. Fayde\n- Bijli ka bill kam hota hai\n- Pradushan nahi hota\n"
        + "- Ghar ki chhat par lag jata hai\n\n### 2. Mushkilein\n1. Raat mein battery chahiye\n2. Shuru ka kharch zyada hai\n\n### 3. Ek chhota code\n```python\nunits = 5 * 30\nprint(units, \"kWh har mahine\")\n```\n\n"
        + string.Join("\n", Enumerable.Range(4, 6).Select(i => $"### {i}. Hissa {i}\nYeh hissa {i} hai, aur yeh poora dikhna chahiye, bina kisi '...' ke, chahe kitna bhi lamba ho.")) + "\n\nAakhri line: poori report yahin khatam hoti hai.";

    [Fact]
    public void A_long_markdown_deliverable_renders_in_full_with_a_copy_button()
    {
        StaTestRunner.Run(() =>
        {
            using var _ = UiText.OverrideForCurrentThread(UiLanguage.Hinglish);
            var vm = ViewTestHost.NewMainViewModel();
            vm.Conversation.Turns.Add(new TurnViewModel(VAANI.Shell.ViewModels.TurnKind.Reply, "Solar energy par report likh do", null, false, DateTimeOffset.Now, isUser: true));
            vm.Conversation.Turns.Add(new TurnViewModel(VAANI.Shell.ViewModels.TurnKind.Work, Report, "you asked", false, DateTimeOffset.Now));
            vm.Conversation.Turns.Add(new TurnViewModel(VAANI.Shell.ViewModels.TurnKind.Reply, "Yeh raha plan:\n\n## Kal ka plan\n- 7 baje: meeting\n- 8 baje: **report** bhejni hai\n1. pehla\n2. doosra", null, false, DateTimeOffset.Now));
            var view = new ConversationView(); var w = ViewTestHost.Show(view, vm.Conversation, 900, 2600);
            view.Height = 2600; ViewTestHost.Settle(w);
            var visible = ViewTestHost.Descendants<MarkdownView>(view).Where(m => m.IsVisible).ToList();
            Assert.Equal(2, visible.Count);                                          // the work result and the markdown reply; never the person's words
            var work = visible.Single(m => m.Name == "WorkMarkdown");
            var texts = ViewTestHost.Descendants<TextBlock>(work).Select(t => string.Concat(t.Inlines.OfType<System.Windows.Documents.Run>().Select(r => r.Text)) + t.Text).ToList();
            Assert.Contains(texts, t => t.Contains("Aakhri line"));                 // the end of the deliverable is shown
            Assert.DoesNotContain(texts, t => t.StartsWith("##"));                   // markdown markers are rendered, never shown raw
            Assert.Single(ViewTestHost.Descendants<Button>(view), b => b.Name == "CopyWorkButton" && b.IsVisible);
            Assert.Single(visible, m => m.Name == "ReplyMarkdown");
            SavePng(Ancestor<Border>(work, "WorkCard"), "markdown-bubble-hinglish.png");
            SavePng(Ancestor<Border>(visible.Single(m => m.Name == "ReplyMarkdown"), null), "markdown-reply-hinglish.png");
            w.Close();
        });
    }
}
