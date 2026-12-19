using System.Globalization;
using VAANI.MicLab.Core;

namespace VAANI.MicLab.Ui;

public enum ChipTone { Neutral, Primary, Ok, Warn, Bad, Pulse }

public sealed record LanguageOption(LabLanguage Value, string Label, string Hint)
{
    public override string ToString() => Label;
}

public sealed record DeviceItem(LabDevice Device)
{
    public int Index => Device.Index;
    public string Display => Device.Kind switch
    {
        DeviceKind.RdpRemoteAudio => Device.Name + "   [remote / RDP]",
        DeviceKind.Virtual => Device.Name + "   [virtual]",
        _ => Device.Name,
    };
    public bool HasWarning => Device.WarningEn is not null || Device.WarningHi is not null;
    public override string ToString() => Display;
}

public sealed record ModelItem(string Path)
{
    public string Display => System.IO.Path.GetFileName(Path);
    public override string ToString() => Display;
}

/// <summary>One bar segment of the stage-timing bar.</summary>
public sealed record TimingSegment(string Name, double Ms, ChipTone Tone)
{
    public string Legend => Name + " " + Fmt.Ms(Ms);
}

/// <summary>One finished take in the history list.</summary>
public sealed class HistoryItem : ObservableObject
{
    public HistoryItem(int number, Take take, TranscribeResult result, bool synthetic, string? referenceId)
    {
        Number = number; Take = take; Result = result; Synthetic = synthetic; ReferenceId = referenceId;
    }
    public int Number { get; }
    public Take Take { get; }
    public TranscribeResult Result { get; }
    public bool Synthetic { get; }
    public string? ReferenceId { get; }
    public string Title => "#" + Number.ToString(CultureInfo.InvariantCulture) + "  " + Take.StartedAt.ToLocalTime().ToString("HH:mm:ss", CultureInfo.InvariantCulture)
        + (Synthetic ? "  SYNTHETIC" : "");
    public string Text => Result.Ok ? Result.Text : "ERROR: " + Result.Error;
    public bool IsError => !Result.Ok;
    public override string ToString() => Title;
    public string Meta => Fmt.Lang(Result.DetectedLanguage) + "  |  " + Result.Settings.Language + "  |  " + Fmt.Seconds(Result.AudioSeconds) + "  |  transcribe "
        + Fmt.Ms(Result.Timings.TranscribeMs) + "  |  RTF " + Fmt.Rtf(Result.RealtimeFactor) + "  |  " + Result.Settings.Threads + " thr";
}

public sealed record CompareRowVm(string Model, string Language, int Threads, string Text, string Wer, string Cer, string TranscribeMs, string Rtf, bool IsError)
{
    public string Detail => Language + "  |  " + Threads + " threads";
    public static CompareRowVm From(CompareRow r)
    {
        var res = r.Result;
        return new CompareRowVm(System.IO.Path.GetFileName(r.Settings.ModelPath), r.Settings.Language.ToString(), r.Settings.Threads,
            res.Ok ? res.Text : "ERROR: " + res.Error,
            r.Wer is null ? "-" : Fmt.Pct(r.Wer.Rate), r.Cer is null ? "-" : Fmt.Pct(r.Cer.Rate),
            Fmt.Ms(res.Timings.TranscribeMs), Fmt.Rtf(res.RealtimeFactor), !res.Ok);
    }
}

public sealed record AccuracyRowVm(string Id, string Language, string Reference, string Hypothesis, string Wer, string Cer, bool Synthetic)
{
    public static AccuracyRowVm From(AccuracyItem a) => new(a.Reference.Id, a.Reference.Language.ToString(), a.Reference.Text, a.Hypothesis,
        Fmt.Pct(a.Wer.Rate), Fmt.Pct(a.Cer.Rate), a.Synthetic);
}

public sealed record LanguageAverageVm(string Language, int Count, string Wer, string Cer)
{
    public static LanguageAverageVm From(LanguageAverage a) => new(a.Language.ToString(), a.Count, Fmt.Pct(a.MeanWer), Fmt.Pct(a.MeanCer));
}

/// <summary>Number formatting used everywhere (invariant culture so a test and the PNG read the same on any PC).</summary>
public static class Fmt
{
    private static readonly CultureInfo C = CultureInfo.InvariantCulture;
    public static string Ms(double ms) => ms >= 10000 ? (ms / 1000).ToString("0.0", C) + " s" : ms.ToString("0", C) + " ms";
    public static string Seconds(double s) => s.ToString("0.0", C) + " s";
    public static string Pct(double rate) => (rate * 100).ToString("0.0", C) + " %";
    public static string Rtf(double rtf) => rtf.ToString("0.00", C) + "x";
    public static string Db(double db) => db <= -95.5 ? "-inf dBFS" : db.ToString("0.0", C) + " dBFS";
    public static string Lang(string? l) => string.IsNullOrWhiteSpace(l) ? "lang ?" : l!;
    public static string Bytes(long b) => b >= 1L << 20 ? (b / 1048576.0).ToString("0", C) + " MB" : b.ToString("0", C) + " B";
}
