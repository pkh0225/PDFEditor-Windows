using System.IO;
using System.Windows;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PdfSharp.Pdf.IO;

namespace PDFEditor.Tests;

/// <summary>양식 읽기, 입력, 저장.</summary>
public sealed class FormTests
{
    /// <summary>300×300 두 페이지. 이름(두 페이지에 모두), 메모(여러 줄), 동의(체크), 성별(라디오 2개), 도시(콤보), 취미(여러 개 고르는 목록), 잠긴 칸.</summary>
    internal static byte[] MakePdf()
    {
        const string mark = "/MK<</BC[0]/BG[1]>>";
        static string Box(string on) => $"<</N<</{on} 21 0 R/Off 22 0 R>>>>";
        return TextTests.Build(
            "<</Type/Catalog/Pages 2 0 R/AcroForm<</Fields[5 0 R 6 0 R 7 0 R 8 0 R 9 0 R 10 0 R 11 0 R]/DA(/Helv 0 Tf 0 g)/DR<</Font<</Helv 12 0 R>>>>>>>>",
            "<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2/MediaBox[0 0 300 300]>>",
            "<</Type/Page/Parent 2 0 R/Annots[13 0 R 6 0 R 7 0 R 14 0 R 15 0 R 9 0 R 10 0 R 11 0 R]>>",
            "<</Type/Page/Parent 2 0 R/Annots[16 0 R]>>",
            "<</FT/Tx/T(name)/TU(Full name)/V(Kim)/DA(/Helv 12 Tf 0 g)/Kids[13 0 R 16 0 R]>>",
            $"<</Type/Annot/Subtype/Widget/FT/Tx/T(memo)/Ff 4096/F 4/Rect[20 180 280 240]/P 3 0 R/DA(/Helv 12 Tf 0 g){mark}>>",
            $"<</Type/Annot/Subtype/Widget/FT/Btn/T(agree)/F 4/Rect[20 150 40 170]/P 3 0 R/AS/Off/V/Off{mark}/AP{Box("Yes")}>>",
            "<</FT/Btn/Ff 49152/T(sex)/V/Off/Kids[14 0 R 15 0 R]>>",
            $"<</Type/Annot/Subtype/Widget/FT/Ch/Ff 131072/T(city)/F 4/Rect[20 100 120 120]/P 3 0 R/Opt[(Seoul)(Busan)(Jeju)]/V(Seoul)/DA(/Helv 12 Tf 0 g){mark}>>",
            $"<</Type/Annot/Subtype/Widget/FT/Ch/Ff 2097152/T(hobby)/F 4/Rect[150 80 280 140]/P 3 0 R/Opt[(A)(B)(C)]/DA(/Helv 12 Tf 0 g){mark}>>",
            $"<</Type/Annot/Subtype/Widget/FT/Tx/Ff 1/T(locked)/V(No)/F 4/Rect[20 40 120 60]/P 3 0 R/DA(/Helv 12 Tf 0 g){mark}>>",
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            $"<</Type/Annot/Subtype/Widget/Parent 5 0 R/F 4/Rect[20 260 280 280]/P 3 0 R{mark}>>",
            $"<</Type/Annot/Subtype/Widget/Parent 8 0 R/F 4/Rect[60 150 80 170]/P 3 0 R/AS/Off{mark}/AP{Box("M")}>>",
            $"<</Type/Annot/Subtype/Widget/Parent 8 0 R/F 4/Rect[100 150 120 170]/P 3 0 R/AS/Off{mark}/AP{Box("F")}>>",
            $"<</Type/Annot/Subtype/Widget/Parent 5 0 R/F 4/Rect[20 260 280 280]/P 4 0 R{mark}>>",
            "null", "null", "null", "null",
            "<</Type/XObject/Subtype/Form/BBox[0 0 20 20]/Length 21>>stream\n1 0 0 rg 4 4 12 12 re f".Replace("21>>", "23>>") + "\nendstream",
            "<</Type/XObject/Subtype/Form/BBox[0 0 20 20]/Length 0>>stream\n\nendstream");
    }

    private static DocumentViewModel MakeModel(byte[] data, string? password = null)
    {
        var model = new DocumentViewModel();
        model.Load(PdfDocument.Open(data, password), @"C:\양식.pdf");
        Assert.NotNull(model.Document);
        model.Document.ReadForm();
        return model;
    }

    private static FormField Field(DocumentViewModel model, string name, int index = 0)
    {
        var form = model.Document?.FindForm();
        Assert.NotNull(form);
        return form.Named(name).ElementAt(index);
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

    /// <summary>칸 안쪽에 있는, 흰색이 아닌 점의 수. 글자나 표시가 그려졌는지 본다.</summary>
    private static int Ink(PageContent page, PdfRect box)
    {
        var image = page.Source.Render(page.Index, 600, 600, new Int32Rect(0, 0, 600, 600), page.Geometry, page.Annotations, page.Fields);
        Assert.NotNull(image);
        var region = new Int32Rect((int)box.Left * 2 + 4, 600 - (int)box.Top * 2 + 4, (int)box.Width * 2 - 8, (int)box.Height * 2 - 8);
        var pixels = new int[region.Width * region.Height];
        image.CopyPixels(region, pixels, region.Width * 4, 0);
        return pixels.Count(pixel => (pixel & 0xFFFFFF) != 0xFFFFFF);
    }

    [Fact]
    public void 양식_칸을_읽는다()
    {
        using var document = PdfDocument.Open(MakePdf());
        var form = document.ReadForm();
        Assert.Equal(["name", "memo", "agree", "sex", "sex", "city", "hobby", "locked"], form.On(0).Select(field => field.Name));
        var name = form.Named("name").First();
        Assert.Equal((FieldKind.Text, "Full name", "Kim", 12.0, new PdfRect(20, 260, 280, 280)), (name.Kind, name.Label, name.Original.Text, name.FontSize, name.Box));
        Assert.True(form.Named("memo").Single() is { IsMultiline: true, FontSize: 12 });
        var city = form.Named("city").Single();
        Assert.Equal((FieldKind.ComboBox, false), (city.Kind, city.IsEditable));
        Assert.Equal(["Seoul", "Busan", "Jeju"], city.Options);
        Assert.Equal([0], city.Original.Selected);
        Assert.True(form.Named("hobby").Single().AllowsMany);
        Assert.True(form.Named("locked").Single().IsReadOnly);
        Assert.Equal(FieldKind.RadioButton, form.Named("sex").First().Kind);
        Assert.Empty(PdfDocument.CreateBlank().ReadForm().On(0));
    }

    [Fact]
    public async Task 입력하고_저장하고_되돌린다()
    {
        using var model = MakeModel(MakePdf());
        var page = model.Pages[0];
        var name = Field(model, "name");
        var agree = Field(model, "agree");
        var second = Field(model, "sex", 1);
        int before = Ink(page.Content, name.Box);
        Assert.Equal(0, Ink(page.Content, Field(model, "memo").Box));
        model.SetField(page, name, new FieldValue("홍길동 (Hong)"));
        model.SetField(page, Field(model, "memo"), new FieldValue("첫 줄\n둘째 줄"));
        model.SetField(page, agree, agree.Toggle(agree.Original));
        model.SetField(page, second, Field(model, "sex").Toggle(second.Original));
        model.SetField(page, second, second.Toggle(new FieldValue()));
        model.SetField(page, Field(model, "city"), new FieldValue("Jeju") { Selected = [2] });
        model.SetField(page, Field(model, "hobby"), new FieldValue { Selected = [0, 2] });
        model.SetField(page, Field(model, "locked"), new FieldValue("X"));
        Assert.Equal(6, model.Pages[0].Content.Fields?.Count);
        // 이름이 같은 칸은 다른 페이지에서도 함께 바뀐다.
        Assert.Equal("홍길동 (Hong)", model.Pages[1].Content.Fields?["name"].Text);
        Assert.NotEqual(before, Ink(page.Content, name.Box));
        Assert.True(Ink(page.Content, Field(model, "memo").Box) > 50);
        Assert.True(Ink(page.Content, agree.Box) > 50);
        Assert.True(Ink(page.Content, second.Box) > 50);
        Assert.Equal(0, Ink(page.Content, Field(model, "sex").Box));

        byte[] saved = await SaveAsync(model);
        using (var reopened = PdfDocument.Open(saved))
        {
            var form = reopened.ReadForm();
            Assert.Equal("홍길동 (Hong)", form.Named("name").First().Original.Text);
            Assert.Equal("첫 줄\n둘째 줄", form.Named("memo").Single().Original.Text);
            Assert.Equal((0, 2), form.Named("agree").Single().Original.Checked);
            Assert.Equal((0, 4), form.Named("sex").First().Original.Checked);
            Assert.Equal([2], form.Named("city").Single().Original.Selected);
            Assert.Equal([0, 2], form.Named("hobby").Single().Original.Selected);
            Assert.Equal("No", form.Named("locked").Single().Original.Text);
            foreach (string filled in new[] { "name", "memo", "agree" })
            {
                Assert.Equal(Ink(page.Content, Field(model, filled).Box), Ink(reopened.Pages[0], Field(model, filled).Box));
            }
        }
        using (var sharp = PdfReader.Open(new MemoryStream(saved), PdfDocumentOpenMode.Modify))
        {
            Assert.Equal("홍길동 (Hong)", sharp.Internals.Catalog.Elements.GetDictionary("/AcroForm")?.Elements.GetArray("/Fields")?.Elements.GetDictionary(0)?.Elements.GetString("/V"));
        }

        while (model.CanUndo) model.Undo();
        Assert.Null(model.Pages[0].Content.Fields);
        Assert.Equal(0, Ink(page.Content, agree.Box));
        Assert.Equal(0, Ink(page.Content, second.Box));
        Assert.Equal(0, Ink(page.Content, Field(model, "memo").Box));
        // 되돌린 뒤 저장하면 손대지 않은 문서와 똑같다.
        using var untouched = PdfDocument.Open(MakePdf());
        Assert.Equal(PdfDocument.Assemble(untouched, untouched.Pages).Length, (await SaveAsync(model)).Length);
    }

    [Fact]
    public async Task 페이지를_편집한_뒤에도_입력한_값이_남는다()
    {
        using var model = MakeModel(MakePdf());
        model.SetField(model.Pages[0], Field(model, "name"), new FieldValue("ABC"));
        model.Rotate([model.Pages[0]], false);
        await model.DuplicateAsync([model.Pages[1]]);
        model.MoveTo([model.Pages[1]], 0);
        using var reopened = PdfDocument.Open(await SaveAsync(model));
        Assert.Equal(3, reopened.PageCount);
        Assert.Equal("ABC", reopened.ReadForm().Named("name").First().Original.Text);
        // 복제한 페이지에도 입력한 값이 보인다.
        Assert.True(Ink(reopened.Pages[2], new PdfRect(20, 260, 280, 280)) > 50);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task 제한된_문서는_허용할_때만_입력한다(bool isAllowed)
    {
        using var document = PdfReader.Open(new MemoryStream(MakePdf()), PdfDocumentOpenMode.Modify);
        document.SecuritySettings.OwnerPassword = "owner";
        document.SecuritySettings.PermitModifyDocument = false;
        document.SecuritySettings.PermitAnnotations = false;
        document.SecuritySettings.PermitFormsFill = isAllowed;
        using var stream = new MemoryStream();
        document.Save(stream, false);
        using var model = MakeModel(stream.ToArray());
        if (!isAllowed)
        {
            Assert.Throws<EditException>(() => model.SetField(model.Pages[0], Field(model, "name"), new FieldValue("X")));
            return;
        }
        model.SetField(model.Pages[0], Field(model, "name"), new FieldValue("OK"));
        using var reopened = PdfDocument.Open(await SaveAsync(model));
        Assert.Equal("OK", reopened.ReadForm().Named("name").First().Original.Text);
        Assert.False(reopened.CanAnnotate);
    }

    [Fact]
    public async Task 입력_중인_내용은_저장하기_전에_넣는다()
    {
        using var model = MakeModel(MakePdf());
        model.PendingInput = () =>
        {
            model.PendingInput = null;
            model.SetField(model.Pages[0], Field(model, "name"), new FieldValue("입력 중"));
        };
        Assert.True(model.IsEdited);
        using var reopened = PdfDocument.Open(await SaveAsync(model));
        Assert.Equal("입력 중", reopened.ReadForm().Named("name").First().Original.Text);
        Assert.False(model.IsEdited);
    }
}
