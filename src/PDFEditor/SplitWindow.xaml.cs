using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace PDFEditor;

/// <summary>몇 페이지마다 나눌지 정하는 창.</summary>
public partial class SplitWindow : Window
{
    private readonly int _pageCount;

    internal SplitWindow(int pageCount)
    {
        _pageCount = pageCount;
        InitializeComponent();
        TotalText.Text = $"전체 {pageCount}페이지";
        CountBox.SelectAll();
        FocusManager.SetFocusedElement(this, CountBox);
        Check();
    }

    /// <returns>파일당 페이지 수. 취소하면 null.</returns>
    public static int? Ask(Window? owner, int pageCount)
    {
        var window = new SplitWindow(pageCount);
        if (owner is { IsVisible: true }) window.Owner = owner;
        return window.ShowDialog() == true ? window.Read() : null;
    }

    internal int? Read() =>
        int.TryParse(CountBox.Text, NumberStyles.None, CultureInfo.CurrentCulture, out int count) && count > 0 ? count : null;

    private void Check()
    {
        if (!IsInitialized) return;
        SplitButton.IsEnabled = Read() is not null;
        ResultText.Text = Read() is { } count ? $"예상 파일 수 {(_pageCount - 1) / count + 1}개" : "1 이상의 숫자를 입력하세요.";
    }

    private void OnTextChanged(object sender, TextChangedEventArgs e) => Check();

    private void OnSplit(object sender, RoutedEventArgs e) => DialogResult = true;
}
