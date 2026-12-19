using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace VAANI.Shell.Views;

/// <summary>Left navigation rail (icon + label items, collapse toggle, Work drawer button). DataContext = MainViewModel; everything is bound.
/// Owner acceptance run1 (2026-12-14): the rail items are RadioButtons whose Command navigates; UI Automation "Select" (SelectionItemPattern) only CHECKS a
/// RadioButton and never runs its Command, so the acceptance harness (and a screen reader) could not open Settings. Navigation therefore also happens when
/// an item becomes checked (<see cref="NavigateOnChecked"/>): a mouse click checks the item AND runs the command (navigation is idempotent, same section),
/// UIA Select / keyboard selection checks it and navigates the same way. Visible behaviour is unchanged.</summary>
public partial class RailView : UserControl
{
    public RailView()
    {
        InitializeComponent();
        Rail.AddHandler(ToggleButton.CheckedEvent, new RoutedEventHandler(OnRailItemChecked));
    }

    private void OnRailItemChecked(object sender, RoutedEventArgs e) => NavigateOnChecked(e.OriginalSource as RadioButton);

    /// <summary>Runs the item's navigation command when it is checked and its section is not the current one. Public for tests.</summary>
    public static bool NavigateOnChecked(RadioButton? item)
    {
        if (item is not { IsChecked: true } || item.Command is not ICommand command) return false;
        var parameter = item.CommandParameter;
        if (item.DataContext is VAANI.Shell.ViewModels.MainViewModel vm && parameter is string section && string.Equals(vm.CurrentSection, section, System.StringComparison.Ordinal))
            return false;   // already there (a click: the command runs itself next)
        if (!command.CanExecute(parameter)) return false;
        command.Execute(parameter);
        return true;
    }
}
