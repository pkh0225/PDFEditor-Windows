using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor.Tests;

/// <summary>글자를 따라 칠하는 형광펜과 밑줄, 지나치게 큰 스캔.</summary>
public sealed class MarkingTests
{
    private static readonly Color Red = Color.FromRgb(230, 38, 38);

    /// <summary>화면에서는 언제나 400 × 300으로 똑바로 보이는, 두 줄의 글자가 있는 페이지들.</summary>
    /// <param name="turns">페이지의 회전(시계 방향 90° 횟수). 글자는 그만큼 반대로 누워 있다.</param>
    private static PdfDocument MakeDocument(int turns, int count = 1)
    {
        var (matrix, box) = turns switch
        {
            0 => ("1 0 0 1 0 0", "0 0 400 300"),
            1 => ("0 1 -1 0 300 0", "0 0 300 400"),
            2 => ("-1 0 0 -1 400 300", "0 0 400 300"),
            _ => ("0 -1 1 0 0 400", "0 0 300 400"),
        };
        string kids = string.Join(' ', Enumerable.Range(0, count).Select(index => $"{index + 5} 0 R"));
        return PdfDocument.Open(TextTests.Build(
        [
            "<</Type/Catalog/Pages 2 0 R>>",
            $"<</Type/Pages/Kids[{kids}]/Count {count}/Rotate {turns * 90}/MediaBox[{box}]/Resources<</Font<</F1 4 0 R>>>>>>",
            TextTests.Stream($"{matrix} cm BT /F1 20 Tf 40 240 Td (Hello World) Tj 0 -100 Td (second line) Tj ET"),
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            .. Enumerable.Repeat("<</Type/Page/Parent 2 0 R/Contents 3 0 R>>", count),
        ]));
    }

    private static MarkupAnnotation MarkAll(PdfDocument document, int page, bool isUnderline)
    {
        var text = document.ReadText(page);
        var mark = AnnotationFactory.Mark(text.LinesOf(0, text.Text.Length), isUnderline, Red);
        Assert.NotNull(mark);
        return mark;
    }

    private static uint[] Render(PageContent page)
    {
        var image = page.Render(400, 300);
        Assert.NotNull(image);
        var pixels = new uint[400 * 300];
        image.CopyPixels(pixels, 1600, 0);
        for (int index = 0; index < pixels.Length; index++) pixels[index] &= 0xFFFFFF;
        return pixels;
    }

    /// <summary>붉은 점들이 있는 줄.</summary>
    private static int[] RedRows(uint[] pixels) =>
        [.. Enumerable.Range(0, 300).Where(y => Enumerable.Range(60, 60).Count(x => (pixels[y * 400 + x] >> 16) - (int)(pixels[y * 400 + x] & 0xFF) > 60) > 40)];

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task 돌아간_페이지에서도_글자를_따라_칠하고_저장한_뒤에도_같다(int turns)
    {
        foreach (bool isUnderline in new[] { false, true })
        {
            using var model = new DocumentViewModel();
            model.Load(MakeDocument(turns), @"C:\글.pdf");
            var before = Render(model.Pages[0].Content);
            Assert.NotNull(model.Document);
            var mark = MarkAll(model.Document, 0, isUnderline);
            Assert.Equal(2, mark.Quads.Count);
            Assert.False(mark.CanMove);
            await model.AddAnnotationAsync(model.Pages[0], mark);

            using var saved = PdfDocument.Open(PdfDocument.Assemble(model.Document, [model.Pages[0].Content]));
            var read = Assert.IsType<MarkupAnnotation>(Assert.Single(saved.ReadFacts(0).Annotations));
            Assert.Equal((mark.Subtype, mark.Color, 2), (read.Subtype, read.Color, read.Quads.Count));
            foreach (var pixels in new[] { Render(model.Pages[0].Content), Render(saved.Pages[0]) })
            {
                int[] rows = RedRows(pixels);
                // 글자의 밑선은 화면 위에서 60과 160이다.
                if (isUnderline)
                {
                    Assert.NotEmpty(rows);
                    Assert.All(rows, row => Assert.True(row is (>= 61 and <= 68) or (>= 161 and <= 168), $"밑줄 {row}"));
                    Assert.Contains(rows, row => row < 100);
                    Assert.Contains(rows, row => row > 100);
                }
                else
                {
                    // 가운데쯤의 줄까지 모두 칠해지고, 글자는 가려지지 않는다.
                    Assert.Contains(48, rows);
                    Assert.Contains(148, rows);
                    Assert.DoesNotContain(100, rows);
                    Assert.All(Enumerable.Range(0, before.Length).Where(index => before[index] == 0), index => Assert.True((pixels[index] & 0xFFFF) < 0x4040));
                }
            }
            model.Undo();
            Assert.False(model.IsEdited);
        }
    }

    [Fact]
    public async Task 여러_페이지에_칠해도_한_번에_되돌린다()
    {
        using var model = new DocumentViewModel();
        model.Load(MakeDocument(0, 3), @"C:\글.pdf");
        Assert.NotNull(model.Document);
        await model.AddAnnotationsAsync([.. model.Pages.Select(page => (page, (Annotation)MarkAll(model.Document, page.Index, false)))]);
        Assert.All(model.Pages, page => Assert.Single(page.Content.Annotations ?? []));
        model.Undo();
        Assert.All(model.Pages, page => Assert.Null(page.Content.Annotations));
        Assert.False(model.CanUndo);
    }

    [Fact]
    public void 줄_사이의_빈_곳은_눌러도_잡히지_않는다()
    {
        using var document = MakeDocument(0);
        var mark = MarkAll(document, 0, false);
        Assert.True(mark.IsHit(new Point(60, 245), 4));
        Assert.True(mark.IsHit(new Point(60, 145), 4));
        Assert.False(mark.IsHit(new Point(60, 195), 4));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    public void 줄_간격이_좁아도_형광펜이_겹치지_않는다(int turns)
    {
        // 글줄이 누워 있으면 다음 줄은 오른쪽에 온다.
        (PdfRect, int)[] lines = turns == 0
            ? [(new(0, 20, 100, 44), 0), (new(0, 0, 80, 24), 0)]
            : [(new(0, 0, 24, 100), 1), (new(20, 0, 44, 80), 1)];
        var mark = AnnotationFactory.Mark(lines, false, Red);
        Assert.NotNull(mark);
        Assert.Equal(turns == 0 ? [new(0, 44), new(100, 44), new(0, 22), new(100, 22)] : [new(0, 0), new(0, 100), new(22, 0), new(22, 100)], mark.Quads[0]);
        Assert.Equal(turns == 0 ? [new(0, 22), new(80, 22), new(0, 0), new(80, 0)] : [new(22, 0), new(22, 80), new(44, 0), new(44, 80)], mark.Quads[1]);
    }

    [Fact]
    public void 형광펜의_색은_섞기_전의_색으로_되돌릴_수_있다()
    {
        foreach (var (_, color) in Palette.Colors)
        {
            var restored = AnnotationFactory.Deepen(AnnotationFactory.Soften(color));
            Assert.InRange(restored.R, color.R - 1, color.R + 1);
            Assert.InRange(restored.G, color.G - 1, color.G + 1);
            Assert.InRange(restored.B, color.B - 1, color.B + 1);
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(3)]
    public void 글줄의_바로_앞뒤는_글자_가까이로_본다(int turns)
    {
        using var document = MakeDocument(turns);
        var text = document.ReadText(0);
        var content = document.Pages[0];
        var boxes = document.ReadBoxes(0);
        bool IsNear(double x, double y)
        {
            var rect = content.ToPageRect(boxes, new Rect(x / 400, y / 300, 0, 0));
            return text.IsNear(new Point(rect.Left, rect.Bottom));
        }
        Assert.True(IsNear(60, 52));
        Assert.True(IsNear(25, 52));
        Assert.True(IsNear(92, 52));
        Assert.False(IsNear(5, 52));
        Assert.False(IsNear(60, 100));
        Assert.False(IsNear(250, 52));
    }

    [Fact]
    public void 빈_페이지는_스캔으로_보지_않는다()
    {
        using var blank = PdfDocument.CreateBlank();
        Assert.False(blank.ReadText(0).IsScan);
        using var text = MakeDocument(0);
        Assert.False(text.ReadText(0).IsScan);
    }

    // ---- 지나치게 큰 스캔 ----

    private static PdfDocument MakePicture(int width, int height, double paperWidth)
    {
        var image = BitmapSource.Create(width, height, 96, 96, PixelFormats.Gray8, null, new byte[width * height], width);
        return PdfDocument.FromImage(StraightenTests.Encode(image), paperWidth);
    }

    [Fact]
    public async Task 픽셀_수가_용지_크기로_저장된_스캔만_골라_방향에_맞춰_A4로_줄인다()
    {
        using var model = new DocumentViewModel();
        model.Load(MakeDocument(0, 2), @"C:\스캔.pdf");
        var tall = MakePicture(1240, 1754, 1240);
        var wide = MakePicture(1754, 1240, 1754);
        // 큰 도면처럼 그림의 해상도가 용지와 다르거나, A3 이하면 건드리지 않는다.
        var poster = MakePicture(620, 877, 1240);
        var small = MakePicture(600, 800, 600);
        model.InsertDocuments(model.Pages[1], true, [(tall, null), (wide, null), (poster, null), (small, null)]);
        Assert.Equal([false, false, true, true, false, false], model.Pages.Select(page => OversizedScan.Matches(page.Content)));
        model.Rotate([model.Pages[3]], false);
        Assert.True(OversizedScan.Matches(model.Pages[3].Content));

        model.CurrentPage = model.Pages[1];
        PagesChange? change = null;
        model.PagesChanged += changed => change = changed;
        var before = model.Pages.Select(page => page.Content.Size).ToArray();
        await model.FitToA4Async([model.Pages[2], model.Pages[3]]);
        // 돌려서 세로로 보이는 페이지는 세로 A4가 된다.
        Assert.All(new[] { 2, 3 }, index =>
        {
            Assert.Equal(595.3, model.Pages[index].Content.Size.Width, 0.1);
            Assert.Equal(841.9, model.Pages[index].Content.Size.Height, 0.1);
        });
        Assert.Equal(before[4], model.Pages[4].Content.Size);
        Assert.DoesNotContain(model.Pages, page => OversizedScan.Matches(page.Content));
        // 보던 페이지에 그대로 있고, 한 번에 되돌린다.
        Assert.Same(model.Pages[1], model.CurrentPage);
        Assert.Same(model.Pages[1], change?.Focus);
        model.Undo();
        Assert.Equal(before, model.Pages.Select(page => page.Content.Size));
        Assert.Equal((841.9, 595.3), (Math.Round(OversizedScan.PaperFor(new Size(2, 1)).Width, 1), Math.Round(OversizedScan.PaperFor(new Size(2, 1)).Height, 1)));
    }

    [Fact]
    public void 큰_페이지가_많으면_번호를_다섯_개까지만_적는다()
    {
        using var model = new DocumentViewModel();
        model.Load(MakeDocument(0, 7), @"C:\글.pdf");
        Assert.Equal("1, 2페이지가 일반 용지보다 훨씬 큽니다", OversizedScan.Heading([.. model.Pages.Take(2)]));
        Assert.Equal("1, 2, 3, 4, 5 외 2페이지가 일반 용지보다 훨씬 큽니다", OversizedScan.Heading([.. model.Pages]));
    }
}
