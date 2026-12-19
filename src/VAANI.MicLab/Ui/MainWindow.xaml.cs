using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;

namespace VAANI.MicLab.Ui;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        // The theme is merged into the window itself (before InitializeComponent) so the window renders the same with or without a running Application (selftest, tests).
        Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri("/VaaniMicLab;component/Ui/Theme.xaml", UriKind.Relative) });
        InitializeComponent();
        SizeChanged += (_, e) => AdaptToWidth(e.NewSize.Width);
    }

    public MainViewModel? Vm => DataContext as MainViewModel;

    /// <summary>Narrow windows give the side columns less room so the centre (record + result) stays readable.</summary>
    public void AdaptToWidth(double width)
    {
        if (width < 1050) { LeftCol.Width = new GridLength(270); RightCol.Width = new GridLength(340); }
        else if (width < 1250) { LeftCol.Width = new GridLength(290); RightCol.Width = new GridLength(400); }
        else { LeftCol.Width = new GridLength(330); RightCol.Width = new GridLength(560); }
    }

    public void SelectTab(string tab)
    {
        Tabs.SelectedIndex = tab switch { "compare" => 1, "accuracy" => 2, "diagnostics" => 3, _ => 0 };
    }

    // ------------------------------------------------------------------ record button (toggle / hold-to-talk)
    private bool _holdingMouse, _holdingKey;

    private void RecordButton_Click(object sender, RoutedEventArgs e)
    {
        if (Vm is null || Vm.HoldMode) return;      // hold mode is handled by mouse down / up and Space down / up
        Vm.RecordCommand.Execute(null);
    }

    private void RecordButton_Down(object sender, MouseButtonEventArgs e)
    {
        if (Vm is null || !Vm.HoldMode) return;
        _holdingMouse = true;
        RecordButton.CaptureMouse();
        Vm.HoldPress();
        e.Handled = true;
    }

    private void RecordButton_Up(object sender, MouseButtonEventArgs e)
    {
        if (!_holdingMouse) return;
        _holdingMouse = false;
        RecordButton.ReleaseMouseCapture();
        Vm?.HoldRelease();
        e.Handled = true;
    }

    /// <summary>Keys that belong to the focused control (text entry, drop-downs, other buttons, sliders) are left alone.</summary>
    private bool FocusOwnsKey()
    {
        var f = Keyboard.FocusedElement as DependencyObject;
        if (f is null || ReferenceEquals(f, RecordButton)) return false;
        return f is TextBoxBase or ComboBox or ComboBoxItem or ButtonBase or Slider or TabItem or ListBoxItem or DataGridCell or Selector;
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (Vm is null) return;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key == Key.Escape)
        {
            Vm.CancelCommand.Execute(null);
            e.Handled = true;
            return;
        }
        if (key is not (Key.Space or Key.Enter) || FocusOwnsKey()) return;
        if (Vm.HoldMode)
        {
            if (key == Key.Space)
            {
                if (!e.IsRepeat && !_holdingKey) { _holdingKey = true; Vm.HoldPress(); }
                e.Handled = true;
            }
            return;
        }
        if (!e.IsRepeat) Vm.RecordCommand.Execute(null);
        e.Handled = true;
    }

    protected override void OnPreviewKeyUp(KeyEventArgs e)
    {
        base.OnPreviewKeyUp(e);
        if (e.Key == Key.Space && _holdingKey)
        {
            _holdingKey = false;
            Vm?.HoldRelease();
            e.Handled = true;
        }
    }
}
