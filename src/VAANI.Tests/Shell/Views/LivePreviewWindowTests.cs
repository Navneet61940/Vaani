// Owner 2026-12-15 LIVE PREVIEW (shell side): the view-model from hub states (no window), one STA offscreen render of the real window (the change
// highlighted in place, named zones, no binding errors; the WebView2 is not created in tests), and the controller: a window is created only on a
// command, shown without activation, enlarged, closed, and the bridge reports what is really on screen.
using System;
using System.IO;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VAANI.Core.Models;
using VAANI.Shell.Composition;
using VAANI.Shell.ViewModels;
using VAANI.Shell.Views;
using VAANI.Wiring.Preview;
using Xunit;

namespace VAANI.Tests.Shell.Views;

public sealed class LivePreviewWindowTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vaani-pv-" + Guid.NewGuid().ToString("N")[..8]);

    public LivePreviewWindowTests()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "index.html"), string.Join("\n", Enumerable.Range(1, 30).Select(i => i == 12 ? "<h1>Old title</h1>" : $"<p>line {i}</p>")) + "\n");
        Directory.CreateDirectory(_dir + "-bak");
    }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (Exception) { }
        try { Directory.Delete(_dir + "-bak", true); } catch (Exception) { }
    }

    /// <summary>A hub that saw a task start and one real change of index.html (line 12).</summary>
    private LivePreviewHub HubWithChange()
    {
        var hub = new LivePreviewHub();
        hub.Started(new CodeTaskStart("t", _dir, CodeTaskKind.RepoFix, "site", LanguageCode.English));
        var full = Path.Combine(_dir, "index.html");
        var bak = Path.Combine(_dir + "-bak", "index.html.orig");
        File.Copy(full, bak, true);
        File.WriteAllText(full, File.ReadAllText(full).Replace("<h1>Old title</h1>", "<h1>Vaani Live Preview</h1>"));
        hub.FileChanged(new CodeFileChange("t", _dir, "index.html", bak, false, 12, 1));
        return hub;
    }

    [Fact]
    public void The_view_model_shows_the_change_in_place_the_counts_the_live_page_and_the_status()
    {
        var vm = new LivePreviewViewModel();
        vm.Apply(LivePreviewState.Empty);
        Assert.False(vm.HasTask);
        Assert.False(string.IsNullOrWhiteSpace(vm.EmptyText));
        var hub = HubWithChange();
        using var sub = vm.Attach(hub);
        Assert.True(vm.HasTask);
        Assert.True(vm.IsRunning);
        Assert.Equal("info", vm.StatusTone);
        Assert.Equal("index.html", vm.FileText);
        Assert.Equal(31, vm.DiffLines.Count);                       // 30 lines + the removed old one
        Assert.Equal(11, vm.FirstChangeIndex);
        Assert.Equal("removed", vm.DiffLines[11].Kind);
        Assert.Equal("added", vm.DiffLines[12].Kind);
        Assert.Equal("<h1>Vaani Live Preview</h1>", vm.DiffLines[12].Text);
        Assert.Equal("12", vm.DiffLines[12].Number);
        Assert.Contains("+1", vm.CountsText);
        Assert.True(vm.HasLive);
        Assert.Equal(Path.Combine(_dir, "index.html"), vm.LiveUri!.LocalPath);
        var rev = vm.Revision;
        hub.TestRan(new CodeTestResult("t", "npm test", true, false, "1 failed", 2));
        Assert.Equal("bad", vm.TestTone);
        Assert.Contains("1 failed", vm.TestText);
        Assert.True(vm.Revision > rev);
        hub.Finished(new CodeTaskEnd("t", "Finished", new[] { "index.html" }));
        Assert.Equal("ok", vm.StatusTone);
        Assert.False(vm.IsRunning);
        sub.Dispose();
        hub.Started(new CodeTaskStart("u", _dir, CodeTaskKind.RepoFix, "other", LanguageCode.English));
        Assert.Equal("site", vm.Title);                             // unsubscribed: no more updates
    }

    [Fact]
    public void The_window_renders_offscreen_with_the_change_highlighted_and_no_binding_errors()
    {
        StaTestRunner.Run(() =>
        {
            using var errors = new BindingErrorCollector();
            var vm = new LivePreviewViewModel();
            using var sub = vm.Attach(HubWithChange());
            var win = new LivePreviewWindow(vm, useWebView: false) { Left = -32000, Top = -32000, Width = 1100, Height = 680, ShowInTaskbar = false };
            Assert.False(win.ShowActivated);
            win.Show();
            ViewTestHost.Settle(win);
            try
            {
                Assert.False(win.IsActive);
                Assert.False(win.HasWebView);
                Assert.Equal("site", ViewTestHost.FindInTree<TextBlock>(win, "TitleText")!.Text);
                Assert.Equal("index.html", ViewTestHost.FindInTree<TextBlock>(win, "FileText")!.Text);
                Assert.Equal(Visibility.Visible, ViewTestHost.FindInTree<FrameworkElement>(win, "FilesPanel")!.Visibility);   // no WebView2 in tests
                var list = ViewTestHost.FindInTree<ListBox>(win, "DiffList")!;
                Assert.Equal(31, list.Items.Count);
                // the added line is drawn on the green tint, the removed one on the red tint
                var added = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(12);
                var removed = (ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(11);
                Assert.NotNull(added);
                Assert.NotNull(removed);
                var addedRow = ViewTestHost.Descendants<Border>(added).First(b => b.Name == "Row");
                var removedRow = ViewTestHost.Descendants<Border>(removed).First(b => b.Name == "Row");
                var green = Assert.IsType<SolidColorBrush>(addedRow.Background).Color;
                var red = Assert.IsType<SolidColorBrush>(removedRow.Background).Color;
                Assert.True(green.G > green.R && green.A > 0, green.ToString());
                Assert.True(red.R > red.G && red.A > 0, red.ToString());
                // a real render: the green row's pixels differ from a plain row's
                var (px, w, h) = ThemePolishViewTests.Render(list);
                Assert.True(w > 100 && h > 100);
                var rowTop = (int)addedRow.TransformToAncestor(list).Transform(new Point(0, 0)).Y + 2;
                var plain = ViewTestHost.Descendants<Border>((ListBoxItem)list.ItemContainerGenerator.ContainerFromIndex(14)).First(b => b.Name == "Row");
                var plainTop = (int)plain.TransformToAncestor(list).Transform(new Point(0, 0)).Y + 2;
                int Px(int y, int c) => px[(y * w + 300) * 4 + c];
                Assert.NotEqual((Px(rowTop, 0), Px(rowTop, 1), Px(rowTop, 2)), (Px(plainTop, 0), Px(plainTop, 1), Px(plainTop, 2)));
                Assert.Empty(errors.Messages);
            }
            finally { win.Close(); }
        });
    }

    [Fact]
    public void The_controller_creates_the_window_only_on_a_command_shows_it_without_activation_enlarges_and_closes_it()
    {
        StaTestRunner.Run(() =>
        {
            var hub = HubWithChange();
            LivePreviewWindow? made = null;
            using var c = new LivePreviewController(hub, System.Windows.Threading.Dispatcher.CurrentDispatcher,
                vm => made = new LivePreviewWindow(vm, useWebView: false) { Left = -32000, Top = -32000, ShowInTaskbar = false });
            Assert.True(hub.Window.Attached);
            Assert.False(hub.Window.Shown);
            Assert.Null(made);                                       // nothing is opened by itself
            Assert.True(hub.Window.Send(PreviewWindowCommand.Show));
            ViewTestHost.Settle(made!);
            Assert.True(hub.Window.Shown);
            Assert.True(made!.IsVisible);
            Assert.False(made.ShowActivated);
            Assert.False(made.IsActive);
            Assert.Equal("index.html", c.ViewModel.FileText);
            Assert.True(hub.Window.Send(PreviewWindowCommand.ShowLarge));
            Assert.Same(made, c.Window);                             // the same window, never a second one
            Assert.True(hub.Window.Send(PreviewWindowCommand.Hide));
            Assert.False(hub.Window.Shown);
            Assert.Null(c.Window);
            Assert.True(hub.Window.Send(PreviewWindowCommand.Hide)); // closing a closed preview is fine
        });
    }
}
