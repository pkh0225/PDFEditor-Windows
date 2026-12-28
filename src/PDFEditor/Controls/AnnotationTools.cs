using System.Windows;
using System.Windows.Media;
using PDFEditor.Pdfium;

namespace PDFEditor.Controls;

/// <summary>페이지에서 마우스로 할 일.</summary>
public enum EditTool
{
    Select,
    Text,
    Draw,
    Line,
    Arrow,
    Rectangle,
    RoundedRectangle,
    Circle,
    Ellipse,
    Highlight,
    Underline,
    Note,
    Signature,
    Image,
}

/// <summary>새로 만들 주석의 기본 스타일. 이미 만든 주석에는 영향을 주지 않는다.</summary>
public sealed class AnnotationStyle
{
    public Color TextColor { get; set; } = Colors.Black;
    public double TextSize { get; set; } = 16;
    public Color InkColor { get; set; } = Palette.Find("파랑");
    public double InkWidth { get; set; } = 2.5;
    /// <summary>도형 안쪽 색. null이면 채우지 않는다.</summary>
    public Color? Fill { get; set; }
    public Color MarkupColor { get; set; } = Palette.Find("빨강");

    /// <summary>도구를 썼을 때 칠해질 색.</summary>
    public Color ColorOf(EditTool tool) => tool switch
    {
        EditTool.Draw or EditTool.Line or EditTool.Arrow or EditTool.Rectangle or EditTool.RoundedRectangle
            or EditTool.Circle or EditTool.Ellipse => InkColor,
        EditTool.Highlight or EditTool.Underline or EditTool.Note => MarkupColor,
        _ => TextColor,
    };

    /// <summary>끌어서 만드는 도구가 시작점과 끝점으로 만들 주석. 너무 작으면 null.</summary>
    internal Annotation? Make(EditTool tool, Point start, Point end) => tool switch
    {
        EditTool.Line => AnnotationFactory.Line(start, end, InkColor, InkWidth),
        EditTool.Arrow => AnnotationFactory.Shape(ShapeKind.Arrow, start, end, InkColor, InkWidth, Fill),
        EditTool.Rectangle => AnnotationFactory.Shape(ShapeKind.Rectangle, start, end, InkColor, InkWidth, Fill),
        EditTool.RoundedRectangle => AnnotationFactory.Shape(ShapeKind.RoundedRectangle, start, end, InkColor, InkWidth, Fill),
        EditTool.Circle => AnnotationFactory.Shape(ShapeKind.Circle, start, end, InkColor, InkWidth, Fill),
        EditTool.Ellipse => AnnotationFactory.Shape(ShapeKind.Ellipse, start, end, InkColor, InkWidth, Fill),
        EditTool.Highlight => AnnotationFactory.Straight(start, end, false, MarkupColor),
        EditTool.Underline => AnnotationFactory.Straight(start, end, true, MarkupColor),
        _ => null,
    };
}

/// <summary>고를 수 있는 색과 크기. 맥용과 같다.</summary>
public static class Palette
{
    public static readonly IReadOnlyList<(string Name, Color Color)> Colors =
    [
        Make("검정", 0, 0, 0), Make("회색", 0.5, 0.5, 0.5), Make("빨강", 0.90, 0.15, 0.15), Make("주황", 0.97, 0.55, 0.10),
        Make("초록", 0.15, 0.65, 0.25), Make("파랑", 0.10, 0.25, 0.85), Make("보라", 0.55, 0.25, 0.80), Make("분홍", 0.95, 0.35, 0.65),
        Make("흰색", 1, 1, 1), Make("노랑", 0.98, 0.82, 0.12), Make("하늘", 0.20, 0.62, 0.92), Make("갈색", 0.55, 0.35, 0.18),
        Make("남색", 0.12, 0.22, 0.48), Make("연두", 0.55, 0.78, 0.18), Make("청록", 0.10, 0.62, 0.58), Make("자주", 0.62, 0.16, 0.38),
    ];

    public static readonly IReadOnlyList<double> TextSizes = [10, 12, 14, 16, 20, 24, 32, 48];
    public static readonly IReadOnlyList<double> LineWidths = [1, 2.5, 4, 6, 9, 14];

    private static (string, Color) Make(string name, double r, double g, double b) =>
        (name, Color.FromRgb((byte)Math.Round(r * 255), (byte)Math.Round(g * 255), (byte)Math.Round(b * 255)));

    public static Color Find(string name) => Colors.First(item => item.Name == name).Color;

    /// <summary>목록에 없는 현재 값도 고를 수 있게 끼워 넣는다.</summary>
    public static IReadOnlyList<double> With(IReadOnlyList<double> sizes, double current) =>
        sizes.Contains(current) ? sizes : [.. sizes.Append(current).Order()];
}

/// <summary>문서 화면이 <see cref="PdfView"/>에서 한 주석 편집을 처리한다. 페이지는 순서로 나타낸다.</summary>
public interface IAnnotationHost
{
    AnnotationStyle Style { get; }

    /// <summary>주석을 만들고 고칠 수 있는가.</summary>
    bool CanAnnotate { get; }

    /// <summary>텍스트, 메모, 이미지, 서명 도구로 페이지의 한 곳을 눌렀다.</summary>
    Task PlaceAsync(int page, Point point);

    /// <summary>주석들을 넣는다. 여러 페이지에 걸쳐도 한 번에 되돌릴 수 있다.</summary>
    Task AddAsync(IReadOnlyList<(int Page, Annotation Annotation)> added);

    /// <summary>글자 정보가 없는 스캔 페이지에서 글자를 고르려 한다. 처음이면 읽을지 묻는다.</summary>
    /// <returns>이제 그 페이지의 글자를 쓸 수 있으면 true.</returns>
    Task<bool> ReadScanAsync(int page);

    Task ChangeAsync(int page, Annotation annotation, int target, Annotation changed);

    /// <summary>주석을 더블클릭했다.</summary>
    Task EditAsync(int page, Annotation annotation);

    Task DeleteAsync(int page, Annotation annotation);

    /// <summary>고른 주석이 없을 때 Delete를 눌렀다.</summary>
    Task DeletePageAsync();

    void CancelTool();

    /// <summary>양식 칸을 채울 수 있는가.</summary>
    bool CanFill { get; }

    void SetField(int page, FormField field, FieldValue value);
}
