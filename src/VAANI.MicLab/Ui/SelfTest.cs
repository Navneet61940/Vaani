using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace VAANI.MicLab.Ui;

public sealed record SelfTestResult(int ExitCode, string Message);

/// <summary>
/// <c>--selftest</c>: builds the main window with SAMPLE data, lays it out offscreen at the requested size and writes a PNG (RenderTargetBitmap, no screen capture).
/// Never opens the microphone and never loads a model.
/// </summary>
public static class MicLabSelfTest
{
    public static SelfTestResult Run(MicLabCommandLine cl)
    {
        if (!cl.IsSelfTest) return new(2, "not a selftest command line");
        if (!cl.Ok) return new(2, cl.Error ?? "bad arguments");
        try
        {
            var vm = SampleData.Create(cl.State);
            var window = new MainWindow { DataContext = vm };
            window.SelectTab(cl.Tab);
            window.AdaptToWidth(cl.Width);
            return WritePng(window, cl.Width, cl.Height, cl.SelfTestPath!);
        }
        catch (Exception e) { return new(4, "selftest failed: " + e.GetType().Name + ": " + e.Message); }
    }

    public static SelfTestResult WritePng(MainWindow window, int width, int height, string path)
    {
        var root = (FrameworkElement)window.Content;
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();
        // let deferred (Loaded / Render priority) work such as DataGrid rows and item containers finish, then lay out again
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
        root.Measure(new Size(width, height));
        root.Arrange(new Rect(0, 0, width, height));
        root.UpdateLayout();

        var dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        var rtb = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(root);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = File.Create(path)) enc.Save(fs);
        var len = new FileInfo(path).Length;
        return len > 0 ? new(0, "wrote " + len + " bytes to " + path + " (" + width + "x" + height + ")") : new(3, "PNG file is empty: " + path);
    }
}

/// <summary>One long-lived STA thread with a WPF Application, shared by tests (an AppDomain can host only one Application).</summary>
public static class SharedUiThread
{
    private static readonly object Gate = new();
    private static Dispatcher? _dispatcher;

    private static Dispatcher Start()
    {
        lock (Gate)
        {
            if (_dispatcher is not null) return _dispatcher;
            var ready = new ManualResetEventSlim();
            Dispatcher? d = null;
            var t = new Thread(() =>
            {
                if (Application.Current is null)
                {
                    Application.ResourceAssembly ??= typeof(MainWindow).Assembly;
                    _ = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
                }
                d = Dispatcher.CurrentDispatcher;
                ready.Set();
                Dispatcher.Run();
            }) { IsBackground = true, Name = "MicLab shared STA" };
            t.SetApartmentState(ApartmentState.STA);
            t.Start();
            ready.Wait();
            _dispatcher = d!;
            return _dispatcher;
        }
    }

    public static T Invoke<T>(Func<T> f) => Start().Invoke(f);
    public static void Invoke(Action a) => Start().Invoke(a);
}
