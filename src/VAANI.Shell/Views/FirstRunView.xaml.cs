using System.Windows;
using System.Windows.Controls;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Views;

/// <summary>First-run welcome; says openly that Vaani is an AI. DataContext = MainViewModel.</summary>
public partial class FirstRunView : UserControl
{
    public FirstRunView()
    {
        InitializeComponent();
        var logo = LogoLoader.TryLoadForDark();
        if (logo is null) WelcomeLogoPlate.Visibility = Visibility.Collapsed; else WelcomeLogo.Source = logo;
        Loaded += (_, _) => StartButton.Focus();
    }

    /// <summary>An example chip puts its sentence in the message box (nothing is sent), goes to Talk and closes the welcome.</summary>
    private void OnExample(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Content: string text } || DataContext is not MainViewModel vm) return;
        vm.Conversation.InputText = text;
        vm.Navigate("Talk");
        vm.DismissFirstRunCommand.Execute(null);
    }
}
