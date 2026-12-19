using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Views;

/// <summary>
/// SU 2026-12-14: one setting as a card - title, one-line plain explanation, the current value, a "what this does" tip, reset to default and the
/// "changed by Vaani" note (template Hub.SettingCard in SettingsKit.xaml); the control itself is the card's content. The card follows its entry:
/// hidden when Simple view or the search hides it. The DataContext stays the page's, so the controls inside keep their old bindings.
/// </summary>
public class SettingCard : ContentControl
{
    public static readonly DependencyProperty EntryProperty = DependencyProperty.Register(nameof(Entry), typeof(SettingEntryViewModel), typeof(SettingCard),
        new PropertyMetadata(null, OnEntryChanged));

    public SettingEntryViewModel? Entry { get => (SettingEntryViewModel?)GetValue(EntryProperty); set => SetValue(EntryProperty, value); }

    /// <summary>The flat colour of the card's category (the small bar and the icon badge).</summary>
    public static readonly DependencyProperty CategoryProperty = DependencyProperty.Register(nameof(Category), typeof(string), typeof(SettingCard), new PropertyMetadata("home"));
    public string Category { get => (string)GetValue(CategoryProperty); set => SetValue(CategoryProperty, value); }

    static SettingCard()
    {
        FocusableProperty.OverrideMetadata(typeof(SettingCard), new FrameworkPropertyMetadata(false));
        IsTabStopProperty.OverrideMetadata(typeof(SettingCard), new FrameworkPropertyMetadata(false));
    }

    private static void OnEntryChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        var card = (SettingCard)d;
        if (e.NewValue is not SettingEntryViewModel entry) { BindingOperations.ClearBinding(card, VisibilityProperty); return; }
        card.SetBinding(VisibilityProperty, new Binding(nameof(SettingEntryViewModel.IsVisible)) { Source = entry, Converter = new BoolToVisibilityConverter() });
        card.SetBinding(AutomationProperties.NameProperty, new Binding(nameof(SettingEntryViewModel.Title)) { Source = entry });
        AutomationProperties.SetAutomationId(card, entry.CardAutomationId);
        card.Category = entry.Def.Category;
    }
}
