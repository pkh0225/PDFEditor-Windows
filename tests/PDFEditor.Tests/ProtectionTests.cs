using System.IO;
using System.Text;
using System.Windows.Media;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PdfSharp.Pdf.IO;

namespace PDFEditor.Tests;

/// <summary>암호 설정, 변경, 해제.</summary>
public sealed class ProtectionTests
{
    private static byte[] Protect(byte[] data, bool isRestricted)
    {
        using var document = PdfReader.Open(new MemoryStream(data), PdfDocumentOpenMode.Modify);
        document.SecuritySettings.UserPassword = "open";
        document.SecuritySettings.OwnerPassword = "owner";
        if (isRestricted)
        {
            document.SecuritySettings.PermitModifyDocument = false;
            document.SecuritySettings.PermitAssembleDocument = false;
            document.SecuritySettings.PermitAnnotations = false;
            document.SecuritySettings.PermitExtractContent = false;
        }
        using var stream = new MemoryStream();
        document.Save(stream, false);
        return stream.ToArray();
    }

    private static DocumentViewModel MakeModel(byte[] data, string? password = null)
    {
        var model = new DocumentViewModel();
        model.Load(PdfDocument.Open(data, password), @"C:\암호.pdf");
        return model;
    }

    private static async Task<byte[]> SaveAsync(DocumentViewModel model)
    {
        string path = Path.GetTempFileName();
        try
        {
            await model.SaveAsync(path);
            return await File.ReadAllBytesAsync(path);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static void AssertOpensOnlyWith(byte[] data, string password, params string[] others)
    {
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(data));
        foreach (string other in others) Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(data, other));
        using var opened = PdfDocument.Open(data, password);
        Assert.False(opened.IsOwnerRequired);
        using var sharp = PdfReader.Open(new MemoryStream(data), password, PdfDocumentOpenMode.Modify);
        Assert.Equal(opened.PageCount, sharp.PageCount);
    }

    [Fact]
    public async Task 암호를_걸고_바꾸고_푼다()
    {
        using var model = MakeModel(FormTests.MakePdf());
        Assert.False(model.IsProtected);
        model.SetPassword(new PasswordChange("first"));
        Assert.True(model.IsEdited);
        Assert.True(model.IsProtected);
        // 저장하기 전에 풀면 바꾼 것이 없다.
        model.SetPassword(new PasswordChange(null));
        Assert.False(model.IsEdited);

        model.SetPassword(new PasswordChange("first"));
        model.Rotate([model.Pages[1]], false);
        var document = model.Document;
        Assert.NotNull(document);
        document.ReadForm();
        model.SetField(model.Pages[0], Assert.Single(document.ReadForm().Named("memo")), new FieldValue("비밀 메모"));
        byte[] saved = await SaveAsync(model);
        Assert.False(model.IsEdited);
        AssertOpensOnlyWith(saved, "first", "FIRST");
        Assert.DoesNotContain("Seoul", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        using (var opened = PdfDocument.Open(saved, "first"))
        {
            Assert.Equal("비밀 메모", opened.ReadForm().Named("memo").Single().Original.Text);
            Assert.Equal(["Seoul", "Busan", "Jeju"], opened.ReadForm().Named("city").Single().Options);
        }

        // 다른 편집을 하고 다시 저장해도 암호가 남는다.
        model.Undo();
        Assert.True(model.IsEdited);
        AssertOpensOnlyWith(await SaveAsync(model), "first");
        model.SetPassword(new PasswordChange("second"));
        AssertOpensOnlyWith(await SaveAsync(model), "second", "first");
        model.SetPassword(new PasswordChange(null));
        Assert.True(model.IsEdited);
        using var plain = PdfDocument.Open(await SaveAsync(model));
        Assert.False(plain.IsEncrypted);
    }

    [Fact]
    public async Task 암호로_연_문서의_암호를_바꾸거나_푼다()
    {
        byte[] data = Protect(FormTests.MakePdf(), false);
        foreach (string opening in new[] { "open", "owner" })
        {
            using var model = MakeModel(data, opening);
            Assert.True(model.IsProtected);
            Assert.False(model.IsOwnerRequired);
            model.SetPassword(new PasswordChange("new one"));
            AssertOpensOnlyWith(await SaveAsync(model), "new one", "open", "owner");
            model.SetPassword(new PasswordChange(null));
            using var plain = PdfDocument.Open(await SaveAsync(model));
            Assert.False(plain.IsEncrypted);
            Assert.Equal("Kim", plain.ReadForm().Named("name").First().Original.Text);
        }
    }

    [Fact]
    public async Task 제한된_문서는_소유자_암호를_확인해야_바꾼다()
    {
        using var model = MakeModel(Protect(FormTests.MakePdf(), true), "open");
        Assert.True(model.IsOwnerRequired);
        Assert.Throws<EditException>(() => model.SetPassword(new PasswordChange(null)));
        Assert.Throws<EditException>(() => model.Rotate([model.Pages[0]], false));
        Assert.Contains("편집 제한됨", model.Title, StringComparison.Ordinal);
        Assert.False(await model.UnlockAsync("wrong"));
        Assert.False(await model.UnlockAsync("open"));
        Assert.True(model.IsOwnerRequired);

        Assert.True(await model.UnlockAsync("owner"));
        Assert.False(model.IsOwnerRequired);
        Assert.DoesNotContain("편집 제한됨", model.Title, StringComparison.Ordinal);
        Assert.False(model.IsEdited);
        // 확인만 하고 편집해 저장하면 원래 암호와 제한이 남는다.
        model.Rotate([model.Pages[0]], false);
        byte[] saved = await SaveAsync(model);
        using (var limited = PdfDocument.Open(saved, "open"))
        {
            Assert.True(limited.IsOwnerRequired);
        }
        model.SetPassword(new PasswordChange(null));
        using var plain = PdfDocument.Open(await SaveAsync(model));
        Assert.False(plain.IsEncrypted);
        Assert.False(plain.IsOwnerRequired);
    }

    [Theory]
    [InlineData("a", true)]
    [InlineData("12345678901234567890123456789012", true)]
    [InlineData("123456789012345678901234567890123", false)]
    [InlineData("", false)]
    [InlineData("한글", false)]
    [InlineData("tab\t", false)]
    [InlineData(" ~", true)]
    public void 쓸_수_있는_암호를_가린다(string password, bool isAllowed) => Assert.Equal(isAllowed, PasswordChange.IsAllowed(password));

    [Fact]
    public void 암호는_글로_바꿔도_드러나지_않는다() => Assert.DoesNotContain("secret", $"{new PasswordChange("secret")}", StringComparison.Ordinal);

    [Fact]
    public void 암호를_건_문서의_그림이_원본과_같다()
    {
        using var original = PdfDocument.Open(FormTests.MakePdf());
        using var locked = PdfDocument.Open(PdfDocument.Assemble(original, original.Pages, null, new PasswordChange("x")), "x");
        Assert.Equal(Pixels(original), Pixels(locked));

        static byte[] Pixels(PdfDocument document)
        {
            var image = document.Render(0, 300, 300, new System.Windows.Int32Rect(0, 0, 300, 300));
            Assert.NotNull(image);
            Assert.Equal(PixelFormats.Bgr32, image.Format);
            var pixels = new byte[300 * 300 * 4];
            image.CopyPixels(pixels, 1200, 0);
            return pixels;
        }
    }
}
