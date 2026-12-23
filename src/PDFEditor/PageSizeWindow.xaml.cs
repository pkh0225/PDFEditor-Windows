using System.Globalization;
using System.Windows;
using System.Windows.Controls;

namespace PDFEditor;

/// <summary>고른 페이지의 용지 크기를 정하는 창.</summary>
public partial class PageSizeWindow : Window
{
    private const double PointsPerMillimeter = 72 / 25.4;

    /// <param name="Size">세로 방향의 크기(mm). 직접 입력이면 null.</param>
    private sealed record Paper(string Name, Size? Size);

    private static readonly Paper[] Papers =
    [
        new("A3", new Size(297, 420)),
        new("A4", new Size(210, 297)),
        new("A5", new Size(148, 210)),
        new("Letter", new Size(215.9, 279.4)),
        new("Legal", new Size(215.9, 355.6)),
        new("직접 입력", null),
    ];

    private PageSizeWindow(IReadOnlyList<Size> current)
    {
        InitializeComponent();
        CountText.Text = $"선택한 {current.Count}페이지의 용지 크기를 변경합니다.";
        CurrentText.Text = Describe(current);
        PaperBox.ItemsSource = Papers;
        PaperBox.SelectedItem = Papers[1];
        ShowFitText();
    }

    /// <summary>보이는 방향의 용지 크기(pt)와 내용을 맞출지를 돌려준다. 취소하면 null.</summary>
    public static (Size Paper, bool FitsContent)? Ask(Window? owner, IReadOnlyList<Size> current)
    {
        var window = new PageSizeWindow(current) { Owner = owner };
        if (window.ShowDialog() != true || window.ReadSize() is not { } size) return null;
        return (size, window.FitBox.IsChecked == true);
    }

    internal static string Describe(IReadOnlyList<Size> sizes)
    {
        if (sizes.Count == 0) return "선택한 페이지 없음";
        var first = sizes[0];
        if (sizes.Any(size => Math.Abs(size.Width - first.Width) >= 0.5 || Math.Abs(size.Height - first.Height) >= 0.5)) return "혼합 크기";
        double width = first.Width / PointsPerMillimeter;
        double height = first.Height / PointsPerMillimeter;
        var match = Papers.FirstOrDefault(paper => paper.Size is { } size
            && Math.Abs(Math.Min(width, height) - size.Width) < 0.5 && Math.Abs(Math.Max(width, height) - size.Height) < 0.5);
        string name = match is null ? "" : $"{match.Name} · ";
        return $"{name}{width:F1} × {height:F1}mm · {(width > height ? "가로" : "세로")}";
    }

    private static double? ReadMillimeters(TextBox box) =>
        double.TryParse(box.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out double value) && value is >= 1 and <= 5080 ? value : null;

    private Size? ReadSize() => ReadMillimeters(WidthBox) is { } width && ReadMillimeters(HeightBox) is { } height
        ? new Size(width * PointsPerMillimeter, height * PointsPerMillimeter) : null;

    private void ShowPaper()
    {
        if (PaperBox.SelectedItem is not Paper { Size: { } size }) return;
        bool isLandscape = LandscapeButton.IsChecked == true;
        WidthBox.Text = (isLandscape ? size.Height : size.Width).ToString("F1", CultureInfo.CurrentCulture);
        HeightBox.Text = (isLandscape ? size.Width : size.Height).ToString("F1", CultureInfo.CurrentCulture);
    }

    private void OnPaperChanged(object sender, SelectionChangedEventArgs e) => ShowPaper();

    private void OnOrientationChanged(object sender, RoutedEventArgs e)
    {
        // XAML을 읽는 동안에도 불리므로 다른 컨트롤이 아직 없을 수 있다.
        if (!IsInitialized) return;
        if (PaperBox.SelectedItem is Paper { Size: not null })
        {
            ShowPaper();
        }
        else if (ReadMillimeters(WidthBox) is { } width && ReadMillimeters(HeightBox) is { } height
            && width > height != (LandscapeButton.IsChecked == true))
        {
            (WidthBox.Text, HeightBox.Text) = (HeightBox.Text, WidthBox.Text);
        }
    }

    private void OnSizeTextChanged(object sender, TextChangedEventArgs e)
    {
        if (!IsInitialized) return;
        ApplyButton.IsEnabled = ReadSize() is not null;
        // 크기를 고쳐 쓰면 용지 이름과 맞지 않으므로 직접 입력으로 바꾼다.
        if (((TextBox)sender).IsKeyboardFocused) PaperBox.SelectedItem = Papers[^1];
    }

    private void OnFitChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized) ShowFitText();
    }

    private void ShowFitText() => FitText.Text = FitBox.IsChecked == true
        ? "내용의 비율을 유지하고 가운데 배치합니다. 주석은 페이지에 합쳐져 개별 편집이 어려울 수 있습니다."
        : "내용의 크기를 유지합니다. 용지 밖의 내용은 가려질 수 있습니다.";

    private void OnApply(object sender, RoutedEventArgs e) => DialogResult = true;
}
