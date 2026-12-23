using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using PDFEditor.Pdfium;

namespace PDFEditor;

/// <summary>저장 확인 창에 넣는 "용량 줄이기" 선택지.</summary>
internal sealed class CompressionPanel : StackPanel
{
    private static readonly (string Title, string Detail)[] Choices =
    [
        ("약하게", "화질을 거의 유지합니다. 조금 줄어듭니다."),
        ("보통", "화질과 용량의 균형을 맞춥니다."),
        ("강하게", "용량을 가장 많이 줄입니다. 사진·스캔이 흐려질 수 있습니다."),
    ];

    private readonly CheckBox? _box;
    private readonly ComboBox _list = new() { MinWidth = 120, ItemsSource = Choices.Select(choice => choice.Title), SelectedIndex = 1 };
    private readonly TextBlock _detail = new() { Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap };

    /// <param name="isOptional">줄이지 않는 것도 고를 수 있게 확인란을 보인다.</param>
    public CompressionPanel(bool isOptional)
    {
        AutomationProperties.SetName(_list, "용량 줄이기 강도");
        _detail.SetResourceReference(TextBlock.ForegroundProperty, "TextFillColorSecondaryBrush");
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        if (isOptional)
        {
            _box = new CheckBox { Content = "용량 줄이기", Margin = new Thickness(0, 0, 16, 0), VerticalAlignment = VerticalAlignment.Center };
            _box.Checked += (_, _) => Show();
            _box.Unchecked += (_, _) => Show();
            row.Children.Add(_box);
        }
        row.Children.Add(_list);
        Children.Add(row);
        Children.Add(_detail);
        _list.SelectionChanged += (_, _) => Show();
        Show();
    }

    /// <summary>고른 강도. 줄이지 않으면 null.</summary>
    public CompressionStrength? Strength => _box is { IsChecked: not true } ? null : (CompressionStrength)_list.SelectedIndex;

    private void Show()
    {
        _list.IsEnabled = _box is not { IsChecked: not true };
        _detail.Text = Strength is { } strength ? Choices[(int)strength].Detail : "사진·스캔 이미지를 다시 압축합니다. 글자 검색은 그대로 됩니다.";
    }
}
