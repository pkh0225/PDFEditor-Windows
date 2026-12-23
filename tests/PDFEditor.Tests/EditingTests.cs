using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.Advanced;
using PdfSharp.Pdf.IO;
using PdfDocument = PDFEditor.Pdfium.PdfDocument;
using SharpDocument = PdfSharp.Pdf.PdfDocument;

namespace PDFEditor.Tests;

public sealed class EditingTests
{
    /// <summary>페이지마다 너비가 다르고(100, 110, 120…) 왼쪽 위 1/4이 검은 PDF.</summary>
    private static byte[] MakePdf(int count, Action<SharpDocument>? configure = null)
    {
        using var document = new SharpDocument();
        for (int index = 0; index < count; index++)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(100 + index * 10);
            page.Height = XUnit.FromPoint(200);
            using var graphics = XGraphics.FromPdfPage(page);
            graphics.DrawRectangle(XBrushes.Black, 0, 0, page.Width.Point / 2, 100);
        }
        configure?.Invoke(document);
        using var stream = new MemoryStream();
        document.Save(stream, false);
        return stream.ToArray();
    }

    private static DocumentViewModel MakeModel(int count, Action<SharpDocument>? configure = null, string? password = null)
    {
        var model = new DocumentViewModel();
        model.Load(PdfDocument.Open(MakePdf(count, configure), password), @"C:\원본.pdf");
        return model;
    }

    private static int[] Widths(DocumentViewModel model) => [.. model.Pages.Select(page => (int)Math.Round(page.Content.Size.Width))];

    private static PdfDocument Reopen(DocumentViewModel model, string? password = null)
    {
        Assert.NotNull(model.Document);
        return PdfDocument.Open(PdfDocument.Assemble(model.Document, [.. model.Pages.Select(page => page.Content)]), password);
    }

    private static int[] Widths(PdfDocument document) => [.. document.PageSizes.Select(size => (int)Math.Round(size.Width))];

    /// <summary>페이지를 네 칸으로 나눠 검은 칸을 "왼쪽위 오른쪽위 왼쪽아래 오른쪽아래" 순서로 나타낸다.</summary>
    private static string Quarters(PageContent page)
    {
        int width = (int)Math.Round(page.Size.Width);
        int height = (int)Math.Round(page.Size.Height);
        var image = page.Source.Render(page.Index, width, height, new Int32Rect(0, 0, width, height), page.Geometry);
        Assert.NotNull(image);
        return string.Concat(new[] { (1, 1), (3, 1), (1, 3), (3, 3) }.Select(cell => IsDark(image, width * cell.Item1 / 4, height * cell.Item2 / 4) ? '#' : '.'));
    }

    private static uint PixelAt(BitmapSource image, int x, int y)
    {
        var pixel = new uint[1];
        image.CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return pixel[0] & 0xFFFFFF;
    }

    private static bool IsDark(BitmapSource image, int x, int y) => (PixelAt(image, x, y) & 0xFF) < 100;

    private static bool ContainsText(byte[] data, string text)
    {
        using var document = PdfReader.Open(new MemoryStream(data), PdfDocumentOpenMode.Modify);
        return document.Internals.GetAllObjects().OfType<PdfDictionary>()
            .Any(item => item.Stream is { } stream && Encoding.Latin1.GetString(stream.UnfilteredValue).Contains(text, StringComparison.Ordinal));
    }

    [Fact]
    public void 순서와_삭제를_저장하고_되돌린다()
    {
        using var model = MakeModel(4);
        model.MoveTo([model.Pages[3]], 0);
        Assert.Equal([130, 100, 110, 120], Widths(model));
        model.Delete([model.Pages[1], model.Pages[3]]);
        Assert.Equal([130, 110], Widths(model));
        Assert.True(model.IsEdited);
        using (var saved = Reopen(model)) Assert.Equal([130, 110], Widths(saved));

        model.Undo();
        Assert.Equal([130, 100, 110, 120], Widths(model));
        model.Undo();
        Assert.Equal([100, 110, 120, 130], Widths(model));
        Assert.False(model.IsEdited);
        Assert.Equal([1, 2, 3, 4], model.Pages.Select(page => page.Number));
        model.Redo();
        model.Redo();
        Assert.Equal([130, 110], Widths(model));
        Assert.False(model.CanRedo);
        Assert.Throws<EditException>(() => model.Delete([.. model.Pages]));
    }

    [Fact]
    public void 여러_장을_서로의_순서를_지켜_옮긴다()
    {
        using var model = MakeModel(5);
        PageItem[] picked = [model.Pages[1], model.Pages[3]];
        model.Move(picked, PagePlacement.Up);
        Assert.Equal([110, 130, 100, 120, 140], Widths(model));
        Assert.False(model.CanMove(picked, PagePlacement.First));
        model.Move(picked, PagePlacement.Down);
        Assert.Equal([100, 110, 130, 120, 140], Widths(model));
        model.Move(picked, PagePlacement.Last);
        Assert.Equal([100, 120, 140, 110, 130], Widths(model));
        Assert.False(model.CanMove(picked, PagePlacement.Down));
        model.Move(picked, PagePlacement.First);
        Assert.Equal([110, 130, 100, 120, 140], Widths(model));
    }

    [Theory]
    [InlineData(1, ".#..")]
    [InlineData(2, "...#")]
    [InlineData(3, "..#.")]
    public void 회전하면_화면과_저장한_파일이_같다(int turns, string expected)
    {
        using var model = MakeModel(2);
        for (int turn = 0; turn < turns; turn++) model.Rotate([model.Pages[0]], false);
        Assert.Equal(expected, Quarters(model.Pages[0].Content));
        Assert.Equal("#...", Quarters(model.Pages[1].Content));
        using var saved = Reopen(model);
        Assert.Equal(expected, Quarters(saved.Pages[0]));
        Assert.Equal(model.Pages[0].Content.Size, saved.PageSizes[0]);

        for (int turn = 0; turn < turns; turn++) model.Undo();
        Assert.Equal("#...", Quarters(model.Pages[0].Content));
        using var restored = Reopen(model);
        Assert.Equal("#...", Quarters(restored.Pages[0]));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task 회전한_페이지도_화면에서_고른_자리를_자른다(int turns)
    {
        // 원본에 회전 값이 있는 페이지를 한 번 더 돌린 뒤 자른다.
        using var model = MakeModel(1, pdf => pdf.Pages[0].Rotate = 90);
        for (int turn = 0; turn < turns; turn++) model.Rotate([model.Pages[0]], true);
        string before = Quarters(model.Pages[0].Content);
        var size = model.Pages[0].Content.Size;
        int dark = before.IndexOf('#');
        // 검은 칸 하나만 남긴다.
        await model.CropAsync(model.Pages[0], new Rect(dark % 2 * 0.5, dark / 2 * 0.5, 0.5, 0.5));
        Assert.Equal("####", Quarters(model.Pages[0].Content));
        Assert.Equal(size.Width / 2, model.Pages[0].Content.Size.Width, 0.01);
        Assert.Equal(size.Height / 2, model.Pages[0].Content.Size.Height, 0.01);
        using (var saved = Reopen(model)) Assert.Equal("####", Quarters(saved.Pages[0]));

        await model.CropAsync(model.Pages[0], null);
        Assert.Equal(before, Quarters(model.Pages[0].Content));
        model.Undo();
        Assert.Equal("####", Quarters(model.Pages[0].Content));
        model.Undo();
        Assert.Equal(before, Quarters(model.Pages[0].Content));
    }

    [Theory]
    [InlineData(0, "#...")]
    [InlineData(1, ".#..")]
    [InlineData(2, "...#")]
    [InlineData(3, "..#.")]
    public async Task 내용을_용지에_맞추면_비율을_지켜_가운데에_놓인다(int turns, string quarters)
    {
        using var model = MakeModel(1);
        for (int turn = 0; turn < turns; turn++) model.Rotate([model.Pages[0]], false);
        var paper = new Size(400, 400);
        await model.ResizeAsync([model.Pages[0]], paper, true);
        var page = model.Pages[0].Content;
        Assert.Equal(paper, page.Size);
        var image = page.Source.Render(page.Index, 400, 400, new Int32Rect(0, 0, 400, 400), page.Geometry);
        Assert.NotNull(image);
        // 100 × 200이 200 × 400(또는 400 × 200)으로 커지고 남는 곳은 양쪽에 100씩 생긴다.
        bool isWide = turns % 2 != 0;
        for (int cell = 0; cell < 4; cell++)
        {
            int x = isWide ? 100 + cell % 2 * 200 : 150 + cell % 2 * 100;
            int y = isWide ? 150 + cell / 2 * 100 : 100 + cell / 2 * 200;
            Assert.Equal(quarters[cell] == '#', IsDark(image, x, y));
        }
        Assert.False(isWide ? IsDark(image, 100, 50) : IsDark(image, 50, 100));
        using var saved = Reopen(model);
        Assert.Equal(paper, saved.PageSizes[0]);
        model.Undo();
        Assert.Equal(quarters, Quarters(model.Pages[0].Content));
    }

    [Fact]
    public async Task 내용을_그대로_두고_용지만_키운다()
    {
        using var model = MakeModel(1);
        await model.ResizeAsync([model.Pages[0]], new Size(200, 400), false);
        var page = model.Pages[0].Content;
        Assert.Equal(new Size(200, 400), page.Size);
        var image = page.Source.Render(page.Index, 200, 400, new Int32Rect(0, 0, 200, 400), page.Geometry);
        Assert.NotNull(image);
        Assert.False(IsDark(image, 25, 75));
        Assert.True(IsDark(image, 75, 150));
        Assert.False(IsDark(image, 125, 150));
        model.Undo();
        using var saved = Reopen(model);
        Assert.Equal("#...", Quarters(saved.Pages[0]));
    }

    [Fact]
    public async Task 복제와_빈_페이지와_다른_PDF를_넣어_저장한다()
    {
        using var model = MakeModel(2);
        model.Rotate([model.Pages[1]], false);
        await model.DuplicateAsync([model.Pages[1]]);
        Assert.Equal([100, 200, 200], Widths(model));
        Assert.Equal(".#..", Quarters(model.Pages[2].Content));
        // 복제본은 원본과 따로 바뀐다.
        model.Rotate([model.Pages[2]], true);
        Assert.Equal(".#..", Quarters(model.Pages[1].Content));
        model.InsertBlank(model.Pages[0], false);
        Assert.Equal("....", Quarters(model.Pages[0].Content));
        model.InsertDocuments(model.Pages[^1], true, [(PdfDocument.Open(MakePdf(4)), [1, 3]), (PdfDocument.Open(MakePdf(1)), null)]);
        int[] expected = [100, 100, 200, 110, 110, 130, 100];
        Assert.Equal(expected, Widths(model));
        using var saved = Reopen(model);
        Assert.Equal(expected, Widths(saved));
        Assert.Equal(["....", "#...", ".#..", "#...", "#...", "#...", "#..."], saved.Pages.Select(Quarters));
        for (int step = 0; step < 5; step++) model.Undo();
        Assert.Equal([100, 110], Widths(model));
        Assert.False(model.IsEdited);
    }

    [Fact]
    public async Task 다른_문서로_복사하고_옮긴다()
    {
        using var source = MakeModel(3);
        using var target = MakeModel(1);
        await target.ReceiveAsync(source, [source.Pages[2], source.Pages[1]], 0, false);
        Assert.Equal([110, 120, 100], Widths(target));
        Assert.False(source.IsEdited);
        await target.ReceiveAsync(source, [source.Pages[0]], 3, true);
        Assert.Equal([110, 120, 100, 100], Widths(target));
        Assert.Equal([110, 120], Widths(source));
        source.Undo();
        Assert.Equal(3, source.Pages.Count);
        // 원래 문서를 닫아도 받은 페이지는 남는다.
        source.Dispose();
        using var saved = Reopen(target);
        Assert.Equal([110, 120, 100, 100], Widths(saved));
        using var single = MakeModel(1);
        // 마지막 한 장까지 옮겨 빈 문서가 되게 할 수는 없다.
        await Assert.ThrowsAsync<EditException>(() => target.ReceiveAsync(single, [.. single.Pages], 0, true));
    }

    private static void Protect(SharpDocument document, bool isRestricted)
    {
        document.SecuritySettings.UserPassword = "open";
        document.SecuritySettings.OwnerPassword = "owner";
        document.SecuritySettings.PermitModifyDocument = !isRestricted;
        document.SecuritySettings.PermitAssembleDocument = !isRestricted;
        document.SecurityHandler.SetEncryptionToV5();
    }

    [Fact]
    public void 암호_문서를_편집해_저장해도_암호가_유지된다()
    {
        using var model = MakeModel(3, pdf => Protect(pdf, false), "open");
        model.InsertDocuments(model.Pages[0], true, [(PdfDocument.Open(MakePdf(1)), null)]);
        model.Delete([model.Pages[0]]);
        Assert.Throws<PdfPasswordException>(() => Reopen(model));
        using var byUser = Reopen(model, "open");
        Assert.Equal([100, 110, 120], Widths(byUser));
        Assert.Equal("#...", Quarters(byUser.Pages[0]));
        using var byOwner = Reopen(model, "owner");
        Assert.Equal(3, byOwner.PageCount);
    }

    [Fact]
    public async Task 편집이_제한된_문서는_바꾸거나_보낼_수_없다()
    {
        using var model = MakeModel(2, pdf => Protect(pdf, true), "open");
        Assert.Throws<EditException>(() => model.Rotate([model.Pages[0]], false));
        Assert.Throws<EditException>(() => model.Delete([model.Pages[0]]));
        await Assert.ThrowsAsync<EditException>(() => model.CropAsync(model.Pages[0], new Rect(0, 0, 0.5, 0.5)));
        using var target = MakeModel(1);
        await Assert.ThrowsAsync<EditException>(() => target.ReceiveAsync(model, [model.Pages[0]], 0, false));
        Assert.False(model.IsEdited);
        Assert.False(target.IsEdited);
    }

    [Fact]
    public void 삭제한_페이지의_내용은_파일에_남지_않는다()
    {
        using var model = MakeModel(3, pdf =>
        {
            // 내용 스트림에 찾기 쉬운 표시를 남기고, 목차와 양식이 그 페이지를 가리키게 한다.
            pdf.Pages[1].Contents.AppendContent().CreateStream(Encoding.ASCII.GetBytes("% SECRET-MARK\n"));
            pdf.Pages[2].Contents.AppendContent().CreateStream(Encoding.ASCII.GetBytes("% KEEP-MARK\n"));
            pdf.Outlines.Add("둘째", pdf.Pages[1]);
            pdf.Outlines.Add("셋째", pdf.Pages[2]);
            AddField(pdf, pdf.Pages[1]);
        });
        Assert.NotNull(model.Document);
        Assert.True(ContainsText(model.Document.ToBytes(), "SECRET-MARK"));
        model.Delete([model.Pages[1]]);
        byte[] saved = PdfDocument.Assemble(model.Document, [.. model.Pages.Select(page => page.Content)]);
        Assert.True(ContainsText(saved, "KEEP-MARK"));
        Assert.False(ContainsText(saved, "SECRET-MARK"));
        using var sharp = PdfReader.Open(new MemoryStream(saved), PdfDocumentOpenMode.Modify);
        Assert.NotNull(sharp.Internals.Catalog.Elements.GetDictionary("/Outlines"));
    }

    private static PdfReference Reference(PdfObject item) =>
        PdfInternals.GetReference(item) ?? throw new InvalidOperationException("문서에 넣지 않은 개체입니다.");

    /// <summary>모양(AP) 없이 값만 있는 글자 칸을 넣는다.</summary>
    private static void AddField(SharpDocument document, PdfPage page)
    {
        var font = new PdfDictionary(document);
        font.Elements.SetName("/Type", "/Font");
        font.Elements.SetName("/Subtype", "/Type1");
        font.Elements.SetName("/BaseFont", "/Helvetica");
        document.Internals.AddObject(font);
        var field = new PdfDictionary(document);
        field.Elements.SetName("/Type", "/Annot");
        field.Elements.SetName("/Subtype", "/Widget");
        field.Elements.SetName("/FT", "/Tx");
        field.Elements.SetString("/T", "name");
        field.Elements.SetString("/V", "MMMMMMMM");
        field.Elements.SetString("/DA", "/Helv 40 Tf 0 g");
        field.Elements["/Rect"] = new PdfArray(document, new PdfInteger(0), new PdfInteger(10), new PdfInteger(100), new PdfInteger(60));
        document.Internals.AddObject(field);
        field.Elements.SetReference("/P", page);
        page.Elements["/Annots"] = new PdfArray(document, Reference(field));
        var fonts = new PdfDictionary(document);
        fonts.Elements["/Helv"] = PdfInternals.GetReference(font);
        var resources = new PdfDictionary(document);
        resources.Elements["/Font"] = fonts;
        var form = new PdfDictionary(document);
        form.Elements["/Fields"] = new PdfArray(document, Reference(field));
        form.Elements["/DR"] = resources;
        form.Elements.SetString("/DA", "/Helv 40 Tf 0 g");
        document.Internals.AddObject(form);
        document.Internals.Catalog.Elements["/AcroForm"] = PdfInternals.GetReference(form);
    }

    private static int CountDarkBelow(PageContent page)
    {
        int width = (int)Math.Round(page.Size.Width);
        int height = (int)Math.Round(page.Size.Height);
        var image = page.Source.Render(page.Index, width, height, new Int32Rect(0, 0, width, height), page.Geometry);
        Assert.NotNull(image);
        int count = 0;
        for (int y = height / 2 + 5; y < height; y++)
        {
            for (int x = 0; x < width; x++) count += IsDark(image, x, y) ? 1 : 0;
        }
        return count;
    }

    [Fact]
    public async Task 입력한_양식_값은_복사하거나_용지에_맞춰도_보인다()
    {
        using var model = MakeModel(1, pdf => AddField(pdf, pdf.Pages[0]));
        Assert.True(CountDarkBelow(model.Pages[0].Content) > 100);
        await model.DuplicateAsync([model.Pages[0]]);
        Assert.True(CountDarkBelow(model.Pages[1].Content) > 100);
        using (var saved = Reopen(model))
        {
            Assert.True(CountDarkBelow(saved.Pages[0]) > 100);
            Assert.True(CountDarkBelow(saved.Pages[1]) > 100);
        }
        await model.ResizeAsync([model.Pages[0]], new Size(200, 400), true);
        Assert.True(CountDarkBelow(model.Pages[0].Content) > 100);
    }

    private static byte[] EncodeImage(BitmapEncoder encoder, bool isTransparent = false, ushort? orientation = null)
    {
        // 40 × 20, 왼쪽 위 칸만 검다.
        var pixels = new byte[40 * 20 * 4];
        for (int y = 0; y < 20; y++)
        {
            for (int x = 0; x < 40; x++)
            {
                byte value = x < 20 && y < 10 ? (byte)0 : (byte)255;
                int at = (y * 40 + x) * 4;
                pixels[at] = pixels[at + 1] = pixels[at + 2] = isTransparent ? (byte)0 : value;
                pixels[at + 3] = isTransparent ? (byte)(255 - value) : (byte)255;
            }
        }
        var image = BitmapSource.Create(40, 20, 96, 96, PixelFormats.Bgra32, null, pixels, 160);
        BitmapMetadata? metadata = null;
        if (orientation is { } value2)
        {
            metadata = new BitmapMetadata("jpg");
            metadata.SetQuery("/app1/ifd/{ushort=274}", value2);
        }
        encoder.Frames.Add(BitmapFrame.Create(image, null, metadata, null));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    [Theory]
    [InlineData(1, "#...")]
    [InlineData(2, ".#..")]
    [InlineData(3, "...#")]
    [InlineData(4, "..#.")]
    [InlineData(5, "#...")]
    [InlineData(6, ".#..")]
    [InlineData(7, "...#")]
    [InlineData(8, "..#.")]
    public void 사진은_찍은_방향대로_들어간다(int orientation, string expected)
    {
        using var document = PdfDocument.FromImage(EncodeImage(new JpegBitmapEncoder { QualityLevel = 95 }, false, (ushort)orientation), 200);
        Assert.Equal(new Size(200, orientation >= 5 ? 400 : 100), document.PageSizes[0]);
        Assert.Equal(expected, Quarters(document.Pages[0]));
        // 저장해도 내용이 남아 있어야 한다.
        using var reopened = PdfDocument.Open(document.ToBytes());
        Assert.Equal(expected, Quarters(reopened.Pages[0]));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void 투명한_PNG도_흰_바탕에_들어간다(bool isTransparent)
    {
        using var document = PdfDocument.FromImage(EncodeImage(new PngBitmapEncoder(), isTransparent), 200);
        using var reopened = PdfDocument.Open(document.ToBytes());
        Assert.Equal("#...", Quarters(reopened.Pages[0]));
        Assert.Throws<InvalidDataException>(() => PdfDocument.FromImage([1, 2, 3], 200));
    }

    [Fact]
    public async Task 저장한_뒤에는_그_시점을_기준으로_편집_여부를_정한다()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var model = MakeModel(3);
            model.Delete([model.Pages[0]]);
            await model.SaveAsync(Path.Combine(folder, "편집.pdf"));
            Assert.False(model.IsEdited);
            Assert.False(model.CanSave);
            model.Undo();
            Assert.True(model.IsEdited);
            Assert.EndsWith("편집됨", model.Title);
            await model.SaveAsync(Path.Combine(folder, "편집.pdf"));
            using var saved = PdfDocument.Open(await File.ReadAllBytesAsync(Path.Combine(folder, "편집.pdf")));
            Assert.Equal([100, 110, 120], Widths(saved));
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }

    [Fact]
    public void 바뀐_페이지를_보여_주도록_알린다()
    {
        using var model = MakeModel(4);
        PagesChange? change = null;
        model.PagesChanged += value => change = value;
        model.CurrentPage = model.Pages[0];
        var third = model.Pages[2];
        model.Rotate([third], false);
        Assert.Same(third, change?.Focus);
        Assert.Same(third, model.CurrentPage);
        model.Delete([third]);
        // 지운 자리에 온 페이지를 보여 준다.
        Assert.Same(model.Pages[2], change?.Focus);
        model.Undo();
        Assert.Same(third, change?.Focus);
        model.MoveTo([third], 0);
        Assert.Null(change?.Focus);
        Assert.Equal([third], change?.Selection);
    }
}
