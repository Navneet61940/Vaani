using System;
using VAANI.Shell.Ports;

namespace VAANI.Shell.ViewModels;

public sealed class WorkRowViewModel : ObservableBase
{
    private string _progress = "", _elapsed = "", _result = "";
    private bool _finished, _stopRequested;
    private readonly Action<WorkRowViewModel> _stop;

    public WorkRowViewModel(WorkJobInfo info, Action<WorkRowViewModel> stop)
    {
        JobId = info.JobId; Title = info.Title; _stop = stop;
        StopCommand = new RelayCommand(() => _stop(this), () => !_finished && !_stopRequested);
        Update(info);
    }

    public string JobId { get; }
    public string Title { get; }
    public string ProgressSentence { get => _progress; private set => Set(ref _progress, value); }
    public string ElapsedText { get => _elapsed; private set => Set(ref _elapsed, value); }
    public bool IsFinished { get => _finished; private set { if (Set(ref _finished, value)) StopCommand.RaiseCanExecuteChanged(); } }
    public string Outcome { get => _outcome; private set => Set(ref _outcome, value); }
    private string _outcome = "done";
    public string ResultSummary { get => _result; private set => Set(ref _result, value); }
    public bool IsStopRequested { get => _stopRequested; internal set { if (Set(ref _stopRequested, value)) StopCommand.RaiseCanExecuteChanged(); } }
    public RelayCommand StopCommand { get; }

    public void Update(WorkJobInfo i)
    {
        ProgressSentence = i.ProgressSentence;
        ElapsedText = FormatElapsed(i.Elapsed);
        ResultSummary = i.ResultSummary ?? "";
        Outcome = i.Outcome;
        IsFinished = i.IsFinished;
    }

    public static string FormatElapsed(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}:{t.Minutes:00}:{t.Seconds:00}" : $"{t.Minutes}:{t.Seconds:00}";
}
