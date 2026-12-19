// Entry point of Vaani Mic Lab (ML-b-ui). Normal start = real wiring (Composition); --selftest <png> = SAMPLE layout render, no microphone, no model.
using System.Windows;
using VAANI.MicLab.Ui;

namespace VAANI.MicLab;

public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var cl = MicLabCommandLine.Parse(e.Args);
        if (!cl.Ok)
        {
            Console.Error.WriteLine("VaaniMicLab: " + cl.Error);
            Console.Error.WriteLine("usage: VaaniMicLab.exe [--selftest <png> [--size WxH] [--tab history|compare|accuracy|diagnostics] [--state idle|recording|transcribing|error]]");
            Shutdown(2);
            return;
        }
        if (cl.IsSelfTest)
        {
            var r = MicLabSelfTest.Run(cl);
            (r.ExitCode == 0 ? Console.Out : Console.Error).WriteLine("VaaniMicLab selftest: " + r.Message);
            Shutdown(r.ExitCode);
            return;
        }

        MainViewModel? vm = null;
        try
        {
            vm = Composition.CreateViewModel(Dispatcher);
            var w = new MainWindow { DataContext = vm };
            MainWindow = w;
            w.Closed += (_, _) => vm.Dispose();
            w.Show();
            _ = vm.InitializeAsync();
        }
        catch (Exception ex)
        {
            MessageBox.Show("Vaani Mic Lab could not start:\n\n" + ex, "Vaani Mic Lab", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }
}
