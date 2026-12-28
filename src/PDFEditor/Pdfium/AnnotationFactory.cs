using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PDFEditor.Pdfium;

/// <summary>새 주석을 만든다. 크기와 여백은 맥용과 같다. 글자를 배치하므로 UI 스레드에서 부른다.</summary>
public static class AnnotationFactory
{
    public const double HighlightWidth = 20;
    public const double UnderlineWidth = 2;
    /// <summary>형광펜의 투명도(0.55).</summary>
    public const byte HighlightAlpha = 140;

    private const double InkPadding = 14;
    private const double MaximumTextWidth = 480;
    /// <summary>페이지 번호와 페이지 아래쪽 사이의 간격.</summary>
    private const double LabelMargin = 24;
    private static readonly Size TextPadding = new(6, 4);
    private static readonly Typeface TextFace = new("Segoe UI, Malgun Gothic");

    // ---- 텍스트와 메모 ----

    /// <param name="topLeft">화면에서 봤을 때 왼쪽 위가 될 페이지 좌표.</param>
    /// <param name="turns">페이지가 시계 방향으로 돌아간 90° 횟수.</param>
    public static TextAnnotation Text(string text, Point topLeft, int turns, Color color, double fontSize)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        turns &= 3;
        var (outline, size) = Layout(text, fontSize);
        return new TextAnnotation(Below(topLeft, size, turns), text, color, fontSize, turns, outline);
    }

    /// <summary>워터마크나 페이지 번호. 회전한 페이지에서도 화면에 보이는 방향을 기준으로 놓는다.</summary>
    /// <param name="isAtBottom">가운데 대신 아래쪽 가운데에 놓는다.</param>
    public static TextAnnotation Label(string text, PdfRect visible, int turns, double fontSize, double opacity, bool isAtBottom)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        turns &= 3;
        var (outline, size) = Layout(text, fontSize);
        double shownHeight = (turns & 1) == 0 ? visible.Height : visible.Width;
        double below = isAtBottom ? Math.Max(shownHeight / 2 - LabelMargin - size.Height / 2, 0) : 0;
        var middle = new Point((visible.Left + visible.Right) / 2, (visible.Bottom + visible.Top) / 2);
        var center = Annotation.Turn(new Point(0, -below), turns * Math.PI / 2, middle);
        return new TextAnnotation(Around(center, size, turns), text, Colors.Black, fontSize, turns, outline) { LabelOpacity = opacity };
    }

    private static PdfRect Around(Point center, Size size, int turns)
    {
        double width = (turns & 1) == 0 ? size.Width : size.Height;
        double height = (turns & 1) == 0 ? size.Height : size.Width;
        return new PdfRect(center.X - width / 2, center.Y - height / 2, center.X + width / 2, center.Y + height / 2);
    }

    /// <summary>왼쪽 위 자리를 유지하고 내용과 스타일을 바꾼다. 워터마크와 페이지 번호는 가운데를 유지한다.</summary>
    public static TextAnnotation Restyle(TextAnnotation annotation, string text, Color color, double fontSize)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (annotation.LabelOpacity is not null)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(text);
            var (outline, size) = Layout(text, fontSize);
            var box = annotation.Box;
            var center = new Point((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);
            return annotation with { Box = Around(center, size, annotation.Turns), Content = text, Color = color, FontSize = fontSize, Outline = outline };
        }
        return Text(text, TopLeft(annotation.Box, annotation.Turns), annotation.Turns, color, fontSize) with { Origin = annotation.Origin };
    }

    /// <summary>파일에서 읽은 텍스트를 다시 그릴 수 있게 글자 모양을 만든다.</summary>
    public static Annotation Prepare(Annotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        if (annotation is not TextAnnotation { Outline: null } text || string.IsNullOrWhiteSpace(text.Content)) return annotation;
        var (outline, size) = Layout(text.Content, text.FontSize);
        if (text.LabelOpacity is not null) return text with { Outline = outline };
        // 다른 앱이 만든 상자는 크기가 다를 수 있으므로 상자의 왼쪽 위에 맞춰 놓는다.
        bool isSideways = (text.Turns & 1) != 0;
        double width = isSideways ? text.Box.Height : text.Box.Width;
        double height = isSideways ? text.Box.Width : text.Box.Height;
        var shift = new Vector((size.Width - width) / 2, (height - size.Height) / 2);
        return text with { Outline = [.. outline.Select(step => step with { A = step.A + shift, B = step.B + shift, C = step.C + shift })] };
    }

    public static NoteAnnotation Note(string text, Point topLeft, int turns, Color color)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        return new NoteAnnotation(Below(topLeft, new Size(NoteAnnotation.Side, NoteAnnotation.Side), turns & 3), text, color, turns & 3);
    }

    /// <summary>화면에서 봤을 때 <paramref name="topLeft"/>가 왼쪽 위인 상자.</summary>
    private static PdfRect Below(Point topLeft, Size size, int turns)
    {
        return Around(Annotation.Turn(new Point(size.Width / 2, -size.Height / 2), turns * Math.PI / 2, topLeft), size, turns);
    }

    private static Point TopLeft(PdfRect box, int turns) => (turns & 3) switch
    {
        0 => new Point(box.Left, box.Top),
        1 => new Point(box.Left, box.Bottom),
        2 => new Point(box.Right, box.Bottom),
        _ => new Point(box.Right, box.Top),
    };

    /// <summary>글자를 배치해 경로로 바꾼다. 경로는 상자의 중심이 원점이고 위쪽이 +다.</summary>
    private static (IReadOnlyList<PathStep> Outline, Size Size) Layout(string text, double fontSize)
    {
        var layout = new FormattedText(
            text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, TextFace, fontSize, Brushes.Black, 1)
        {
            MaxTextWidth = MaximumTextWidth,
        };
        var size = new Size(
            Math.Ceiling(layout.WidthIncludingTrailingWhitespace) + TextPadding.Width * 2, Math.Ceiling(layout.Height) + TextPadding.Height * 2);
        var geometry = PathGeometry.CreateFromGeometry(layout.BuildGeometry(new Point(TextPadding.Width, TextPadding.Height)));
        List<PathStep> steps = [];
        Point At(Point point) => new(point.X - size.Width / 2, size.Height / 2 - point.Y);
        foreach (var figure in geometry.Figures)
        {
            var last = figure.StartPoint;
            steps.Add(new PathStep('M', At(last)));
            foreach (var segment in figure.Segments)
            {
                switch (segment)
                {
                    case LineSegment line:
                        Line(line.Point);
                        break;
                    case PolyLineSegment lines:
                        foreach (var point in lines.Points) Line(point);
                        break;
                    case BezierSegment curve:
                        Curve(curve.Point1, curve.Point2, curve.Point3);
                        break;
                    case PolyBezierSegment curves:
                        for (int index = 0; index + 2 < curves.Points.Count; index += 3) Curve(curves.Points[index], curves.Points[index + 1], curves.Points[index + 2]);
                        break;
                    case QuadraticBezierSegment curve:
                        Quadratic(curve.Point1, curve.Point2);
                        break;
                    case PolyQuadraticBezierSegment curves:
                        for (int index = 0; index + 1 < curves.Points.Count; index += 2) Quadratic(curves.Points[index], curves.Points[index + 1]);
                        break;
                }
            }
            steps.Add(new PathStep('Z', default));

            void Line(Point point)
            {
                steps.Add(new PathStep('L', At(point)));
                last = point;
            }

            void Curve(Point a, Point b, Point end)
            {
                steps.Add(new PathStep('C', At(a), At(b), At(end)));
                last = end;
            }

            // PDF에는 2차 곡선이 없어 같은 모양의 3차 곡선으로 바꾼다.
            void Quadratic(Point control, Point end) => Curve(last + (control - last) * (2.0 / 3), end + (control - end) * (2.0 / 3), end);
        }
        return (steps, size);
    }

    // ---- 선과 도형 ----

    public static InkAnnotation? Ink(IReadOnlyList<Point> points, Color color, double width)
    {
        ArgumentNullException.ThrowIfNull(points);
        return points.Count < 2 ? null : Ink([points], color, width, InkRole.Pen);
    }

    public static InkAnnotation? Line(Point start, Point end, Color color, double width) =>
        (end - start).Length < 4 ? null : Ink([[start, end]], color, width, InkRole.Pen);

    public static InkAnnotation? Straight(Point start, Point end, bool isUnderline, Color color)
    {
        if ((end - start).Length < 4) return null;
        color.A = isUnderline ? (byte)255 : HighlightAlpha;
        return Ink([[start, end]], color, isUnderline ? UnderlineWidth : HighlightWidth, isUnderline ? InkRole.Underline : InkRole.Highlight);
    }

    /// <summary>글줄을 따라 칠하는 형광펜이나 밑줄. 다른 PDF 앱도 알아보는 표준 형식이다. 글줄이 없으면 null.</summary>
    /// <param name="lines">줄마다의 영역과, 글줄이 시계 반대 방향으로 돌아간 90° 횟수.</param>
    public static MarkupAnnotation? Mark(IReadOnlyList<(PdfRect Box, int Turns)> lines, bool isUnderline, Color color)
    {
        ArgumentNullException.ThrowIfNull(lines);
        if (lines.Count == 0) return null;
        if (!isUnderline) lines = PageText.Separate(lines);
        var box = new PdfRect(lines.Min(line => line.Box.Left), lines.Min(line => line.Box.Bottom), lines.Max(line => line.Box.Right), lines.Max(line => line.Box.Top));
        color.A = byte.MaxValue;
        return new MarkupAnnotation(isUnderline ? NativeMethods.AnnotationUnderline : NativeMethods.AnnotationHighlight, box,
            [.. lines.Select(line => new[] { TopLeft(line.Box, line.Turns), TopLeft(line.Box, line.Turns + 3), TopLeft(line.Box, line.Turns + 1), TopLeft(line.Box, line.Turns + 2) })],
            isUnderline ? color : Soften(color), "");
    }

    /// <summary>
    /// 글자에 붙이는 형광펜의 색. 투명도를 무시하는 PDF 앱에서도 글자가 가려지지 않게, 투명하게 만드는 대신 흰색을 섞는다.
    /// </summary>
    internal static Color Soften(Color color)
    {
        static byte Mix(byte value) => (byte)Math.Round(255 - (255 - value) * (HighlightAlpha / 255.0));
        return Color.FromRgb(Mix(color.R), Mix(color.G), Mix(color.B));
    }

    /// <summary><see cref="Soften"/>으로 섞기 전의 색.</summary>
    internal static Color Deepen(Color color)
    {
        static byte Separate(byte value) => (byte)Math.Round(Math.Max(255 - (255 - value) / (HighlightAlpha / 255.0), 0));
        return Color.FromRgb(Separate(color.R), Separate(color.G), Separate(color.B));
    }

    private static InkAnnotation Ink(IReadOnlyList<IReadOnlyList<Point>> strokes, Color color, double width, InkRole role)
    {
        var points = strokes.SelectMany(stroke => stroke).ToArray();
        double padding = Math.Max(InkPadding, width / 2 + 2);
        return new InkAnnotation(new PdfRect(
            points.Min(point => point.X) - padding, points.Min(point => point.Y) - padding,
            points.Max(point => point.X) + padding, points.Max(point => point.Y) + padding), strokes, color, width, role);
    }

    /// <summary>굵기가 바뀌어도 선이 잘리지 않게 영역을 다시 잡는다.</summary>
    public static InkAnnotation Restyle(InkAnnotation annotation, Color color, double width)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        return Ink(annotation.Strokes, color, width, annotation.Role) with { Origin = annotation.Origin };
    }

    /// <summary>두 점을 대각선으로 하는 도형, 또는 두 점을 잇는 화살표. 너무 작으면 null.</summary>
    public static ShapeAnnotation? Shape(ShapeKind kind, Point start, Point end, Color color, double width, Color? fill)
    {
        if (kind == ShapeKind.Arrow)
        {
            if ((end - start).Length < 4) return null;
            var middle = start + (end - start) / 2;
            return new ShapeAnnotation(kind, (Point)(start - middle), (Point)(end - middle), color, fill, width)
            {
                Center = middle,
                Size = new Size(12, 12),
            }.FitArrow();
        }
        if (kind == ShapeKind.Circle)
        {
            var delta = end - start;
            double side = Math.Max(Math.Abs(delta.X), Math.Abs(delta.Y));
            end = start + new Vector(delta.X < 0 ? -side : side, delta.Y < 0 ? -side : side);
        }
        var size = new Size(Math.Abs(end.X - start.X), Math.Abs(end.Y - start.Y));
        if (size.Width < 2 || size.Height < 2) return null;
        return new ShapeAnnotation(kind, default, default, color, fill, width) { Center = start + (end - start) / 2, Size = size };
    }

    // ---- 이미지 ----

    /// <summary>파일의 이미지를 읽어 카메라가 기록한 방향대로 세운다.</summary>
    /// <exception cref="InvalidDataException">읽을 수 없는 이미지다.</exception>
    public static AnnotationPicture ReadPicture(byte[] file)
    {
        ArgumentNullException.ThrowIfNull(file);
        try
        {
            var (decoder, frame) = PdfDocument.Decode(file);
            int orientation = PdfDocument.ReadOrientation(frame);
            BitmapSource image = new FormatConvertedBitmap(frame, PixelFormats.Pbgra32, null, 0);
            if (orientation != 1)
            {
                image = new TransformedBitmap(image, orientation switch
                {
                    2 => new ScaleTransform(-1, 1),
                    3 => new RotateTransform(180),
                    4 => new ScaleTransform(1, -1),
                    5 => new MatrixTransform(0, 1, 1, 0, 0, 0),
                    6 => new RotateTransform(90),
                    7 => new MatrixTransform(0, -1, -1, 0, 0, 0),
                    _ => new RotateTransform(270),
                });
            }
            // 원본 스트림과 관계없이 쓰도록 픽셀을 복사한다.
            image = new WriteableBitmap(image);
            image.Freeze();
            return new AnnotationPicture(image, decoder is JpegBitmapDecoder && orientation == 1 ? file : null);
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException or OverflowException or COMException)
        {
            throw new InvalidDataException("이미지를 읽을 수 없습니다.", ex);
        }
    }

    /// <summary>너비 <paramref name="maximumWidth"/>pt 이하로 이미지를 놓는다.</summary>
    public static ImageAnnotation Image(AnnotationPicture picture, Point topLeft, int turns, PdfRect page, double maximumWidth)
    {
        ArgumentNullException.ThrowIfNull(picture);
        double aspect = (picture.Image.PixelHeight / Math.Max(picture.Image.DpiY, 1)) / (picture.Image.PixelWidth / Math.Max(picture.Image.DpiX, 1));
        double shownWidth = (turns & 1) == 0 ? page.Width : page.Height;
        double width = Math.Min(Math.Max(maximumWidth, 40), Math.Max(shownWidth - 8, 40));
        var size = new Size(width, Math.Max(Math.Round(width * aspect), 12));
        double angle = (turns & 3) * Math.PI / 2;
        return new ImageAnnotation(picture)
        {
            Center = Annotation.Turn(new Point(size.Width / 2, -size.Height / 2), angle, topLeft),
            Size = size,
            Rotation = angle,
        };
    }
}
