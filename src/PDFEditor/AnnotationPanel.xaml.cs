using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor;

/// <summary>주석 목록의 한 줄.</summary>
public sealed record AnnotationRow(PageItem Page, int PageNumber, Annotation Annotation)
{
    public string Text => Annotation.Text.Trim();
    public bool HasText => Text.Length > 0;
    public bool CanEdit => Annotation.CanEdit;
    public string Heading => $"{PageNumber}페이지 · {NameOf(Annotation.Kind)}";
    public string AccessibleName => HasText ? $"{Heading}, {Text}" : Heading;

    public static string NameOf(AnnotationKind kind) => kind switch
    {
        AnnotationKind.Text => "텍스트",
        AnnotationKind.Note => "메모",
        AnnotationKind.Markup => "형광펜·밑줄",
        AnnotationKind.Shape => "도형",
        AnnotationKind.Ink => "손글씨",
        AnnotationKind.Image => "이미지",
        _ => "기타",
    };
}

/// <summary>문서의 모든 주석을 검색하고, 찾아가고, 고치거나 지우는 목록.</summary>
public partial class AnnotationPanel : UserControl
{
    private sealed record Choice<T>(string Name, T? Value) where T : struct;

    private static readonly Choice<AnnotationKind>[] Kinds =
        [new("전체", null), .. Enum.GetValues<AnnotationKind>().Select(kind => new Choice<AnnotationKind>(AnnotationRow.NameOf(kind), kind))];

    private IReadOnlyList<AnnotationRow> _all = [];
    private CancellationTokenSource? _reading;
    private bool _isFilling;

    public AnnotationPanel()
    {
        InitializeComponent();
        KindBox.ItemsSource = Kinds;
        KindBox.SelectedIndex = 0;
        FillPages(0);
    }

    public event EventHandler? Closed;
    public event EventHandler<AnnotationRow>? GoToRequested;
    public event EventHandler<AnnotationRow>? EditRequested;
    public event EventHandler<AnnotationRow>? DeleteRequested;

    /// <summary>문서에서 주석을 다시 읽는다. 앞서 읽던 것은 멈춘다.</summary>
    public async Task RefreshAsync(IReadOnlyList<PageItem> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        Stop();
        using var reading = new CancellationTokenSource();
        _reading = reading;
        (PageItem Item, PageContent Content)[] targets = [.. pages.Select(page => (page, page.Content))];
        List<AnnotationRow> rows = [];
        try
        {
            for (int index = 0; index < targets.Length; index++)
            {
                try
                {
                    foreach (var annotation in await targets[index].Content.ReadAnnotationsAsync())
                    {
                        rows.Add(new AnnotationRow(targets[index].Item, index + 1, annotation));
                    }
                }
                catch (InvalidDataException ex)
                {
                    // 한 페이지가 손상돼도 나머지 주석은 보여 준다.
                    Trace.TraceWarning($"{index + 1}페이지의 주석을 읽지 못했습니다: {ex.Message}");
                }
                if (reading.IsCancellationRequested) return;
                if (index % 50 == 49) CountText.Text = $"주석을 읽는 중… {index + 1}/{targets.Length}페이지";
            }
            _all = rows;
            FillPages(targets.Length);
            ShowRows();
        }
        catch (ObjectDisposedException)
        {
            // 읽는 동안 탭을 닫았다.
        }
        finally
        {
            if (ReferenceEquals(_reading, reading)) _reading = null;
        }
    }

    /// <summary>읽던 것을 멈춘다.</summary>
    public void Stop() => _reading?.Cancel();

    private void FillPages(int count)
    {
        int? selected = (PageBox.SelectedItem as Choice<int>)?.Value;
        // 주석이 있는 페이지만 고를 수 있게 한다. 고른 페이지의 주석을 모두 지워도 필터는 유지한다.
        var numbers = _all.Select(row => row.PageNumber).Distinct().Union(selected is { } kept && kept <= count ? [kept] : []).Order();
        Choice<int>[] choices = [new("전체 페이지", null), .. numbers.Select(number => new Choice<int>($"{number}페이지", number))];
        _isFilling = true;
        PageBox.ItemsSource = choices;
        PageBox.SelectedItem = choices.FirstOrDefault(choice => choice.Value == selected) ?? choices[0];
        _isFilling = false;
    }

    private void ShowRows()
    {
        var kind = (KindBox.SelectedItem as Choice<AnnotationKind>)?.Value;
        int? page = (PageBox.SelectedItem as Choice<int>)?.Value;
        string search = SearchBox.Text.Trim();
        var selected = (Rows.SelectedItem as AnnotationRow)?.Annotation;
        AnnotationRow[] shown =
        [
            .. _all.Where(row => (kind is null || row.Annotation.Kind == kind) && (page is null || row.PageNumber == page)
                && row.AccessibleName.Contains(search, StringComparison.CurrentCultureIgnoreCase)),
        ];
        Rows.ItemsSource = shown;
        Rows.SelectedItem = shown.FirstOrDefault(row => ReferenceEquals(row.Annotation, selected));
        CountText.Text = shown.Length == 0 ? (_all.Count == 0 ? "주석이 없습니다" : "조건에 맞는 주석이 없습니다") : $"{shown.Length}개 주석";
    }

    private void OnFilterChanged(object sender, RoutedEventArgs e)
    {
        if (IsInitialized && !_isFilling) ShowRows();
    }

    private static AnnotationRow? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as AnnotationRow;

    private void OnGoTo(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) GoToRequested?.Invoke(this, row);
    }

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) EditRequested?.Invoke(this, row);
    }

    private void OnDelete(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) DeleteRequested?.Invoke(this, row);
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (RowOf(e.OriginalSource) is { } row) GoToRequested?.Invoke(this, row);
    }

    private void OnRowsKeyDown(object sender, KeyEventArgs e)
    {
        if (Rows.SelectedItem is not AnnotationRow row || e.OriginalSource is Button) return;
        if (e.Key == Key.Enter) GoToRequested?.Invoke(this, row);
        else if (e.Key == Key.Delete) DeleteRequested?.Invoke(this, row);
        else return;
        e.Handled = true;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Closed?.Invoke(this, EventArgs.Empty);
}
