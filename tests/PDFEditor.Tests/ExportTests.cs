using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PdfSharp.Pdf.IO;

namespace PDFEditor.Tests;

/// <summary>고른 페이지 내보내기, 자동 분할, 용량 줄이기.</summary>
public sealed class ExportTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("내보내기 시험 ").FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    /// <summary>사진처럼 압축이 잘 안 되는 이미지.</summary>
    private static byte[] MakePhoto(int width, int height, bool isJpeg, bool isGray = false)
    {
        var random = new Random(7);
        int unit = isGray ? 1 : 3;
        var pixels = new byte[width * height * unit];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int start = (y * width + x) * unit;
                if (isGray)
                {
                    pixels[start] = (byte)Math.Clamp(200 + random.Next(-12, 12), 0, 255);
                    continue;
                }
                // 왼쪽은 빨강, 오른쪽은 파랑에 가깝다. 색 순서가 뒤바뀌면 바로 드러난다.
                pixels[start] = (byte)Math.Clamp((x < width / 2 ? 30 : 220) + random.Next(-12, 12), 0, 255);
                pixels[start + 1] = (byte)(60 + random.Next(-12, 12));
                pixels[start + 2] = (byte)Math.Clamp((x < width / 2 ? 220 : 30) + random.Next(-12, 12), 0, 255);
            }
        }
        var image = BitmapSource.Create(width, height, 96, 96, isGray ? PixelFormats.Gray8 : PixelFormats.Bgr24, null, pixels, width * unit);
        BitmapEncoder encoder = isJpeg ? new JpegBitmapEncoder { QualityLevel = 98 } : new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static DocumentViewModel MakeModel(byte[] data, string? password = null, string name = "보고서 v1.2.pdf")
    {
        var model = new DocumentViewModel();
        model.Load(PdfDocument.Open(data, password), Path.Combine(@"C:\", name));
        return model;
    }

    /// <summary>글자와 양식이 있는 두 쪽 뒤에 이미지 쪽을 붙인 문서.</summary>
    private static byte[] MakeMixed(params byte[][] images)
    {
        using var form = PdfDocument.Open(FormTests.MakePdf());
        PdfDocument[] pictures = [.. images.Select(image => PdfDocument.FromImage(image, 595))];
        byte[] data = PdfDocument.Assemble(form, [.. form.Pages, .. pictures.Select(picture => picture.Pages[0])]);
        foreach (var picture in pictures) picture.Dispose();
        return data;
    }

    private static byte[] Protect(byte[] data, string user, string owner)
    {
        using var document = PdfReader.Open(new MemoryStream(data), PdfDocumentOpenMode.Modify);
        document.SecuritySettings.UserPassword = user;
        document.SecuritySettings.OwnerPassword = owner;
        document.SecuritySettings.PermitModifyDocument = false;
        using var stream = new MemoryStream();
        document.Save(stream, false);
        return stream.ToArray();
    }

    private static (byte R, byte G, byte B) ColorAt(PdfDocument document, int page, double x, double y)
    {
        var image = document.Pages[page].Render(400, 400);
        Assert.NotNull(image);
        var pixel = new byte[4];
        image.CopyPixels(new System.Windows.Int32Rect((int)(400 * x), (int)(400 * y), 1, 1), pixel, 4, 0);
        return (pixel[2], pixel[1], pixel[0]);
    }

    [Fact]
    public async Task 고른_페이지만_편집한_순서대로_내보낸다()
    {
        byte[] data = MakeMixed(MakePhoto(900, 900, false));
        using var model = MakeModel(data);
        model.Rotate([model.Pages[1]], false);
        model.MoveTo([model.Pages[1]], 0);
        string path = Path.Combine(_folder, "발췌.pdf");
        await model.ExportPdfAsync([model.Pages[1], model.Pages[0]], path);
        Assert.False(model.IsBusy);
        Assert.True(model.IsEdited);
        using var saved = PdfDocument.Open(await File.ReadAllBytesAsync(path));
        Assert.Equal(model.Pages.Take(2).Select(page => page.Content.Size), saved.PageSizes);
        Assert.False(saved.IsEncrypted);
        // 고르지 않은 사진 페이지의 내용이 파일에 남지 않는다.
        Assert.True(new FileInfo(path).Length < data.Length / 4);
    }

    [Theory]
    [InlineData("open", "owner")]
    [InlineData("", "owner")]
    public async Task 내보내고_줄인_파일도_원래_암호와_제한을_지킨다(string user, string owner)
    {
        byte[] data = Protect(MakeMixed(MakePhoto(1600, 1600, true)), user, owner);
        using var model = MakeModel(data, user);
        string extracted = Path.Combine(_folder, "발췌.pdf");
        string reduced = Path.Combine(_folder, "축소.pdf");
        await model.ExportPdfAsync([model.Pages[0]], extracted);
        var size = await model.SaveCompressedAsync(reduced, CompressionStrength.High);
        Assert.True(size.After < size.Before / 2);
        foreach (var (path, count) in new[] { (extracted, 1), (reduced, 3) })
        {
            byte[] saved = await File.ReadAllBytesAsync(path);
            if (user.Length > 0) Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(saved));
            using var limited = PdfDocument.Open(saved, user);
            Assert.Equal(count, limited.PageCount);
            Assert.Equal(model.Document?.Permissions, limited.Permissions);
            Assert.True(limited.IsOwnerRequired);
            using var full = PdfDocument.Open(saved, owner);
            Assert.False(full.IsOwnerRequired);
        }
        using var picture = PdfDocument.Open(await File.ReadAllBytesAsync(reduced), user);
        Assert.True(ColorAt(picture, 2, 0.25, 0.5).R > 180);
    }

    [Fact]
    public async Task 정한_수마다_나누고_새_암호를_건다()
    {
        using var model = MakeModel(MakeMixed(MakePhoto(300, 300, true), MakePhoto(200, 200, true), MakePhoto(100, 100, true)));
        model.SetPassword(new PasswordChange("split"));
        List<int> steps = [];
        await model.SplitAsync(2, _folder, steps.Add, default);
        Assert.Equal([1, 2, 3], steps);
        Assert.Equal(["보고서 v1.2_1-2.pdf", "보고서 v1.2_3-4.pdf", "보고서 v1.2_5-5.pdf"], Directory.GetFiles(_folder).Select(Path.GetFileName).Order());
        foreach (var (name, count) in new[] { ("보고서 v1.2_1-2.pdf", 2), ("보고서 v1.2_5-5.pdf", 1) })
        {
            byte[] saved = await File.ReadAllBytesAsync(Path.Combine(_folder, name));
            Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(saved));
            using var opened = PdfDocument.Open(saved, "split");
            Assert.Equal(count, opened.PageCount);
        }

        // 취소하면 이미 저장한 파일만 남고, 다시 편집할 수 있다.
        string other = Directory.CreateDirectory(Path.Combine(_folder, "취소")).FullName;
        using var cancellation = new CancellationTokenSource();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => model.SplitAsync(1, other, _ => cancellation.Cancel(), cancellation.Token));
        Assert.Single(Directory.GetFiles(other));
        Assert.False(model.IsBusy);
    }

    [Fact]
    public async Task 보이는_방향_그대로_이미지로_저장하고_실패한_페이지를_알린다()
    {
        using var model = MakeModel(MakeMixed(MakePhoto(400, 200, true)));
        model.Rotate([model.Pages[2]], false);
        string good = Path.Combine(_folder, "사진.jpg");
        List<double> progress = [];
        var (saved, failed) = await model.ExportImagesAsync(
            [(model.Pages[2], good), (model.Pages[0], Path.Combine(_folder, "없는 폴더", "a.jpg"))], new Recorder(progress), default);
        Assert.Equal(1, saved);
        Assert.Equal([1], failed);
        Assert.Equal([0.5, 1], progress);
        var (_, image) = PdfDocument.Decode(await File.ReadAllBytesAsync(good));
        Assert.Equal((model.Pages[2].Content.Size.Width * 2, model.Pages[2].Content.Size.Height * 2), (image.PixelWidth, image.PixelHeight));
        // 오른쪽으로 돌렸으므로 왼쪽의 빨강이 위로 간다.
        var pixel = new byte[4];
        new FormatConvertedBitmap(image, PixelFormats.Bgr32, null, 0)
            .CopyPixels(new System.Windows.Int32Rect(image.PixelWidth / 2, image.PixelHeight / 4, 1, 1), pixel, 4, 0);
        Assert.True(pixel[2] > 180 && pixel[0] < 80);
    }

    private sealed class Recorder(List<double> values) : IProgress<double>
    {
        public void Report(double value) => values.Add(value);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(false, true)]
    public async Task 이미지만_줄이고_글자와_색은_남긴다(bool isJpeg, bool isGray)
    {
        byte[] data = MakeMixed(MakePhoto(2000, 2000, isJpeg, isGray));
        using var model = MakeModel(data);
        string path = Path.Combine(_folder, "축소.pdf");
        int previous = int.MaxValue;
        foreach (var strength in Enum.GetValues<CompressionStrength>())
        {
            var size = await model.SaveCompressedAsync(path, strength);
            Assert.True(size.After < size.Before);
            Assert.True(size.After < previous);
            previous = size.After;
        }
        Assert.False(model.IsEdited);
        using var before = PdfDocument.Open(data);
        using var after = PdfDocument.Open(await File.ReadAllBytesAsync(path));
        Assert.Equal(before.PageSizes, after.PageSizes);
        Assert.Equal(before.ReadText(0).Text, after.ReadText(0).Text);
        Assert.Equal(before.ReadForm().Named("city").Single().Options, after.ReadForm().Named("city").Single().Options);
        foreach (double x in new[] { 0.25, 0.75 })
        {
            var (r, g, b) = ColorAt(before, 2, x, 0.5);
            var (r2, g2, b2) = ColorAt(after, 2, x, 0.5);
            Assert.InRange(Math.Abs(r - r2), 0, 25);
            Assert.InRange(Math.Abs(g - g2), 0, 25);
            Assert.InRange(Math.Abs(b - b2), 0, 25);
        }
        using var sharp = PdfReader.Open(path, PdfDocumentOpenMode.Import);
        Assert.Equal(3, sharp.PageCount);
    }

    [Fact]
    public async Task 줄일_이미지가_없으면_그대로_저장하고_취소하면_만들지_않는다()
    {
        using var model = MakeModel(FormTests.MakePdf());
        string path = Path.Combine(_folder, "축소.pdf");
        var size = await model.SaveAsync(path, CompressionStrength.High);
        Assert.Equal(size.Before, size.After);
        Assert.Equal(path, model.FilePath);

        using var photo = MakeModel(MakeMixed(MakePhoto(1500, 1500, true)));
        string cancelled = Path.Combine(_folder, "취소.pdf");
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => photo.SaveCompressedAsync(cancelled, CompressionStrength.Low, null, new CancellationToken(true)));
        Assert.False(File.Exists(cancelled));
        Assert.False(photo.IsBusy);
    }

    [Fact]
    public void 같은_이름이_있으면_번호를_붙인다()
    {
        string folder = Path.Combine(_folder, "문서 v1.2_분할");
        Assert.Equal(folder, DocumentView.FreePath(folder, ""));
        Directory.CreateDirectory(folder);
        Assert.Equal(folder + "_2", DocumentView.FreePath(folder, ""));
        string image = Path.Combine(_folder, "문서_1.jpg");
        File.WriteAllText(image, "");
        Assert.Equal(Path.Combine(_folder, "문서_1_2.jpg"), DocumentView.FreePath(image, ".jpg"));
    }
}
