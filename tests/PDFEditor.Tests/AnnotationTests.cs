using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PdfSharp.Drawing;
using PdfSharp.Pdf;
using PdfSharp.Pdf.IO;
using PdfDocument = PDFEditor.Pdfium.PdfDocument;
using SharpDocument = PdfSharp.Pdf.PdfDocument;

namespace PDFEditor.Tests;

public sealed class AnnotationTests
{
    private const string Contents = "안녕하세요\nHello (괄호) 100%";
    private static readonly Color Red = Color.FromRgb(230, 38, 38);
    private static readonly Color Blue = Color.FromRgb(26, 64, 217);

    /// <summary>400 × 600 크기의 빈 페이지들.</summary>
    private static byte[] MakePdf(int count, Action<SharpDocument>? configure = null)
    {
        using var document = new SharpDocument();
        for (int index = 0; index < count; index++)
        {
            var page = document.AddPage();
            page.Width = XUnit.FromPoint(400);
            page.Height = XUnit.FromPoint(600);
        }
        configure?.Invoke(document);
        using var stream = new MemoryStream();
        document.Save(stream, false);
        return stream.ToArray();
    }

    private static DocumentViewModel MakeModel(int count = 1, Action<SharpDocument>? configure = null, string? password = null)
    {
        var model = new DocumentViewModel();
        model.Load(PdfDocument.Open(MakePdf(count, configure), password), @"C:\원본.pdf");
        return model;
    }

    private static byte[] Save(DocumentViewModel model)
    {
        Assert.NotNull(model.Document);
        return PdfDocument.Assemble(model.Document, [.. model.Pages.Select(page => page.Content)]);
    }

    private static DocumentViewModel Reopen(DocumentViewModel model, string? password = null)
    {
        var reopened = new DocumentViewModel();
        reopened.Load(PdfDocument.Open(Save(model), password), @"C:\저장.pdf");
        return reopened;
    }

    private static async Task<Annotation> Only(DocumentViewModel model, int page = 0) =>
        Assert.Single(await model.Pages[page].Content.ReadAnnotationsAsync());

    private static BitmapSource Render(PageContent page, int factor = 1)
    {
        int width = (int)page.Size.Width * factor;
        int height = (int)page.Size.Height * factor;
        var image = page.Source.Render(page.Index, width, height, new Int32Rect(0, 0, width, height), page.Geometry, page.Annotations);
        Assert.NotNull(image);
        return image;
    }

    private static uint[] Pixels(BitmapSource image)
    {
        var pixels = new uint[image.PixelWidth * image.PixelHeight];
        image.CopyPixels(pixels, image.PixelWidth * 4, 0);
        for (int index = 0; index < pixels.Length; index++) pixels[index] &= 0xFFFFFF;
        return pixels;
    }

    private static uint PixelAt(BitmapSource image, double x, double y) => Pixels(image)[(int)y * image.PixelWidth + (int)x];

    /// <summary>흰색이 아닌 점들을 둘러싸는 영역(왼쪽 위 원점). 비어 있으면 null.</summary>
    private static Int32Rect? Inked(BitmapSource image)
    {
        var pixels = Pixels(image);
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (int index = 0; index < pixels.Length; index++)
        {
            if (pixels[index] == 0xFFFFFF) continue;
            int x = index % image.PixelWidth;
            int y = index / image.PixelWidth;
            left = Math.Min(left, x);
            right = Math.Max(right, x);
            top = Math.Min(top, y);
            bottom = Math.Max(bottom, y);
        }
        return right < 0 ? null : new Int32Rect(left, top, right - left + 1, bottom - top + 1);
    }

    /// <summary>눈에 띄게 다른 점의 수.</summary>
    private static int Difference(BitmapSource first, BitmapSource second) => Pixels(first).Zip(Pixels(second)).Count(pair =>
        Enumerable.Range(0, 3).Any(channel => Math.Abs((int)(pair.First >> channel * 8 & 0xFF) - (int)(pair.Second >> channel * 8 & 0xFF)) > 24));

    /// <summary>왼쪽은 빨강, 오른쪽은 파랑인 40 × 20 PNG.</summary>
    private static byte[] MakePicture()
    {
        var pixels = new uint[40 * 20];
        for (int index = 0; index < pixels.Length; index++) pixels[index] = index % 40 < 20 ? 0xFFFF0000 : 0xFF0000FF;
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(40, 20, 96, 96, PixelFormats.Bgra32, null, pixels, 160)));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    private static Annotation Make(string kind)
    {
        var start = new Point(100, 400);
        var end = new Point(220, 330);
        Annotation? made = kind switch
        {
            "텍스트" => AnnotationFactory.Text(Contents, start, 0, Blue, 20),
            "메모" => AnnotationFactory.Note(Contents, start, 0, Red),
            "손글씨" => AnnotationFactory.Ink([start, new(130, 420), new(170, 350), end], Blue, 4),
            "직선" => AnnotationFactory.Line(start, end, Blue, 6),
            "화살표" => AnnotationFactory.Shape(ShapeKind.Arrow, start, end, Blue, 4, Red),
            "사각형" => AnnotationFactory.Shape(ShapeKind.Rectangle, start, end, Blue, 4, Red),
            "둥근 사각형" => AnnotationFactory.Shape(ShapeKind.RoundedRectangle, start, end, Blue, 4, null),
            "원" => AnnotationFactory.Shape(ShapeKind.Circle, start, end, Blue, 4, Red),
            "타원" => AnnotationFactory.Shape(ShapeKind.Ellipse, start, end, Blue, 4, Red),
            "형광펜" => AnnotationFactory.Straight(start, end, false, Red),
            "밑줄" => AnnotationFactory.Straight(start, end, true, Red),
            _ => AnnotationFactory.Image(AnnotationFactory.ReadPicture(MakePicture()), start, 0, new PdfRect(0, 0, 400, 600), 120),
        };
        Assert.NotNull(made);
        return made;
    }

    private static void AssertClose(Point expected, Point actual)
    {
        Assert.Equal(expected.X, actual.X, 0.01);
        Assert.Equal(expected.Y, actual.Y, 0.01);
    }

    /// <summary>파일을 거치면 소수점 오차가 생기므로 종류별 값을 허용 오차로 비교한다.</summary>
    private static void AssertSame(Annotation expected, Annotation actual)
    {
        Assert.Equal(expected.GetType(), actual.GetType());
        Assert.Equal(expected.Kind, actual.Kind);
        Assert.Equal(expected.Text, actual.Text);
        Assert.Equal(expected.Bounds.Left, actual.Bounds.Left, 0.01);
        Assert.Equal(expected.Bounds.Bottom, actual.Bounds.Bottom, 0.01);
        Assert.Equal(expected.Bounds.Right, actual.Bounds.Right, 0.01);
        Assert.Equal(expected.Bounds.Top, actual.Bounds.Top, 0.01);
        switch (expected, actual)
        {
            case (TextAnnotation a, TextAnnotation b):
                Assert.Equal((a.Color, a.FontSize, a.Turns), (b.Color, b.FontSize, b.Turns));
                break;
            case (NoteAnnotation a, NoteAnnotation b):
                Assert.Equal((a.Color, a.Turns), (b.Color, b.Turns));
                break;
            case (InkAnnotation a, InkAnnotation b):
                Assert.Equal((a.Color, a.Width, a.Role), (b.Color, b.Width, b.Role));
                Assert.Equal(a.Strokes.Count, b.Strokes.Count);
                foreach (var (x, y) in a.Strokes.SelectMany(stroke => stroke).Zip(b.Strokes.SelectMany(stroke => stroke))) AssertClose(x, y);
                break;
            case (ShapeAnnotation a, ShapeAnnotation b):
                Assert.Equal((a.Shape, a.Color, a.Fill, a.Width), (b.Shape, b.Color, b.Fill, b.Width));
                AssertClose(a.Start, b.Start);
                AssertClose(a.End, b.End);
                break;
        }
        if (expected is not BoxAnnotation first || actual is not BoxAnnotation second) return;
        AssertClose(first.Center, second.Center);
        Assert.Equal(first.Size.Width, second.Size.Width, 0.01);
        Assert.Equal(first.Size.Height, second.Size.Height, 0.01);
        Assert.Equal(first.Rotation, second.Rotation, 0.0001);
    }

    private static readonly string[] KindNames =
        ["텍스트", "메모", "손글씨", "직선", "화살표", "사각형", "둥근 사각형", "원", "타원", "형광펜", "밑줄", "이미지"];

    public static TheoryData<string> Kinds => new(KindNames);

    [Theory]
    [MemberData(nameof(Kinds))]
    public async Task 저장하고_다시_열어도_같은_주석이다(string kind)
    {
        var annotation = Make(kind);
        using var model = MakeModel();
        await model.AddAnnotationAsync(model.Pages[0], annotation);
        var shown = Render(model.Pages[0].Content);
        // 그린 내용은 주석 영역을 벗어나지 않는다.
        var inked = Assert.NotNull(Inked(shown));
        Assert.InRange(inked.X, annotation.Bounds.Left - 1.5, annotation.Bounds.Right);
        Assert.InRange(inked.X + inked.Width, annotation.Bounds.Left, annotation.Bounds.Right + 1.5);
        Assert.InRange(inked.Y, 600 - annotation.Bounds.Top - 1.5, 600 - annotation.Bounds.Bottom);
        Assert.InRange(inked.Y + inked.Height, 600 - annotation.Bounds.Top, 600 - annotation.Bounds.Bottom + 1.5);

        using var saved = Reopen(model);
        var read = await Only(saved);
        AssertSame(annotation, read);
        Assert.Equal(0, Difference(shown, Render(saved.Pages[0].Content)));

        // 다시 연 주석을 옮기고, 지우고, 되돌린다.
        var moved = read.MoveBy(new Vector(40, -100));
        await saved.ChangeAnnotationAsync(saved.Pages[0], read, saved.Pages[0], moved);
        var after = Assert.NotNull(Inked(Render(saved.Pages[0].Content)));
        Assert.InRange(after.X - inked.X, 39, 41);
        Assert.InRange(after.Y - inked.Y, 99, 101);
        using (var again = Reopen(saved))
        {
            AssertSame(moved, await Only(again));
            Assert.Equal(0, Difference(Render(saved.Pages[0].Content), Render(again.Pages[0].Content)));
        }
        await saved.RemoveAnnotationAsync(saved.Pages[0], await Only(saved));
        Assert.Null(Inked(Render(saved.Pages[0].Content)));
        using (var empty = Reopen(saved)) Assert.Empty(await empty.Pages[0].Content.ReadAnnotationsAsync());
        saved.Undo();
        saved.Undo();
        Assert.False(saved.IsEdited);
        Assert.Equal(0, Difference(shown, Render(saved.Pages[0].Content)));
    }

    [Fact]
    public async Task 맥용과_같은_키를_숫자로_적는다()
    {
        using var model = MakeModel();
        foreach (string kind in new[] { "텍스트", "메모", "화살표", "형광펜" }) await model.AddAnnotationAsync(model.Pages[0], Make(kind));
        using var file = PdfReader.Open(new MemoryStream(Save(model)), PdfDocumentOpenMode.Modify);
        var annotations = file.Pages[0].Elements.GetArray("/Annots");
        Assert.NotNull(annotations);
        PdfDictionary[] items = [.. annotations.Elements.OfType<PdfSharp.Pdf.Advanced.PdfReference>().Select(item => item.Value).OfType<PdfDictionary>()];
        Assert.Equal(["/FreeText", "/Text", "/Stamp", "/Ink"], items.Select(item => item.Elements.GetName("/Subtype")));
        Assert.Equal(20, items[0].Elements.GetReal("/PDFEditorFontSize"));
        Assert.Equal("/Comment", items[1].Elements.GetName("/Name"));
        Assert.Equal("arrow", items[2].Elements.GetString("/PDFEditorShapeKind"));
        foreach (string name in new[] { "Width", "Height", "Rotation", "StartX", "StartY", "EndX", "EndY", "LineWidth" })
        {
            Assert.True(items[2].Elements["/PDFEditorShape" + name] is PdfReal or PdfInteger, name);
        }
        Assert.Equal(-60, items[2].Elements.GetReal("/PDFEditorShapeStartX"), 0.001);
        Assert.Equal("highlight", items[3].Elements.GetString("/PDFEditorStrokeRole"));
        Assert.All(items, item => Assert.Equal(4, item.Elements.GetInteger("/F")));
        Assert.DoesNotContain("~PDFEditorPad", Encoding.Latin1.GetString(Save(model)), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("화살표")]
    [InlineData("둥근 사각형")]
    [InlineData("이미지")]
    public async Task 크기와_회전을_바꿔_저장한다(string kind)
    {
        using var model = MakeModel();
        await model.AddAnnotationAsync(model.Pages[0], Make(kind));
        using var opened = Reopen(model);
        var read = Assert.IsAssignableFrom<BoxAnnotation>(await Only(opened));
        var changed = read.Scale(1.4) with { Rotation = 0.6 };
        Assert.True(changed.Size.Width > read.Size.Width * 1.3);
        var result = await opened.ChangeAnnotationAsync(opened.Pages[0], read, opened.Pages[0], changed);
        Assert.Same(result, await Only(opened));
        using var saved = Reopen(opened);
        AssertSame(changed, await Only(saved));
        Assert.Equal(0, Difference(Render(opened.Pages[0].Content), Render(saved.Pages[0].Content)));
        // 원본 주석이 남아 겹쳐 보이면 안 된다.
        using var fresh = MakeModel();
        await fresh.AddAnnotationAsync(fresh.Pages[0], result with { Origin = null });
        Assert.Equal(0, Difference(Render(fresh.Pages[0].Content), Render(saved.Pages[0].Content)));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public async Task 돌리고_자른_페이지에서도_누른_자리에_똑바로_놓인다(int turns)
    {
        using var model = MakeModel(1, pdf => pdf.Pages[0].Rotate = 90);
        for (int turn = 0; turn < turns; turn++) model.Rotate([model.Pages[0]], false);
        await model.CropAsync(model.Pages[0], new Rect(0.1, 0.1, 0.8, 0.8));
        var content = model.Pages[0].Content;
        var facts = await content.Source.ReadFactsAsync(content.Index);
        var toScreen = content.ToScreen(facts.Boxes, new Rect(content.Size));
        var toPage = toScreen;
        toPage.Invert();
        var topLeft = toPage.Transform(new Point(50, 70));
        var picture = AnnotationFactory.ReadPicture(MakePicture());
        await model.AddAnnotationAsync(model.Pages[0], AnnotationFactory.Image(picture, topLeft, content.TurnsFrom(facts.Boxes), content.VisibleBox(facts.Boxes), 120));
        using var saved = Reopen(model);
        foreach (var page in new[] { model.Pages[0].Content, saved.Pages[0].Content })
        {
            var image = Render(page);
            var inked = Assert.NotNull(Inked(image));
            Assert.InRange(inked.X, 49, 51);
            Assert.InRange(inked.Y, 69, 71);
            Assert.InRange(inked.Width, 119, 122);
            Assert.InRange(inked.Height, 59, 62);
            Assert.Equal(0xFF0000u, PixelAt(image, 70, 100));
            Assert.Equal(0x0000FFu, PixelAt(image, 150, 100));
        }

        // 글자도 화면에서 똑바로 보여야 한다. 넓은 글자이므로 가로가 세로보다 길다.
        await model.RemoveAnnotationAsync(model.Pages[0], await Only(model));
        await model.AddAnnotationAsync(model.Pages[0], AnnotationFactory.Text("가로로 긴 글자", topLeft, content.TurnsFrom(facts.Boxes), Blue, 20));
        var text = Assert.NotNull(Inked(Render(model.Pages[0].Content)));
        Assert.InRange(text.X, 50, 62);
        Assert.InRange(text.Y, 70, 86);
        Assert.True(text.Width > text.Height * 3);
    }

    [Fact]
    public async Task 다른_페이지로_옮기고_한_번에_되돌린다()
    {
        using var source = MakeModel(2);
        await source.AddAnnotationAsync(source.Pages[0], Make("이미지"));
        await source.AddAnnotationAsync(source.Pages[0], Make("텍스트"));
        using var model = Reopen(source);
        foreach (var annotation in await model.Pages[0].Content.ReadAnnotationsAsync())
        {
            await model.ChangeAnnotationAsync(model.Pages[0], annotation, model.Pages[1], annotation.MoveBy(new Vector(20, 20)));
        }
        Assert.Null(Inked(Render(model.Pages[0].Content)));
        using (var saved = Reopen(model))
        {
            Assert.Empty(await saved.Pages[0].Content.ReadAnnotationsAsync());
            var moved = await saved.Pages[1].Content.ReadAnnotationsAsync();
            Assert.Equal([AnnotationKind.Image, AnnotationKind.Text], moved.Select(item => item.Kind));
            Assert.Equal(120, moved[0].Bounds.Left, 0.01);
            Assert.Equal(Contents, moved[1].Text);
            Assert.Equal(0, Difference(Render(model.Pages[1].Content), Render(saved.Pages[1].Content)));
        }
        model.Undo();
        Assert.Single(await model.Pages[1].Content.ReadAnnotationsAsync());
        model.Undo();
        Assert.Null(Inked(Render(model.Pages[1].Content)));
        Assert.Equal(2, (await model.Pages[0].Content.ReadAnnotationsAsync()).Count);
        Assert.False(model.IsEdited);
    }

    [Fact]
    public async Task 암호가_걸린_문서에도_저장된다()
    {
        const string password = "test-1234";
        using var model = MakeModel(2, pdf => pdf.SecuritySettings.UserPassword = password, password);
        foreach (string kind in KindNames) await model.AddAnnotationAsync(model.Pages[1], Make(kind));
        byte[] data = Save(model);
        Assert.DoesNotContain("Hello", Encoding.Latin1.GetString(data), StringComparison.Ordinal);
        using var saved = Reopen(model, password);
        var annotations = await saved.Pages[1].Content.ReadAnnotationsAsync();
        Assert.Equal(KindNames.Length, annotations.Count);
        foreach (var (kind, read) in KindNames.Zip(annotations)) AssertSame(Make(kind), read);
        Assert.Equal(0, Difference(Render(model.Pages[1].Content), Render(saved.Pages[1].Content)));
    }

    [Fact]
    public async Task 주석을_고친_페이지를_복제하고_다른_문서로_보낸다()
    {
        using var model = MakeModel(1);
        foreach (string kind in KindNames) await model.AddAnnotationAsync(model.Pages[0], Make(kind));
        await model.DuplicateAsync([model.Pages[0]]);
        using var other = MakeModel(1);
        await other.ReceiveAsync(model, [model.Pages[0]], 1, false);
        var expected = Render(model.Pages[0].Content);
        foreach (var page in new[] { model.Pages[1].Content, other.Pages[1].Content })
        {
            var annotations = await page.ReadAnnotationsAsync();
            foreach (var (kind, read) in KindNames.Zip(annotations)) AssertSame(Make(kind), read);
            Assert.Equal(0, Difference(expected, Render(page)));
        }
        // 사본을 고쳐도 원래 페이지는 그대로다.
        await model.RemoveAnnotationAsync(model.Pages[1], (await model.Pages[1].Content.ReadAnnotationsAsync())[0]);
        Assert.Equal(0, Difference(expected, Render(model.Pages[0].Content)));
        using var saved = Reopen(model);
        Assert.Equal(KindNames.Length, (await saved.Pages[0].Content.ReadAnnotationsAsync()).Count);
        Assert.Equal(KindNames.Length - 1, (await saved.Pages[1].Content.ReadAnnotationsAsync()).Count);
    }

    /// <summary>다른 앱이 만든 것처럼 주석 사전을 직접 적는다.</summary>
    private static void AddRaw(SharpDocument document, string subtype, PdfRectangle rect, params (string Key, PdfItem Value)[] values)
    {
        var page = document.Pages[0];
        var annotation = new PdfDictionary(document);
        annotation.Elements.SetName("/Type", "/Annot");
        annotation.Elements.SetName("/Subtype", subtype);
        annotation.Elements["/Rect"] = rect;
        annotation.Elements.SetInteger("/F", 4);
        foreach (var (key, value) in values) annotation.Elements[key] = value;
        document.Internals.AddObject(annotation);
        if (page.Elements.GetArray("/Annots") is not { } list) page.Elements["/Annots"] = list = new PdfArray(document);
        list.Elements.Add(PdfSharp.Pdf.Advanced.PdfInternals.GetReference(annotation) ?? throw new InvalidOperationException());
    }

    private static PdfArray Numbers(SharpDocument document, params double[] values) => new(document, [.. values.Select(value => new PdfReal(value))]);

    [Fact]
    public async Task 다른_앱의_주석은_고친_것만_바꾼다()
    {
        using var model = MakeModel(1, pdf =>
        {
            AddRaw(pdf, "/Link", new PdfRectangle(new XRect(10, 10, 50, 20)), ("/Border", Numbers(pdf, 0, 0, 0)));
            AddRaw(pdf, "/Highlight", new PdfRectangle(new XRect(100, 500, 80, 20)), ("/C", Numbers(pdf, 1, 1, 0)), ("/Contents", new PdfString("형광", PdfStringEncoding.Unicode)),
                ("/QuadPoints", Numbers(pdf, 100, 520, 180, 520, 100, 500, 180, 500)));
            AddRaw(pdf, "/Square", new PdfRectangle(new XRect(100, 300, 100, 60)), ("/C", Numbers(pdf, 1, 0, 0)), ("/IC", Numbers(pdf, 0, 1, 0)), ("/Border", Numbers(pdf, 0, 0, 3)));
        });
        var page = model.Pages[0];
        var before = await page.Content.ReadAnnotationsAsync();
        var markup = Assert.IsType<MarkupAnnotation>(before[0]);
        Assert.Equal((Colors.Yellow, "형광"), (markup.Color, markup.Text));
        var square = Assert.IsType<ShapeAnnotation>(before[1]);
        Assert.Equal((ShapeKind.Rectangle, Colors.Red, Color.FromRgb(0, 255, 0), 3), (square.Shape, square.Color, square.Fill, square.Width));
        Assert.Equal(2, before.Count);

        await model.ChangeAnnotationAsync(page, markup, page, markup with { Color = Colors.Cyan });
        await model.ChangeAnnotationAsync(page, square, page, square with { Fill = null });
        using var saved = Reopen(model);
        var after = await saved.Pages[0].Content.ReadAnnotationsAsync();
        Assert.Equal(Colors.Cyan, Assert.Single(after.OfType<MarkupAnnotation>()).Color);
        Assert.Null(Assert.Single(after.OfType<ShapeAnnotation>()).Fill);
        var image = Render(saved.Pages[0].Content);
        Assert.Equal(0, Difference(Render(page.Content), image));
        Assert.Equal(0x00FFFFu, PixelAt(image, 140, 90));
        Assert.Equal(0xFFFFFFu, PixelAt(image, 150, 270));

        // 화면에서 다루지 않는 링크는 그대로 남는다.
        using var file = PdfReader.Open(new MemoryStream(Save(model)), PdfDocumentOpenMode.Modify);
        var annotations = file.Pages[0].Elements.GetArray("/Annots");
        Assert.NotNull(annotations);
        Assert.Equal(3, annotations.Elements.Count);
        Assert.Contains(annotations.Elements.OfType<PdfSharp.Pdf.Advanced.PdfReference>(),
            item => item.Value is PdfDictionary dictionary && dictionary.Elements.GetName("/Subtype") == "/Link");
    }

    [Fact]
    public async Task 주석을_제한한_문서는_고칠_수_없다()
    {
        using var model = MakeModel(1, pdf =>
        {
            pdf.SecuritySettings.OwnerPassword = "owner-1234";
            pdf.SecuritySettings.PermitAnnotations = false;
        });
        Assert.Throws<EditException>(model.RequireAnnotating);
        await Assert.ThrowsAsync<EditException>(() => model.AddAnnotationAsync(model.Pages[0], Make("사각형")));
        Assert.False(model.IsEdited);
    }

    [Fact]
    public async Task 용지에_맞춰도_고친_주석이_남는다()
    {
        using var model = MakeModel(1);
        await model.AddAnnotationAsync(model.Pages[0], Make("사각형"));
        await model.ResizeAsync([model.Pages[0]], new Size(800, 1200), true);
        var inked = Assert.NotNull(Inked(Render(model.Pages[0].Content)));
        Assert.InRange(inked.X, 198, 202);
        Assert.InRange(inked.Width, 238, 242);
    }

    [Fact]
    public void 너무_작은_도형은_만들지_않는다()
    {
        Assert.Null(AnnotationFactory.Shape(ShapeKind.Rectangle, new(10, 10), new(11, 90), Red, 2, null));
        Assert.Null(AnnotationFactory.Shape(ShapeKind.Arrow, new(10, 10), new(12, 11), Red, 2, null));
        Assert.Null(AnnotationFactory.Line(new(10, 10), new(12, 11), Red, 2));
        Assert.Null(AnnotationFactory.Straight(new(10, 10), new(12, 11), true, Red));
        var circle = AnnotationFactory.Shape(ShapeKind.Circle, new(100, 100), new(60, 170), Red, 2, null);
        Assert.NotNull(circle);
        Assert.Equal(new PdfRect(30, 100, 100, 170), circle.Bounds);
        Assert.False(circle.CanRotate);
        // 페이지 밖으로 나가지 않게 옮긴다.
        Assert.Equal(new PdfRect(0, 130, 70, 200), circle.MoveBy(new Vector(-200, 500)).ClampTo(new PdfRect(0, 0, 200, 200)).Bounds);
    }

    [Theory]
    [InlineData("/Helv 12 Tf 1 0 0 rg", 12, "#FFFF0000")]
    [InlineData("0 g /F1 9.5 Tf", 9.5, "#FF000000")]
    [InlineData("0 0 0 1 k /F1 0 Tf", 12, "#FF000000")]
    [InlineData("", 12, "#FF000000")]
    public void 다른_앱의_글자_모양을_읽는다(string appearance, double size, string color) =>
        Assert.Equal((size, color), (PdfDocument.ReadTextStyle(appearance).Size, PdfDocument.ReadTextStyle(appearance).Color.ToString()));
}
