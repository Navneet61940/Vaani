using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using VAANI.Brain.Screen;

namespace VAANI.Shell.Overlay;

/// <summary>
/// Screen Lens overlay: transparent, topmost, click-through, never takes focus. Draws Brain overlay shapes
/// (physical pixels) onto a Canvas after per-monitor DPI conversion. Native WPF only.
/// </summary>
public sealed class ScreenLensWindow : Window
{
    private readonly Canvas _canvas = new() { Background = Brushes.Transparent, IsHitTestVisible = false };
    private IReadOnlyList<OverlayShape> _shapes = Array.Empty<OverlayShape>();
    private ScreenRect _physical = new(0, 0, 0, 0);

    public ScreenLensWindow()
    {
        AllowsTransparency = true;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        Background = Brushes.Transparent;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Focusable = false;
        IsHitTestVisible = false;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = 0; Top = 0; Width = 1; Height = 1;
        Content = _canvas;
        System.Windows.Automation.AutomationProperties.SetName(this, "Vaani Screen Lens overlay");
        SourceInitialized += OnSourceInitialized;
        DpiChanged += (_, _) => Redraw();
    }

    /// <summary>The primitives of the last drawn overlay (DIPs). Empty after <see cref="ClearOverlay"/>.</summary>
    public IReadOnlyList<OverlayPrimitive> LastPrimitives { get; private set; } = Array.Empty<OverlayPrimitive>();
    /// <summary>False when the extended-style call failed on a real handle (reported, not swallowed).</summary>
    public bool ClickThroughApplied { get; private set; }
    /// <summary>False when the window could not be kept out of screenshots (reported, not swallowed).</summary>
    public bool ExcludedFromCapture { get; private set; }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        ClickThroughApplied = OverlayWindowStyles.ApplyTo(hwnd);
        ExcludedFromCapture = OverlayWindowStyles.ExcludeFromCapture(hwnd);
        if (_physical.W > 0) PlacePhysical(hwnd);
    }

    /// <summary>Draws the shapes. <paramref name="screenPhysical"/> is the monitor rectangle in physical pixels the window covers (default: remembered or primary).</summary>
    public void ShowOverlay(IReadOnlyList<OverlayShape> shapes, ScreenRect? screenPhysical = null)
    {
        _shapes = shapes ?? Array.Empty<OverlayShape>();
        if (screenPhysical is not null) _physical = screenPhysical;
        else if (_physical.W <= 0)
            _physical = new ScreenRect(0, 0, GetSystemMetrics(0), GetSystemMetrics(1));
        if (!IsVisible) Show();
        PlacePhysical(new WindowInteropHelper(this).Handle);
        Redraw();
    }

    public void ClearOverlay()
    {
        _shapes = Array.Empty<OverlayShape>();
        LastPrimitives = Array.Empty<OverlayPrimitive>();
        _canvas.Children.Clear();
        if (IsVisible) Hide();
    }

    private void Redraw()
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var conv = OverlayDpiConverter.FromDpi(dpi.PixelsPerInchX, dpi.PixelsPerInchY, _physical.X, _physical.Y);
        LastPrimitives = OverlayShapeMapper.Map(_shapes, conv);
        OverlayCanvasRenderer.Render(_canvas, LastPrimitives);
    }

    private void PlacePhysical(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || _physical.W <= 0) return;
        // HWND_TOPMOST = -1, SWP_NOACTIVATE = 0x10. Physical pixels, so per-monitor DPI cannot skew the placement.
        SetWindowPos(hwnd, new IntPtr(-1), (int)_physical.X, (int)_physical.Y, (int)_physical.W, (int)_physical.H, 0x0010);
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool SetWindowPos(IntPtr hWnd, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);
}
