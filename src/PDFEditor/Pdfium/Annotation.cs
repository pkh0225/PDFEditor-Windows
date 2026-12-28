using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PDFEditor.Pdfium;

/// <summary>주석 목록에서 나누는 종류.</summary>
public enum AnnotationKind
{
    Text,
    Note,
    Markup,
    Shape,
    Ink,
    Image,
    Other,
}

/// <summary>크기를 조절할 수 있는 도형. 이름은 맥용이 파일에 적는 값과 이어진다.</summary>
public enum ShapeKind
{
    Rectangle,
    RoundedRectangle,
    Circle,
    Ellipse,
    Arrow,
}

/// <summary>선을 긋는 도구의 종류. 형광펜과 밑줄도 PDF에는 선으로 저장된다.</summary>
public enum InkRole
{
    Pen,
    Highlight,
    Underline,
}

/// <summary>경로 한 조각. M은 이동, L은 직선, C는 곡선(A·B가 제어점, C가 끝점), Z는 닫기다.</summary>
public readonly record struct PathStep(char Kind, Point A, Point B = default, Point C = default);

/// <summary>주석을 그리는 경로 하나. 화면과 PDF에 같은 경로를 써서 모양이 달라지지 않게 한다.</summary>
/// <param name="IsRound">선 끝과 꺾인 곳을 둥글게 그린다.</param>
public sealed record ArtPath(IReadOnlyList<PathStep> Steps, Color? Stroke, double Width, Color? Fill, bool IsRound = false);

/// <summary>
/// 페이지에 있는 주석 하나. 좌표는 회전 전의 PDF 좌표(왼쪽 아래 원점, pt)다.
/// 바뀌지 않는 값이므로 편집하면 새 객체가 된다.
/// </summary>
public abstract record Annotation
{
    /// <summary>파일에 있던 주석이면 그 순서. 새로 만들었으면 null이다.</summary>
    public int? Origin { get; init; }

    public abstract AnnotationKind Kind { get; }

    /// <summary>회전까지 반영해 둘러싸는 영역.</summary>
    public abstract PdfRect Bounds { get; }

    /// <summary>목록에 보여 줄 내용.</summary>
    public virtual string Text => "";

    /// <summary>끌어서 옮길 수 있는가. 본문 글자에 붙은 표시는 옮기지 않는다.</summary>
    public virtual bool CanMove => true;

    /// <summary>더블클릭으로 내용이나 스타일을 고칠 수 있는가.</summary>
    public virtual bool CanEdit => true;

    /// <summary>다른 페이지로 옮길 수 있는가. 모양을 다시 만들 수 있는 주석만 가능하다.</summary>
    public virtual bool CanChangePage => CanMove;

    /// <summary>페이지 좌표의 경로들.</summary>
    public virtual IReadOnlyList<ArtPath> Art => [];

    public abstract Annotation MoveBy(Vector offset);

    /// <summary>페이지 좌표 <paramref name="point"/>를 눌렀을 때 이 주석이 잡히는가.</summary>
    public virtual bool IsHit(Point point, double tolerance)
    {
        var box = Bounds;
        return point.X >= box.Left - tolerance && point.X <= box.Right + tolerance
            && point.Y >= box.Bottom - tolerance && point.Y <= box.Top + tolerance;
    }

    protected static double Distance(Point point, Point start, Point end)
    {
        var line = end - start;
        double along = line.LengthSquared == 0 ? 0 : Math.Clamp((point - start) * line / line.LengthSquared, 0, 1);
        return (point - (start + line * along)).Length;
    }

    /// <summary><paramref name="original"/>에서 위치만 바뀌었는가. 그러면 파일의 모양을 그대로 두고 자리만 옮긴다.</summary>
    internal virtual bool IsMovedFrom(Annotation original) => false;

    /// <summary>영역이 <paramref name="limit"/> 밖으로 나가지 않게 옮긴다. 더 크면 왼쪽 아래를 맞춘다.</summary>
    public Annotation ClampTo(PdfRect limit)
    {
        var bounds = Bounds;
        double x = Math.Min(Math.Max(bounds.Left, limit.Left), Math.Max(limit.Right - bounds.Width, limit.Left)) - bounds.Left;
        double y = Math.Min(Math.Max(bounds.Bottom, limit.Bottom), Math.Max(limit.Top - bounds.Height, limit.Bottom)) - bounds.Bottom;
        return x == 0 && y == 0 ? this : MoveBy(new Vector(x, y));
    }

    protected static PdfRect Offset(PdfRect box, Vector offset) =>
        new(box.Left + offset.X, box.Bottom + offset.Y, box.Right + offset.X, box.Top + offset.Y);

    protected static bool HasSameSize(PdfRect a, PdfRect b) =>
        Math.Abs(a.Width - b.Width) < 0.001 && Math.Abs(a.Height - b.Height) < 0.001;

    /// <summary>중심이 원점인 좌표를 <paramref name="radians"/>만큼 시계 반대 방향으로 돌려 <paramref name="center"/>로 옮긴다.</summary>
    internal static Point Turn(Point local, double radians, Point center)
    {
        var (sin, cos) = Math.SinCos(radians);
        return new Point(center.X + local.X * cos - local.Y * sin, center.Y + local.X * sin + local.Y * cos);
    }

    protected static ArtPath Turn(ArtPath path, double radians, Point center) => path with
    {
        Steps = [.. path.Steps.Select(step => step with
        {
            A = Turn(step.A, radians, center),
            B = Turn(step.B, radians, center),
            C = Turn(step.C, radians, center),
        })],
    };

    protected static PdfRect Around(Point center, Size size, double radians)
    {
        var (sin, cos) = Math.SinCos(radians);
        double width = size.Width * Math.Abs(cos) + size.Height * Math.Abs(sin);
        double height = size.Width * Math.Abs(sin) + size.Height * Math.Abs(cos);
        return new PdfRect(center.X - width / 2, center.Y - height / 2, center.X + width / 2, center.Y + height / 2);
    }

    protected static Point CenterOf(PdfRect box) => new((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);
}

/// <param name="Turns">돌아간 페이지에서도 똑바로 보이도록 시계 반대 방향으로 돌린 90° 횟수.</param>
/// <param name="Outline">글자 모양의 경로(중심이 원점). 파일에서 읽은 텍스트는 고치기 전까지 null이다.</param>
public sealed record TextAnnotation(
    PdfRect Box, string Content, Color Color, double FontSize, int Turns, IReadOnlyList<PathStep>? Outline) : Annotation
{
    /// <summary>워터마크와 페이지 번호의 불투명도(0~1). 보통 텍스트면 null이다.</summary>
    public double? LabelOpacity { get; init; }

    public override AnnotationKind Kind => AnnotationKind.Text;
    public override PdfRect Bounds => Box;
    public override string Text => Content;

    public override IReadOnlyList<ArtPath> Art => Outline is null
        ? [] : [Turn(new ArtPath(Outline, null, 0, Shown), Turns * Math.PI / 2, CenterOf(Box))];

    private Color Shown => Color.FromArgb((byte)Math.Round(Math.Clamp(LabelOpacity ?? 1, 0, 1) * 255), Color.R, Color.G, Color.B);

    public override Annotation MoveBy(Vector offset) => this with { Box = Offset(Box, offset) };

    internal override bool IsMovedFrom(Annotation original) =>
        original is TextAnnotation other && HasSameSize(Box, other.Box) && this with { Box = other.Box, Outline = other.Outline } == other;
}

public sealed record NoteAnnotation(PdfRect Box, string Content, Color Color, int Turns) : Annotation
{
    public const double Side = 28;

    public override AnnotationKind Kind => AnnotationKind.Note;
    public override PdfRect Bounds => Box;
    public override string Text => Content;

    /// <summary>말풍선 그림. 어두운 색에는 흰 줄을, 밝은 색에는 검은 줄을 긋는다.</summary>
    public override IReadOnlyList<ArtPath> Art
    {
        get
        {
            double scale = Math.Min(Box.Width, Box.Height) / Side;
            Point At(double x, double y) => new(x * scale, y * scale);
            bool isDark = Color.R * 0.3 + Color.G * 0.59 + Color.B * 0.11 < 140;
            var line = isDark ? Colors.White : Color.FromRgb(40, 40, 40);
            PathStep[] bubble =
            [
                new('M', At(-12, 11)), new('L', At(12, 11)), new('L', At(12, -6)), new('L', At(-2, -6)),
                new('L', At(-7, -12)), new('L', At(-7, -6)), new('L', At(-12, -6)), new('Z', default),
            ];
            PathStep[] lines =
            [
                new('M', At(-8, 6)), new('L', At(8, 6)), new('M', At(-8, 2.5)), new('L', At(8, 2.5)),
                new('M', At(-8, -1)), new('L', At(3, -1)),
            ];
            var edge = Color.FromRgb((byte)(Color.R * 0.55), (byte)(Color.G * 0.55), (byte)(Color.B * 0.55));
            double angle = Turns * Math.PI / 2;
            return
            [
                Turn(new ArtPath(bubble, edge, scale, Color, true), angle, CenterOf(Box)),
                Turn(new ArtPath(lines, line, 1.4 * scale, null, true), angle, CenterOf(Box)),
            ];
        }
    }

    public override Annotation MoveBy(Vector offset) => this with { Box = Offset(Box, offset) };

    internal override bool IsMovedFrom(Annotation original) =>
        original is NoteAnnotation other && HasSameSize(Box, other.Box) && this with { Box = other.Box } == other;
}

/// <summary>손글씨, 직선, 형광펜, 밑줄.</summary>
public sealed record InkAnnotation(
    PdfRect Box, IReadOnlyList<IReadOnlyList<Point>> Strokes, Color Color, double Width, InkRole Role) : Annotation
{
    public override AnnotationKind Kind => Role == InkRole.Pen ? AnnotationKind.Ink : AnnotationKind.Markup;
    public override PdfRect Bounds => Box;

    public override IReadOnlyList<ArtPath> Art =>
    [
        .. Strokes.Where(stroke => stroke.Count > 0).Select(stroke => new ArtPath(
            [.. stroke.Select((point, index) => new PathStep(index == 0 ? 'M' : 'L', point))], Color, Width, null, true)),
    ];

    /// <summary>대각선은 영역이 넓어 뒤의 주석을 가리므로 선 가까이를 눌렀을 때만 잡는다.</summary>
    public override bool IsHit(Point point, double tolerance) => Strokes.Any(stroke =>
        Enumerable.Range(0, Math.Max(stroke.Count - 1, 0)).Any(index => Distance(point, stroke[index], stroke[index + 1]) <= Width / 2 + tolerance));

    public override Annotation MoveBy(Vector offset) => this with
    {
        Box = Offset(Box, offset),
        Strokes = [.. Strokes.Select(stroke => (IReadOnlyList<Point>)[.. stroke.Select(point => point + offset)])],
    };
}

/// <summary>본문 글자에 붙은 형광펜·밑줄·취소선. 색만 바꿀 수 있다.</summary>
/// <param name="Quads">줄마다 글을 읽는 방향으로 왼쪽 위, 오른쪽 위, 왼쪽 아래, 오른쪽 아래.</param>
public sealed record MarkupAnnotation(int Subtype, PdfRect Box, IReadOnlyList<Point[]> Quads, Color Color, string Content) : Annotation
{
    public override AnnotationKind Kind => AnnotationKind.Markup;
    public override PdfRect Bounds => Box;
    public override string Text => Content;
    public override bool CanMove => false;
    public override Annotation MoveBy(Vector offset) => this;

    /// <summary>여러 줄이면 줄 사이의 빈 곳은 잡지 않는다.</summary>
    public override bool IsHit(Point point, double tolerance) => Quads.Count == 0
        ? base.IsHit(point, tolerance)
        : Quads.Any(quad => point.X >= quad.Min(corner => corner.X) - tolerance && point.X <= quad.Max(corner => corner.X) + tolerance
            && point.Y >= quad.Min(corner => corner.Y) - tolerance && point.Y <= quad.Max(corner => corner.Y) + tolerance);

    /// <summary>형광펜은 파일에서 글자와 곱해 그리지만, 화면에 잠깐 직접 그릴 때는 같은 색이 되는 반투명으로 칠한다.</summary>
    public override IReadOnlyList<ArtPath> Art => Subtype switch
    {
        NativeMethods.AnnotationHighlight => [.. Quads.Select(quad => new ArtPath(
            [new('M', quad[0]), new('L', quad[1]), new('L', quad[3]), new('L', quad[2]), new('Z', default)], null, 0, Translucent))],
        NativeMethods.AnnotationUnderline => [.. Quads.Select(Underline)],
        _ => [],
    };

    private Color Translucent
    {
        get
        {
            var color = Color.A == byte.MaxValue ? AnnotationFactory.Deepen(Color) : Color;
            color.A = AnnotationFactory.HighlightAlpha;
            return color;
        }
    }

    private ArtPath Underline(Point[] quad)
    {
        var up = quad[0] - quad[2];
        double width = Math.Clamp(up.Length / 16, 0.75, 3);
        // 굵기가 주석 영역 밖으로 나가 잘리지 않게 안쪽으로 올린다.
        var shift = up.Length > 0 ? up / up.Length * (width / 2) : default;
        return new ArtPath([new('M', quad[2] + shift), new('L', quad[3] + shift)], Color.FromRgb(Color.R, Color.G, Color.B), width, null);
    }
}

/// <summary>모서리로 크기를, 손잡이로 회전을 바꿀 수 있는 주석.</summary>
public abstract record BoxAnnotation : Annotation
{
    public required Point Center { get; init; }

    /// <summary>회전하기 전의 크기.</summary>
    public required Size Size { get; init; }

    /// <summary>시계 반대 방향 라디안.</summary>
    public double Rotation { get; init; }

    public virtual bool CanRotate => true;

    public override PdfRect Bounds => Around(Center, Size, Rotation);

    /// <summary>왼쪽 아래, 오른쪽 아래, 오른쪽 위, 왼쪽 위.</summary>
    public Point[] Corners()
    {
        double x = Size.Width / 2;
        double y = Size.Height / 2;
        return [At(-x, -y), At(x, -y), At(x, y), At(-x, y)];
        Point At(double left, double up) => Turn(new Point(left, up), Rotation, Center);
    }

    public override bool IsHit(Point point, double tolerance)
    {
        var local = ToLocal(point);
        return Math.Abs(local.X) <= Size.Width / 2 + tolerance && Math.Abs(local.Y) <= Size.Height / 2 + tolerance;
    }

    /// <summary>중심이 원점이고 회전하기 전인 좌표.</summary>
    protected Point ToLocal(Point point) => Turn((Point)(point - Center), -Rotation, default);

    /// <summary>위쪽 변에서 <paramref name="distance"/>만큼 떨어진 회전 손잡이.</summary>
    public Point RotateHandle(double distance) => Turn(new Point(0, Size.Height / 2 + distance), Rotation, Center);

    /// <summary>중심을 유지하고 비율대로 키운다.</summary>
    public abstract BoxAnnotation Scale(double factor);

    protected static Size Scale(Size size, double factor, double minimum) =>
        new(Math.Max(size.Width * factor, minimum), Math.Max(size.Height * factor, minimum));

    public override Annotation MoveBy(Vector offset) => this with { Center = Center + offset };

    internal override bool IsMovedFrom(Annotation original) =>
        original is BoxAnnotation other && this with { Center = other.Center } == other;
}

/// <summary>사각형, 원, 타원, 화살표.</summary>
/// <param name="Start">화살표의 시작. 중심이 원점이고 회전하기 전이다.</param>
public sealed record ShapeAnnotation(ShapeKind Shape, Point Start, Point End, Color Color, Color? Fill, double Width) : BoxAnnotation
{
    /// <summary>원호를 3차 곡선으로 그릴 때의 제어점 비율.</summary>
    private const double Arc = 0.5522847498;

    public override AnnotationKind Kind => AnnotationKind.Shape;

    public override bool IsHit(Point point, double tolerance) => Shape == ShapeKind.Arrow
        ? Distance(ToLocal(point), Start, End) <= Width * 2 + tolerance + 2 : base.IsHit(point, tolerance);

    /// <summary>원은 돌려도 모양이 같다.</summary>
    public override bool CanRotate => Shape != ShapeKind.Circle;

    public override IReadOnlyList<ArtPath> Art => [.. LocalArt().Select(path => Turn(path, Rotation, Center))];

    private IEnumerable<ArtPath> LocalArt()
    {
        double width = Math.Max(Width, 0.5);
        if (Shape == ShapeKind.Arrow)
        {
            if (Arrow(Start, End, width) is not { } arrow) yield break;
            yield return new ArtPath([new('M', Start), new('L', arrow.Base)], Color, width, null, true);
            yield return new ArtPath([new('M', arrow.Left), new('L', End), new('L', arrow.Right), new('Z', default)], Color, width, Fill);
            yield break;
        }
        double x = (Size.Width - width) / 2;
        double y = (Size.Height - width) / 2;
        if (x <= 0 || y <= 0) yield break;
        double radius = Math.Min(Math.Max(Math.Min(Size.Width, Size.Height) * 0.2 - width / 2, 1), Math.Min(x, y));
        yield return new ArtPath(Shape switch
        {
            ShapeKind.Rectangle => [new('M', new(-x, -y)), new('L', new(x, -y)), new('L', new(x, y)), new('L', new(-x, y)), new('Z', default)],
            ShapeKind.RoundedRectangle => Rounded(x, y, radius, radius),
            _ => Rounded(x, y, x, y),
        }, Color, width, Fill);
    }

    private static PathStep[] Rounded(double x, double y, double rx, double ry)
    {
        double cx = rx * (1 - Arc);
        double cy = ry * (1 - Arc);
        return
        [
            new('M', new(-x + rx, -y)),
            new('L', new(x - rx, -y)), new('C', new(x - cx, -y), new(x, -y + cy), new(x, -y + ry)),
            new('L', new(x, y - ry)), new('C', new(x, y - cy), new(x - cx, y), new(x - rx, y)),
            new('L', new(-x + rx, y)), new('C', new(-x + cx, y), new(-x, y - cy), new(-x, y - ry)),
            new('L', new(-x, -y + ry)), new('C', new(-x, -y + cy), new(-x + cx, -y), new(-x + rx, -y)),
            new('Z', default),
        ];
    }

    /// <summary>세모 촉의 밑변. 자루는 여기에서 끝난다. 너무 짧으면 null.</summary>
    private static (Point Base, Point Left, Point Right)? Arrow(Point start, Point end, double width)
    {
        var direction = end - start;
        double length = direction.Length;
        if (length < 4) return null;
        direction /= length;
        double head = Math.Min(Math.Max(width * 4.5, 14), length * 0.5);
        var normal = new Vector(-direction.Y, direction.X) * (head * 0.5);
        var root = end - direction * head;
        return (root, root + normal, root - normal);
    }

    /// <summary>촉과 선 굵기가 상자 안에 들어오게 크기를 다시 잡는다.</summary>
    internal ShapeAnnotation FitArrow()
    {
        if (Shape != ShapeKind.Arrow || Arrow(Start, End, Width) is not { } arrow) return this;
        double pad = Width / 2 + 2;
        Point[] points = [Start, End, arrow.Left, arrow.Right];
        return this with
        {
            Size = new Size(
                (Math.Max(points.Max(point => Math.Abs(point.X)), 6) + pad) * 2,
                (Math.Max(points.Max(point => Math.Abs(point.Y)), 6) + pad) * 2),
        };
    }

    public override BoxAnnotation Scale(double factor)
    {
        var size = Scale(Size, factor, 12);
        double applied = Size.Width > 0 ? size.Width / Size.Width : factor;
        return (this with
        {
            Size = size,
            Start = new Point(Start.X * applied, Start.Y * applied),
            End = new Point(End.X * applied, End.Y * applied),
        }).FitArrow();
    }
}

/// <summary>페이지에 올릴 그림. JPEG 원본이 있으면 다시 압축하지 않고 저장한다.</summary>
public sealed record AnnotationPicture(BitmapSource Image, byte[]? Jpeg);

/// <summary>이미지와 서명.</summary>
/// <param name="Picture">파일에서 읽은 이미지는 고치기 전까지 null이다.</param>
public sealed record ImageAnnotation(AnnotationPicture? Picture) : BoxAnnotation
{
    public override AnnotationKind Kind => AnnotationKind.Image;
    public override bool CanEdit => false;

    public override BoxAnnotation Scale(double factor) => this with { Size = Scale(Size, factor, 16) };

    internal override bool IsMovedFrom(Annotation original) =>
        original is ImageAnnotation other && this with { Center = other.Center, Picture = other.Picture } == other;
}

/// <summary>내용을 해석하지 않는 주석. 페이지 안에서 옮기거나 지울 수만 있다.</summary>
public sealed record FileAnnotation(PdfRect Box, AnnotationKind Category, string Content) : Annotation
{
    public override AnnotationKind Kind => Category;
    public override PdfRect Bounds => Box;
    public override string Text => Content;
    public override bool CanEdit => false;
    public override bool CanChangePage => false;
    public override Annotation MoveBy(Vector offset) => this with { Box = Offset(Box, offset) };

    internal override bool IsMovedFrom(Annotation original) =>
        original is FileAnnotation other && HasSameSize(Box, other.Box) && this with { Box = other.Box } == other;
}
