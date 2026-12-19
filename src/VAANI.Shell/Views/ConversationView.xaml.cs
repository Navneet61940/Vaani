using System.Collections.Specialized;
using System.Windows;
using System.Windows.Controls;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Views;

/// <summary>Turn cards + input bar. Code-behind only scrolls to the newest turn and exposes FocusInput (Ctrl+K).</summary>
public partial class ConversationView : UserControl
{
    private INotifyCollectionChanged? _watched;

    public ConversationView()
    {
        InitializeComponent();
        DataContextChanged += (_, _) => Rewire();
        Loaded += (_, _) => TurnScroll.ScrollToEnd();
    }

    /// <summary>Puts the keyboard caret in the message box.</summary>
    public bool FocusInput() => InputBox.Focus();

    /// <summary>The attach button opens its menu (file / folder) on a normal click.</summary>
    private void OnAttachClick(object sender, RoutedEventArgs e)
    {
        if (AttachButton.ContextMenu is { } menu)
        {
            menu.DataContext = DataContext;
            menu.PlacementTarget = AttachButton;
            menu.Placement = System.Windows.Controls.Primitives.PlacementMode.Top;
            menu.IsOpen = true;
        }
    }

    /// <summary>The real Windows pickers (the person chooses; nothing is read or opened by them).</summary>
    private string? PickFile()
    {
        var d = new Microsoft.Win32.OpenFileDialog { CheckFileExists = true, Multiselect = false };
        return d.ShowDialog(Window.GetWindow(this)) == true ? d.FileName : null;
    }

    private string? PickFolder()
    {
        var d = new Microsoft.Win32.OpenFolderDialog { Multiselect = false };
        return d.ShowDialog(Window.GetWindow(this)) == true ? d.FolderName : null;
    }

    private void Rewire()
    {
        if (DataContext is ConversationViewModel vm)
        {
            vm.PickFile ??= PickFile;
            vm.PickFolder ??= PickFolder;
        }
        if (_watched != null) _watched.CollectionChanged -= OnTurnsChanged;
        _watched = (DataContext as ConversationViewModel)?.Turns;
        if (_watched != null) _watched.CollectionChanged += OnTurnsChanged;
    }

    private void OnTurnsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (e.Action == NotifyCollectionChangedAction.Add)
            Dispatcher.BeginInvoke(new System.Action(TurnScroll.ScrollToEnd), System.Windows.Threading.DispatcherPriority.Background);
    }
}
