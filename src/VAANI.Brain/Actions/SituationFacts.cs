// REAL facts for the planner's situation block (2026-12-14): the model never knew the clock or the battery and invented them ("Abhi exactly
// 12:34 PM hai", selfbrain bench RESULTS.md root cause 4). The engine reads these right before the planner call and the prompt carries them;
// a fact that cannot be read is written as "unknown" (the model must then say it cannot read it, never guess).
using System.Globalization;

namespace VAANI.Brain.Actions;

/// <summary>One reading of the facts. Null power / volume = not readable (no port, or Windows gave no answer).</summary>
public sealed record SituationFacts(DateTimeOffset LocalNow, PowerReading? Power, VolumeReading? Volume)
{
    public string LocalTime => LocalNow.ToString("HH:mm", CultureInfo.InvariantCulture);
    public string Date => LocalNow.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    public string Weekday => LocalNow.DayOfWeek.ToString();

    public string UtcOffset
    {
        get
        {
            var o = LocalNow.Offset;
            return (o < TimeSpan.Zero ? "-" : "+") + o.Duration().ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        }
    }

    /// <summary>"80% charging" / "40% on battery" / "100% plugged in" / "no battery (mains power)" / "unknown".</summary>
    public string Battery => Power switch
    {
        null => "unknown",
        { HasBattery: false } => "no battery (mains power)",
        { Percent: null } => "unknown",
        { Charging: true } p => $"{p.Percent}% charging",
        { PluggedIn: true } p => $"{p.Percent}% plugged in, not charging",
        { PluggedIn: false } p => $"{p.Percent}% on battery",
        var p => $"{p.Percent}%",
    };

    /// <summary>"40%" / "40% muted" / "unknown".</summary>
    public string VolumeText => Volume is null ? "unknown" : Volume.Muted ? $"{Volume.Level}% muted" : $"{Volume.Level}%";
}

/// <summary>Reads <see cref="SituationFacts"/> from the injected clock and the device ports. Never throws.</summary>
public sealed class SituationFactsReader
{
    private readonly TimeProvider _time;
    private readonly DevicePorts _devices;

    public SituationFactsReader(TimeProvider? time = null, DevicePorts? devices = null)
    {
        _time = time ?? TimeProvider.System;
        _devices = devices ?? DevicePorts.None;
    }

    public SituationFacts Read()
    {
        PowerReading? power = null;
        VolumeReading? volume = null;
        try { power = _devices.Power?.Read(); } catch (Exception) { }
        try { volume = _devices.Volume?.Read(); } catch (Exception) { }
        return new SituationFacts(_time.GetLocalNow(), power, volume);
    }
}
