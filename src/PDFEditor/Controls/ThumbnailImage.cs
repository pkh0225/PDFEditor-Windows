using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor.Controls;

/// <summary>썸네일 한 장. 화면에 나타날 때 그리고, 사라지면 요청을 취소한다.</summary>
public sealed class ThumbnailImage : FrameworkElement
{
    /// <summary>너비가 정해지지 않은 곳에서 차지하는 가장 큰 영역(DIP).</summary>
    private static readonly Size MaximumSize = new(420, 180);
    /// <summary>아주 긴 페이지가 목록을 다 차지하지 않게 하는, 너비에 대한 높이의 최대 비율.</summary>
    private const double MaximumRatio = 2;
    /// <summary>문서에 아주 넓은 페이지가 섞여 있어도 알아볼 수 있게 하는, 쓸 수 있는 너비에 대한 최소 비율.</summary>
    private const double MinimumShare = 0.5;
    /// <summary>그림을 다시 그리는 크기 간격(DIP). 너비를 조금 바꿀 때마다 다시 그리지 않게 한다.</summary>
    private const double SizeStep = 80;

    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(
        nameof(Page), typeof(PageContent), typeof(ThumbnailImage),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            static (sender, e) => ((ThumbnailImage)sender).Reload(e.OldValue as PageContent)));

    public static readonly DependencyProperty CacheProperty = DependencyProperty.Register(
        nameof(Cache), typeof(ThumbnailCache), typeof(ThumbnailImage),
        new PropertyMetadata(null, static (sender, _) => ((ThumbnailImage)sender).Reload()));

    public static readonly DependencyProperty WidestPageProperty = DependencyProperty.Register(
        nameof(WidestPage), typeof(double), typeof(ThumbnailImage),
        new FrameworkPropertyMetadata(0.0, FrameworkPropertyMetadataOptions.AffectsMeasure));

    private BitmapSource? _image;
    private CancellationTokenSource? _request;
    /// <summary>그리고 있는 그림의 너비(픽셀). 그리고 있지 않으면 0이다.</summary>
    private int _requestedWidth;

    public ThumbnailImage()
    {
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
        Loaded += (_, _) => Reload();
        Unloaded += (_, _) => Release();
    }

    public PageContent? Page
    {
        get => (PageContent?)GetValue(PageProperty);
        set => SetValue(PageProperty, value);
    }

    /// <summary>그린 그림을 보관할 곳. 같은 문서의 썸네일이 함께 쓴다.</summary>
    public ThumbnailCache? Cache
    {
        get => (ThumbnailCache?)GetValue(CacheProperty);
        set => SetValue(CacheProperty, value);
    }

    /// <summary>쓸 수 있는 너비를 채울 페이지의 너비(pt). 이보다 좁은 페이지는 그만큼 좁게 보인다. 0이면 저마다 너비를 채운다.</summary>
    public double WidestPage
    {
        get => (double)GetValue(WidestPageProperty);
        set => SetValue(WidestPageProperty, value);
    }

    private static Size Fit(Size page, Size box)
    {
        double scale = Math.Min(box.Width / page.Width, box.Height / page.Height);
        return new Size(Math.Max(page.Width * scale, 1), Math.Max(page.Height * scale, 1));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Page is not { } page) return default;
        if (double.IsInfinity(availableSize.Width)) return Fit(page.Size, MaximumSize);
        double width = Math.Max(availableSize.Width, 1);
        double share = WidestPage > page.Size.Width ? Math.Max(page.Size.Width / WidestPage, MinimumShare) : 1;
        return Fit(page.Size, new Size(width * share, width * MaximumRatio));
    }

    /// <summary>지금 크기로 선명하게 보이는 데 필요한 픽셀 수.</summary>
    private (int Width, int Height) PixelSize()
    {
        double longest = Math.Max(RenderSize.Width, RenderSize.Height);
        double scale = Math.Ceiling(longest / SizeStep) * SizeStep / longest * VisualTreeHelper.GetDpi(this).DpiScaleX;
        return (Math.Max((int)Math.Round(RenderSize.Width * scale), 1), Math.Max((int)Math.Round(RenderSize.Height * scale), 1));
    }

    protected override void OnRenderSizeChanged(SizeChangedInfo sizeInfo)
    {
        base.OnRenderSizeChanged(sizeInfo);
        if (RenderSize.Width <= 0 || RenderSize.Height <= 0) return;
        // 커져서 흐려질 때만 다시 그린다. 그동안은 지금 그림을 늘려서 보여 준다.
        if (Math.Max(_image?.PixelWidth ?? 0, _requestedWidth) < PixelSize().Width) Reload(Page);
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        var bounds = new Rect(RenderSize);
        drawingContext.DrawRectangle(Brushes.White, null, bounds);
        if (_image is not null) drawingContext.DrawImage(_image, bounds);
    }

    protected override void OnDpiChanged(DpiScale oldDpi, DpiScale newDpi)
    {
        base.OnDpiChanged(oldDpi, newDpi);
        Cache?.Clear();
        Reload();
    }

    private void Release()
    {
        _request?.Cancel();
        _request = null;
        _requestedWidth = 0;
        _image = null;
    }

    /// <param name="previous">바뀌기 전의 페이지. 주석만 다르면 새로 그릴 때까지 이전 그림을 남겨 깜박이지 않게 한다.</param>
    private async void Reload(PageContent? previous = null)
    {
        var kept = previous is not null && Page?.IsSamePage(previous) == true ? _image : null;
        // 목록이 행을 재사용하므로 이전 페이지의 그림과 요청을 먼저 버린다.
        Release();
        _image = kept;
        InvalidateVisual();
        // 크기가 아직 정해지지 않았으면 정해질 때 다시 부른다.
        if (!IsLoaded || Page is not { } page || Cache is not { } cache || RenderSize.Width <= 0 || RenderSize.Height <= 0) return;
        var (width, height) = PixelSize();
        if (cache.Find(page) is { } cached)
        {
            _image = cached;
            if (cached.PixelWidth >= width) return;
        }

        using var request = new CancellationTokenSource();
        _request = request;
        _requestedWidth = width;
        try
        {
            var image = await page.RenderAsync(width, height, new Int32Rect(0, 0, width, height), request.Token);
            if (image is null || request.IsCancellationRequested) return;
            cache.Add(page, image);
            _image = image;
            InvalidateVisual();
        }
        catch (OperationCanceledException)
        {
            // 화면 밖으로 나갔거나 다른 페이지로 바뀐 정상적인 취소다.
        }
        finally
        {
            if (ReferenceEquals(_request, request))
            {
                _request = null;
                _requestedWidth = 0;
            }
        }
    }
}
