using System;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using VAANI.Shell.Theme;

namespace VAANI.Shell.Presence;

/// <summary>What the stage caption line shows.</summary>
public enum StageCaptionSource { None, Reply, Live }

/// <summary>Pure rules of the stage subtitle (tests in VAANI.Tests.Ux.Stage).</summary>
public static class StageCaptionRules
{
    public static readonly TimeSpan MinHold = TimeSpan.FromSeconds(6);
    public static readonly TimeSpan MaxHold = TimeSpan.FromSeconds(8);
    public static readonly TimeSpan FadeIn = TimeSpan.FromMilliseconds(200);
    public static readonly TimeSpan FadeOut = TimeSpan.FromMilliseconds(250);

    /// <summary>How long a reply stays readable: 6 s, plus 50 ms per character after the first 40, at most 8 s.</summary>
    public static TimeSpan HoldFor(string? text)
    {
        var n = string.IsNullOrWhiteSpace(text) ? 0 : text.Trim().Length;
        var extra = Math.Max(0, n - 40) * 0.05;
        return TimeSpan.FromSeconds(Math.Clamp(MinHold.TotalSeconds + extra, MinHold.TotalSeconds, MaxHold.TotalSeconds));
    }

    /// <summary>
    /// The user's live words win while they are speaking (non-empty live caption); otherwise the newest reply while its hold
    /// has not run out; otherwise nothing.
    /// </summary>
    public static StageCaptionSource Decide(string? liveCaption, string? latestReply, bool replyHoldActive) =>
        !string.IsNullOrWhiteSpace(liveCaption) ? StageCaptionSource.Live
        : replyHoldActive && !string.IsNullOrWhiteSpace(latestReply) ? StageCaptionSource.Reply
        : StageCaptionSource.None;
}

/// <summary>
/// Drives the two caption lines under Vaani on the stage: the subtitle (her latest reply: fades in, holds 6-8 s, fades out) and
/// the live caption (the user's words while speaking, shown instead of the subtitle). UI thread only. Reduced motion = no fades.
/// </summary>
public sealed class StageCaptionController : IDisposable
{
    private readonly TextBlock _subtitle;
    private readonly FrameworkElement _subtitleHost;
    private readonly FrameworkElement _liveHost;
    private readonly DispatcherTimer _hold;
    private string _reply = "", _live = "";
    private bool _holdActive;

    public StageCaptionController(TextBlock subtitle, FrameworkElement subtitleHost, FrameworkElement liveHost)
    {
        _subtitle = subtitle ?? throw new ArgumentNullException(nameof(subtitle));
        _subtitleHost = subtitleHost ?? throw new ArgumentNullException(nameof(subtitleHost));
        _liveHost = liveHost ?? throw new ArgumentNullException(nameof(liveHost));
        _hold = new DispatcherTimer(DispatcherPriority.Normal);
        _hold.Tick += (_, _) => { _hold.Stop(); _holdActive = false; Render(); };
        _subtitleHost.Opacity = 0;
        _liveHost.Opacity = 0;
    }

    public StageCaptionSource Showing { get; private set; }

    /// <summary>A new latest reply ("" = none). A changed, non-empty reply restarts the hold.</summary>
    public void OnReply(string? text)
    {
        var t = text ?? "";
        if (t == _reply) return;
        _reply = t;
        _hold.Stop();
        _holdActive = t.Length > 0;
        if (_holdActive) { _subtitle.Text = t; _hold.Interval = StageCaptionRules.HoldFor(t); _hold.Start(); }
        Render();
    }

    /// <summary>The live caption changed ("" = the user stopped speaking).</summary>
    public void OnLive(string? text)
    {
        var t = text ?? "";
        if (t == _live) return;
        _live = t;
        Render();
    }

    private void Render()
    {
        var next = StageCaptionRules.Decide(_live, _reply, _holdActive);
        Showing = next;
        Fade(_subtitleHost, next == StageCaptionSource.Reply, StageCaptionRules.FadeIn, StageCaptionRules.FadeOut);
        Fade(_liveHost, next == StageCaptionSource.Live, TimeSpan.FromMilliseconds(150), StageCaptionRules.FadeOut);
    }

    private static void Fade(FrameworkElement el, bool show, TimeSpan inTime, TimeSpan outTime)
    {
        var target = show ? 1.0 : 0.0;
        if (Motion.ReduceMotion || !el.IsLoaded)
        {
            el.BeginAnimation(UIElement.OpacityProperty, null);
            el.Opacity = target;
            return;
        }
        var anim = new DoubleAnimation(target, new Duration(show ? inTime : outTime)) { EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut } };
        el.BeginAnimation(UIElement.OpacityProperty, anim);
    }

    public void Dispose() => _hold.Stop();
}
