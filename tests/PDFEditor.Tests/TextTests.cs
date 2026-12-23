using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using PDFEditor.Pdfium;

namespace PDFEditor.Tests;

/// <summary>본문 글자 읽기, 찾기, 선택.</summary>
public sealed class TextTests
{
    /// <summary>개체 내용을 차례로 이어 PDF를 만든다. 첫 개체가 문서 목록(Catalog)이다.</summary>
    internal static byte[] Build(params string[] objects)
    {
        var text = new StringBuilder("%PDF-1.7\n");
        List<int> offsets = [];
        for (int index = 0; index < objects.Length; index++)
        {
            offsets.Add(text.Length);
            text.Append(CultureInfo.InvariantCulture, $"{index + 1} 0 obj\n{objects[index]}\nendobj\n");
        }
        int start = text.Length;
        text.Append(CultureInfo.InvariantCulture, $"xref\n0 {objects.Length + 1}\n0000000000 65535 f \n");
        foreach (int offset in offsets) text.Append(CultureInfo.InvariantCulture, $"{offset:D10} 00000 n \n");
        text.Append(CultureInfo.InvariantCulture, $"trailer\n<</Size {objects.Length + 1}/Root 1 0 R>>\nstartxref\n{start}\n%%EOF\n");
        return Encoding.Latin1.GetBytes(text.ToString());
    }

    internal static string Stream(string content) => $"<</Length {content.Length}>>stream\n{content}\nendstream";

    /// <summary>두 줄의 글자가 있는 300 × 200 페이지.</summary>
    private static PdfDocument MakeDocument(string page = "") => PdfDocument.Open(Build(
        "<</Type/Catalog/Pages 2 0 R>>",
        "<</Type/Pages/Kids[3 0 R]/Count 1>>",
        $"<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 200]/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>{page}>>",
        Stream("BT /F1 20 Tf 40 150 Td (Hello World) Tj 0 -40 Td (second line) Tj ET"),
        "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>"));

    [Fact]
    public void 글자와_자리를_읽어_띄어쓰기와_대소문자를_무시하고_찾는다()
    {
        using var document = MakeDocument();
        var text = document.ReadText(0);
        Assert.Contains("Hello World", text.Text, StringComparison.Ordinal);
        var match = Assert.Single(text.Find("LOWORLD"));
        Assert.Equal("lo World", text.Text[match.Start..match.End]);
        var box = Assert.Single(text.RectsOf(match.Start, match.End));
        Assert.InRange(box.Left, 70, 95);
        Assert.InRange(box.Right, 135, 160);
        Assert.InRange(box.Bottom, 140, 152);
        Assert.InRange(box.Top, 160, 178);
        Assert.Empty(text.Find("  "));
        Assert.Empty(text.Find("없는 말"));
        // 줄이 바뀌어도 이어서 찾고, 줄마다 표시한다.
        var across = Assert.Single(text.Find("world second"));
        Assert.Equal(2, text.RectsOf(across.Start, across.End).Count);
        Assert.True(document.CanCopy);
    }

    [Fact]
    public void 글자마다_공백이_있는_한글도_찾는다()
    {
        const string source = "성명: 박 길 호\r\n박길호 박 길\r\n호";
        var text = new PageText(source, new PdfRect[source.Length]);
        Assert.Equal(["박 길 호", "박길호", "박 길\r\n호"], text.Find(" 박길호").Select(range => source[range.Start..range.End]));
        Assert.Equal(["aa", "aa"], new PageText("aaaaa", new PdfRect[5]).Find("AA").Select(range => "aaaaa"[range.Start..range.End]));
    }

    [Theory]
    [InlineData(0, "1 0 0 1 60 100")]
    [InlineData(1, "0 1 -1 0 100 60")]
    [InlineData(2, "-1 0 0 -1 200 100")]
    [InlineData(3, "0 -1 1 0 100 180")]
    public void 글줄의_방향과_페이지의_회전에_관계없이_고른다(int turns, string matrix)
    {
        using var document = PdfDocument.Open(Build(
            "<</Type/Catalog/Pages 2 0 R>>",
            "<</Type/Pages/Kids[3 0 R]/Count 1>>",
            $"<</Type/Page/Parent 2 0 R/MediaBox[0 0 300 200]/CropBox[20 10 260 190]/Rotate {turns * 90}/Contents 4 0 R/Resources<</Font<</F1 5 0 R>>>>>>",
            Stream($"BT /F1 20 Tf {matrix} Tm (Hello World) Tj ET"),
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>"));
        var content = document.Pages[0];
        var facts = document.ReadFacts(0);
        var text = document.ReadText(0);
        var match = Assert.Single(text.Find("World"));
        var box = Assert.Single(text.RectsOf(match.Start, match.End));
        var toScreen = content.ToScreen(facts.Boxes, new Rect(content.Size));
        // 시계 방향으로 돌린 페이지에서 반대로 돌아간 글은 화면에서 똑바로 보인다.
        var shown = new Rect(toScreen.Transform(new Point(box.Left, box.Bottom)), toScreen.Transform(new Point(box.Right, box.Top)));
        Assert.True(shown.Width > shown.Height * 1.5, $"{shown}");
        Assert.True(new Rect(content.Size).Contains(shown));
        toScreen.Invert();
        Point At(double x, double y) => toScreen.Transform(new Point(x, y));
        double middle = shown.Y + shown.Height / 2;
        Assert.InRange(text.IndexAt(At(shown.X + shown.Width / 2, middle)) ?? -1, match.Start, match.End - 1);
        Assert.Equal(match.End, text.CaretAt(At(shown.Right + 30, middle)));
        Assert.Equal(match.Start, text.CaretAt(At(shown.Left + 1, middle)));
    }
    [Fact]
    public void 낱말과_줄을_고른다()
    {
        using var document = MakeDocument();
        var text = document.ReadText(0);
        int index = text.Text.IndexOf("World", StringComparison.Ordinal) + 2;
        var word = text.WordAt(index);
        Assert.Equal("World", text.Text[word.Start..word.End]);
        var line = text.LineAt(index);
        Assert.Equal("Hello World", text.Text[line.Start..line.End].Trim());
    }

    [Fact]
    public void 글자가_없는_페이지는_빈_본문이다()
    {
        using var blank = PdfDocument.CreateBlank();
        var text = blank.ReadText(0);
        Assert.Equal("", text.Text);
        Assert.Equal(0, text.CaretAt(new Point(10, 10)));
        Assert.Empty(text.RectsOf(0, 10));
    }
}
