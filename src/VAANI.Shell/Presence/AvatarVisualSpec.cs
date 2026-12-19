using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using VAANI.Shell.Ports;

namespace VAANI.Shell.Presence;

/// <summary>Pure state -> visual mapping for the placeholder orb (docs/DESIGN_DIRECTION.md section 5).</summary>
public sealed record AvatarVisualSpec(bool Animated, double PulsePeriodSeconds, double ScaleMin, double ScaleMax, double HaloOpacity, string StateName)
{
    public const string RendererNotAttachedText = "avatar renderer not attached";

    /// <param name="stopped">Stop-all is active: the pulse is flat.</param>
    /// <param name="animationsEnabled">False when the user asked for reduced motion (SystemParameters.ClientAreaAnimation).</param>
    public static AvatarVisualSpec For(AvatarState state, bool stopped, bool animationsEnabled)
    {
        if (stopped) return new(false, 0, 1.0, 1.0, 0.10, "stopped");
        var (period, lo, hi, halo, name) = state switch
        {
            AvatarState.Idle => (1.6, 0.92, 1.08, 0.25, "idle"),
            AvatarState.Listening => (1.1, 0.90, 1.14, 0.45, "listening"),
            AvatarState.Thinking => (0.9, 0.94, 1.06, 0.35, "thinking"),
            AvatarState.Speaking => (0.6, 0.90, 1.12, 0.50, "speaking"),
            AvatarState.Working => (0.8, 0.96, 1.04, 0.40, "working"),   // tighter while working
            _ => (1.6, 0.92, 1.08, 0.25, "idle"),
        };
        return new(animationsEnabled, period, lo, hi, halo, name);
    }
}
