namespace VAANI.Shell.ViewModels;

/// <summary>Tone of a status chip / row; the view maps it to a design-token brush (ok = green, warn = amber, bad = red, info = cyan, muted = grey).</summary>
public static class StatusTone
{
    public const string Ok = "ok", Warn = "warn", Bad = "bad", Info = "info", Muted = "muted";
}
