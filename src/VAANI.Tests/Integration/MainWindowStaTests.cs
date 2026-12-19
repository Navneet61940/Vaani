// W6c: the REAL MainWindow, with the real shell adapters over the real runtime graph (fake engines at the edge), on an STA thread.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Threading;
using VAANI.Shell.Composition;
using VAANI.Shell.Views;
using VAANI.Tests.Shell;
using Xunit;

namespace VAANI.Tests.Integration;

public class MainWindowStaTests
{
    private static IEnumerable<T> Visual<T>(DependencyObject root) where T : DependencyObject
    {
        var n = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var d in Visual<T>(c)) yield return d;
        }
    }

    private static void PumpUntil(Func<bool> cond, int ms = 8000)
    {
        var end = Environment.TickCount64 + ms;
        while (Environment.TickCount64 < end && !cond()) { StaTestRunner.Pump(); Thread.Sleep(10); }
        StaTestRunner.Pump();
    }

    [Fact]
    public void The_real_main_window_shows_a_typed_turn_a_work_row_and_the_stop_result_from_the_real_runtime()
    {
        StaTestRunner.Run(() =>
        {
            using var temp = new IntTemp();
            using var server = new LoopbackModelServer();
            var dispatcher = Dispatcher.CurrentDispatcher;
            IntegrationRig.SeedSettingsAsync(temp, ("server.stop.endpoint", server.Endpoint)).GetAwaiter().GetResult();
            // the person's language setting is English here (owner 2026-12-13: Hinglish by default, no auto-detect)
            IntegrationRig.SeedSettingsAsync(temp, (VAANI.Shell.Ports.SettingKeys.ReplyLanguage, "en")).GetAwaiter().GetResult();
            var rig = Task.Run(() => IntegrationRig.StartAsync(temp, r =>
            {
                r.Model.Plans["write the long report"] = Wire.Work("english", "the long report on rivers", "reasoning");
                r.Model.Plans["what is a river"] = Wire.Reply("english", "A river is a large natural stream of water.");
            }, server: server, ui: new WpfUiDispatcher(dispatcher))).GetAwaiter().GetResult();
            try
            {
                var window = new MainWindow { DataContext = rig.Vm, Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false, Width = 1280, Height = 800 };
                window.Show();
                StaTestRunner.Pump();

                // a typed reply appears as a card in the real visual tree
                rig.Vm.Conversation.InputText = "what is a river";
                var send = rig.Vm.Conversation.SendAsync();
                PumpUntil(() => send.IsCompleted);
                PumpUntil(() => Visual<TextBlock>(window).Any(t => t.Text.Contains("large natural stream")));
                Assert.Contains(Visual<TextBlock>(window), t => t.Text.Contains("large natural stream"));

                // a work item appears as a row with its natural progress sentence
                rig.Vm.Conversation.InputText = "write the long report";
                var work = rig.Vm.Conversation.SendAsync();
                PumpUntil(() => work.IsCompleted);
                PumpUntil(() => Visual<TextBlock>(window).Any(t => t.Text == "I am working on it."));
                Assert.Contains(Visual<TextBlock>(window), t => t.Text == "I am working on it.");

                // the stop button: kill switch + result words in the ribbon of the real window
                rig.Vm.StopAllCommand.Execute(null);
                PumpUntil(() => !string.IsNullOrEmpty(rig.Vm.Ribbon.StopResultText));
                PumpUntil(() => Visual<TextBlock>(window).Any(t => t.Text.Contains("The model server was told to stop")));
                Assert.Contains(Visual<TextBlock>(window), t => t.Text.Contains("The model server was told to stop"));
                Assert.True(rig.Graph.Permissions.IsKillSwitchEngaged);
                Assert.True(server.CancelCount >= 1);
                window.Close();
            }
            finally
            {
                Task.Run(async () => await rig.DisposeAsync()).GetAwaiter().GetResult();
            }
        }, timeoutSeconds: 90);
    }
}
