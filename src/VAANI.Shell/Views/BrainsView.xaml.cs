using System.Windows;
using System.Windows.Controls;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Views;

/// <summary>
/// The Brains page. The key boxes are PasswordBoxes: their text is copied as a SecureString, the box is cleared at once and nothing about a key is ever bound,
/// logged or kept here. DataContext = BrainsViewModel.
/// </summary>
public partial class BrainsView : UserControl
{
    public BrainsView()
    {
        InitializeComponent();
        Resources.MergedDictionaries.Add(SettingsPalette.Build(false, SystemParameters.HighContrast));
        IsVisibleChanged += (_, _) => { if (IsVisible && DataContext is BrainsViewModel vm) _ = vm.LoadAsync(); };
    }

    private void OnSaveKey(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.Tag is not PasswordBox box || b.DataContext is not BrainCardViewModel card || DataContext is not BrainsViewModel vm) return;
        var secret = box.SecurePassword.Copy();   // ownership passes to the view-model, which disposes it
        box.Clear();
        _ = vm.SaveKeyAsync(card, secret);
    }
}
