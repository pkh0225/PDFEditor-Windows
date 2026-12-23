using System.IO;
using System.Text;
using System.Windows;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PdfSharp.Pdf.IO;
using SharpDocument = PdfSharp.Pdf.PdfDocument;

namespace PDFEditor.Tests;

/// <summary>목차 읽기, 편집, 저장.</summary>
public sealed class OutlineTests
{
    /// <summary>
    /// 너비가 200, 210, 220인 세 페이지와 목차: 첫째(빨강, 1쪽) > 하위(2쪽 위치 지정), 누리집(웹 주소), 셋째(접힘, 3쪽) > 숨은 항목(3쪽).
    /// </summary>
    private static byte[] MakePdf() => TextTests.Build(
        "<</Type/Catalog/Pages 2 0 R/Outlines 6 0 R/PageMode/UseOutlines>>",
        "<</Type/Pages/Kids[3 0 R 4 0 R 5 0 R]/Count 3>>",
        "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 300]>>",
        "<</Type/Page/Parent 2 0 R/MediaBox[0 0 210 300]>>",
        "<</Type/Page/Parent 2 0 R/MediaBox[0 0 220 300]>>",
        "<</Type/Outlines/First 7 0 R/Last 10 0 R/Count 4>>",
        "<</Title(First \\(1\\))/Parent 6 0 R/Next 9 0 R/First 8 0 R/Last 8 0 R/Count 1/C[1 0 0]/F 2/Dest[3 0 R/Fit]>>",
        "<</Title<FEFFD558C704>/Parent 7 0 R/A<</S/GoTo/D[4 0 R/XYZ 20 150 null]>>>>",
        "<</Title(Site)/Parent 6 0 R/Prev 7 0 R/Next 10 0 R/A<</S/URI/URI(https://example.com/a)>>>>",
        "<</Title(Third)/Parent 6 0 R/Prev 9 0 R/First 11 0 R/Last 11 0 R/Count -1/Dest[5 0 R/Fit]>>",
        "<</Title(Hidden)/Parent 10 0 R/Dest[5 0 R/Fit]>>");

    private static DocumentViewModel MakeModel(byte[]? data = null, string? password = null)
    {
        var model = new DocumentViewModel();
        model.Load(PdfDocument.Open(data ?? MakePdf(), password), @"C:\목차.pdf");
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

    private static string[] Describe(PdfDocument document) =>
        [.. document.Outline.Select(entry => $"{new string('>', entry.Depth)}{entry.Title}:{(entry.Page is { } page ? $"{document.PageSizes[page].Width}" : entry.Uri)}")];

    private static string[] Describe(DocumentViewModel model) => [.. model.Outline.Select(item => new string('>', item.Depth) + item.Title)];

    [Fact]
    public void 목차를_읽는다()
    {
        using var document = PdfDocument.Open(MakePdf());
        Assert.Equal(["First (1):200", ">하위:210", "Site:https://example.com/a", "Third:220", ">Hidden:220"], Describe(document));
        Assert.Equal([true, false, false, false, false], document.Outline.Select(entry => entry.IsOpen));
        Assert.Equal(new Point(20, 150), document.Outline[1].Position);
        Assert.True(document.Outline[2].HasAction);
    }

    [Fact]
    public void 반복해서_이어진_손상된_목차도_끝난다()
    {
        using var document = PdfDocument.Open(TextTests.Build(
            "<</Type/Catalog/Pages 2 0 R/Outlines 4 0 R>>", "<</Type/Pages/Kids[3 0 R]/Count 1>>", "<</Type/Page/Parent 2 0 R/MediaBox[0 0 200 300]>>",
            "<</First 5 0 R/Last 5 0 R>>", "<</Title(A)/First 5 0 R/Next 6 0 R>>", "<</Title(B)/Next 5 0 R>>"));
        Assert.InRange(document.Outline.Count, 1, 3);
    }

    [Fact]
    public async Task 고치지_않은_목차는_그대로_저장된다()
    {
        using var model = MakeModel();
        model.Rotate([model.Pages[0]], false);
        byte[] saved = await SaveAsync(model);
        Assert.NotNull(model.Document);
        Assert.Equal(PdfDocument.Assemble(model.Document, [.. model.Pages.Select(page => page.Content)]).Length, saved.Length);
        using var reopened = PdfDocument.Open(saved);
        Assert.Equal(["First (1):300", ">하위:210", "Site:https://example.com/a", "Third:220", ">Hidden:220"], Describe(reopened));
    }

    [Fact]
    public async Task 추가하고_고치고_지워_저장하고_되돌린다()
    {
        using var model = MakeModel();
        var original = model.Outline;
        int id = model.AddOutline("새 항목 (둘째)", model.Pages[1], model.Outline[0]);
        Assert.Equal(["First (1)", ">하위", "새 항목 (둘째)", "Site", "Third", ">Hidden"], Describe(model));
        model.AddOutline("끝", model.Pages[0], null);
        model.RenameOutline(model.Outline[0], "처음");
        model.RetargetOutline(model.Outline.Single(item => item.Title == "Site"), model.Pages[2]);
        model.DeleteOutline(model.Outline.Single(item => item.Title == "Third"));
        Assert.Equal(["처음", ">하위", "새 항목 (둘째)", "Site", "끝"], Describe(model));
        Assert.True(model.IsEdited);
        // 페이지를 옮겨도 항목은 같은 페이지를 따라간다.
        model.MoveTo([model.Pages[2]], 0);

        byte[] saved = await SaveAsync(model);
        Assert.False(model.IsEdited);
        using (var reopened = PdfDocument.Open(saved))
        {
            Assert.Equal(["처음:200", ">하위:210", "새 항목 (둘째):210", "Site:220", "끝:200"], Describe(reopened));
            Assert.True(reopened.Outline[0].IsOpen);
            Assert.Equal(new Point(20, 150), reopened.Outline[1].Position);
        }
        // 다른 프로그램도 읽을 수 있고, 고치지 않은 색과 굵기는 남는다. 지운 제목은 파일에 남지 않는다.
        using (var sharp = PdfReader.Open(new MemoryStream(saved), PdfDocumentOpenMode.Modify))
        {
            var first = sharp.Internals.Catalog.Elements.GetDictionary("/Outlines")?.Elements.GetDictionary("/First");
            Assert.NotNull(first);
            Assert.Equal("처음", first.Elements.GetString("/Title"));
            Assert.Equal(2, first.Elements.GetInteger("/F"));
            Assert.NotNull(first.Elements.GetArray("/C"));
        }
        Assert.DoesNotContain("Hidden", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);

        while (model.CanUndo) model.Undo();
        Assert.Same(original, model.Outline);
        Assert.True(model.IsEdited);
        model.Redo();
        Assert.Equal(id, model.Outline[2].Id);
    }

    [Fact]
    public async Task 순서와_단계를_바꾼다()
    {
        using var model = MakeModel();
        OutlineItem Item(string title) => model.Outline.Single(item => item.Title == title);
        Assert.False(model.CanMove(Item("First (1)"), OutlineMove.Up));
        Assert.False(model.CanMove(Item("First (1)"), OutlineMove.Indent));
        Assert.False(model.CanMove(Item("First (1)"), OutlineMove.Outdent));
        Assert.False(model.CanMove(Item("하위"), OutlineMove.Down));
        Assert.False(model.CanMove(Item("Third"), OutlineMove.Down));
        model.Move(Item("First (1)"), OutlineMove.Down);
        Assert.Equal(["Site", "First (1)", ">하위", "Third", ">Hidden"], Describe(model));
        model.Move(Item("Third"), OutlineMove.Up);
        Assert.Equal(["Site", "Third", ">Hidden", "First (1)", ">하위"], Describe(model));
        model.Move(Item("First (1)"), OutlineMove.Indent);
        Assert.Equal(["Site", "Third", ">Hidden", ">First (1)", ">>하위"], Describe(model));
        // 꺼내면 상위 항목의 나머지 하위 항목 뒤로 간다.
        model.Move(Item("Hidden"), OutlineMove.Outdent);
        Assert.Equal(["Site", "Third", ">First (1)", ">>하위", "Hidden"], Describe(model));
        using var reopened = PdfDocument.Open(await SaveAsync(model));
        Assert.Equal(["Site:https://example.com/a", "Third:220", ">First (1):200", ">>하위:210", "Hidden:220"], Describe(reopened));
        for (int step = 0; step < 4; step++) model.Undo();
        Assert.Equal(["First (1)", ">하위", "Site", "Third", ">Hidden"], Describe(model));
    }

    [Fact]
    public async Task 모두_지우면_목차가_없어진다()
    {
        using var model = MakeModel();
        while (model.Outline.Count > 0) model.DeleteOutline(model.Outline[0]);
        using var reopened = PdfDocument.Open(await SaveAsync(model));
        Assert.Empty(reopened.Outline);
        Assert.Equal(3, reopened.PageCount);
    }

    [Fact]
    public async Task 용지에_맞춘_페이지와_지운_페이지의_목차를_저장한다()
    {
        using var model = MakeModel();
        await model.ResizeAsync([model.Pages[0]], new Size(500, 600), true);
        model.Delete([model.Pages[2]]);
        Assert.Null(model.TargetOf(model.Outline[3]));
        Assert.Equal(model.Pages[0], model.TargetOf(model.Outline[0]));
        using (var reopened = PdfDocument.Open(await SaveAsync(model)))
        {
            Assert.Equal(["First (1):500", ">하위:210", "Site:https://example.com/a", "Third:", ">Hidden:"], Describe(reopened));
        }
        model.Undo();
        Assert.Equal(model.Pages[2], model.TargetOf(model.Outline[3]));
    }

    private static byte[] Protect(byte[] data, string method, bool isRestricted)
    {
        using var document = PdfReader.Open(new MemoryStream(data), PdfDocumentOpenMode.Modify);
        document.SecuritySettings.UserPassword = "open";
        document.SecuritySettings.OwnerPassword = "owner";
        document.SecuritySettings.PermitPrint = !isRestricted;
        switch (method)
        {
            case "RC4-40":
                document.SecurityHandler.SetEncryptionToV1();
                break;
            case "RC4-128":
                document.SecurityHandler.SetEncryptionToV2();
                break;
            case "RC4-CF":
                document.SecurityHandler.SetEncryptionToV4UsingRC4();
                break;
            case "AES-128":
                document.SecurityHandler.SetEncryptionToV4UsingAES();
                break;
            default:
                document.SecurityHandler.SetEncryptionToV5();
                break;
        }
        using var stream = new MemoryStream();
        document.Save(stream, false);
        return stream.ToArray();
    }

    [Theory]
    [InlineData("RC4-40", "open")]
    [InlineData("RC4-40", "owner")]
    [InlineData("RC4-128", "open")]
    [InlineData("RC4-CF", "open")]
    [InlineData("AES-128", "open")]
    [InlineData("AES-128", "owner")]
    [InlineData("AES-256", "open")]
    [InlineData("AES-256", "owner")]
    public async Task 암호_문서의_목차를_고쳐도_암호와_제한이_그대로다(string method, string password)
    {
        using var model = MakeModel(Protect(MakePdf(), method, method != "RC4-40"), password);
        Assert.NotNull(model.Document);
        model.AddOutline("비밀 항목", model.Pages[1], null);
        model.RenameOutline(model.Outline[0], "Plain");
        model.Rotate([model.Pages[2]], false);
        byte[] saved = await SaveAsync(model);
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(saved));
        Assert.DoesNotContain("Plain", Encoding.Latin1.GetString(saved), StringComparison.Ordinal);
        // PDFsharp가 RC4-128로 만든 파일은 PDFium이 처음부터 소유자 암호로 열지 못한다.
        foreach (string key in method == "RC4-128" ? ["open"] : new[] { "open", "owner" })
        {
            using var reopened = PdfDocument.Open(saved, key);
            Assert.Equal(["Plain:200", ">하위:210", "Site:https://example.com/a", "Third:300", ">Hidden:300", "비밀 항목:210"], Describe(reopened));
            Assert.Equal(method != "RC4-40" && key == "open", reopened.IsOwnerRequired);
            using var sharp = PdfReader.Open(new MemoryStream(saved), key, PdfDocumentOpenMode.Import);
            Assert.Equal(3, sharp.PageCount);
        }
    }

    [Fact]
    public void 편집이_제한된_문서의_목차는_고칠_수_없다()
    {
        using var document = PdfReader.Open(new MemoryStream(MakePdf()), PdfDocumentOpenMode.Modify);
        document.SecuritySettings.OwnerPassword = "owner";
        document.SecuritySettings.PermitModifyDocument = false;
        document.SecuritySettings.PermitAssembleDocument = false;
        using var stream = new MemoryStream();
        document.Save(stream, false);
        using var model = MakeModel(stream.ToArray());
        Assert.Throws<EditException>(() => model.AddOutline("항목", model.Pages[0], null));
        Assert.Throws<EditException>(() => model.DeleteOutline(model.Outline[0]));
        Assert.False(model.IsEdited);
    }

    [Fact]
    public void 새_암호로_건_파일은_PDFium과_PDFsharp에서_열린다()
    {
        using var document = PdfDocument.Open(MakePdf());
        byte[] saved = PdfDocument.Assemble(document, document.Pages, null, new PasswordChange("Pa ss~1!"));
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(saved));
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(saved, "pa ss~1!"));
        using var reopened = PdfDocument.Open(saved, "Pa ss~1!");
        Assert.True(reopened.IsEncrypted);
        Assert.False(reopened.IsOwnerRequired);
        Assert.Equal(5, reopened.Outline.Count);
        using var sharp = PdfReader.Open(new MemoryStream(saved), "Pa ss~1!", PdfDocumentOpenMode.Modify);
        Assert.Equal(3, sharp.PageCount);
        // 우리가 건 암호도 그대로 두고 다시 저장할 수 있다.
        byte[] again = PdfDocument.Assemble(reopened, [reopened.Pages[1], reopened.Pages[0]], [new OutlineTarget(0, "하나", null, true, 1, false)]);
        using var third = PdfDocument.Open(again, "Pa ss~1!");
        Assert.Equal(["하나:200"], Describe(third));
    }
}
