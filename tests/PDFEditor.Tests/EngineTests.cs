using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media.Imaging;
using PDFEditor.Pdfium;
using PDFEditor.Services;
using PdfSharp.Drawing;
using PdfSharp.Pdf.IO;
using SharpDocument = PdfSharp.Pdf.PdfDocument;

namespace PDFEditor.Tests;

public sealed class EngineTests
{
    /// <summary>PDFsharp으로 페이지마다 크기가 다른 PDF를 만든다. 각 페이지 왼쪽 위에 검은 사각형이 있다.</summary>
    private static byte[] MakePdf(Action<SharpDocument>? configure = null, params (double Width, double Height)[] sizes)
    {
        using var document = new SharpDocument();
        foreach (var (width, height) in sizes)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(width);
            page.Height = XUnit.FromPoint(height);
            using var graphics = XGraphics.FromPdfPage(page);
            graphics.DrawRectangle(XBrushes.Black, 0, 0, 50, 50);
        }
        configure?.Invoke(document);
        using var stream = new MemoryStream();
        document.Save(stream, false);
        return stream.ToArray();
    }

    private static byte[] MakeProtectedPdf(bool useAes256) => MakePdf(document =>
    {
        document.SecuritySettings.UserPassword = "open";
        document.SecuritySettings.OwnerPassword = "owner";
        document.SecuritySettings.PermitModifyDocument = false;
        document.SecuritySettings.PermitAssembleDocument = false;
        document.SecuritySettings.PermitAnnotations = false;
        if (useAes256) document.SecurityHandler.SetEncryptionToV5();
        else document.SecurityHandler.SetEncryptionToV4UsingAES();
    }, (200, 300));

    private static uint PixelAt(BitmapSource image, int x, int y)
    {
        var pixel = new uint[1];
        image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel[0] & 0xFFFFFF;
    }

    [Fact]
    public void 페이지_크기와_수를_읽는다()
    {
        using var document = PdfDocument.Open(MakePdf(null, (200, 300), (595, 842)));
        Assert.Equal([new Size(200, 300), new Size(595, 842)], document.PageSizes);
        Assert.False(document.IsEncrypted);
        Assert.False(document.IsEditingRestricted);
    }

    [Fact]
    public void 회전한_페이지는_보이는_방향의_크기를_쓴다()
    {
        using var document = PdfDocument.Open(MakePdf(pdf => pdf.Pages[0].Rotate = 90, (200, 300)));
        Assert.Equal(new Size(300, 200), document.PageSizes[0]);
    }

    [Fact]
    public void 페이지_일부만_그려도_전체를_그린_결과와_같다()
    {
        using var document = PdfDocument.Open(MakePdf(null, (200, 300)));
        var full = document.Render(0, 400, 600, new Int32Rect(0, 0, 400, 600));
        var part = document.Render(0, 400, 600, new Int32Rect(80, 80, 60, 60));
        Assert.NotNull(full);
        Assert.NotNull(part);
        Assert.Equal(0u, PixelAt(full, 50, 50));
        Assert.Equal(0xFFFFFFu, PixelAt(full, 200, 200));
        Assert.Equal(PixelAt(full, 90, 90), PixelAt(part, 10, 10));
        Assert.Equal(PixelAt(full, 110, 110), PixelAt(part, 30, 30));
        Assert.NotEqual(PixelAt(part, 10, 10), PixelAt(part, 30, 30));
    }

    [Fact]
    public void 새_문서를_저장하면_A4_한_장으로_다시_열린다()
    {
        using var blank = PdfDocument.CreateBlank();
        byte[] saved = blank.ToBytes();
        using var reopened = PdfDocument.Open(saved);
        Assert.Equal([PdfDocument.BlankPageSize], reopened.PageSizes);
        // 뒤 단계에서 암호와 목차를 다룰 PDFsharp도 PDFium이 만든 파일을 읽을 수 있어야 한다.
        using var sharp = PdfReader.Open(new MemoryStream(saved), PdfDocumentOpenMode.Modify);
        Assert.Equal(1, sharp.PageCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 암호가_없거나_틀리면_열지_않는다(bool useAes256)
    {
        byte[] data = MakeProtectedPdf(useAes256);
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(data));
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(data, "wrong"));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 암호_문서를_저장하면_두_암호와_제한이_유지된다(bool useAes256)
    {
        using var original = PdfDocument.Open(MakeProtectedPdf(useAes256), "open");
        Assert.True(original.IsEncrypted);
        Assert.True(original.IsEditingRestricted);

        byte[] saved = original.ToBytes();
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(saved));
        using var byUser = PdfDocument.Open(saved, "open");
        Assert.True(byUser.IsEditingRestricted);
        Assert.Equal(original.Permissions, byUser.Permissions);
        using var byOwner = PdfDocument.Open(saved, "owner");
        Assert.False(byOwner.IsEditingRestricted);
        var image = byUser.Render(0, 200, 300, new Int32Rect(0, 0, 200, 300));
        Assert.NotNull(image);
        Assert.Equal(0u, PixelAt(image, 25, 25));
    }

    [Fact]
    public void PDFium이_저장한_문서에_PDFsharp으로_암호를_걸_수_있다()
    {
        using var blank = PdfDocument.CreateBlank();
        using var sharp = PdfReader.Open(new MemoryStream(blank.ToBytes()), PdfDocumentOpenMode.Modify);
        sharp.SecuritySettings.UserPassword = "new";
        sharp.SecuritySettings.OwnerPassword = "new";
        sharp.SecurityHandler.SetEncryptionToV5();
        using var stream = new MemoryStream();
        sharp.Save(stream, false);
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(stream.ToArray()));
        using var reopened = PdfDocument.Open(stream.ToArray(), "new");
        Assert.Equal(1, reopened.PageCount);
    }

    [Fact]
    public void PDF가_아니면_열지_않는다()
    {
        Assert.Throws<InvalidDataException>(() => PdfDocument.Open(Encoding.UTF8.GetBytes("PDF가 아닌 파일")));
        Assert.Throws<InvalidDataException>(() => PdfDocument.Open([]));
    }

    [Fact]
    public async Task 그리는_중에_닫아도_안전하다()
    {
        byte[] data = MakePdf(null, (595, 842), (595, 842), (595, 842));
        for (int round = 0; round < 20; round++)
        {
            var document = PdfDocument.Open(data);
            var renders = Enumerable.Range(0, 3)
                .Select(page => document.RenderAsync(page, 595, 842, new Int32Rect(0, 0, 595, 842), CancellationToken.None))
                .ToArray();
            document.Dispose();
            await Task.WhenAll(renders);
        }
    }

    [Fact]
    public async Task 저장은_원본을_통째로_바꾸고_임시_파일을_남기지_않는다()
    {
        string folder = Directory.CreateTempSubdirectory("한글 폴더 ").FullName;
        try
        {
            string path = Path.Combine(folder, "문서 1.pdf");
            await FileStore.WriteAtomicAsync(path, [1, 2, 3]);
            await FileStore.WriteAtomicAsync(path, [4]);
            Assert.Equal([4], await File.ReadAllBytesAsync(path));
            Assert.Single(Directory.GetFiles(folder));

            // 읽기 전용 파일은 바꿀 수 없고, 원본과 폴더가 그대로여야 한다.
            File.SetAttributes(path, FileAttributes.ReadOnly);
            await Assert.ThrowsAnyAsync<Exception>(() => FileStore.WriteAtomicAsync(path, [5]));
            Assert.Equal([4], await File.ReadAllBytesAsync(path));
            Assert.Single(Directory.GetFiles(folder));
            File.SetAttributes(path, FileAttributes.Normal);

            Assert.True(FileStore.IsSameFile(path, path.ToUpperInvariant()));
            Assert.False(FileStore.IsSameFile(path, Path.Combine(folder, "없음.pdf")));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void 최근_파일은_중복_없이_열_개까지_남는다()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            string path = Path.Combine(folder, "settings.json");
            var settings = AppSettings.Load(path);
            for (int number = 0; number < 12; number++) settings.AddRecentFile($@"C:\{number}.pdf");
            settings.AddRecentFile(@"c:\5.PDF");
            var reloaded = AppSettings.Load(path);
            Assert.Equal(10, reloaded.RecentFiles.Count);
            Assert.Equal(@"c:\5.PDF", reloaded.RecentFiles[0]);
            Assert.Equal(@"C:\11.pdf", reloaded.RecentFiles[1]);

            File.WriteAllText(path, "{ 손상");
            Assert.Empty(AppSettings.Load(path).RecentFiles);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
