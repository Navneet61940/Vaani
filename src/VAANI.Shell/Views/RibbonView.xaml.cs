using System.Windows.Controls;
using VAANI.Shell.Theme;

namespace VAANI.Shell.Views;

/// <summary>
/// Always-visible honesty ribbon: brand (logo, word mark, sample badge), status chips, language chip and the safety cluster (kill switch + Stop all).
/// DataContext = MainViewModel (chips bind Ribbon.*). Code-behind only loads the logo defensively; everything else is bound.
/// </summary>
public partial class RibbonView : UserControl
{
    public RibbonView()
    {
        InitializeComponent();
        AttachLogo();
        SizeChanged += (_, e) => ApplyWidth(e.NewSize.Width);
    }

    /// <summary>Below this width the status chips move to their own row under the brand and safety cluster, so no chip text is cut.</summary>
    public const double WideLayoutMinWidth = 1280;

    private void ApplyWidth(double width)
    {
        var wide = width >= WideLayoutMinWidth;
        System.Windows.Controls.Grid.SetRow(StatusChips, wide ? 0 : 1);
        System.Windows.Controls.Grid.SetColumn(StatusChips, wide ? 1 : 0);
        System.Windows.Controls.Grid.SetColumnSpan(StatusChips, wide ? 1 : 4);
        StatusChips.Margin = wide ? new System.Windows.Thickness(0) : new System.Windows.Thickness(0, 6, 0, 0);
    }

    private void AttachLogo()
    {
        var logo = LogoLoader.TryLoadForDark();
        if (logo is null) { LogoPlate.Visibility = System.Windows.Visibility.Collapsed; return; }   // the text mark remains
        LogoImage.Source = logo;
    }
}
