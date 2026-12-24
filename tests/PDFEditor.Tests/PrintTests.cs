using System.IO;
using System.Printing;
using System.Windows;
using System.Windows.Media;
using PDFEditor.Pdfium;
using PDFEditor.Services;

namespace PDFEditor.Tests;

/// <summary>인쇄 배치와, Microsoft Print to PDF로 실제로 인쇄한 결과.</summary>
public sealed class PrintTests
{
    [Theory]
    [InlineData(600, 800, 600, 800, 0, 0, 600, 800, false)]
    [InlineData(200, 100, 600, 800, 250, 300, 100, 200, true)]
    [InlineData(1200, 1600, 600, 800, 0, 0, 600, 800, false)]
    [InlineData(1600, 800, 600, 800, 100, 0, 400, 800, true)]
    [InlineData(100, 100, 800, 600, 350, 250, 100, 100, false)]
    public void 용지에_맞춰_돌리고_줄인다(
        double pageWidth, double pageHeight, double paperWidth, double paperHeight, double x, double y, double width, double height, bool isTurned)
    {
        Assert.Equal((x, y, width, height, isTurned), Printer.Place(new Size(pageWidth, pageHeight), new Size(paperWidth, paperHeight)));
    }

    [Fact]
    public void 여러_부를_순서대로_보낸다()
    {
        var job = new PrintJob("", [], "", 2, 2, 2, true);
        Assert.Equal([2, 3, 2, 3], Printer.Sequence(job));
        Assert.Equal([2, 2, 3, 3], Printer.Sequence(job with { IsCollated = false }));
    }

    [Fact]
    public async Task 편집한_내용을_PDF로_인쇄한다()
    {
        string path = Path.Combine(Path.GetTempPath(), $"인쇄 {Guid.NewGuid():N}.pdf");
        byte[]? printed = null;
        Exception? failure = null;
        bool isAvailable = true;
        var thread = new Thread(() =>
        {
            try
            {
                using var server = new LocalPrintServer();
                using var queue = server.GetPrintQueues().FirstOrDefault(item => item.Name == "Microsoft Print to PDF");
                // Windows 기능에서 이 프린터를 끈 PC에서는 확인할 수 없다.
                isAvailable = queue is not null;
                if (queue is null) return;
                using var document = PdfDocument.Open(TextTests.Build(
                    "<</Type/Catalog/Pages 2 0 R>>",
                    "<</Type/Pages/Kids[3 0 R 3 0 R 4 0 R]/Count 3/Resources<</Font<</F1 6 0 R>>>>>>",
                    "<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 400]/Contents 5 0 R>>",
                    "<</Type/Page/Parent 2 0 R/MediaBox[0 0 2000 1000]/Contents 5 0 R>>",
                    TextTests.Stream("BT /F1 20 Tf 40 150 Td (Hello World) Tj ET"),
                    "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>"));
                var shape = new ShapeAnnotation(ShapeKind.Rectangle, new Point(100, 170), new Point(200, 230), Colors.Black, Colors.Yellow, 2) { Center = new Point(150, 200), Size = new Size(100, 60) };
                using var copy = PdfDocument.Copy(document, [document.Pages[0], document.Pages[1] with { Annotations = [shape] }, document.Pages[2]]);
                var job = Printer.CreateJob(queue, queue.UserPrintTicket ?? queue.DefaultPrintTicket, "시험", 1, 2, path);
                Assert.True(Printer.Print(copy, job));
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                StaThread.CleanUp();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        await Task.Run(thread.Join);
        Assert.Null(failure);
        if (!isAvailable) return;
        try
        {
            // 인쇄 대기열이 파일을 다 쓸 때까지 기다린다.
            for (int attempt = 0; attempt < 100 && printed is null; attempt++)
            {
                await Task.Delay(100);
                try
                {
                    if (new FileInfo(path) is { Exists: true, Length: > 0 }) printed = await File.ReadAllBytesAsync(path);
                }
                catch (IOException) when (attempt < 99)
                {
                    // 아직 쓰는 중이다.
                }
            }
            Assert.NotNull(printed);
            using var result = PdfDocument.Open(printed);
            Assert.Equal(2, result.PageCount);
            // 글자와 도형을 한 장의 그림으로 바꾸지 않고 선으로 보낸다.
            Assert.DoesNotContain("/Image", System.Text.Encoding.Latin1.GetString(printed), StringComparison.Ordinal);
            var size = result.PageSizes[0];
            var image = result.Render(0, (int)size.Width, (int)size.Height, new Int32Rect(0, 0, (int)size.Width, (int)size.Height));
            Assert.NotNull(image);
            var pixel = new byte[4];
            image.CopyPixels(new Int32Rect((int)size.Width / 2, (int)size.Height / 2, 1, 1), pixel, 4, 0);
            Assert.True(pixel[0] < 200 && pixel[2] > 200, $"가운데의 노란 도형이 인쇄되지 않았습니다: {string.Join(',', pixel)}");
        }
        finally
        {
            File.Delete(path);
        }
    }
}
