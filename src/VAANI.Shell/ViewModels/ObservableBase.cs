using System;
using System.ComponentModel;
using System.Runtime.CompilerServices;

namespace VAANI.Shell.ViewModels;

/// <summary>INotifyPropertyChanged base. No dispatcher: callers may pass a post delegate to marshal external events.</summary>
public abstract class ObservableBase : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (Equals(field, value)) return false;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
        return true;
    }

    protected void Raise([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    /// <summary>Runs on the UI thread when a post delegate was supplied, else inline.</summary>
    internal static Action<Action> Poster(Action<Action>? post) => post ?? (a => a());
}
