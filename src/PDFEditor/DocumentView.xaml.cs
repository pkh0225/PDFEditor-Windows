using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PDFEditor.Controls;
using PDFEditor.Documents;

namespace PDFEditor;

/// <summary>탭 하나의 화면. 탭을 바꿔도 스크롤 위치와 배율이 남도록 탭마다 따로 만든다.</summary>
public partial class DocumentView : UserControl
{
    private readonly DocumentViewModel _model;
    /// <summary>코드에서 목록 선택을 바꾸는 중인가. 그동안의 선택 알림으로 화면을 옮기지 않는다.</summary>
    private bool _isSyncingSelection;

    public DocumentView(DocumentViewModel model)
    {
        InitializeComponent();
        _model = model;
        DataContext = model;
        Viewer.PlaceholderProvider = page => model.Thumbnails.Find(page);
        Viewer.CurrentPageChanged += OnCurrentPageChanged;
        // 화면과 모델의 수명이 같으므로 구독을 따로 해제하지 않는다.
        model.PropertyChanged += OnModelPropertyChanged;
        DependencyPropertyDescriptor.FromProperty(PdfView.ZoomPercentProperty, typeof(PdfView))
            .AddValueChanged(Viewer, (_, _) => ShowZoom());
        ShowDocument();
    }

    public PdfView PdfView => Viewer;

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentViewModel.Document)) ShowDocument();
        else if (e.PropertyName == nameof(DocumentViewModel.CurrentPage)) ShowPageNumber();
    }

    private void ShowDocument()
    {
        EmptyState.Visibility = _model.HasDocument ? Visibility.Collapsed : Visibility.Visible;
        Editor.Visibility = _model.HasDocument ? Visibility.Visible : Visibility.Collapsed;
        Viewer.Document = _model.Document;
        SelectOnly(_model.CurrentPage);
        ShowPageNumber();
        ShowZoom();
        if (_model.HasDocument) Dispatcher.InvokeAsync(Viewer.Focus, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void ShowPageNumber() =>
        PageBox.Text = _model.CurrentPage?.Number.ToString(CultureInfo.CurrentCulture) ?? "";

    private void ShowZoom() => ZoomBox.Text = $"{Viewer.ZoomPercent}%";

    private void SelectOnly(PageItem? page)
    {
        _isSyncingSelection = true;
        Thumbnails.SelectedItem = page;
        _isSyncingSelection = false;
        if (page is not null) Thumbnails.ScrollIntoView(page);
    }

    private void OnCurrentPageChanged(object? sender, EventArgs e)
    {
        if (Viewer.CurrentPageIndex >= _model.Pages.Count) return;
        var page = _model.Pages[Viewer.CurrentPageIndex];
        _model.CurrentPage = page;
        // 여러 장을 고른 채 그중 한 장을 보고 있으면 선택을 유지한다.
        if (Thumbnails.SelectedItems.Contains(page)) Thumbnails.ScrollIntoView(page);
        else SelectOnly(page);
    }

    private void OnThumbnailSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_isSyncingSelection || !_model.HasDocument) return;
        if (Thumbnails.SelectedItems.Count == 0)
        {
            SelectOnly(_model.CurrentPage);
            return;
        }
        // 새로 누른 페이지가 하나면 그 페이지로, 아니면 보던 페이지가 선택에 남아 있을 때 그대로 둔다.
        PageItem? target;
        if (e.AddedItems.Count == 1) target = e.AddedItems[0] as PageItem;
        else if (Thumbnails.SelectedItems.Contains(_model.CurrentPage)) return;
        else target = Thumbnails.SelectedItems.OfType<PageItem>().MinBy(page => page.Index);
        if (target is not null) Viewer.GoToPage(target.Index);
    }

    private static int? ReadNumber(string text) =>
        int.TryParse(string.Concat(text.Where(char.IsAsciiDigit)), CultureInfo.InvariantCulture, out int number) ? number : null;

    private void OnPageBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Enter && ReadNumber(PageBox.Text) is { } number)
        {
            int index = Math.Clamp(number, 1, _model.Pages.Count) - 1;
            SelectOnly(_model.Pages[index]);
            Viewer.GoToPage(index);
        }
        // 입력을 마치면 화면으로 돌아가 방향키로 바로 스크롤할 수 있게 한다.
        Viewer.Focus();
    }

    private void OnZoomBoxKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Enter && ReadNumber(ZoomBox.Text) is { } percent and > 0) Viewer.ZoomTo(percent / 100.0);
        Viewer.Focus();
    }

    /// <summary>입력한 값 대신 실제 페이지와 배율을 다시 보여 준다.</summary>
    private void OnBoxLostFocus(object sender, KeyboardFocusChangedEventArgs e)
    {
        ShowPageNumber();
        ShowZoom();
    }
}
