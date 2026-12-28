using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFEditor.Pdfium;

namespace PDFEditor.Tests;

/// <summary>스캔한 페이지의 문자 인식.</summary>
public sealed class RecognitionTests
{
    /// <summary>글자를 그림으로만 넣은 페이지. "홍길동"은 그림의 (500, 300)에서 시작한다.</summary>
    /// <param name="degrees">그림을 시계 방향으로 돌린 각도.</param>
    internal static PdfDocument MakeScan(double degrees)
    {
        var visual = new DrawingVisual();
        using (var context = visual.RenderOpen())
        {
            context.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1000, 1000));
            context.PushTransform(new RotateTransform(degrees, 500, 500));
            void Write(string text, double x, double y) => context.DrawText(new FormattedText(
                text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, new Typeface("Malgun Gothic"), 32, Brushes.Black, 1), new Point(x, y));
            Write("환자 이름", 200, 300);
            Write("홍길동", 500, 300);
            for (int line = 0; line < 6; line++) Write("검사 결과를 기록한 문서의 본문입니다", 200, 400 + line * 60);
        }
        var image = new RenderTargetBitmap(1000, 1000, 96, 96, PixelFormats.Pbgra32);
        image.Render(visual);
        image.Freeze();
        return PdfDocument.FromImage(StraightenTests.Encode(image), 500);
    }

    /// <summary>똑바로 놓인 페이지, 조금 기운 페이지, 옆으로 누워 있어 화면에서 돌린 페이지.</summary>
    [Theory]
    [InlineData(0, 0)]
    [InlineData(4, 0)]
    [InlineData(-90, 1)]
    [InlineData(180, 2)]
    [InlineData(90, 3)]
    public async Task 스캔한_글자를_읽어_자리를_찾는다(double degrees, int turns)
    {
        Assert.True(PdfDocument.CanRecognize, "이 테스트에는 Windows의 한국어 문자 인식(OCR)이 필요합니다.");
        using var document = MakeScan(degrees);
        Assert.True(string.IsNullOrWhiteSpace(document.ReadText(0).Text));
        var content = document.Pages[0].Rotate(turns);
        var text = await PdfDocument.RecognizeTextAsync(content, CancellationToken.None);
        var match = Assert.Single(text.Find("홍 길동"));
        var box = Assert.Single(text.RectsOf(match.Start, match.End));

        // 그림의 글자 가운데를 PDF 좌표(왼쪽 아래 원점)로 바꾼 자리.
        var turned = new RotateTransform(degrees, 500, 500).Transform(new Point(548, 321));
        double unit = document.PageSizes[0].Width / 1000;
        Assert.Equal(turned.X * unit, (box.Left + box.Right) / 2, 5.0);
        Assert.Equal((1000 - turned.Y) * unit, (box.Bottom + box.Top) / 2, 5.0);
        // 한 번 읽은 페이지는 다시 읽지 않는다.
        Assert.Same(text, await PdfDocument.RecognizeTextAsync(content, CancellationToken.None));
    }

    [Fact]
    public async Task 취소하면_읽지_않는다()
    {
        using var document = MakeScan(0);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => PdfDocument.RecognizeTextAsync(document.Pages[0], new CancellationToken(true)));
    }

    [Fact]
    public async Task 인식한_글자는_낱말째_고른다()
    {
        Assert.True(PdfDocument.CanRecognize, "이 테스트에는 Windows의 한국어 문자 인식(OCR)이 필요합니다.");
        using var document = RecognitionTests.MakeScan(0);
        var content = document.Pages[0];
        Assert.True((await content.ReadTextAsync()).IsScan);
        await PdfDocument.RecognizeTextAsync(content, CancellationToken.None);
        var text = await content.ReadTextAsync();
        Assert.True(text is { IsRecognized: true, IsScan: false });
        // 그림의 (548, 321)이 "홍길동"의 가운데다.
        var (start, end) = text.SpanAt(new Point(274, 339));
        Assert.Equal("홍길동", text.Text[start..end]);
        var line = Assert.Single(text.LinesOf(start, end));
        Assert.InRange(line.Box.Left, 245, 255);
        // 돌린 페이지는 그 방향으로 다시 읽어야 한다.
        Assert.True((await content.Rotate(1).ReadTextAsync()).IsScan);
    }
}
