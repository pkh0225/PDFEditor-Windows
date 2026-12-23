using System.Windows;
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
    /// <summary>시계 방향으로 <paramref name="turns"/> × 90° 돌린다.</summary>
    public PageContent Rotate(int turns) => this with
    {
        Geometry = Geometry with { Turns = (Geometry.Turns + turns) & 3 },
        Size = (turns & 1) == 0 ? Size : new Size(Size.Height, Size.Width),
    };

    public Task<PageBoxes> ReadBoxesAsync() => Task.Run(() => Source.ReadBoxes(Index));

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

    private static PdfRect Intersect(PdfRect a, PdfRect b)
    {
        var common = new PdfRect(
            Math.Max(a.Left, b.Left), Math.Max(a.Bottom, b.Bottom), Math.Min(a.Right, b.Right), Math.Min(a.Top, b.Top));
        return common.Width > 0 && common.Height > 0 ? common : b;
    }

    public Task<BitmapSource?> RenderAsync(int fullWidth, int fullHeight, Int32Rect region, CancellationToken cancellationToken) =>
        Source.RenderAsync(Index, fullWidth, fullHeight, region, cancellationToken, Geometry);
}
