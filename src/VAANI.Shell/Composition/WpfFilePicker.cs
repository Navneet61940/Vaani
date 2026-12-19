using System;
using System.IO;
using VAANI.Shell.ViewModels;
using Microsoft.Win32;

namespace VAANI.Shell.Composition;

/// <summary>The Windows open-file dialog. Must be called on the UI thread. Opens nothing but the dialog; never reads the chosen file.</summary>
public sealed class WpfFilePicker : IFilePicker
{
    public string? PickFile(string filter, string? currentPath)
    {
        var dlg = new OpenFileDialog { Filter = filter, CheckFileExists = true, Multiselect = false };
        try
        {
            var dir = string.IsNullOrWhiteSpace(currentPath) ? null : Path.GetDirectoryName(currentPath.Trim().Trim('"'));
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir)) dlg.InitialDirectory = dir;
        }
        catch (Exception) { /* a bad current path only means the dialog starts in its default folder */ }
        return dlg.ShowDialog() == true ? dlg.FileName : null;
    }
}
