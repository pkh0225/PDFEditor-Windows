using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using PDFEditor.Pdfium;

namespace PDFEditor;

/// <summary>페이지에서 남길 영역을 드래그해 고르는 창.</summary>
public partial class CropWindow : Window
{
    private static readonly Rect Everything = new(0, 0, 1, 1);

    private readonly PageContent _page;
    private readonly CancellationTokenSource _closed = new();
    /// <summary>고른 영역(왼쪽 위 원점, 0~1).</summary>
    private Rect _selection = Everything;
    private Point? _dragStart;
    private bool _restoresPaper;

    private CropWindow(PageContent page)
    {
        InitializeComponent();
        _page = page;
        double scale = Math.Min(460 / page.Size.Width, 420 / page.Size.Height);
        Preview.Width = Math.Max(page.Size.Width * scale, 1);
        Preview.Height = Math.Max(page.Size.Height * scale, 1);
        ShowSelection();
        Loaded += OnLoaded;
        Closed += (_, _) => _closed.Cancel();
    }

    /// <summary>
    /// 취소하면 null. Area가 null이면 원래 용지 크기로 되돌린다.
    /// </summary>
    public static (Rect? Area, bool IsConfirmed) Ask(Window? owner, PageContent page)
    {
        var window = new CropWindow(page) { Owner = owner };
        bool isConfirmed = window.ShowDialog() == true;
        return (window._restoresPaper ? null : window._selection, isConfirmed);
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            var dpi = VisualTreeHelper.GetDpi(this);
            int width = Math.Max((int)Math.Round(Preview.Width * dpi.DpiScaleX), 1);
            int height = Math.Max((int)Math.Round(Preview.Height * dpi.DpiScaleY), 1);
            Picture.Source = await _page.RenderAsync(width, height, new Int32Rect(0, 0, width, height), _closed.Token);
        }
        catch (OperationCanceledException)
        {
            // 그리기 전에 창을 닫았다.
        }
    }

    private void ShowSelection()
    {
        var all = new Rect(0, 0, Preview.Width, Preview.Height);
        var chosen = new Rect(_selection.X * all.Width, _selection.Y * all.Height, _selection.Width * all.Width, _selection.Height * all.Height);
        Shade.Data = new CombinedGeometry(GeometryCombineMode.Exclude, new RectangleGeometry(all), new RectangleGeometry(chosen));
        Frame.Data = new RectangleGeometry(chosen);
        CropButton.IsEnabled = _selection.Width >= 0.01 && _selection.Height >= 0.01;
    }

    private Point Unit(MouseEventArgs e)
    {
        var point = e.GetPosition(Preview);
        return new Point(Math.Clamp(point.X / Preview.Width, 0, 1), Math.Clamp(point.Y / Preview.Height, 0, 1));
    }

    private void OnDragStarted(object sender, MouseButtonEventArgs e)
    {
        _dragStart = Unit(e);
        Preview.CaptureMouse();
    }

    private void OnDragged(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start) return;
        _selection = new Rect(start, Unit(e));
        ShowSelection();
    }

    private void OnDragEnded(object sender, MouseEventArgs e)
    {
        _dragStart = null;
        Preview.ReleaseMouseCapture();
    }

    private void OnSelectAll(object sender, RoutedEventArgs e)
    {
        _selection = Everything;
        ShowSelection();
    }

    private void OnRestore(object sender, RoutedEventArgs e)
    {
        _restoresPaper = true;
        DialogResult = true;
    }

    private void OnCrop(object sender, RoutedEventArgs e) => DialogResult = true;
}
