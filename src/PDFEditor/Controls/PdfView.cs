using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFEditor.Pdfium;

namespace PDFEditor.Controls;

/// <summary>페이지를 창에 맞추는 방식.</summary>
public enum PageFit
{
    None,
    /// <summary>가장 넓은 페이지가 창 너비를 채운다.</summary>
    Width,
    /// <summary>페이지 전체가 창에 들어온다.</summary>
    Page,
}

/// <summary>
/// 페이지를 세로로 이어 보여 주는 화면. 한 줄에 한 쪽이나 두 쪽씩 놓는다. <see cref="ScrollViewer"/> 안에 <c>CanContentScroll="True"</c>로 넣어 쓴다.
/// 보이는 페이지만 그리고, 배율이 커서 한 장이 너무 클 때는 보이는 부분만 그린다.
/// </summary>
public sealed partial class PdfView : FrameworkElement, IScrollInfo
{
    public const double MinimumScale = 0.001;
    public const double MaximumScale = 8;

    /// <summary>페이지 위아래의 간격. 두 쪽 보기에서는 두 쪽 사이의 간격이기도 하다.</summary>
    private const double Gap = 12;
    /// <summary>페이지 양옆의 최소 여백. 겹쳐 뜨는 세로 스크롤 막대가 페이지에 붙어 보이지 않을 만큼 둔다.</summary>
    private const double SideGap = 28;
    private const double PointToDip = 96.0 / 72.0;
    /// <summary>이보다 큰 페이지는 보이는 부분만 그린다. 한 장에 약 80MB를 넘지 않게 한다.</summary>
    private const long MaximumFullPixels = 20_000_000;
    /// <summary>이보다 작은 페이지만 화면에 나오기 전에 미리 그린다.</summary>
    private const long MaximumPrefetchPixels = 8_000_000;
    private static readonly double[] ZoomSteps = [0.1, 0.25, 0.5, 0.75, 1, 1.25, 1.5, 2, 3, 4, 6, 8];

    /// <summary>확대/축소 슬라이더의 양 끝 배율이 몇 배 차이인지를 로그로 나타낸 값.</summary>
    private static readonly double ZoomRange = Math.Log(ZoomSteps[^1] / ZoomSteps[0]);

    private static readonly DependencyPropertyKey ZoomPercentKey = DependencyProperty.RegisterReadOnly(
        nameof(ZoomPercent), typeof(int), typeof(PdfView), new PropertyMetadata(100));
    private static readonly DependencyPropertyKey IsNextFitPageKey = DependencyProperty.RegisterReadOnly(
        nameof(IsNextFitPage), typeof(bool), typeof(PdfView), new PropertyMetadata(true));

    public static readonly DependencyProperty ZoomPercentProperty = ZoomPercentKey.DependencyProperty;
    public static readonly DependencyProperty IsNextFitPageProperty = IsNextFitPageKey.DependencyProperty;
    public static readonly DependencyProperty BackgroundProperty = Panel.BackgroundProperty.AddOwner(
        typeof(PdfView), new FrameworkPropertyMetadata(Brushes.Transparent, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty PageBorderBrushProperty = DependencyProperty.Register(
        nameof(PageBorderBrush), typeof(Brush), typeof(PdfView),
        new FrameworkPropertyMetadata(Brushes.Gray, FrameworkPropertyMetadataOptions.AffectsRender));

    /// <summary>그려 둔 그림. Region은 페이지 전체를 FullWidth × FullHeight로 봤을 때 그림이 차지하는 자리다.</summary>
    /// <param name="IsStale">주석이 바뀌기 전의 그림이다. 새로 그릴 때까지만 쓴다.</param>
    private readonly record struct Rendered(BitmapSource Image, int FullWidth, int FullHeight, Int32Rect Region, bool IsStale = false)
    {
        /// <summary>그림에 아직 없는 주석. 화면에 직접 그린다.</summary>
        public IReadOnlyList<Annotation> Missing { get; init; } = [];
    }

    private sealed record Request(int FullWidth, int FullHeight, Int32Rect Region, CancellationTokenSource Cancellation);

    private readonly Dictionary<PageContent, Rendered> _rendered = [];
    private readonly Dictionary<PageContent, Request> _requests = [];
    private IReadOnlyList<PageContent> _pages = [];
    /// <summary>페이지마다의 위쪽 자리. 한 줄에 놓인 페이지는 값이 같다.</summary>
    private double[] _tops = [];
    /// <summary>줄마다의 위쪽 자리.</summary>
    private double[] _rowTops = [];
    /// <summary>한 줄에 놓는 페이지 수.</summary>
    private int _columns = 1;
    /// <summary>가장 넓은 줄의 너비.</summary>
    private double _widestRow;
    /// <summary>창 높이에 맞출 페이지의 높이(pt). 스크롤하거나 주석을 달 때마다 배율이 바뀌지 않게 정해 둔다.</summary>
    private double _fitHeight;
    private Size _extent;
    private Size _viewport;
    private Vector _offset;
    /// <summary>모든 페이지에 똑같이 쓰는 배율.</summary>
    private double _scale = 1;
    private double _dpi = 1;

    public PdfView()
    {
        Focusable = true;
        FocusVisualStyle = null;
        ClipToBounds = true;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        StartText();
        Loaded += (_, _) => UpdateRenders();
        Unloaded += (_, _) =>
        {
            EndTextDrag();
            ReleaseImages();
        };
    }

    /// <summary>보고 있는 페이지가 바뀌었다.</summary>
    public event EventHandler? CurrentPageChanged;

    /// <summary>페이지를 다 그리기 전에 대신 보여 줄 작은 그림을 찾는다.</summary>
    public Func<PageContent, ImageSource?>? PlaceholderProvider { get; set; }

    /// <summary>보여 줄 페이지들. 새로 지정하면 첫 페이지를 창 너비에 맞춰 보여 준다.</summary>
    public IReadOnlyList<PageContent> Pages
    {
        get => _pages;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            CloseEditor();
            CancelDrag();
            _lifted = null;
            _selected = null;
            ClearTextSelection();
            _texts.Clear();
            _pages = value;
            ReleaseImages();
            _offset = default;
            SetCurrentPage(0);
            Relayout();
            // 문서를 열 때는 항상 창 너비에 맞춘 보기로 시작한다.
            FitToWidth();
            InvalidateVisual();
            ScrollOwner?.InvalidateScrollInfo();
        }
    }

    /// <summary>
    /// 편집한 페이지 목록으로 바꾼다. 배율은 유지한다. <paramref name="isMoving"/>이면 <paramref name="current"/> 페이지의
    /// 맨 위로 옮기고, 아니면 그 페이지에서 보던 자리를 유지한다. <see cref="CurrentPageChanged"/>는 발생하지 않는다.
    /// </summary>
    public void Update(IReadOnlyList<PageContent> pages, int current, bool isMoving)
    {
        ArgumentNullException.ThrowIfNull(pages);
        double inside = CurrentPageIndex < _tops.Length ? _offset.Y - _tops[CurrentPageIndex] : 0;
        double scale = _scale;
        double height = RowHeight(CurrentPageIndex);
        CloseEditor();
        CancelDrag();
        ClearTextSelection();
        _lifted = null;
        _pages = pages;
        KeepSelection();
        CurrentPageIndex = Math.Clamp(current, 0, Math.Max(pages.Count - 1, 0));
        // 보던 페이지를 돌리거나 지워 높이가 달라졌을 때만 창 높이에 다시 맞춘다.
        if (RowHeight(CurrentPageIndex) != height) _fitHeight = RowHeight(CurrentPageIndex);
        Relayout();
        ShowScale();
        // 창에 맞춘 상태에서 기준이 되는 페이지가 바뀌면 배율도 달라진다. 페이지 위의 여백은 그대로다.
        if (inside > 0) inside *= _scale / scale;
        if (pages.Count > 0) ScrollTo(_offset.X, _tops[CurrentPageIndex] + (isMoving ? -Gap : inside));
        InvalidateVisual();
        UpdateRenders();
        ScrollOwner?.InvalidateScrollInfo();
    }

    public int CurrentPageIndex { get; private set; }

    public int ZoomPercent => (int)GetValue(ZoomPercentProperty);

    /// <summary>창에 맞추는 방식. 직접 확대하거나 축소하면 풀린다.</summary>
    public PageFit Fit { get; private set; } = PageFit.Width;

    /// <summary><see cref="ToggleFit"/>이 다음에 페이지 전체를 맞추는가. 아니면 너비를 맞춘다. 직접 확대해도 바뀌지 않는다.</summary>
    public bool IsNextFitPage => (bool)GetValue(IsNextFitPageProperty);

    /// <summary>두 쪽씩 나란히 보여 주는가. 바꿔도 보던 페이지의 자리를 유지한다.</summary>
    public bool IsTwoPage
    {
        get => _columns == 2;
        set
        {
            if (value == IsTwoPage) return;
            double inside = 0;
            double height = 1;
            if (PageCount > 0)
            {
                inside = _offset.Y - _tops[CurrentPageIndex];
                height = PageRect(CurrentPageIndex).Height;
            }
            _columns = value ? 2 : 1;
            _fitHeight = RowHeight(CurrentPageIndex);
            Relayout();
            ShowScale();
            if (Fit == PageFit.Page) GoToPage(CurrentPageIndex);
            else if (PageCount > 0)
            {
                // 페이지 위의 여백은 배율과 관계없이 크기가 같다.
                double y = inside <= 0 ? inside : inside / height * PageRect(CurrentPageIndex).Height;
                ScrollTo(OffsetShowing(CurrentPageIndex), _tops[CurrentPageIndex] + y);
            }
            if (_editor is not null) InvalidateArrange();
            InvalidateVisual();
            UpdateRenders();
            ScrollOwner?.InvalidateScrollInfo();
        }
    }

    public Brush Background
    {
        get => (Brush)GetValue(BackgroundProperty);
        set => SetValue(BackgroundProperty, value);
    }

    public Brush PageBorderBrush
    {
        get => (Brush)GetValue(PageBorderBrushProperty);
        set => SetValue(PageBorderBrushProperty, value);
    }

    private int PageCount => _pages.Count;

    // ---- 이동과 확대/축소 ----

    /// <summary>페이지의 맨 위가 화면 맨 위에 오게 옮긴다.</summary>
    public void GoToPage(int index)
    {
        if (PageCount == 0) return;
        index = Math.Clamp(index, 0, PageCount - 1);
        SetCurrentPage(index);
        ScrollTo(OffsetShowing(index), _tops[index] - Gap);
    }

    /// <summary>페이지가 옆으로 벗어나 있으면 보이게 하는 가로 위치. 한 쪽씩 볼 때는 지금 자리를 지킨다.</summary>
    private double OffsetShowing(int page)
    {
        var shown = PageRect(page);
        bool isInside = shown.Left >= 0 && shown.Right <= _viewport.Width;
        return !IsTwoPage || isInside ? _offset.X : _offset.X + shown.Left - Gap;
    }

    /// <summary>페이지 안의 위치가 화면 맨 위에 오게 옮긴다. 정하지 않은 값(NaN)은 페이지의 끝으로 본다.</summary>
    public void GoTo(int page, Point position)
    {
        if (page < 0 || page >= PageCount) return;
        if (ToScreen(page) is not { } toScreen || VisibleBox(page) is not { } box)
        {
            GoToPage(page);
            return;
        }
        var shown = PageRect(page);
        double y = toScreen.Transform(new Point(
            double.IsNaN(position.X) ? box.Left : position.X, double.IsNaN(position.Y) ? box.Top : position.Y)).Y;
        SetCurrentPage(page);
        ScrollTo(OffsetShowing(page), _offset.Y + Math.Clamp(y, shown.Top, shown.Bottom) - Gap);
    }

    public void ZoomIn() => ZoomTo(ZoomSteps.FirstOrDefault(step => step > _scale + 0.005, MaximumScale));

    public void ZoomOut() => ZoomTo(ZoomSteps.LastOrDefault(step => step < _scale - 0.005, ZoomSteps[0]));

    /// <summary>화면 가운데를 기준으로 배율을 바꾼다. 1이 실제 크기(100%)다.</summary>
    public void ZoomTo(double scale) => ZoomTo(scale, new Point(_viewport.Width / 2, _viewport.Height / 2));

    /// <summary>
    /// 확대/축소 슬라이더의 위치(0~1). 배율의 로그에 비례해 낮은 배율도 고르게 조절된다.
    /// 너비 맞춤 등으로 배율이 슬라이더 범위를 벗어나면 가까운 끝으로 본다.
    /// </summary>
    public double ZoomPosition
    {
        get => Math.Clamp(Math.Log(_scale / ZoomSteps[0]) / ZoomRange, 0, 1);
        set
        {
            double scale = ZoomSteps[0] * Math.Exp(Math.Clamp(value, 0, 1) * ZoomRange);
            // 100% 근처에서는 정확히 100%에 맞춘다.
            ZoomTo(Math.Abs(scale - 1) < 0.04 ? 1 : scale);
        }
    }

    private void ZoomTo(double scale, Point anchor)
    {
        Fit = PageFit.None;
        Rescale(Math.Clamp(scale, MinimumScale, MaximumScale), anchor);
        UpdateCurrentPage();
    }

    /// <summary>가장 넓은 줄을 창 너비에 맞춘다. 모든 페이지가 같은 배율이므로 좁은 페이지는 그만큼 좁게 보인다. 창 크기가 바뀌어도 유지된다.</summary>
    public void FitToWidth()
    {
        Fit = PageFit.Width;
        SetValue(IsNextFitPageKey, true);
        ApplyFit();
    }

    /// <summary>
    /// 보고 있는 줄의 높이와 가장 넓은 줄의 너비가 모두 창에 들어오게 하고, 보던 페이지의 맨 위로 옮긴다.
    /// 스크롤해도 배율은 그대로이고, 창 크기가 바뀌면 그때 보던 페이지에 다시 맞춘다.
    /// </summary>
    public void FitToPage()
    {
        Fit = PageFit.Page;
        SetValue(IsNextFitPageKey, false);
        ApplyFit();
        GoToPage(CurrentPageIndex);
    }

    /// <summary>페이지 맞춤과 너비 맞춤을 번갈아 적용한다.</summary>
    public void ToggleFit()
    {
        if (IsNextFitPage) FitToPage();
        else FitToWidth();
    }

    /// <summary>PageUp(-1)과 PageDown(1)의 동작. 페이지 맞춤에서는 한 줄씩, 아니면 한 화면씩 움직인다.</summary>
    public void MovePage(int direction)
    {
        if (Fit == PageFit.Page) TurnPage(direction);
        else if (direction < 0) PageUp();
        else PageDown();
    }

    /// <summary>앞뒤 줄의 첫 페이지로 넘긴다. 처음이나 끝이면 그대로 있는다.</summary>
    private void TurnPage(int direction)
    {
        int target = (CurrentPageIndex / _columns + direction) * _columns;
        if (target >= 0 && target < PageCount) GoToPage(target);
    }

    private void ApplyFit()
    {
        if (PageCount == 0) return;
        _fitHeight = RowHeight(CurrentPageIndex);
        // 페이지의 맨 위가 보이면 그 자리를, 아니면 화면 맨 위를 고정한다.
        double top = _tops[Math.Min(CurrentPageIndex, PageCount - 1)] - _offset.Y;
        double anchor = top >= 0 && top < _viewport.Height ? top : 0;
        Rescale(_scale, new Point(_viewport.Width / 2, anchor));
    }

    /// <summary>가장 넓은 줄이 창 너비에 맞는 배율. 페이지 맞춤이면 높이도 창에 들어오게 한다. 아직 화면 크기를 모르면 지금 배율을 쓴다.</summary>
    private double FittedScale()
    {
        double available = _viewport.Width - SideGap * 2;
        if (available <= 0 || PageCount == 0) return _scale;
        double scale = MaximumScale;
        if (Fit == PageFit.Page)
        {
            // 픽셀로 반올림해도 창을 넘지 않게 1만큼 여유를 둔다.
            double height = _viewport.Height - Gap * 2 - 1;
            if (height <= 0 || _fitHeight <= 0) return _scale;
            scale = Math.Min(scale, height / (_fitHeight * PointToDip));
        }
        for (int first = 0; first < PageCount; first += _columns)
        {
            var row = RowPages(first);
            scale = Math.Min(scale, (available - Gap * (row.Length - 1)) / (row.Sum(page => _pages[page].Size.Width) * PointToDip));
        }
        return Math.Max(scale, MinimumScale);
    }

    /// <summary>페이지와 같은 줄에 놓인 페이지들.</summary>
    private int[] RowPages(int page)
    {
        int first = page - page % _columns;
        return first + 1 < Math.Min(first + _columns, PageCount) ? [first, first + 1] : [first];
    }

    /// <summary>페이지가 있는 줄의 높이(pt).</summary>
    private double RowHeight(int page) => page < PageCount ? RowPages(page).Max(item => _pages[item].Size.Height) : 0;

    /// <summary>배율을 도구 막대에 보여 준다.</summary>
    private void ShowScale() => SetValue(ZoomPercentKey, (int)Math.Round(_scale * 100));

    /// <summary><paramref name="anchor"/> 아래에 있던 문서의 지점이 같은 자리에 남도록 배율을 바꾼다. 창에 맞출 때는 <paramref name="scale"/> 대신 창에 맞는 배율을 쓴다.</summary>
    private void Rescale(double scale, Point anchor)
    {
        if (PageCount == 0) return;
        double contentY = anchor.Y + _offset.Y;
        int page = PageAt(anchor);
        var before = PageRect(page);
        // 페이지 사이 여백은 배율과 관계없이 크기가 같으므로 페이지 안의 위치만 비율로 옮긴다.
        double insideY = Math.Clamp(contentY - _tops[page], 0, before.Height);
        double outsideY = contentY - _tops[page] - insideY;
        double ratioX = (anchor.X - before.X) / before.Width;

        _scale = scale;
        Relayout();
        ShowScale();
        if (_editor is not null) InvalidateArrange();
        var after = PageRect(page);
        double contentX = after.X + _offset.X + ratioX * after.Width;
        ScrollTo(contentX - anchor.X, _tops[page] + insideY / before.Height * after.Height + outsideY - anchor.Y);
        InvalidateVisual();
        UpdateRenders();
        ScrollOwner?.InvalidateScrollInfo();
    }

    private void SetCurrentPage(int index)
    {
        if (CurrentPageIndex == index) return;
        CurrentPageIndex = index;
        CurrentPageChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>사용자가 스크롤하거나 배율을 바꾼 뒤, 화면 가운데에 있는 페이지를 현재 페이지로 삼는다.</summary>
    private void UpdateCurrentPage()
    {
        if (PageCount == 0) return;
        // 맨 위나 맨 아래까지 스크롤하면 가운데에 오지 못하는 작은 페이지도 고를 수 있게 한다.
        int page = _offset.Y <= 0 ? 0 : _offset.Y >= MaximumOffset.Y ? PageCount - 1 : FirstPageAt(_offset.Y + _viewport.Height / 2);
        // 오른쪽 쪽을 골라 보고 있을 때 같은 줄에서 조금 움직였다고 왼쪽 쪽으로 바뀌지 않게 한다.
        if (page / _columns != CurrentPageIndex / _columns) SetCurrentPage(page - page % _columns);
    }

    // ---- 배치 ----

    private (int Width, int Height) PixelSize(int page)
    {
        double factor = PointToDip * _scale * _dpi;
        var size = _pages[page].Size;
        return (Math.Max((int)Math.Round(size.Width * factor), 1), Math.Max((int)Math.Round(size.Height * factor), 1));
    }

    private void Relayout()
    {
        if (Fit != PageFit.None) _scale = FittedScale();
        _tops = new double[PageCount];
        _rowTops = new double[(PageCount + _columns - 1) / _columns];
        double y = Gap;
        _widestRow = 0;
        for (int row = 0; row < _rowTops.Length; row++)
        {
            _rowTops[row] = Snap(y);
            double height = 0;
            for (int page = row * _columns; page < Math.Min((row + 1) * _columns, PageCount); page++)
            {
                _tops[page] = _rowTops[row];
                height = Math.Max(height, PixelSize(page).Height / _dpi);
            }
            y = _rowTops[row] + height + Gap;
            _widestRow = Math.Max(_widestRow, RowWidth(row * _columns));
        }
        double contentWidth = _widestRow + SideGap * 2;
        // 너비에 맞출 때 반올림 오차로 가로 스크롤 막대가 생기지 않게 한다.
        if (contentWidth <= _viewport.Width + 1) contentWidth = _viewport.Width;
        _extent = new Size(contentWidth, PageCount == 0 ? 0 : y);
    }

    /// <summary>페이지가 있는 줄의 너비.</summary>
    private double RowWidth(int page)
    {
        var row = RowPages(page);
        return row.Sum(item => PixelSize(item).Width / _dpi) + Gap * (row.Length - 1);
    }


    private double Snap(double value) => Math.Round(value * _dpi) / _dpi;

    /// <summary>화면 좌표로 나타낸 페이지 자리.</summary>
    private Rect PageRect(int page)
    {
        var (width, height) = PixelSize(page);
        double contentWidth = Math.Max(_extent.Width, _viewport.Width);
        // 두 쪽 보기에서 혼자 남은 마지막 쪽은 왼쪽 칸에 둔다.
        double rowWidth = RowPages(page).Length < _columns ? _widestRow : RowWidth(page);
        double x = Snap((contentWidth - rowWidth) / 2) - _offset.X;
        if (page % _columns != 0) x += Snap(PixelSize(page - 1).Width / _dpi + Gap);
        return new Rect(x, _tops[page] - _offset.Y, width / _dpi, height / _dpi);
    }

    /// <summary>문서의 세로 위치에 있는 줄의 첫 페이지. 줄 사이 여백은 위쪽 줄에 속한다.</summary>
    private int FirstPageAt(double contentY)
    {
        int found = Array.BinarySearch(_rowTops, contentY);
        if (found < 0) found = ~found - 1;
        return Math.Clamp(found, 0, Math.Max(_rowTops.Length - 1, 0)) * _columns;
    }

    /// <summary>문서의 세로 위치에 있는 줄의 마지막 페이지.</summary>
    private int LastPageAt(double contentY) => Math.Min(FirstPageAt(contentY) + _columns, PageCount) - 1;

    /// <summary>화면의 위치에 있거나, 같은 줄에서 옆으로 가장 가까운 페이지.</summary>
    private int PageAt(Point position)
    {
        int first = FirstPageAt(position.Y + _offset.Y);
        if (first + 1 >= Math.Min(first + _columns, PageCount)) return first;
        return position.X < PageRect(first).Right + Gap / 2 ? first : first + 1;
    }

    private Vector MaximumOffset => new(
        Math.Max(_extent.Width - _viewport.Width, 0), Math.Max(_extent.Height - _viewport.Height, 0));

    private bool ScrollTo(double x, double y)
    {
        var maximum = MaximumOffset;
        var next = new Vector(Snap(Math.Clamp(x, 0, maximum.X)), Snap(Math.Clamp(y, 0, maximum.Y)));
        if (next == _offset) return false;
        _offset = next;
        if (_editor is not null) InvalidateArrange();
        InvalidateVisual();
        UpdateRenders();
        ScrollOwner?.InvalidateScrollInfo();
        return true;
    }

    private void ScrollByUser(double x, double y)
    {
        if (ScrollTo(x, y)) UpdateCurrentPage();
    }

    protected override Size MeasureOverride(Size availableSize) => new(
        double.IsInfinity(availableSize.Width) ? _extent.Width : availableSize.Width,
        double.IsInfinity(availableSize.Height) ? _extent.Height : availableSize.Height);

    protected override Size ArrangeOverride(Size finalSize)
    {
        ArrangePages(finalSize);
        ArrangeEditor();
        return finalSize;
    }

    private void ArrangePages(Size finalSize)
    {
        double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
        if (finalSize == _viewport && dpi == _dpi) return;
        _viewport = finalSize;
        _dpi = dpi;
        if (Fit != PageFit.None) ApplyFit();
        else Relayout();
        // 창이 커져 문서 끝을 넘어선 위치를 되돌린다.
        ScrollTo(_offset.X, _offset.Y);
        InvalidateVisual();
        UpdateRenders();
        ScrollOwner?.InvalidateScrollInfo();
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        InvalidateArrange();
    }

    // ---- 그리기 ----

    protected override void OnRender(DrawingContext drawingContext)
    {
        drawingContext.DrawRectangle(Background, null, new Rect(RenderSize));
        if (PageCount == 0) return;
        var border = new Pen(PageBorderBrush, 1 / _dpi);
        // 고대비 테마의 색은 시스템 색을 따라 바뀌므로 고정할 수 없다.
        if (border.CanFreeze) border.Freeze();
        int last = LastPageAt(_offset.Y + _viewport.Height);
        for (int page = FirstPageAt(_offset.Y); page <= last; page++)
        {
            var rect = PageRect(page);
            var outline = rect;
            outline.Inflate(0.5 / _dpi, 0.5 / _dpi);
            drawingContext.DrawRectangle(Brushes.White, border, outline);
            bool hasImage = _rendered.TryGetValue(Shown(page), out var rendered);
            if ((!hasImage || rendered.Region.Width < rendered.FullWidth || rendered.Region.Height < rendered.FullHeight)
                && PlaceholderProvider?.Invoke(_pages[page]) is { } placeholder)
            {
                drawingContext.DrawImage(placeholder, rect);
            }
            if (hasImage)
            {
                drawingContext.DrawImage(rendered.Image, ImageRect(rect, rendered));
                if (rendered.Missing.Count > 0)
                {
                    drawingContext.PushClip(new RectangleGeometry(rect));
                    DrawMissing(drawingContext, page, rendered);
                    drawingContext.Pop();
                }
            }
            DrawFields(drawingContext, page);
            DrawTextMarks(drawingContext, page);
        }
        DrawOverlay(drawingContext);
    }

    /// <summary>그림이 화면에서 차지할 자리.</summary>
    private static Rect ImageRect(Rect page, Rendered rendered)
    {
        double scaleX = page.Width / rendered.FullWidth;
        double scaleY = page.Height / rendered.FullHeight;
        return new Rect(page.X + rendered.Region.X * scaleX, page.Y + rendered.Region.Y * scaleY,
            rendered.Region.Width * scaleX, rendered.Region.Height * scaleY);
    }

    private void ReleaseImages()
    {
        foreach (var request in _requests.Values) request.Cancellation.Cancel();
        _requests.Clear();
        _rendered.Clear();
    }

    /// <summary>보이는 페이지를 지금 배율로 그리도록 요청하고, 멀어진 페이지의 그림을 버린다.</summary>
    private void UpdateRenders()
    {
        if (PageCount == 0 || !IsLoaded || _viewport.Width <= 0 || _viewport.Height <= 0) return;
        int first = FirstPageAt(_offset.Y);
        int last = LastPageAt(_offset.Y + _viewport.Height);
        // 위아래로 한 줄씩 더 준비한다.
        int from = Math.Max(first - _columns, 0);
        int to = Math.Min(last + _columns, PageCount - 1);
        var nearby = Enumerable.Range(from, to - from + 1).Select(Shown).ToHashSet();
        foreach (var page in _rendered.Keys.Where(page => !nearby.Contains(page)).ToArray()) _rendered.Remove(page);
        foreach (var page in _requests.Keys.Where(page => !nearby.Contains(page)).ToArray()) CancelRequest(page);

        KeepTexts(from, to);
        for (int page = first; page <= last; page++)
        {
            EnsureFacts(_pages[page]);
            EnsureForm(_pages[page].Source);
            EnsureText(_pages[page]);
            EnsureRendered(page, true);
        }
        for (int page = last + 1; page <= to; page++) EnsureRendered(page, false);
        for (int page = first - 1; page >= from; page--) EnsureRendered(page, false);
    }

    private void EnsureRendered(int page, bool isVisible)
    {
        var content = Shown(page);
        var (width, height) = PixelSize(page);
        long pixels = (long)width * height;
        if (!isVisible && pixels > MaximumPrefetchPixels) return;

        var needed = new Int32Rect(0, 0, width, height);
        var region = needed;
        if (pixels > MaximumFullPixels)
        {
            needed = VisibleRegion(page, width, height, 0);
            if (needed.Width <= 0 || needed.Height <= 0) return;
            // 조금 스크롤할 때마다 다시 그리지 않도록 주변까지 그린다.
            region = VisibleRegion(page, width, height, 0.5);
        }

        if (_rendered.TryGetValue(content, out var rendered) && !rendered.IsStale
            && rendered.FullWidth == width && rendered.FullHeight == height && Contains(rendered.Region, needed))
        {
            CancelRequest(content);
            return;
        }
        if (_requests.TryGetValue(content, out var pending)
            && pending.FullWidth == width && pending.FullHeight == height && Contains(pending.Region, needed)) return;

        CancelRequest(content);
        var request = new Request(width, height, region, new CancellationTokenSource());
        _requests[content] = request;
        _ = RenderAsync(content, request);
    }

    private async Task RenderAsync(PageContent page, Request request)
    {
        try
        {
            var image = await page.RenderAsync(
                request.FullWidth, request.FullHeight, request.Region, request.Cancellation.Token);
            if (image is null || request.Cancellation.IsCancellationRequested) return;
            _rendered[page] = new Rendered(image, request.FullWidth, request.FullHeight, request.Region);
            InvalidateVisual();
        }
        catch (OperationCanceledException)
        {
            // 스크롤하거나 배율을 바꿔 더는 필요 없는 요청이다.
        }
        finally
        {
            if (_requests.TryGetValue(page, out var current) && ReferenceEquals(current, request)) _requests.Remove(page);
            request.Cancellation.Dispose();
        }
    }

    private void CancelRequest(PageContent page)
    {
        if (_requests.Remove(page, out var request)) request.Cancellation.Cancel();
    }

    private Int32Rect VisibleRegion(int page, int width, int height, double margin)
    {
        var visible = new Rect(_viewport);
        visible.Inflate(_viewport.Width * margin, _viewport.Height * margin);
        var rect = PageRect(page);
        int left = Math.Clamp((int)Math.Floor((visible.Left - rect.X) * _dpi), 0, width);
        int top = Math.Clamp((int)Math.Floor((visible.Top - rect.Y) * _dpi), 0, height);
        int right = Math.Clamp((int)Math.Ceiling((visible.Right - rect.X) * _dpi), 0, width);
        int bottom = Math.Clamp((int)Math.Ceiling((visible.Bottom - rect.Y) * _dpi), 0, height);
        return new Int32Rect(left, top, right - left, bottom - top);
    }

    private static bool Contains(Int32Rect outer, Int32Rect inner) =>
        inner.X >= outer.X && inner.Y >= outer.Y
        && inner.X + inner.Width <= outer.X + outer.Width && inner.Y + inner.Height <= outer.Y + outer.Height;

    // ---- 입력 ----

    protected override void OnMouseDown(MouseButtonEventArgs e)
    {
        base.OnMouseDown(e);
        // 입력 상자 안을 누른 것이면 그대로 둔다.
        if (_editor?.Control.IsMouseOver != true) Focus();
    }

    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        base.OnMouseWheel(e);
        e.Handled = true;
        // 터치패드는 120보다 작은 값을 자주 보내므로 값에 비례해 움직인다.
        double notches = e.Delta / 120.0;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            ZoomTo(_scale * Math.Pow(1.15, notches), e.GetPosition(this));
            return;
        }
        int lines = SystemParameters.WheelScrollLines;
        double step = lines < 0 ? _viewport.Height : lines * 32;
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) ScrollByUser(_offset.X - notches * step, _offset.Y);
        else ScrollByUser(_offset.X, _offset.Y - notches * step);
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        // 입력 상자가 쓰지 않은 글쇠로 화면을 움직이거나 주석을 지우지 않는다.
        if (_editor is not null && !IsKeyboardFocused)
        {
            // 방향키를 넘기면 ScrollViewer가 옆의 컨트롤로 초점을 옮긴다.
            if (e.Key is Key.Up or Key.Down or Key.Left or Key.Right) e.Handled = true;
            return;
        }
        switch (e.Key)
        {
            case var key when HandleAnnotationKey(key):
                break;
            case Key.Tab when (Keyboard.Modifiers & ~ModifierKeys.Shift) == 0 && EditNext(Keyboard.Modifiers == ModifierKeys.Shift ? -1 : 1):
                break;
            // 방향키를 ScrollViewer에 맡기면 맞닿은 슬라이더나 조절 막대로 초점이 옮겨 가므로 모두 여기서 처리한다.
            case Key.Up:
                LineUp();
                break;
            case Key.Down:
                LineDown();
                break;
            // 가로로 스크롤할 것이 없으면 페이지를 넘긴다.
            case Key.Left or Key.Right when _extent.Width <= _viewport.Width && Keyboard.Modifiers == ModifierKeys.None:
                TurnPage(e.Key == Key.Left ? -1 : 1);
                break;
            case Key.Left:
                LineLeft();
                break;
            case Key.Right:
                LineRight();
                break;
            case Key.Home:
                ScrollByUser(_offset.X, 0);
                break;
            case Key.End:
                ScrollByUser(_offset.X, double.MaxValue);
                break;
            // 페이지 맞춤에서는 한 화면 대신 한 페이지씩 넘긴다. 다른 보기의 PageUp과 PageDown은 ScrollViewer가 처리한다.
            case Key.PageUp when Fit == PageFit.Page && Keyboard.Modifiers == ModifierKeys.None:
            case Key.Space when Fit == PageFit.Page && Keyboard.Modifiers == ModifierKeys.Shift:
                TurnPage(-1);
                break;
            case Key.PageDown or Key.Space when Fit == PageFit.Page && Keyboard.Modifiers == ModifierKeys.None:
                TurnPage(1);
                break;
            case Key.Space when Keyboard.Modifiers.HasFlag(ModifierKeys.Shift):
                PageUp();
                break;
            case Key.Space:
                PageDown();
                break;
            default:
                return;
        }
        e.Handled = true;
    }

    protected override AutomationPeer OnCreateAutomationPeer() => new PdfViewAutomationPeer(this);

    private sealed class PdfViewAutomationPeer(PdfView owner) : FrameworkElementAutomationPeer(owner)
    {
        protected override string GetClassNameCore() => nameof(PdfView);
        protected override AutomationControlType GetAutomationControlTypeCore() => AutomationControlType.Document;
        protected override string GetNameCore() => $"PDF 문서, {owner.PageCount}페이지 중 {owner.CurrentPageIndex + 1}페이지";
    }

    // ---- IScrollInfo ----

    public bool CanVerticallyScroll { get; set; }
    public bool CanHorizontallyScroll { get; set; }
    public double ExtentWidth => _extent.Width;
    public double ExtentHeight => _extent.Height;
    public double ViewportWidth => _viewport.Width;
    public double ViewportHeight => _viewport.Height;
    public double HorizontalOffset => _offset.X;
    public double VerticalOffset => _offset.Y;
    public ScrollViewer? ScrollOwner { get; set; }

    private const double LineStep = 48;

    public void LineUp() => ScrollByUser(_offset.X, _offset.Y - LineStep);
    public void LineDown() => ScrollByUser(_offset.X, _offset.Y + LineStep);
    public void LineLeft() => ScrollByUser(_offset.X - LineStep, _offset.Y);
    public void LineRight() => ScrollByUser(_offset.X + LineStep, _offset.Y);
    public void PageUp() => ScrollByUser(_offset.X, _offset.Y - _viewport.Height * 0.9);
    public void PageDown() => ScrollByUser(_offset.X, _offset.Y + _viewport.Height * 0.9);
    public void PageLeft() => ScrollByUser(_offset.X - _viewport.Width * 0.9, _offset.Y);
    public void PageRight() => ScrollByUser(_offset.X + _viewport.Width * 0.9, _offset.Y);
    public void MouseWheelUp() => LineUp();
    public void MouseWheelDown() => LineDown();
    public void MouseWheelLeft() => LineLeft();
    public void MouseWheelRight() => LineRight();
    public void SetHorizontalOffset(double offset) => ScrollByUser(offset, _offset.Y);
    public void SetVerticalOffset(double offset) => ScrollByUser(_offset.X, offset);

    public Rect MakeVisible(Visual visual, Rect rectangle) => rectangle;
}
