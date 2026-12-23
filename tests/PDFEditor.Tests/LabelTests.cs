using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor.Tests;

/// <summary>워터마크와 페이지 번호.</summary>
public sealed class LabelTests
{
    /// <summary>똑바른 쪽, 90° 돌아간 쪽, 잘라 낸 쪽.</summary>
    private static byte[] MakePdf() => TextTests.Build(
        "<< /Type /Catalog /Pages 2 0 R >>",
        "<< /Type /Pages /Kids [3 0 R 4 0 R 5 0 R] /Count 3 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 400] >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 200 400] /Rotate 90 >>",
        "<< /Type /Page /Parent 2 0 R /MediaBox [0 0 400 500] /CropBox [100 50 300 450] /Rotate 270 >>");

    private static DocumentViewModel MakeModel(byte[] data)
    {
        var model = new DocumentViewModel();
        model.Load(PdfDocument.Open(data), @"C:\번호.pdf");
        return model;
    }

    /// <summary>보이는 방향으로 그린 페이지에서 흰색이 아닌 영역과 가장 어두운 밝기.</summary>
    private static (Int32Rect Box, int Darkest) Ink(PdfDocument document, int index, int width, int height)
    {
        var image = document.Render(index, width, height, new Int32Rect(0, 0, width, height));
        Assert.NotNull(image);
        Assert.Equal(PixelFormats.Bgr32, image.Format);
        var pixels = new byte[width * height * 4];
        image.CopyPixels(pixels, width * 4, 0);
        int left = width, top = height, right = -1, bottom = -1, darkest = 255;
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                int value = pixels[(y * width + x) * 4];
                if (value > 250) continue;
                (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                darkest = Math.Min(darkest, value);
            }
        }
        Assert.True(right >= 0, $"{index}쪽에 그려진 것이 없습니다.");
        return (new Int32Rect(left, top, right - left + 1, bottom - top + 1), darkest);
    }

    private static readonly (int Width, int Height)[] Shown = [(200, 400), (400, 200), (400, 200)];

    [Fact]
    public async Task 워터마크를_돌아간_쪽에서도_똑바로_가운데에_넣는다()
    {
        using var model = MakeModel(MakePdf());
        await model.AddLabelsAsync(model.Pages, new PageLabel("DRAFT", null, 40, 0.3));
        byte[] saved = PdfDocument.Assemble(Source(model), [.. model.Pages.Select(page => page.Content)]);
        using var opened = PdfDocument.Open(saved);
        for (int index = 0; index < 3; index++)
        {
            var (box, darkest) = Ink(opened, index, Shown[index].Width, Shown[index].Height);
            Assert.Equal(Shown[index].Width / 2.0, box.X + box.Width / 2.0, 4.0);
            Assert.Equal(Shown[index].Height / 2.0, box.Y + box.Height / 2.0, 6.0);
            Assert.True(box.Width > box.Height * 2, $"{index}쪽 글자가 누워 있습니다.");
            // 검은 글자를 30%로 그리면 255 * 0.7이다.
            Assert.InRange(darkest, 174, 184);

            var label = Assert.IsType<TextAnnotation>(Assert.Single(opened.ReadFacts(index).Annotations));
            Assert.Equal(("DRAFT", 40.0, 0.3), (label.Content, label.FontSize, Math.Round(label.LabelOpacity ?? 0, 4)));
            Assert.Equal(new[] { 0, 1, 3 }[index], label.Turns);
        }
        // 맥용이 읽는 값이다.
        string text = Encoding.Latin1.GetString(saved);
        foreach (string value in new[] { "/PDFEditorLabelSize 40", "/PDFEditorLabelOpacity 0.3", "/PDFEditorLabelAngle 90", "/PDFEditorLabelAngle 270", "/Stamp" })
        {
            Assert.Contains(value, text, StringComparison.Ordinal);
        }
        model.Undo();
        Assert.False(model.IsEdited);
        Assert.False(model.CanUndo);
    }

    [Fact]
    public async Task 고른_페이지의_아래쪽에_번호를_차례로_넣는다()
    {
        using var model = MakeModel(MakePdf());
        await model.AddLabelsAsync([model.Pages[1], model.Pages[2]], new PageLabel("", 9, 12, 1));
        using var opened = PdfDocument.Open(PdfDocument.Assemble(Source(model), [.. model.Pages.Select(page => page.Content)]));
        Assert.Empty(opened.ReadFacts(0).Annotations);
        for (int index = 1; index < 3; index++)
        {
            Assert.Equal($"{index + 8}", Assert.Single(opened.ReadFacts(index).Annotations).Text);
            var (box, darkest) = Ink(opened, index, 400, 200);
            Assert.Equal(200.0, box.X + box.Width / 2.0, 3.0);
            // 글자 상자가 아래에서 24pt 위에 놓인다.
            Assert.InRange(200 - (box.Y + box.Height), 26, 36);
            Assert.True(darkest < 80);
        }
    }

    [Fact]
    public async Task 저장한_워터마크를_고치고_옮긴다()
    {
        using var first = MakeModel(MakePdf());
        await first.AddLabelsAsync(first.Pages, new PageLabel("초안", null, 48, 0.3));
        using var model = MakeModel(PdfDocument.Assemble(Source(first), [.. first.Pages.Select(page => page.Content)]));
        var page = model.Pages[1];
        var label = Assert.IsType<TextAnnotation>(Assert.Single(await page.Content.ReadAnnotationsAsync()));
        var changed = AnnotationFactory.Restyle(label, "대외비 문서", Colors.Red, 30);
        Assert.Equal(label.LabelOpacity, changed.LabelOpacity);
        Assert.Equal((label.Box.Left + label.Box.Right) / 2, (changed.Box.Left + changed.Box.Right) / 2, 3);
        Assert.Equal((label.Box.Bottom + label.Box.Top) / 2, (changed.Box.Bottom + changed.Box.Top) / 2, 3);
        var result = await model.ChangeAnnotationAsync(page, label, page, changed);
        await model.ChangeAnnotationAsync(page, result, page, result.MoveBy(new Vector(-20, 0)));

        using var opened = PdfDocument.Open(PdfDocument.Assemble(Source(model), [.. model.Pages.Select(item => item.Content)]));
        var saved = Assert.IsType<TextAnnotation>(Assert.Single(opened.ReadFacts(1).Annotations));
        Assert.Equal(("대외비 문서", 30.0, Colors.Red), (saved.Content, saved.FontSize, saved.Color));
        Assert.Equal(0.3, saved.LabelOpacity ?? 0, 3);
        Assert.Equal(changed.Box.Left - 20, saved.Box.Left, 2);
        Assert.Equal("초안", Assert.Single(opened.ReadFacts(0).Annotations).Text);
    }

    [Fact]
    public async Task 암호를_함께_걸어도_다시_고칠_수_있다()
    {
        using var model = MakeModel(MakePdf());
        await model.AddLabelsAsync(model.Pages, new PageLabel("비밀", null, 40, 0.3));
        byte[] saved = PdfDocument.Assemble(Source(model), [.. model.Pages.Select(page => page.Content)], null, new PasswordChange("x"));
        using var opened = PdfDocument.Open(saved, "x");
        var label = Assert.IsType<TextAnnotation>(Assert.Single(opened.ReadFacts(1).Annotations));
        Assert.Equal(("비밀", 40.0, 1), (label.Content, label.FontSize, label.Turns));
    }

    private static PdfDocument Source(DocumentViewModel model) => model.Document ?? throw new InvalidOperationException();
}
