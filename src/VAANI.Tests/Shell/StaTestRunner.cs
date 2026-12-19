using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using System.Windows.Threading;

namespace VAANI.Tests.Shell;

/// <summary>
/// Runs WPF test bodies on a dedicated STA thread (xunit runs on MTA pool threads, WPF controls need STA).
/// Each call gets a fresh thread, so a Dispatcher never leaks between tests. Exceptions are rethrown with their
/// original stack on the calling (test) thread. No external packages. Use: <c>StaTestRunner.Run(() => { ... });</c>
/// </summary>
public static class StaTestRunner
{
    public static void Run(Action body, int timeoutSeconds = 60)
    {
        ArgumentNullException.ThrowIfNull(body);
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try { body(); }
            catch (Exception ex) { failure = ExceptionDispatchInfo.Capture(ex); }
            finally
            {
                try { Dispatcher.CurrentDispatcher.InvokeShutdown(); } catch (InvalidOperationException) { }
            }
        })
        { IsBackground = true, Name = "VAANI.Tests STA" };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        if (!thread.Join(TimeSpan.FromSeconds(timeoutSeconds)))
            throw new TimeoutException($"STA test body did not finish within {timeoutSeconds} s.");
        failure?.Throw();
    }

    /// <summary>Lets the current thread's dispatcher process layout, bindings and Loaded events.</summary>
    public static void Pump()
    {
        Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.ApplicationIdle, new Action(() => { }));
    }
}
