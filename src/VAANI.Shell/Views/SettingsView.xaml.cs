using System;
using System.ComponentModel;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Views;

/// <summary>
/// The redesigned Settings (SU 2026-12-14): rail of categories, search, Simple / Advanced, setting cards, undo toast, status chips, Skills &amp; Plugins.
/// DataContext = SettingsViewModel. The key boxes are PasswordBoxes: their text is copied as a SecureString, the box is cleared at once and nothing
/// about a key is ever bound, logged or kept here. While the page is visible it re-reads the settings Vaani can change herself every few seconds
/// (SettingsViewModel.RefreshFromStoreAsync), so a change she made shows up live with a "changed by Vaani" note.
/// </summary>
public partial class SettingsView : UserControl
{
    /// <summary>True below <see cref="CompactWidth"/>: the rail shows icons only.</summary>
    public static readonly DependencyProperty IsCompactProperty = DependencyProperty.Register(nameof(IsCompact), typeof(bool), typeof(SettingsView), new PropertyMetadata(false));
    public bool IsCompact { get => (bool)GetValue(IsCompactProperty); set => SetValue(IsCompactProperty, value); }
    public const double CompactWidth = 860;
    /// <summary>How often the visible page re-reads the settings Vaani can change.</summary>
    public static readonly TimeSpan RefreshEvery = TimeSpan.FromSeconds(3);

    private bool _guiLoading;

    private void OnGuiModeChanged(object sender, System.Windows.RoutedEventArgs e)
    {
        if (_guiLoading) return;
        (System.Windows.Application.Current as App)?.SetGuiMode(GuiModeBox.IsChecked == true);
    }

    private ResourceDictionary? _palette;
    private readonly DispatcherTimer _timer;
    private int _ticks;
    private bool _refreshing;
    private SettingsViewModel? _vm;

    public SettingsView()
    {
        InitializeComponent();
        Loaded += (_, _) => { _guiLoading = true; try { GuiModeBox.IsChecked = (System.Windows.Application.Current as App)?.GuiMode ?? true; } finally { _guiLoading = false; } };
        ApplyPalette(false);
        _timer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += OnTick;
        SizeChanged += (_, e) => UpdateCompact(e.NewSize.Width);
        IsVisibleChanged += (_, _) => OnVisibilityChanged();
        PreviewKeyDown += OnPreviewKeyDown;
        // screenshot self-test only (a window cannot be taller than the screen): VAANI_SELFTEST_SCROLL=<pixels> scrolls the page before the PNG is taken
        Loaded += (_, _) =>
        {
            if (double.TryParse(Environment.GetEnvironmentVariable("VAANI_SELFTEST_SCROLL"), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var px) && px > 0)
                Dispatcher.BeginInvoke(new Action(() => PageScroll.ScrollToVerticalOffset(px)), DispatcherPriority.ApplicationIdle);
        };
        DataContextChanged += (_, e) =>
        {
            if (e.OldValue is SettingsViewModel old) Detach(old);
            if (e.NewValue is SettingsViewModel now) Attach(now);
        };
        Unloaded += (_, _) => { _timer.Stop(); };
        Loaded += (_, _) =>
        {
            if (_vm is null) return;
            OnVisibilityChanged();
        };
    }

    private void Attach(SettingsViewModel vm)
    {
        _vm = vm;
        if (vm.Avatar.BrowseFile is null) vm.Avatar.BrowseFile = PickAvatarFile;
        vm.PropertyChanged += OnVmPropertyChanged;
        vm.Page.PropertyChanged += OnPagePropertyChanged;
        ApplyPalette(vm.IsLightTheme);
    }

    private void Detach(SettingsViewModel vm)
    {
        vm.PropertyChanged -= OnVmPropertyChanged;
        vm.Page.PropertyChanged -= OnPagePropertyChanged;
        if (ReferenceEquals(_vm, vm)) _vm = null;
    }

    private void OnVmPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(SettingsViewModel.IsLightTheme) && sender is SettingsViewModel vm)
        {
            if (Dispatcher.CheckAccess()) ApplyPalette(vm.IsLightTheme); else Dispatcher.BeginInvoke(new Action(() => ApplyPalette(vm.IsLightTheme)));
        }
    }

    private void OnPagePropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // a new category / search starts at the top of the list (no jump into the middle of another page)
        if (e.PropertyName is nameof(SettingsPageViewModel.PageTitle) && Dispatcher.CheckAccess()) PageScroll.ScrollToTop();
    }

    /// <summary>Swaps the page's colour dictionary (dark / light; Windows high contrast wins).</summary>
    public void ApplyPalette(bool light)
    {
        var next = SettingsPalette.Build(light, SystemParameters.HighContrast);
        if (_palette is not null) Resources.MergedDictionaries.Remove(_palette);
        Resources.MergedDictionaries.Add(next);
        _palette = next;
        LogoImage.Source = light ? LogoLoader.TryLoad() : LogoLoader.TryLoadForDark();   // no white box: each theme gets the logo variant that reads on it
    }

    /// <summary>The theme the page currently shows (tests).</summary>
    public bool ShowsLightPalette => _palette?["St.IsLight"] is true;

    private void UpdateCompact(double width)
    {
        var compact = width > 0 && width < CompactWidth;
        if (compact == IsCompact) return;
        IsCompact = compact;
        RailColumn.Width = new GridLength(compact ? 78 : 244);
        LogoPlate.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnVisibilityChanged()
    {
        if (IsVisible) { _timer.Start(); _ = RefreshNowAsync(); }
        else _timer.Stop();
    }

    private void OnTick(object? sender, EventArgs e)
    {
        _vm?.Page.Tick();
        if (++_ticks % (int)RefreshEvery.TotalSeconds == 0) _ = RefreshNowAsync();
    }

    private async System.Threading.Tasks.Task RefreshNowAsync()
    {
        if (_vm is null || _refreshing) return;
        _refreshing = true;
        try { await _vm.RefreshFromStoreAsync(); }
        catch (Exception) { /* a failed read changes nothing on the page */ }
        finally { _refreshing = false; }
    }

    /// <summary>A control pushed a value into the view-model (click, typing, keyboard, UI Automation): the card that owns it offers "undo".</summary>
    private void OnSourceUpdated(object? sender, DataTransferEventArgs e)
    {
        if (_vm is null || e.TargetObject is null) return;
        var be = BindingOperations.GetBindingExpression(e.TargetObject, e.Property);
        if (be?.ResolvedSource is not { } src || be.ResolvedSourcePropertyName is not { Length: > 0 } prop) return;
        // a radio group unchecks the old choice by itself and writes "false" back: that is not a person's change. Only the choice that is now true counts.
        if (e.TargetObject is RadioButton && src.GetType().GetProperty(prop)?.GetValue(src) is false) return;
        _vm.Page.NoteUserEdit(src, prop);
    }

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        else if (e.Key == Key.Escape && SearchBox.IsKeyboardFocusWithin && _vm is not null && _vm.Page.HasSearchText) { _vm.Page.SearchText = ""; e.Handled = true; }
    }

    /// <summary>The file picker for avatar.model.path (.vrm only). Returns null when cancelled.</summary>
    private static string? PickAvatarFile()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = UiText.Get("settings.avatar.model.path"),
            Filter = "VRM (*.vrm)|*.vrm",
            CheckFileExists = true,
            InitialDirectory = System.IO.Directory.Exists(VAANI.Shell.Presence.AvatarModelDiscovery.DefaultDirectory) ? VAANI.Shell.Presence.AvatarModelDiscovery.DefaultDirectory : "",
        };
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }

    private void OnSaveKey(object sender, RoutedEventArgs e)
    {
        if (sender is not Button b || b.DataContext is not ProviderSwitchViewModel provider || DataContext is not SettingsViewModel vm) return;
        var box = FindSibling<PasswordBox>(b);
        if (box is null) return;
        var secret = box.SecurePassword.Copy();   // ownership passes to the view-model, which disposes it
        box.Clear();
        _ = vm.SaveProviderKeyAsync(provider, secret);
    }

    /// <summary>FX 2026-12-14 (D): the OpenRouter key: copied as a SecureString, the box cleared at once; nothing about the key is bound, logged or kept here.</summary>
    private void OnSaveOpenRouterKey(object sender, RoutedEventArgs e)
    {
        if (DataContext is not SettingsViewModel vm) return;
        var secret = OpenRouterKeyBox.SecurePassword.Copy();   // ownership passes to the view-model, which disposes it
        OpenRouterKeyBox.Clear();
        _ = vm.OpenRouter.SaveKeyAsync(secret);
    }

    private void OnSaveTerms(object sender, RoutedEventArgs e)
    {
        if (sender is Button b && b.DataContext is ProviderSwitchViewModel provider && DataContext is SettingsViewModel vm)
            _ = vm.SaveTermsAsync(provider);
    }

    private static T? FindSibling<T>(DependencyObject from) where T : DependencyObject
    {
        // climb to the item card (the nearest StackPanel that holds the key row), then search down
        DependencyObject? cur = from;
        while (cur is not null)
        {
            cur = VisualTreeHelper.GetParent(cur);
            if (cur is StackPanel sp && Descend<T>(sp) is { } found) return found;
        }
        return null;
    }

    private static T? Descend<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) return t;
            if (Descend<T>(c) is { } d) return d;
        }
        return null;
    }
}
