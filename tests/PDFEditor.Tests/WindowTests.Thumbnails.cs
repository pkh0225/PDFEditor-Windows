using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor.Tests;

/// <summary>왼쪽 패널의 썸네일 크기.</summary>
public sealed partial class WindowTests
{
    private static ThumbnailImage? FindThumbnail(DependencyObject root)
    {
        if (root is ThumbnailImage found) return found;
        return Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(root))
            .Select(index => FindThumbnail(VisualTreeHelper.GetChild(root, index))).FirstOrDefault(child => child is not null);
    }

    /// <summary>세로로 긴 페이지의 썸네일도 패널을 넓히는 만큼 계속 커지고, 커진 크기로 다시 그린다.</summary>
    private static async Task CheckThumbnailsAsync(WindowManager manager)
    {
        var model = new DocumentViewModel();
        model.Load(PdfDocument.Open(TextTests.Build(
            "<< /Type /Catalog /Pages 2 0 R >>",
            "<< /Type /Pages /Kids [3 0 R 4 0 R] /Count 2 /MediaBox [0 0 595 842] >>",
            "<< /Type /Page /Parent 2 0 R >>",
            "<< /Type /Page /Parent 2 0 R >>")), @"C:\썸네일.pdf");
        var (view, _) = Show(manager, model);
        var list = Named<ListBox>(view, "Thumbnails");
        var column = Named<Grid>(view, "Editor").ColumnDefinitions[0];
        double previous = 0;
        foreach (double width in new[] { 180.0, 300.0, 420.0 })
        {
            column.Width = new GridLength(width);
            view.UpdateLayout();
            var thumbnail = FindThumbnail(list);
            Assert.NotNull(thumbnail);
            Assert.True(thumbnail.ActualWidth > previous + 25, $"패널 {width}에서 썸네일 너비가 {thumbnail.ActualWidth}입니다.");
            Assert.True(thumbnail.ActualWidth > width - 60);
            Assert.Equal(842.0 / 595, thumbnail.ActualHeight / thumbnail.ActualWidth, 0.02);
            await Until(() => model.Thumbnails.Find(model.Pages[0].Content) is { } image && image.PixelWidth >= Math.Floor(thumbnail.ActualWidth));
            previous = thumbnail.ActualWidth;
        }
    }
}
