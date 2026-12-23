using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Ink;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PDFEditor.Pdfium;

namespace PDFEditor;

/// <summary>서명을 그리거나 이미지에서 가져오는 창.</summary>
public partial class SignatureWindow : Window
{
    private AnnotationPicture? _picture;

    private SignatureWindow() => InitializeComponent();

    /// <summary>만든 서명을 돌려준다. 취소하면 null.</summary>
    public static AnnotationPicture? Ask(Window? owner)
    {
        var window = new SignatureWindow();
        if (owner is { IsVisible: true }) window.Owner = owner;
        return window.ShowDialog() == true ? window._picture : null;
    }

    /// <summary>이미지 파일을 골라 읽는다. 취소하면 null.</summary>
    /// <exception cref="InvalidDataException">읽을 수 없는 이미지다.</exception>
    public static async Task<AnnotationPicture?> PickImageAsync(Window? owner, string title)
    {
        string images = string.Join(";", DocumentView.ImageExtensions.Select(extension => $"*{extension}"));
        var dialog = new OpenFileDialog { Title = title, Filter = $"이미지|{images}" };
        bool? isChosen = owner is { IsVisible: true } ? dialog.ShowDialog(owner) : dialog.ShowDialog();
        if (isChosen != true) return null;
        byte[] data = await File.ReadAllBytesAsync(dialog.FileName);
        return await Task.Run(() => AnnotationFactory.ReadPicture(data));
    }

    /// <summary>선이 있는 부분만 배경 없이 그림으로 만든다.</summary>
    internal static AnnotationPicture Render(StrokeCollection strokes)
    {
        const double padding = 10;
        const double scale = 4;
        var bounds = strokes.GetBounds();
        bounds.Inflate(padding, padding);
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.PushTransform(new TranslateTransform(-bounds.X, -bounds.Y));
            strokes.Draw(context);
            context.Pop();
        }
        var image = new RenderTargetBitmap(
            (int)Math.Ceiling(bounds.Width * scale), (int)Math.Ceiling(bounds.Height * scale), 96 * scale, 96 * scale, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return new AnnotationPicture(image, null);
    }

    private void OnStrokeCollected(object sender, InkCanvasStrokeCollectedEventArgs e) => ShowState();

    private void ShowState() => UseButton.IsEnabled = ClearButton.IsEnabled = Pad.Strokes.Count > 0;

    private void OnClear(object sender, RoutedEventArgs e)
    {
        Pad.Strokes.Clear();
        ShowState();
    }

    private async void OnPick(object sender, RoutedEventArgs e)
    {
        try
        {
            if (await PickImageAsync(this, "서명 이미지를 선택하세요") is not { } picture || !IsVisible) return;
            _picture = picture;
            DialogResult = true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            MessageWindow.ShowError(this, ex.Message);
        }
    }

    private void OnUse(object sender, RoutedEventArgs e)
    {
        _picture = Render(Pad.Strokes);
        DialogResult = true;
    }
}
