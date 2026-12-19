using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;

namespace VAANI.MicLab.Ui;

/// <summary>Minimal INotifyPropertyChanged base (no framework).</summary>
public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Raise(name);
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>Synchronous command. CanExecute is re-queried with <see cref="RaiseCanExecuteChanged"/> (no CommandManager magic: the view model decides).</summary>
public sealed class RelayCommand : ICommand
{
    private readonly Action<object?> _run;
    private readonly Func<object?, bool>? _can;
    public RelayCommand(Action run, Func<bool>? can = null) : this(_ => run(), can is null ? null : _ => can()) { }
    public RelayCommand(Action<object?> run, Func<object?, bool>? can = null) { _run = run; _can = can; }
    public event EventHandler? CanExecuteChanged;
    public bool CanExecute(object? parameter) => _can?.Invoke(parameter) ?? true;
    public void Execute(object? parameter) { if (CanExecute(parameter)) _run(parameter); }
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}

/// <summary>Async command: runs the task without blocking the UI thread; an exception is passed to <paramref name="onError"/> verbatim (never swallowed).</summary>
public sealed class AsyncRelayCommand : ICommand
{
    private readonly Func<object?, Task> _run;
    private readonly Func<object?, bool>? _can;
    private readonly Action<Exception> _onError;
    private bool _busy;

    public AsyncRelayCommand(Func<Task> run, Action<Exception> onError, Func<bool>? can = null)
        : this(_ => run(), onError, can is null ? null : _ => can()) { }
    public AsyncRelayCommand(Func<object?, Task> run, Action<Exception> onError, Func<object?, bool>? can = null) { _run = run; _onError = onError; _can = can; }

    public event EventHandler? CanExecuteChanged;
    public bool IsBusy => _busy;
    public bool CanExecute(object? parameter) => !_busy && (_can?.Invoke(parameter) ?? true);
    public async void Execute(object? parameter)
    {
        if (!CanExecute(parameter)) return;
        _busy = true; RaiseCanExecuteChanged();
        try { await _run(parameter).ConfigureAwait(true); }
        catch (OperationCanceledException) { }
        catch (Exception e) { _onError(e); }
        finally { _busy = false; RaiseCanExecuteChanged(); }
    }
    public void RaiseCanExecuteChanged() => CanExecuteChanged?.Invoke(this, EventArgs.Empty);
}
