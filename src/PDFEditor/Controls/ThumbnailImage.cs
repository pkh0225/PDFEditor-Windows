using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor.Controls;

/// <summary>썸네일 한 장. 화면에 나타날 때 그리고, 사라지면 요청을 취소한다.</summary>
public sealed class ThumbnailImage : FrameworkElement
{
    /// <summary>썸네일이 차지할 수 있는 가장 큰 영역(DIP).</summary>
    private static readonly Size MaximumSize = new(420, 180);

    public static readonly DependencyProperty PageProperty = DependencyProperty.Register(
        nameof(Page), typeof(PageContent), typeof(ThumbnailImage),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsMeasure | FrameworkPropertyMetadataOptions.AffectsRender,
            static (sender, e) => ((ThumbnailImage)sender).Reload(e.OldValue as PageContent)));

    public static readonly DependencyProperty CacheProperty = DependencyProperty.Register(
        nameof(Cache), typeof(ThumbnailCache), typeof(ThumbnailImage),
        new PropertyMetadata(null, static (sender, _) => ((ThumbnailImage)sender).Reload()));

    private BitmapSource? _image;
    private CancellationTokenSource? _request;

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

    private static Size Fit(Size page, Size box)
    {
        double scale = Math.Min(box.Width / page.Width, box.Height / page.Height);
        return new Size(Math.Max(page.Width * scale, 1), Math.Max(page.Height * scale, 1));
    }

    protected override Size MeasureOverride(Size availableSize)
    {
        if (Page is not { } page) return default;
        double width = Math.Clamp(availableSize.Width, 1, MaximumSize.Width);
        return Fit(page.Size, new Size(width, MaximumSize.Height));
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
        if (!IsLoaded || Page is not { } page || Cache is not { } cache) return;
        if (cache.Find(page) is { } cached)
        {
            _image = cached;
            return;
        }

        using var request = new CancellationTokenSource();
        _request = request;
        try
        {
            double dpi = VisualTreeHelper.GetDpi(this).DpiScaleX;
            var size = Fit(page.Size, MaximumSize);
            int width = Math.Max((int)Math.Round(size.Width * dpi), 1);
            int height = Math.Max((int)Math.Round(size.Height * dpi), 1);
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
            if (ReferenceEquals(_request, request)) _request = null;
        }
    }
}
