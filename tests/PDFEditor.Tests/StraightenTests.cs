using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PdfSharp.Drawing;
using SharpDocument = PdfSharp.Pdf.PdfDocument;

namespace PDFEditor.Tests;

/// <summary>기울기 재기와 맞추기.</summary>
public sealed class StraightenTests
{
    private const string Mixed = "스캔한 page 문서의 lines 글줄을 are 재는 level 시험 here 입니다 now 확인.";

    /// <summary>글자를 도형으로만 그린 스캔 같은 페이지. <paramref name="degrees"/>만큼 시계 방향으로 기울인다.</summary>
    private static BitmapSource MakeScan(double degrees, Color paper, int lines = 18, double size = 16)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(new SolidColorBrush(paper), null, new Rect(0, 0, 1000, 1400));
            context.PushTransform(new RotateTransform(degrees, 500, 700));
            for (int line = 0; line < lines; line++)
            {
                var text = new FormattedText(Mixed,
                    System.Globalization.CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Malgun Gothic"), size, Brushes.Black, 1);
                context.DrawText(text, new Point(150, 200 + line * size * 2.2));
            }
        }
        var image = new RenderTargetBitmap(1000, 1400, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return image;
    }

    internal static byte[] Encode(BitmapSource image)
    {
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static PdfDocument MakeDocument(BitmapSource scan) => PdfDocument.FromImage(Encode(scan), 595);

    [Theory]
    [InlineData(0)]
    [InlineData(0.6)]
    [InlineData(-3.3)]
    [InlineData(7)]
    [InlineData(-12.5)]
    public void 스캔한_글자의_기울기를_잰다(double degrees)
    {
        using var document = MakeDocument(MakeScan(degrees, Colors.White));
        Assert.Equal(degrees, Assert.NotNull(PdfDocument.MeasureSkew(document.Pages[0])), 0.15);
        // 누런 종이에 작은 글자 몇 줄만 있어도 찾는다.
        using var aged = MakeDocument(MakeScan(degrees, Color.FromRgb(215, 200, 170), 3, 13));
        Assert.Equal(degrees, Assert.NotNull(PdfDocument.MeasureSkew(aged.Pages[0])), 0.4);
    }

    /// <summary>글자가 없는 그림들.</summary>
    private static IEnumerable<BitmapSource> MakePictures()
    {
        var random = new Random(3);
        var noise = new byte[1000 * 1400];
        random.NextBytes(noise);
        yield return BitmapSource.Create(1000, 1400, 96, 96, PixelFormats.Gray8, null, noise, 1000);
        foreach (int kind in Enumerable.Range(0, 4))
        {
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
            {
                context.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1000, 1400));
                if (kind == 1) context.DrawRectangle(new LinearGradientBrush(Colors.SkyBlue, Colors.DarkGreen, 87), null, new Rect(50, 50, 900, 1200));
                for (int index = 0; index < (kind is 2 or 3 ? 400 : 0); index++)
                {
                    double radius = kind == 2 ? random.Next(4, 60) : random.Next(5, 12);
                    context.DrawEllipse(Brushes.DarkSlateGray, null, new Point(random.Next(1000), random.Next(1400)), radius, radius * 0.8);
                }
            }
            var image = new RenderTargetBitmap(1000, 1400, 96, 96, PixelFormats.Pbgra32);
            image.Render(visual);
            yield return image;
        }
    }

    [Fact]
    public void 글자가_없는_그림은_글자로_보지_않는다()
    {
        foreach (var picture in MakePictures())
        {
            using var document = MakeDocument(picture);
            Assert.Null(PdfDocument.MeasureSkew(document.Pages[0]));
        }
    }

    [Fact]
    public async Task 여러_장을_맞추고_한_번에_되돌린다()
    {
        using var model = new DocumentViewModel();
        model.Load(PdfDocument.CreateBlank(), null);
        model.InsertDocuments(model.Pages[0], true,
            [(MakeDocument(MakeScan(4, Colors.White)), null), (MakeDocument(MakeScan(-2.4, Colors.White)), null), (MakeDocument(MakeScan(0, Colors.White)), null)]);
        // 돌려 놓은 페이지도 보이는 방향을 기준으로 맞춘다.
        model.Rotate([model.Pages[2]], false);
        model.Rotate([model.Pages[2]], true);
        PageContent[] before = [.. model.Pages.Select(page => page.Content)];
        string? problem = await model.StraightenAsync([.. model.Pages]);
        Assert.Equal("일부 페이지는 글자가 없거나 기울기를 맞추지 못했습니다.", problem);
        Assert.Equal(before[0], model.Pages[0].Content);
        Assert.Equal(before[3], model.Pages[3].Content);
        foreach (int index in new[] { 1, 2 })
        {
            var page = model.Pages[index].Content;
            Assert.True(page.Size.Width > before[index].Size.Width);
            Assert.InRange(Math.Abs(Assert.NotNull(PdfDocument.MeasureSkew(page))), 0, 0.2);
        }
        Assert.Equal("글자가 이미 수평입니다.", await model.StraightenAsync([model.Pages[1]]));
        Assert.Equal("글자를 찾지 못해 기울기를 맞출 수 없습니다.", await model.StraightenAsync([model.Pages[0]]));
        model.Undo();
        Assert.Equal(before, model.Pages.Select(page => page.Content));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.StraightenAsync([model.Pages[1]], null, new CancellationToken(true)));
        Assert.False(model.IsBusy);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public async Task 글자를_그대로_둔_채_잘린_부분은_숨긴다(int turns)
    {
        if (PdfSharp.Fonts.GlobalFontSettings.FontResolver is null) PdfSharp.Fonts.GlobalFontSettings.UseWindowsFontsUnderWindows = true;
        using var sharp = new SharpDocument();
        var paper = sharp.AddPage();
        paper.Width = XUnit.FromPoint(500);
        paper.Height = XUnit.FromPoint(700);
        using (var graphics = XGraphics.FromPdfPage(paper))
        {
            // 위쪽 붉은 띠는 잘라 숨긴다.
            graphics.DrawRectangle(XBrushes.Red, 0, 0, 500, 100);
            graphics.RotateAtTransform(3, new XPoint(250, 350));
            var font = new XFont("Arial", 14);
            for (int line = 0; line < 15; line++) graphics.DrawString($"Straight line number {line} of the page", font, XBrushes.Black, new XPoint(80, 200 + line * 26));
        }
        using var stream = new MemoryStream();
        sharp.Save(stream, false);
        using var model = new DocumentViewModel();
        model.Load(PdfDocument.Open(stream.ToArray()), null);
        await model.CropAsync(model.Pages[0], new Rect(0, 100 / 700.0, 1, 600 / 700.0));
        for (int turn = 0; turn < turns; turn++) model.Rotate([model.Pages[0]], false);
        if ((turns & 1) != 0)
        {
            // 옆으로 누운 글줄은 세로로 보여 기울기를 잴 수 없으므로 돌리기만 직접 확인한다.
            using var turned = PdfDocument.Straighten(model.Pages[0].Content, 3);
            AssertNoRed(turned.Pages[0]);
            Assert.Contains("Straight line number 14", turned.ReadText(0).Text, StringComparison.Ordinal);
            return;
        }
        Assert.Null(await model.StraightenAsync([model.Pages[0]]));
        var page = model.Pages[0].Content;
        Assert.Contains("Straight line number 14", page.Source.ReadText(0).Text, StringComparison.Ordinal);
        Assert.InRange(Math.Abs(Assert.NotNull(PdfDocument.MeasureSkew(page))), 0, 0.15);
        AssertNoRed(page);
        var saved = PdfDocument.Assemble(Assert.IsType<PdfDocument>(model.Document), [page]);
        using var reopened = PdfDocument.Open(saved);
        Assert.Contains("Straight line number 0", reopened.ReadText(0).Text, StringComparison.Ordinal);
    }

    private static void AssertNoRed(PageContent page)
    {
        var image = page.Render(500, 500);
        Assert.NotNull(image);
        var pixels = new byte[500 * 500 * 4];
        image.CopyPixels(pixels, 2000, 0);
        int red = 0;
        for (int index = 0; index < pixels.Length; index += 4)
        {
            if (pixels[index + 2] > 200 && pixels[index] < 100) red++;
        }
        // 가장자리에 걸친 픽셀은 한 줄까지 봐준다.
        Assert.InRange(red, 0, 700);
    }
}
