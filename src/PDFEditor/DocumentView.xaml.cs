using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor;

/// <summary>탭 하나의 화면. 탭을 바꿔도 스크롤 위치와 배율이 남도록 탭마다 따로 만든다.</summary>
public partial class DocumentView : UserControl
{
    private const double MaximumSidebarWidth = 420;

    private readonly DocumentViewModel _model;
    /// <summary>코드에서 목록 선택을 바꾸는 중인가. 그동안의 선택 알림으로 화면을 옮기지 않는다.</summary>
    private bool _isSyncingSelection;
    /// <summary>코드에서 슬라이더를 옮기는 중인가. 그동안의 값 변경 알림으로 배율을 바꾸지 않는다.</summary>
    private bool _isShowingZoom;
    private readonly WindowManager _manager;
    /// <summary>닫은 왼쪽 패널을 다시 열 때의 너비. 열려 있으면 null이다.</summary>
    private (GridLength Width, double Minimum)? _closedSidebar;
    /// <summary>고른 페이지들. 편집으로 목록이 바뀌는 동안에도 유지된다.</summary>
    private HashSet<PageItem> _selection = [];

    public DocumentView(DocumentViewModel model, WindowManager manager)
    {
        InitializeComponent();
        _model = model;
        _manager = manager;
        DataContext = model;
        Viewer.PlaceholderProvider = page => model.Thumbnails.Find(page);
        Viewer.CurrentPageChanged += OnCurrentPageChanged;
        // 화면과 모델의 수명이 같으므로 구독을 따로 해제하지 않는다.
        model.PropertyChanged += OnModelPropertyChanged;
        model.PagesChanged += OnPagesChanged;
        DependencyPropertyDescriptor.FromProperty(PdfView.ZoomPercentProperty, typeof(PdfView))
            .AddValueChanged(Viewer, (_, _) => ShowZoom());
        StartAnnotations();
        StartFind();
        StartOutline();
        ShowDocument();
        // 단추 등은 마우스 이벤트를 처리한 것으로 표시하므로 그런 이벤트도 받는다.
        AddHandler(MouseUpEvent, new MouseButtonEventHandler(OnMouseReleased), true);
    }

    public PdfView PdfView => Viewer;

    /// <summary>
    /// 단추, 슬라이더, 조절 막대를 마우스로 쓰고 나면 초점을 본문에 돌려주어 글쇠로 바로 페이지를 움직일 수 있게 한다.
    /// Tab으로 옮겨 간 초점은 그대로 두고, 찾기 막대에서는 Esc와 Enter를 계속 쓸 수 있게 둔다.
    /// </summary>
    private void OnMouseReleased(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || !_model.HasDocument) return;
        if (FocusManager.GetFocusedElement(FocusManager.GetFocusScope(this)) is not DependencyObject focused) return;
        if (focused is not (ButtonBase or Slider or GridSplitter) || focused is not Visual visual) return;
        if (IsAncestorOf(visual) && !FindBar.IsAncestorOf(visual)) Viewer.Focus();
    }

    private void OnModelPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(DocumentViewModel.Document)) ShowDocument();
        else if (e.PropertyName == nameof(DocumentViewModel.CurrentPage)) ShowPageNumber();
    }

    private void ShowDocument()
    {
        EmptyState.Visibility = _model.HasDocument ? Visibility.Collapsed : Visibility.Visible;
        Editor.Visibility = _model.HasDocument ? Visibility.Visible : Visibility.Collapsed;
        SetTool(EditTool.Select);
        _scanAnswer = ScanAnswer.None;
        ShowSidebar(true);
        TwoPageButton.IsChecked = false;
        Viewer.Pages = PageContents();
        SelectOnly(_model.CurrentPage);
        ShowPageNumber();
        ShowZoom();
        RestartFind();
        Outline.Reset();
        _ = RefreshAnnotationListAsync();
        if (_model.HasDocument) Dispatcher.InvokeAsync(Viewer.Focus, System.Windows.Threading.DispatcherPriority.Input);
    }

    private PageContent[] PageContents() => [.. _model.Pages.Select(page => page.Content)];

    private void OnPagesChanged(PagesChange change)
    {
        _ = RefreshAnnotationListAsync();
        if (change.Annotated.Count > 0)
        {
            Viewer.UpdateAnnotations(PageContents());
            // 되돌린 주석이 화면 밖에 있으면 그 페이지를 보여 준다.
            if (!change.Annotated.Any(page => Viewer.IsPageVisible(page.Index))) Viewer.GoToPage(change.Annotated[0].Index);
            return;
        }
        Viewer.Update(PageContents(), _model.CurrentPage?.Index ?? 0, change.Focus is not null);
        RestartFind();
        var pages = _model.Pages.ToHashSet();
        PageItem[] selection = [.. (change.Selection ?? [.. _selection]).Where(pages.Contains)];
        if (selection.Length == 0 && _model.CurrentPage is { } current) selection = [current];
        Select(selection);
        if ((change.Focus ?? selection.FirstOrDefault()) is { } shown) Thumbnails.ScrollIntoView(shown);
        ShowPageNumber();
        ShowZoom();
    }

    private void Select(IReadOnlyCollection<PageItem> pages)
    {
        _isSyncingSelection = true;
        if (pages.Count == _model.Pages.Count)
        {
            Thumbnails.SelectAll();
        }
        else
        {
            Thumbnails.UnselectAll();
            foreach (var page in pages) Thumbnails.SelectedItems.Add(page);
        }
        _isSyncingSelection = false;
        _selection = [.. pages];
    }

    private void ShowPageNumber() =>
        PageBox.Text = _model.CurrentPage?.Number.ToString(CultureInfo.CurrentCulture) ?? "";

    private void ShowZoom()
    {
        ZoomBox.Text = $"{Viewer.ZoomPercent}%";
        _isShowingZoom = true;
        ZoomSlider.Value = Viewer.ZoomPosition;
        _isShowingZoom = false;
        AutomationProperties.SetItemStatus(ZoomSlider, ZoomBox.Text);
    }

    private void OnZoomSliderChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (_isShowingZoom) return;
        Viewer.ZoomPosition = e.NewValue;
        // 100%에 맞춰졌으면 손잡이도 그 자리로 옮긴다.
        ShowZoom();
    }

    private void OnTwoPageToggled(object sender, RoutedEventArgs e) => Viewer.IsTwoPage = TwoPageButton.IsChecked == true;

    private void OnSidebarToggled(object sender, RoutedEventArgs e) => ShowSidebar(_closedSidebar is not null);

    /// <summary>왼쪽 패널을 열거나 닫는다. 닫는 동안에는 페이지 번호 칸을 아래쪽 바에서 보여 준다.</summary>
    private void ShowSidebar(bool isShown)
    {
        if (isShown == _closedSidebar is null) return;
        var visibility = isShown ? Visibility.Visible : Visibility.Collapsed;
        Sidebar.Visibility = SidebarBackground.Visibility = SidebarSplitter.Visibility = visibility;
        if (_closedSidebar is { } closed)
        {
            // 조절 막대의 너비를 알아야 패널이 본문을 밀어내지 않게 제한할 수 있다.
            UpdateLayout();
            LimitSidebar();
            (SidebarColumn.Width, SidebarColumn.MinWidth) = closed;
            _closedSidebar = null;
            LimitSidebar();
            BottomBar.Children.Remove(PageNumberBar);
            DockPanel.SetDock(PageNumberBar, Dock.Bottom);
            // 남은 자리를 채우는 목록보다 앞에 두어야 한다.
            Sidebar.Children.Insert(Sidebar.Children.Count - 1, PageNumberBar);
        }
        else
        {
            _closedSidebar = (SidebarColumn.Width, SidebarColumn.MinWidth);
            (SidebarColumn.Width, SidebarColumn.MinWidth) = (new GridLength(0), 0);
            Sidebar.Children.Remove(PageNumberBar);
            DockPanel.SetDock(PageNumberBar, Dock.Left);
            BottomBar.Children.Insert(0, PageNumberBar);
        }
        string label = isShown ? "왼쪽 패널 닫기" : "왼쪽 패널 열기";
        AutomationProperties.SetName(SidebarButton, label);
        SidebarButton.ToolTip = label;
    }

    private void OnEditorSizeChanged(object sender, SizeChangedEventArgs e) => LimitSidebar();

    /// <summary>창이 좁으면 왼쪽 패널을 줄여 본문과 주석 목록이 창 밖으로 밀려나지 않게 한다. 창을 넓히면 정해 둔 너비로 돌아간다.</summary>
    private void LimitSidebar()
    {
        // 테마가 조절 막대를 지정한 너비보다 넓힐 수 있으므로 실제 너비를 쓴다. 작게 잡으면 화면이 창보다 커지면서 제한도 함께 풀린다.
        double others = SplitterColumn.ActualWidth + PageColumn.MinWidth + (IsAnnotationListShown ? AnnotationList.Width : 0);
        SidebarColumn.MaxWidth = Math.Clamp(Editor.ActualWidth - others, SidebarColumn.MinWidth, MaximumSidebarWidth);
    }

    private void SelectOnly(PageItem? page)
    {
        _isSyncingSelection = true;
        Thumbnails.SelectedItem = page;
        _isSyncingSelection = false;
        _selection = page is null ? [] : [page];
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
        if (_isSyncingSelection || _model.IsUpdatingPages || !_model.HasDocument) return;
        if (Thumbnails.SelectedItems.Count == 0)
        {
            SelectOnly(_model.CurrentPage);
            return;
        }
        _selection = [.. Thumbnails.SelectedItems.OfType<PageItem>()];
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
