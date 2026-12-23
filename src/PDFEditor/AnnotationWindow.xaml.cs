using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using PDFEditor.Controls;

namespace PDFEditor;

/// <summary>주석의 내용과 스타일을 묻는 창. 종류에 따라 필요한 칸만 보여 준다. 취소하면 모두 null을 돌려준다.</summary>
public partial class AnnotationWindow : Window
{
    private AnnotationWindow(string title, string message)
    {
        InitializeComponent();
        Title = title;
        Heading.Text = title;
        Message.Text = message;
        ContentBox.Visibility = Visibility.Collapsed;
        ColorPanel.Visibility = Visibility.Collapsed;
        FillPanel.Visibility = Visibility.Collapsed;
        SizePanel.Visibility = Visibility.Collapsed;
    }

    public static (string Text, Color Color, double Size)? AskText(Window? owner, string title, string message, string text, Color color, double size)
    {
        var window = new AnnotationWindow(title, message);
        window.ShowText(text);
        window.ShowColor("색상", color);
        window.ShowSize("글자 크기", Palette.TextSizes, size);
        return window.Ask(owner) ? (window.Text, window.ColorBox.SelectedColor ?? color, window.SelectedSize ?? size) : null;
    }

    public static string? AskNote(Window? owner, string title, string message, string text)
    {
        var window = new AnnotationWindow(title, message);
        window.ShowText(text);
        return window.Ask(owner) ? window.Text : null;
    }

    public static (Color Color, double Width)? AskInk(Window? owner, string title, string message, Color color, double width)
    {
        var window = new AnnotationWindow(title, message);
        window.ShowColor("색상", color);
        window.ShowSize("굵기", Palette.LineWidths, width);
        return window.Ask(owner) ? (window.ColorBox.SelectedColor ?? color, window.SelectedSize ?? width) : null;
    }

    public static (Color Color, double Width, Color? Fill)? AskShape(Window? owner, string title, string message, Color color, double width, Color? fill)
    {
        var window = new AnnotationWindow(title, message);
        window.ShowColor("테두리", color);
        window.FillPanel.Visibility = Visibility.Visible;
        window.FillBox.SelectedColor = fill;
        window.ShowSize("굵기", Palette.LineWidths, width);
        return window.Ask(owner) ? (window.ColorBox.SelectedColor ?? color, window.SelectedSize ?? width, window.FillBox.SelectedColor) : null;
    }

    public static Color? AskColor(Window? owner, string title, string message, Color color)
    {
        var window = new AnnotationWindow(title, message);
        window.ShowColor("색상", color);
        return window.Ask(owner) ? window.ColorBox.SelectedColor ?? color : null;
    }

    // 줄바꿈은 PDF에 저장하는 방식과 같게 맞춘다.
    private string Text => ContentBox.Text.ReplaceLineEndings("\n").TrimEnd();

    private double? SelectedSize => SizeBox.SelectedItem as double?;

    private bool Ask(Window? owner)
    {
        if (owner is { IsVisible: true }) Owner = owner;
        return ShowDialog() == true;
    }

    private void ShowText(string text)
    {
        ContentBox.Visibility = Visibility.Visible;
        ContentBox.Text = text;
        ConfirmButton.IsEnabled = !string.IsNullOrWhiteSpace(text);
        Loaded += (_, _) =>
        {
            ContentBox.Focus();
            ContentBox.SelectAll();
        };
    }

    private void ShowColor(string label, Color color)
    {
        ColorPanel.Visibility = Visibility.Visible;
        ColorLabel.Text = label;
        AutomationProperties.SetName(ColorBox, label);
        // 투명도는 종류마다 정해져 있으므로 색만 비교한다.
        color.A = 255;
        ColorBox.SelectedColor = color;
    }

    private void ShowSize(string label, IReadOnlyList<double> sizes, double current)
    {
        SizePanel.Visibility = Visibility.Visible;
        SizeLabel.Text = label;
        AutomationProperties.SetName(SizeBox, label);
        current = Math.Round(current, 2);
        SizeBox.ItemsSource = Palette.With(sizes, current);
        SizeBox.SelectedItem = current;
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e) => ConfirmButton.IsEnabled = !string.IsNullOrWhiteSpace(ContentBox.Text);

    /// <summary>내용 칸에서 Enter는 줄을 바꾸므로 Ctrl+Enter로 확인한다.</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.Control || !ConfirmButton.IsEnabled) return;
        e.Handled = true;
        DialogResult = true;
    }

    private void OnConfirm(object sender, RoutedEventArgs e) => DialogResult = true;
}
