using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using PDFEditor.Documents;

namespace PDFEditor;

/// <summary>워터마크나 페이지 번호의 내용과 범위를 정하는 창.</summary>
public partial class LabelWindow : Window
{
    private readonly bool _isNumber;

    internal LabelWindow(bool isNumber, int pageCount, int selectedCount)
    {
        _isNumber = isNumber;
        InitializeComponent();
        Title = Heading.Text = isNumber ? "페이지 번호 추가" : "워터마크 추가";
        WatermarkPanel.Visibility = isNumber ? Visibility.Collapsed : Visibility.Visible;
        NumberPanel.Visibility = isNumber ? Visibility.Visible : Visibility.Collapsed;
        SizeBox.Text = isNumber ? "12" : "48";
        AllButton.Content = $"모든 페이지 ({pageCount}페이지)";
        SelectedButton.Content = $"선택한 페이지 ({selectedCount}페이지)";
        SelectedButton.IsEnabled = selectedCount > 0;
        var first = isNumber ? StartBox : WatermarkBox;
        first.SelectAll();
        System.Windows.Input.FocusManager.SetFocusedElement(this, first);
        Check();
    }

    /// <returns>취소하면 null.</returns>
    public static (PageLabel Label, bool AllPages)? Ask(Window? owner, bool isNumber, int pageCount, int selectedCount)
    {
        var window = new LabelWindow(isNumber, pageCount, selectedCount);
        if (owner is { IsVisible: true }) window.Owner = owner;
        return window.ShowDialog() == true && window.Read() is { } label ? (label, window.AllButton.IsChecked == true) : null;
    }

    /// <summary>입력한 값. 쓸 수 없는 값이 있으면 null.</summary>
    internal PageLabel? Read()
    {
        if (!double.TryParse(SizeBox.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double size) || size is not (>= 1 and <= 300)) return null;
        if (!_isNumber) return string.IsNullOrWhiteSpace(WatermarkBox.Text) ? null : new PageLabel(WatermarkBox.Text, null, size, OpacitySlider.Value / 100);
        return int.TryParse(StartBox.Text, NumberStyles.None, CultureInfo.CurrentCulture, out int start) && start is >= 1 and <= 1_000_000
            ? new PageLabel("", start, size, 1) : null;
    }

    private void Check()
    {
        if (!IsInitialized) return;
        bool isValid = Read() is not null;
        AddButton.IsEnabled = isValid;
        ProblemText.Text = isValid ? ""
            : _isNumber ? "시작 번호는 1~1,000,000, 글자 크기는 1~300으로 입력하세요." : "글자를 입력하고, 글자 크기는 1~300으로 입력하세요.";
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e) => Check();

    private void OnOpacityChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (OpacityText is not null) OpacityText.Text = $"{e.NewValue:0}%";
    }

    private void OnAdd(object sender, RoutedEventArgs e) => DialogResult = true;
}
