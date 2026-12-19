using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using VAANI.Shell;
using VAANI.Shell.ViewModels;

namespace VAANI.Tests.Shell.Views;

/// <summary>Collects WPF data-binding trace output (BindingExpression path errors etc.) while a view is alive.</summary>
internal sealed class BindingErrorCollector : TraceListener, IDisposable
{
    private readonly List<string> _messages = new();
    private readonly SourceLevels _old;

    public BindingErrorCollector()
    {
        PresentationTraceSources.Refresh();
        _old = PresentationTraceSources.DataBindingSource.Switch.Level;
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;
        PresentationTraceSources.DataBindingSource.Listeners.Add(this);
    }

    public IReadOnlyList<string> Messages => _messages;
    public override void Write(string? message) { if (!string.IsNullOrWhiteSpace(message)) lock (_messages) _messages.Add(message); }
    public override void WriteLine(string? message) => Write(message);

    public new void Dispose()
    {
        PresentationTraceSources.DataBindingSource.Listeners.Remove(this);
        PresentationTraceSources.DataBindingSource.Switch.Level = _old;
        base.Dispose();
    }
}

internal static class ViewTestHost
{
    /// <summary>Shows content in an off-screen window (so Loaded fires and templates generate) and lays it out.</summary>
    public static Window Show(FrameworkElement content, object? dataContext = null, double width = 900, double height = 700)
    {
        if (dataContext is not null) content.DataContext = dataContext;
        var w = new Window
        {
            Content = content, Width = width, Height = height, WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -32000, Top = -32000, ShowInTaskbar = false, ShowActivated = false,
            Background = Brushes.Black,
        };
        w.Resources.MergedDictionaries.Add(VAANI.Tests.Shell.Theme.ThemeLoader.Load());
        w.Show();
        Settle(w);
        return w;
    }

    public static void Settle(Window w)
    {
        w.UpdateLayout();
        StaTestRunner.Pump();
        w.UpdateLayout();
        StaTestRunner.Pump();
    }

    public static MainViewModel NewMainViewModel(bool firstRun = false) => ShellComposition.Create(showFirstRun: firstRun);

    public static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        var n = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < n; i++)
        {
            var c = VisualTreeHelper.GetChild(root, i);
            if (c is T t) yield return t;
            foreach (var d in Descendants<T>(c)) yield return d;
        }
    }

    /// <summary>Interactive controls that appear in the view itself (not the inner parts of another control's template).</summary>
    public static IEnumerable<Control> InteractiveControls(DependencyObject root)
    {
        foreach (var c in Descendants<Control>(root))
        {
            if (c is not (Button or ToggleButton or TextBox or CheckBox or ComboBox or RadioButton)) continue;
            if (c is RepeatButton or Thumb) continue;
            if (c is FrameworkElement { TemplatedParent: Control }) continue;
            yield return c;
        }
    }

    public static string Describe(Control c) =>
        $"{c.GetType().Name} name='{c.Name}' content='{(c as ContentControl)?.Content ?? (c as TextBox)?.Text}'";

    /// <summary>
    /// Finds the element with the given Name anywhere under root, across XAML namescopes (the redesigned shell nests RailView, RibbonView,
    /// StageView... each with its own scope, so MainWindow.FindName no longer reaches their parts). Walks the logical and the visual tree.
    /// </summary>
    /// <summary>Untyped FindInTree, the drop-in for <c>window.FindName(name)</c> that also reaches inside nested views.</summary>
    public static object? FindAny(DependencyObject root, string name) => FindInTree<FrameworkElement>(root, name);

    public static T? FindInTree<T>(DependencyObject root, string name) where T : class
    {
        var seen = new HashSet<DependencyObject>();
        return Walk(root);

        T? Walk(DependencyObject d)
        {
            if (!seen.Add(d)) return null;
            if (d is FrameworkElement { Name: var n } fe && n == name && fe is T hit) return hit;
            if (d is FrameworkElement scopeOwner && scopeOwner.FindName(name) is T viaScope) return viaScope;
            foreach (var child in LogicalTreeHelper.GetChildren(d).OfType<DependencyObject>())
                if (Walk(child) is { } r) return r;
            if (d is System.Windows.Media.Visual or System.Windows.Media.Media3D.Visual3D)
            {
                var count = VisualTreeHelper.GetChildrenCount(d);
                for (var i = 0; i < count; i++)
                    if (Walk(VisualTreeHelper.GetChild(d, i)) is { } r) return r;
            }
            return null;
        }
    }

    public static T Named<T>(FrameworkElement scope, string name) where T : class =>
        // ADAPTED for the redesign: parts now live inside nested views (RailView, RibbonView, ...) with their own namescopes, so fall back to a tree search.
        (scope.FindName(name) as T ?? FindInTree<T>(scope, name)) ?? throw new InvalidOperationException($"element '{name}' ({typeof(T).Name}) not found");

    /// <summary>The element with the given name inside the generated container of an ItemsControl item.</summary>
    public static T InItem<T>(ItemsControl list, int index, string name) where T : class
    {
        var container = (ContentPresenter?)list.ItemContainerGenerator.ContainerFromIndex(index)
            ?? throw new InvalidOperationException("no container for item " + index);
        container.ApplyTemplate();
        return container.ContentTemplate.FindName(name, container) as T
            ?? throw new InvalidOperationException($"'{name}' not found in item {index}");
    }
}
