using System;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using VAANI.Shell.Ports;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;
using Xunit;

namespace VAANI.Tests.Shell.Views;

/// <summary>Wave-4 polish: root background, logo legibility, presence collapse, empty states, Devanagari rendering. STA, no GPU, no network.</summary>
public class ThemePolishViewTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 12, 9, 30, 0, TimeSpan.Zero);

    private static MainWindow Open(MainViewModel vm, double w = 1280, double h = 800)
    {
        var win = new MainWindow { DataContext = vm, Width = w, Height = h, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false };
        win.Show(); ViewTestHost.Settle(win);
        return win;
    }

    internal static (byte[] Px, int W, int H) Render(FrameworkElement el)
    {
        var w = (int)Math.Ceiling(el.ActualWidth); var h = (int)Math.Ceiling(el.ActualHeight);
        var rtb = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(el);
        var px = new byte[w * h * 4];
        rtb.CopyPixels(px, w * 4, 0);
        return (px, w, h);
    }

    internal static double Lum(byte r, byte g, byte b)
    {
        static double C(byte v) { var s = v / 255.0; return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4); }
        return 0.2126 * C(r) + 0.7152 * C(g) + 0.0722 * C(b);
    }

    internal static double Contrast(double l1, double l2) => (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);

    private static Rect BoundsIn(FrameworkElement el, FrameworkElement ancestor) =>
        el.TransformToAncestor(ancestor).TransformBounds(new Rect(0, 0, el.ActualWidth, el.ActualHeight));

    [Fact]
    public void Window_and_root_background_resolve_to_Night0()
    {
        StaTestRunner.Run(() =>
        {
            var win = Open(ViewTestHost.NewMainViewModel());
            var night0 = (Color)ColorConverter.ConvertFromString(VAANI.Shell.Theme.Tokens.Night0);
            // ADAPTED (redesign): the window itself paints the WindowBackdropBrush (Night0 base plus glows); intent kept: never transparent or white.
            Assert.True(win.Background is DrawingBrush || (win.Background is SolidColorBrush sb && sb.Color == night0), "window background must be the Night0 backdrop");
            var root = Assert.IsAssignableFrom<Panel>(win.Content);
            // ADAPTED (redesign): the root is the rich WindowBackdropBrush (Night0 base + Primary/violet glows, a DrawingBrush), not a flat Night0.
            // The intent stays: it is not transparent and the render is deep dark navy. Corner pixels must be near Night0 (within the 35 % glow).
            Assert.IsType<DrawingBrush>(root.Background);
            var (px, w, h) = Render(root);
            var i = ((h - 3) * w + 2) * 4;   // bottom-left corner: away from both glows
            Assert.True(Math.Abs(night0.B - px[i]) < 24 && Math.Abs(night0.G - px[i + 1]) < 24 && Math.Abs(night0.R - px[i + 2]) < 24,
                $"backdrop corner is not near Night0: {px[i + 2]},{px[i + 1]},{px[i]}");
            Assert.True(Lum(px[i + 2], px[i + 1], px[i]) < 0.02, "backdrop corner is too light");
            win.Close();
        });
    }

    [Fact]
    public void Conversation_area_is_a_dark_panel_not_white()
    {
        StaTestRunner.Run(() =>
        {
            var win = Open(ViewTestHost.NewMainViewModel());
            var panel = (FrameworkElement)ViewTestHost.Named<ConversationView>(win, "ConversationPane").FindName("TurnPanel");
            var b = BoundsIn(panel, (FrameworkElement)win.Content);
            var (px, w, _) = Render((FrameworkElement)win.Content);
            var x = (int)(b.Left + 6); var y = (int)(b.Top + b.Height / 2);
            var l = Lum(px[(y * w + x) * 4 + 2], px[(y * w + x) * 4 + 1], px[(y * w + x) * 4]);
            Assert.True(l < 0.05, "conversation panel pixel is too light, luminance " + l);
            win.Close();
        });
    }

    [Fact]
    public void Logo_has_no_white_box_and_reads_straight_on_the_dark_window()
    {
        // CHANGED 2026-12-14 (owner: "remove logo side white box"): the logo no longer sits on a light plate. The intent the old test guarded is kept:
        // the logo must be really loaded and clearly readable (>= 4.5:1) - now measured straight against the dark window, using the dark-background variant.
        StaTestRunner.Run(() =>
        {
            var win = Open(ViewTestHost.NewMainViewModel());
            var logo = ViewTestHost.Named<Image>(win, "LogoImage");
            var plate = ViewTestHost.Named<Border>(win, "LogoPlate");
            Assert.NotNull(logo.Source);                       // pack URI resource really loaded
            var plateBrush = plate.Background as SolidColorBrush;
            Assert.True(plateBrush is null || plateBrush.Color.A == 0, "the logo must not sit on a visible box");
            var root = (FrameworkElement)win.Content;
            var (px, w, _) = Render(root);
            double L(int x, int y) { var i = (y * w + x) * 4; return Lum(px[i + 2], px[i + 1], px[i]); }
            var lb = BoundsIn(logo, root);
            var windowL = L((int)lb.Left - 6, (int)(lb.Top + lb.Height / 2));   // the dark window just left of the logo
            Assert.True(windowL < 0.05, "window behind the logo is not dark: " + windowL);
            var best = 0.0;
            for (var y = (int)lb.Top; y < (int)lb.Bottom; y++)
                for (var x = (int)lb.Left; x < (int)lb.Right; x++) best = Math.Max(best, Contrast(windowL, L(x, y)));
            Assert.True(best >= 4.5, "logo ink vs window contrast " + best);
            win.Close();
        });
    }

    [Fact]
    public void Wordmark_is_the_Ink_colour_on_the_dark_window()
    {
        StaTestRunner.Run(() =>
        {
            var win = Open(ViewTestHost.NewMainViewModel());
            var wm = ViewTestHost.Named<TextBlock>(win, "WordMark");
            var ink = (Color)ColorConverter.ConvertFromString(VAANI.Shell.Theme.Tokens.Ink);
            // ADAPTED (redesign): the wordmark is an Ink-to-pale-blue gradient; intent kept = starts at Ink and every stop reads on the dark ribbon (>= 4.5:1 vs Night1).
            var g = Assert.IsType<LinearGradientBrush>(wm.Foreground);
            Assert.Equal(ink, g.GradientStops.First().Color);
            foreach (var st in g.GradientStops)
                Assert.True(VAANI.Shell.Theme.Tokens.ContrastRatio($"#{st.Color.R:X2}{st.Color.G:X2}{st.Color.B:X2}", VAANI.Shell.Theme.Tokens.Night1) >= 4.5);
            win.Close();
        });
    }

    [Fact]
    public void Presence_collapses_to_an_orb_and_expands_by_button_command_and_Ctrl_Shift_P()
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            var seen = new System.Collections.Generic.List<bool>();
            vm.PresenceCollapsedChanged += seen.Add;
            var win = Open(vm);
            var host = ViewTestHost.Named<ContentControl>(win, "PresenceHost");
            var orb = ViewTestHost.Named<System.Windows.Shapes.Ellipse>(win, "PresenceOrb");
            var toggle = ViewTestHost.Named<Button>(win, "PresenceToggle");
            Assert.False(vm.IsPresenceCollapsed);
            Assert.Equal(Visibility.Visible, host.Visibility); Assert.Equal(Visibility.Collapsed, orb.Visibility);
            var openWidth = host.ActualWidth;

            Assert.Null(toggle.Command);   // owner 2026-12-18: the « button takes Vaani back to the avatar window (hides this one), it no longer collapses the panel
            vm.TogglePresenceCommand.Execute(null); ViewTestHost.Settle(win);
            Assert.True(vm.IsPresenceCollapsed);
            // ADAPTED (redesign, UX-a StageLayout): collapsing no longer sets the host to Collapsed; the stage shrinks to a small figure and the orb shows.
            // Intent kept: the collapsed state is visible in the layout (host much smaller) and the orb appears. FLAG: a renderer can no longer stop by IsVisible.
            Assert.Equal(Visibility.Visible, orb.Visibility);
            Assert.True(host.ActualWidth < openWidth, $"collapsed host {host.ActualWidth} should be narrower than open {openWidth}");

            vm.TogglePresenceCommand.Execute(null); ViewTestHost.Settle(win);
            Assert.False(vm.IsPresenceCollapsed); Assert.Equal(Visibility.Visible, host.Visibility); Assert.Equal(openWidth, host.ActualWidth, 0);
            Assert.Equal(new[] { true, false }, seen);

            var kb = win.InputBindings.OfType<KeyBinding>().Single(k => k.Key == Key.P);
            Assert.Equal(ModifierKeys.Control | ModifierKeys.Shift, kb.Modifiers);
            kb.Command.Execute(null);
            Assert.True(vm.IsPresenceCollapsed);
            win.Close();
        });
    }

    [Fact]
    public void Empty_conversation_shows_the_say_something_state_and_a_turn_hides_it()
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            var win = Open(vm);
            var view = ViewTestHost.Named<ConversationView>(win, "ConversationPane");
            var empty = (FrameworkElement)view.FindName("EmptyState");
            Assert.Equal(Visibility.Visible, empty.Visibility);
            var title = ((TextBlock)view.FindName("EmptyTitle")).Text; var sub = ((TextBlock)view.FindName("EmptySub")).Text;
            Assert.Equal("Say something", title); Assert.Contains("Hindi, English or Hinglish", sub);
            vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Reply, "hello", null, false, At, isUser: true)); ViewTestHost.Settle(win);
            Assert.Equal(Visibility.Collapsed, empty.Visibility);
            win.Close();
        });
    }

    [Fact]
    public void Devanagari_turn_text_actually_paints_pixels()
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Reply, "नमस्ते, मैं आपकी कैसे मदद कर सकती हूँ?", null, false, At));
            var win = Open(vm);
            var view = ViewTestHost.Named<ConversationView>(win, "ConversationPane");
            var box = ViewTestHost.Descendants<TextBox>(view).First(t => AutomationPropertiesName(t) == "Reply text");
            var root = (FrameworkElement)win.Content;
            var (px, w, _) = Render(root);
            var b = BoundsIn(box, root);
            int bright = 0;
            for (var y = (int)b.Top; y < (int)b.Bottom; y++)
                for (var x = (int)b.Left; x < (int)b.Right; x++)
                { var i = (y * w + x) * 4; if (Lum(px[i + 2], px[i + 1], px[i]) > 0.5) bright++; }
            Assert.True(bright > 150, "Devanagari glyph pixels in the turn card: " + bright);
            // the text is in the model unchanged (no interpretation, no transliteration)
            Assert.Equal("नमस्ते, मैं आपकी कैसे मदद कर सकती हूँ?", box.Text);
            win.Close();
        });
    }

    private static string AutomationPropertiesName(DependencyObject d) => System.Windows.Automation.AutomationProperties.GetName(d);

    [Fact]
    public void Turn_cards_exist_for_all_four_kinds_and_research_memory_views_follow_data()
    {
        StaTestRunner.Run(() =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            var win = Open(vm);
            var research = ViewTestHost.Named<ResearchView>(win, "ResearchPane");
            var memory = ViewTestHost.Named<MemoryView>(win, "MemoryPane");
            Assert.Equal(Visibility.Visible, ((UIElement)research.FindName("EmptyState")).Visibility);
            Assert.Equal(Visibility.Visible, ((UIElement)memory.FindName("EmptyState")).Visibility);
            vm.Conversation.Turns.Add(new TurnViewModel(TurnKind.Remember, "Sister's birthday 4 March", null, false, At));
            vm.WorkTray.Rows.Add(new WorkRowViewModel(new WorkJobInfo("j", "Solar tariffs", "", TimeSpan.FromSeconds(9), true, "Done: 11 sources"), _ => { }));
            vm.Navigate("Memory"); ViewTestHost.Settle(win);
            Assert.Equal(Visibility.Collapsed, ((UIElement)memory.FindName("EmptyState")).Visibility);
            Assert.Single(((ItemsControl)memory.FindName("ItemList")).Items);
            Assert.Equal(Visibility.Collapsed, ((UIElement)research.FindName("EmptyState")).Visibility);
            Assert.Single(((ItemsControl)research.FindName("ItemList")).Items);
            // EXD-06 (Wave 7): the Memory view now lists the stored notes, so the old "not connected yet" limit note is gone; it says saved notes are listed.
            Assert.Contains("Saved notes are listed", ((TextBlock)memory.FindName("LimitNote")).Text);
            win.Close();
        });
    }

    [Fact]
    public void Ribbon_unavailable_reads_as_words_with_the_reason_in_the_tooltip()
    {
        StaTestRunner.Run(async () =>
        {
            var vm = ViewTestHost.NewMainViewModel();
            await vm.Ribbon.RefreshAsync();
            var win = Open(vm);
            var ribbon = ViewTestHost.Named<RibbonView>(win, "Ribbon");
            Assert.Equal("brain: not available yet", ((TextBlock)ribbon.FindName("BrainText")).Text);
            Assert.DoesNotContain("checking", vm.Ribbon.BrainText + vm.Ribbon.PrivacyText + vm.Ribbon.ProviderText);
            Assert.Contains("not connected", vm.Ribbon.UnavailableDetail);
            win.Close();
        });
    }
}
