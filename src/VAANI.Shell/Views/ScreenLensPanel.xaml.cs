using System.Windows.Controls;

namespace VAANI.Shell.Views;

/// <summary>On/off + the last explanation. The overlay itself is a separate window (Overlay/). DataContext = MainViewModel.</summary>
public partial class ScreenLensPanel : UserControl
{
    public ScreenLensPanel() => InitializeComponent();
}
