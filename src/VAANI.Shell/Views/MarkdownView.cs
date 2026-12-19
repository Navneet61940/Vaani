// FX 2026-12-14 (E5): renders MarkdownLite blocks in the turn bubble: headings, bullets, numbered lists, bold / italic / inline code and code blocks,
// with NO truncation (the whole text, wrapping). Every block is a TextBlock (screen readers and UI Automation read each one as text); a code block is a
// read-only, selectable TextBox in a monospace font. Colours come from the conversation theme (inherited foreground), so it works on every bubble.
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using VAANI.Shell.Theme;

namespace VAANI.Shell.Views;

public sealed class MarkdownView : ContentControl
{
    public static readonly DependencyProperty MarkdownProperty = DependencyProperty.Register(nameof(Markdown), typeof(string), typeof(MarkdownView),
        new PropertyMetadata("", (d, _) => ((MarkdownView)d).Rebuild()));

    public string Markdown { get => (string)GetValue(MarkdownProperty); set => SetValue(MarkdownProperty, value); }

    /// <summary>Base font size of the body text (headings are larger).</summary>
    public double BodySize { get; set; } = 15;

    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Courier New");

    public MarkdownView() { Focusable = false; IsTabStop = false; }

    private void Rebuild()
    {
        var panel = new StackPanel();
        var blocks = MarkdownLite.Parse(Markdown);
        for (var i = 0; i < blocks.Count; i++)
        {
            var b = blocks[i];
            var first = i == 0;
            switch (b.Kind)
            {
                case MdBlockKind.Heading:
                {
                    var t = Text(b, BodySize + (b.Level switch { 1 => 6, 2 => 4, _ => 2 }), FontWeights.SemiBold);
                    t.Margin = new Thickness(0, first ? 0 : 12, 0, 4);
                    panel.Children.Add(t);
                    break;
                }
                case MdBlockKind.Bullet or MdBlockKind.Numbered:
                {
                    var g = new Grid { Margin = new Thickness(6 + b.Level * 18, 2, 0, 2) };
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(b.Kind == MdBlockKind.Numbered ? 26 : 16) });
                    g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    var mark = new TextBlock { Text = b.Kind == MdBlockKind.Numbered ? b.Number + "." : "•", FontSize = BodySize, Opacity = 0.85 };
                    var body = Text(b, BodySize, FontWeights.Normal);
                    Grid.SetColumn(body, 1);
                    g.Children.Add(mark); g.Children.Add(body);
                    panel.Children.Add(g);
                    break;
                }
                case MdBlockKind.Code:
                {
                    var box = new TextBox
                    {
                        Text = b.Code ?? "", IsReadOnly = true, FontFamily = Mono, FontSize = BodySize - 2, TextWrapping = TextWrapping.Wrap,
                        Background = new SolidColorBrush(Color.FromArgb(0x33, 0, 0, 0)), BorderBrush = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)),
                        BorderThickness = new Thickness(1), Padding = new Thickness(10, 8, 10, 8), Margin = new Thickness(0, 6, 0, 6),
                    };
                    box.SetBinding(TextBox.ForegroundProperty, new System.Windows.Data.Binding(nameof(Foreground)) { RelativeSource = new System.Windows.Data.RelativeSource(System.Windows.Data.RelativeSourceMode.FindAncestor, typeof(MarkdownView), 1) });
                    System.Windows.Automation.AutomationProperties.SetName(box, "Code" + (b.Language is { } l ? " (" + l + ")" : ""));
                    System.Windows.Automation.AutomationProperties.SetAutomationId(box, "MarkdownCode" + i);
                    panel.Children.Add(box);
                    break;
                }
                case MdBlockKind.Rule:
                    panel.Children.Add(new Border { Height = 1, Background = new SolidColorBrush(Color.FromArgb(0x40, 0xFF, 0xFF, 0xFF)), Margin = new Thickness(0, 8, 0, 8) });
                    break;
                default:
                {
                    var t = Text(b, BodySize, FontWeights.Normal);
                    t.Margin = new Thickness(0, first ? 0 : 6, 0, 2);
                    panel.Children.Add(t);
                    break;
                }
            }
        }
        Content = panel;
    }

    private TextBlock Text(MdBlock b, double size, FontWeight weight)
    {
        var t = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = size, FontWeight = weight, LineHeight = size * 1.4 };
        foreach (var s in b.Spans)
        {
            Inline run = s.Kind switch
            {
                MdSpanKind.Bold => new Bold(new Run(s.Text)),
                MdSpanKind.Italic => new Italic(new Run(s.Text)),
                MdSpanKind.Code => new Run(s.Text) { FontFamily = Mono, Background = new SolidColorBrush(Color.FromArgb(0x30, 0x80, 0x80, 0x80)) },
                _ => new Run(s.Text),
            };
            t.Inlines.Add(run);
        }
        return t;
    }
}
