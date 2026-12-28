using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PDFEditor.Pdfium;

/// <summary>PDF 좌표(왼쪽 아래가 원점, pt)의 사각형.</summary>
public readonly record struct PdfRect(double Left, double Bottom, double Right, double Top)
{
    public double Width => Right - Left;
    public double Height => Top - Bottom;
}

/// <summary>원본 파일에 적힌 용지 영역, 표시 영역, 회전(시계 방향 90° 횟수).</summary>
public sealed record PageBoxes(PdfRect Media, PdfRect Crop, int Turns);

/// <summary>원본 페이지에 더한 변경. 기본값은 "바꾸지 않음"이다.</summary>
/// <param name="Turns">원본에서 시계 방향으로 더 돌린 90° 횟수(0~3).</param>
/// <param name="Media">새 용지 영역. null이면 원본 그대로다.</param>
/// <param name="Crop">새 표시 영역. null이면 원본 그대로다.</param>
public readonly record struct PageGeometry(int Turns, PdfRect? Media, PdfRect? Crop);

/// <summary>
/// 화면과 저장에 쓰는 페이지 한 장의 상태. 원본 문서의 페이지를 가리키고 회전·자르기만 따로 갖는다.
/// 바뀌지 않는 값이므로 실행 취소는 이전 값으로 되돌리기만 하면 된다.
/// </summary>
/// <param name="Size">보이는 방향의 크기(pt).</param>
public sealed record PageContent(PdfDocument Source, int Index, PageGeometry Geometry, Size Size)
{
    /// <summary>편집한 주석 전체. null이면 파일 그대로다. 편집할 때마다 새 목록을 만들므로 목록 객체로 변경을 구분한다.</summary>
    public IReadOnlyList<Annotation>? Annotations { get; init; }

    /// <summary>이 페이지에 있는 양식 칸 중 값을 바꾼 것들. null이면 파일 그대로다. 바꿀 때마다 새로 만든다.</summary>
    public IReadOnlyDictionary<string, FieldValue>? Fields { get; init; }

    /// <summary>시계 방향으로 <paramref name="turns"/> × 90° 돌린다.</summary>
    public PageContent Rotate(int turns) => this with
    {
        Geometry = Geometry with { Turns = (Geometry.Turns + turns) & 3 },
        Size = (turns & 1) == 0 ? Size : new Size(Size.Height, Size.Width),
    };

    public Task<PageBoxes> ReadBoxesAsync() => Task.Run(() => Source.ReadBoxes(Index));

    /// <summary>지금 이 페이지에 있는 주석. 뒤에 있을수록 위에 그려진다.</summary>
    public async Task<IReadOnlyList<Annotation>> ReadAnnotationsAsync() =>
        Annotations ?? (await Source.ReadFactsAsync(Index)).Annotations;

    /// <summary>파일의 글자. 글자 정보가 없는 페이지에서 이미 인식한 글자가 있으면 그것을 쓴다.</summary>
    /// <exception cref="System.IO.InvalidDataException">페이지를 읽을 수 없다.</exception>
    public async Task<PageText> ReadTextAsync() => WithRecognized(await Source.ReadTextAsync(Index));

    /// <summary>파일에서 읽은 <paramref name="text"/>가 비어 있고 이미 인식한 글자가 있으면 그것으로 바꾼다.</summary>
    internal PageText WithRecognized(PageText text) =>
        string.IsNullOrWhiteSpace(text.Text) ? Source.FindRecognized(Index, Geometry) ?? text : text;

    /// <summary>주석과 양식 값만 다르고 나머지는 같은 페이지인가.</summary>
    public bool IsSamePage(PageContent other) =>
        ReferenceEquals(Source, other.Source) && Index == other.Index && Geometry == other.Geometry;

    /// <summary>화면에서 시계 방향으로 돌아가 있는 90° 횟수(0~3).</summary>
    public int TurnsFrom(PageBoxes original) => (original.Turns + Geometry.Turns) & 3;

    /// <summary>지금 보이는 영역.</summary>
    public PdfRect VisibleBox(PageBoxes original) =>
        Intersect(Geometry.Crop ?? original.Crop, Geometry.Media ?? original.Media);

    /// <summary>용지와 표시 영역을 바꾼다. <paramref name="media"/>가 null이면 용지는 그대로 둔다.</summary>
    public PageContent WithBoxes(PageBoxes original, PdfRect? media, PdfRect crop)
    {
        var changed = this with { Geometry = Geometry with { Media = media ?? Geometry.Media, Crop = crop } };
        var visible = changed.VisibleBox(original);
        bool isSideways = ((original.Turns + Geometry.Turns) & 1) != 0;
        return changed with { Size = isSideways ? new Size(visible.Height, visible.Width) : new Size(visible.Width, visible.Height) };
    }

    /// <summary>화면에서 고른 영역(왼쪽 위 원점, 0~1)을 회전 전의 PDF 좌표로 바꾼다.</summary>
    public PdfRect ToPageRect(PageBoxes original, Rect unit)
    {
        var box = VisibleBox(original);
        var (x1, y1) = ToPagePoint(box, original.Turns + Geometry.Turns, unit.Left, 1 - unit.Top);
        var (x2, y2) = ToPagePoint(box, original.Turns + Geometry.Turns, unit.Right, 1 - unit.Bottom);
        return new PdfRect(Math.Min(x1, x2), Math.Min(y1, y2), Math.Max(x1, x2), Math.Max(y1, y2));
    }

    private static (double X, double Y) ToPagePoint(PdfRect box, int turns, double right, double up) => (turns & 3) switch
    {
        0 => (box.Left + right * box.Width, box.Bottom + up * box.Height),
        1 => (box.Right - up * box.Width, box.Bottom + right * box.Height),
        2 => (box.Right - right * box.Width, box.Top - up * box.Height),
        _ => (box.Left + up * box.Width, box.Top - right * box.Height),
    };

    /// <summary>회전 전의 PDF 좌표를 화면의 <paramref name="shown"/> 자리(위쪽 원점)로 옮기는 변환.</summary>
    public Matrix ToScreen(PageBoxes original, Rect shown)
    {
        var box = VisibleBox(original);
        // 보이는 방향의 오른쪽(right)과 위쪽(up)을 0~1로 나타낸 뒤 화면 자리에 맞춘다.
        var (rx, ry, r0, ux, uy, u0) = ((original.Turns + Geometry.Turns) & 3) switch
        {
            0 => (1 / box.Width, 0.0, -box.Left / box.Width, 0.0, 1 / box.Height, -box.Bottom / box.Height),
            1 => (0.0, 1 / box.Height, -box.Bottom / box.Height, -1 / box.Width, 0.0, box.Right / box.Width),
            2 => (-1 / box.Width, 0.0, box.Right / box.Width, 0.0, -1 / box.Height, box.Top / box.Height),
            _ => (0.0, -1 / box.Height, box.Top / box.Height, 1 / box.Width, 0.0, -box.Left / box.Width),
        };
        return new Matrix(rx * shown.Width, -ux * shown.Height, ry * shown.Width, -uy * shown.Height,
            shown.X + r0 * shown.Width, shown.Y + (1 - u0) * shown.Height);
    }

    private static PdfRect Intersect(PdfRect a, PdfRect b)
    {
        var common = new PdfRect(
            Math.Max(a.Left, b.Left), Math.Max(a.Bottom, b.Bottom), Math.Min(a.Right, b.Right), Math.Min(a.Top, b.Top));
        return common.Width > 0 && common.Height > 0 ? common : b;
    }

    /// <summary>페이지 전체를 그린다. 읽을 수 없는 페이지면 null.</summary>
    public BitmapSource? Render(int width, int height) =>
        Source.Render(Index, width, height, new Int32Rect(0, 0, width, height), Geometry, Annotations, Fields);

    public Task<BitmapSource?> RenderAsync(int fullWidth, int fullHeight, Int32Rect region, CancellationToken cancellationToken) =>
        Source.RenderAsync(Index, fullWidth, fullHeight, region, cancellationToken, Geometry, Annotations, Fields);
}
