using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Views;

/// <summary>Memory view: saved notes (list, search, edit, delete) and the empty state. DataContext = MemoryViewModel.</summary>
public partial class MemoryView : UserControl
{
    public MemoryView() { InitializeComponent(); }

    private MemoryViewModel? Vm => DataContext as MemoryViewModel;

    private static TextBox? NoteBoxOf(Button b)
    {
        DependencyObject? p = b;
        while (p is not null and not Border) p = VisualTreeHelper.GetParent(p);
        // the card holds exactly one note TextBox
        return p is null ? null : Find<TextBox>(p);
    }

    private static T? Find<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (Find<T>(c) is { } deeper) return deeper;
        }
        return null;
    }

    private async void OnEdit(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not MemoryItemViewModel item || Vm is not { } vm || NoteBoxOf(b) is not { } box) return;
        if (b.Content as string == UiText.Get("memory.save"))
        {
            // second click: save what the person wrote
            var said = await vm.EditAsync(item, box.Text);
            if (said.Length > 0) { vm.Notice = said; return; }
            box.IsReadOnly = true; b.Content = UiText.Get("memory.edit");
            return;
        }
        box.IsReadOnly = false; box.Focus(); box.CaretIndex = box.Text.Length;
        b.Content = UiText.Get("memory.save");
        box.KeyDown += (_, k) => { if (k.Key == Key.Escape) { box.Text = item.Text; box.IsReadOnly = true; b.Content = UiText.Get("memory.edit"); } };
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not MemoryItemViewModel item || Vm is not { } vm) return;
        var said = await vm.DeleteAsync(item);
        if (said.Length > 0) vm.Notice = said;
    }
}
