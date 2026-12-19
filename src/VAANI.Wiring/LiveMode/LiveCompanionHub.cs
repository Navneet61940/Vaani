// Owner 2026-12-17 (Skydive style): the companion on the screen flies to the place where Vaani is about to act. The live loop only says WHERE (screen pixels of the centre of
// the control it will click); the shell's overlay window decides how to move. A static hub like VaaniLog keeps the Wiring project free of any UI reference.
using System;

namespace VAANI.Wiring.LiveMode;

public static class LiveCompanionHub
{
    /// <summary>Raised (any thread) just before a live step clicks a control: the centre of that control in physical screen pixels.</summary>
    public static event Action<int, int>? Target;

    /// <summary>Owner 2026-12-18: "show a loading effect so the person knows work is going on". Raised (any thread) with true while Vaani is working on something (a heard sentence, a Live step), false when idle again.</summary>
    public static event Action<bool>? Busy;
    private static int _busyDepth;
    public static bool IsBusy => System.Threading.Volatile.Read(ref _busyDepth) > 0;

    /// <summary>Marks "working" until the returned handle is disposed (nested uses count; the effect stays until the last one ends).</summary>
    public static IDisposable BeginBusy()
    {
        if (System.Threading.Interlocked.Increment(ref _busyDepth) == 1) { try { Busy?.Invoke(true); } catch (Exception) { } }
        return new Done();
    }

    private sealed class Done : IDisposable
    {
        private int _d;
        public void Dispose()
        {
            if (System.Threading.Interlocked.Exchange(ref _d, 1) != 0) return;
            if (System.Threading.Interlocked.Decrement(ref _busyDepth) <= 0) { System.Threading.Interlocked.Exchange(ref _busyDepth, 0); try { Busy?.Invoke(false); } catch (Exception) { } }
        }
    }

    /// <summary>True when a companion window is listening: only then is there a flight to wait for.</summary>
    public static bool HasCompanion => Target is not null;

    /// <summary>The flight takes this long (the overlay animates 420 ms): a click must not be sent while the window still sweeps over the screen.</summary>
    public const int FlightMs = 450;

    public static void Announce(int x, int y)
    {
        try { Target?.Invoke(x, y); }
        catch (Exception) { /* the companion must never break a step */ }
    }
}
