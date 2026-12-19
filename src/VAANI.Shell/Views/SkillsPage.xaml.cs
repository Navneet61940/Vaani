using System;
using System.Collections.Generic;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using VAANI.Shell.Theme;
using VAANI.Shell.ViewModels;

namespace VAANI.Shell.Views;

/// <summary>Settings > Skills &amp; Plugins (SU 2026-12-14). DataContext = SkillsPageViewModel. Drag several zips / folders onto the page, or pick
/// several zips at once; the view-model expands folders, imports off the UI thread and lists a plain result per item.</summary>
public partial class SkillsPage : UserControl
{
    public SkillsPage()
    {
        InitializeComponent();
        DragEnter += OnDragOver;
        DragOver += OnDragOver;
        DragLeave += (_, _) => DropHint.Visibility = Visibility.Collapsed;
        Drop += OnDrop;
        DataContextChanged += (_, e) => { if (e.NewValue is SkillsPageViewModel vm && vm.PickZips is null) vm.PickZips = PickZipFiles; };
    }

    private void OnDragOver(object sender, DragEventArgs e)
    {
        var ok = e.Data.GetDataPresent(DataFormats.FileDrop) && DataContext is SkillsPageViewModel { IsAvailable: true, IsBusy: false };
        e.Effects = ok ? DragDropEffects.Copy : DragDropEffects.None;
        DropHint.Visibility = ok ? Visibility.Visible : Visibility.Collapsed;
        e.Handled = true;
    }

    private void OnDrop(object sender, DragEventArgs e)
    {
        DropHint.Visibility = Visibility.Collapsed;
        if (DataContext is not SkillsPageViewModel vm || e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;
        e.Handled = true;
        _ = vm.ImportPathsAsync(paths);
    }

    /// <summary>Multi-select picker for .zip files. Null when cancelled.</summary>
    private static IReadOnlyList<string>? PickZipFiles()
    {
        var dlg = new Microsoft.Win32.OpenFileDialog
        {
            Title = UiText.Get("skills.add.choose"),
            Filter = UiText.Get("skills.add.filter") + " (*.zip)|*.zip",
            Multiselect = true,
            CheckFileExists = true,
        };
        return dlg.ShowDialog() == true ? dlg.FileNames.ToList() : null;
    }
}
