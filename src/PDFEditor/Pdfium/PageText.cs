using System.IO;
using System.Text;
using System.Windows;

namespace PDFEditor.Pdfium;

/// <summary>한 페이지의 본문 글자와 자리. 좌표는 회전 전의 PDF 좌표다.</summary>
public sealed class PageText
{
    private readonly PdfRect[] _boxes;
    /// <summary>글자마다 글줄이 시계 반대 방향으로 돌아간 90° 횟수.</summary>
    private readonly byte[] _turns;

    /// <param name="boxes"><paramref name="text"/>의 글자마다의 자리. 줄바꿈처럼 자리가 없는 글자는 기본값이다.</param>
    internal PageText(string text, PdfRect[] boxes, byte[]? turns = null)
    {
        Text = text;
        _boxes = boxes;
        _turns = turns ?? new byte[boxes.Length];
    }

    public string Text { get; }

    /// <summary>글자 정보 없이 그림만 있는 페이지인가. 문자 인식으로 읽을 수 있다.</summary>
    public bool IsScan { get; init; }

    /// <summary>문자 인식으로 읽은 글자인가. 낱말 안의 글자 자리는 짐작한 값이다.</summary>
    public bool IsRecognized { get; init; }

    private static bool HasBox(PdfRect box) => box.Width > 0 && box.Height > 0;

    /// <summary>누른 자리의 글자. 없으면 null.</summary>
    public int? IndexAt(Point point)
    {
        for (int index = 0; index < _boxes.Length; index++)
        {
            var box = _boxes[index];
            if (HasBox(box) && point.X >= box.Left && point.X <= box.Right && point.Y >= box.Bottom && point.Y <= box.Top) return index;
        }
        return null;
    }

    /// <summary>끌고 있는 위치에서 가장 가까운 글자 사이의 자리(0부터 글자 수까지).</summary>
    public int CaretAt(Point point) => Nearest(point).Caret;

    /// <summary>
    /// 끌고 있는 위치에서 고를 범위. 보통은 글자 사이의 자리 하나(길이 0)이고, 인식한 글자는 글자마다의 자리가 정확하지 않으므로 낱말 전체다.
    /// </summary>
    public (int Start, int End) SpanAt(Point point)
    {
        var (index, caret) = Nearest(point);
        return IsRecognized && index is { } at ? Spread(at, next => !char.IsWhiteSpace(Text[next])) : (caret, caret);
    }

    /// <summary>글자 위이거나, 글줄의 앞뒤로 줄 높이만큼 안쪽인가. 형광펜을 줄 바로 앞에서 시작해도 글자를 따라 칠하게 한다.</summary>
    public bool IsNear(Point point)
    {
        for (int index = 0; index < _boxes.Length; index++)
        {
            if (!HasBox(_boxes[index])) continue;
            var at = Upright(point, _turns[index]);
            var box = Upright(_boxes[index], _turns[index]);
            double reach = Math.Clamp(box.Height, 12, 30);
            if (at.Y >= box.Bottom && at.Y <= box.Top && at.X >= box.Left - reach && at.X <= box.Right + reach) return true;
        }
        return false;
    }

    private (int? Index, int Caret) Nearest(Point point)
    {
        int? nearest = null;
        int caret = 0;
        double best = double.MaxValue;
        for (int index = 0; index < _boxes.Length; index++)
        {
            if (!HasBox(_boxes[index])) continue;
            var at = Upright(point, _turns[index]);
            var box = Upright(_boxes[index], _turns[index]);
            double along = Math.Max(Math.Max(box.Left - at.X, at.X - box.Right), 0);
            double across = Math.Max(Math.Max(box.Bottom - at.Y, at.Y - box.Top), 0);
            // 줄 끝의 빈 곳에서는 옆 줄보다 같은 줄의 글자를 고른다.
            double distance = along + across * 8;
            if (distance >= best) continue;
            best = distance;
            nearest = index;
            caret = at.X > (box.Left + box.Right) / 2 ? index + (IsPair(index) ? 2 : 1) : index;
        }
        return (nearest, caret);
    }

    private bool IsPair(int index) => index + 1 < Text.Length && char.IsSurrogatePair(Text[index], Text[index + 1]);

    /// <summary>글줄이 오른쪽으로 이어지도록 돌린 좌표.</summary>
    private static Point Upright(Point point, int turns) => (turns & 3) switch
    {
        0 => point,
        1 => new Point(point.Y, -point.X),
        2 => new Point(-point.X, -point.Y),
        _ => new Point(-point.Y, point.X),
    };

    private static PdfRect Upright(PdfRect box, int turns)
    {
        var a = Upright(new Point(box.Left, box.Bottom), turns);
        var b = Upright(new Point(box.Right, box.Top), turns);
        return new PdfRect(Math.Min(a.X, b.X), Math.Min(a.Y, b.Y), Math.Max(a.X, b.X), Math.Max(a.Y, b.Y));
    }

    /// <summary>글자 범위를 덮는 사각형들. 한 줄에 하나씩이다.</summary>
    public IReadOnlyList<PdfRect> RectsOf(int start, int end) => [.. LinesOf(start, end).Select(line => line.Box)];

    /// <summary>글자 범위를 덮는 줄마다의 사각형과, 글줄이 시계 반대 방향으로 돌아간 90° 횟수.</summary>
    internal IReadOnlyList<(PdfRect Box, int Turns)> LinesOf(int start, int end)
    {
        List<(PdfRect Box, int Turns)> lines = [];
        for (int index = Math.Max(start, 0); index < Math.Min(end, _boxes.Length); index++)
        {
            if (!HasBox(_boxes[index])) continue;
            int turns = _turns[index];
            var box = Upright(_boxes[index], turns);
            if (lines.Count > 0 && lines[^1].Turns == turns && Join(lines[^1].Box, box) is { } joined) lines[^1] = (joined, turns);
            else lines.Add((box, turns));
        }
        return [.. lines.Select(line => (Upright(line.Box, -line.Turns), line.Turns))];
    }

    /// <summary>이어지는 두 줄이 위아래로 조금 겹치면 겹친 곳의 가운데에서 나눈다. 형광펜이 겹친 곳만 진해지지 않게 한다.</summary>
    internal static IReadOnlyList<(PdfRect Box, int Turns)> Separate(IReadOnlyList<(PdfRect Box, int Turns)> lines)
    {
        (PdfRect Box, int Turns)[] result = [.. lines.Select(line => (Upright(line.Box, line.Turns), line.Turns))];
        for (int index = 1; index < result.Length; index++)
        {
            var (above, below) = (result[index - 1].Box, result[index].Box);
            double overlap = below.Top - above.Bottom;
            if (result[index - 1].Turns != result[index].Turns || overlap <= 0 || overlap >= Math.Min(above.Height, below.Height) * 0.5) continue;
            if (below.Bottom >= above.Bottom || below.Left >= above.Right || below.Right <= above.Left) continue;
            double middle = above.Bottom + overlap / 2;
            result[index - 1].Box = above with { Bottom = middle };
            result[index].Box = below with { Top = middle };
        }
        return [.. result.Select(line => (Upright(line.Box, -line.Turns), line.Turns))];
    }

    /// <summary>같은 줄에서 이어지는 글자면 합친 영역을 돌려준다.</summary>
    private static PdfRect? Join(PdfRect line, PdfRect box)
    {
        double overlap = Math.Min(line.Top, box.Top) - Math.Max(line.Bottom, box.Bottom);
        if (overlap <= Math.Min(line.Height, box.Height) * 0.5) return null;
        if (box.Left < line.Left - 1 || box.Left - line.Right > line.Height * 3) return null;
        return new PdfRect(Math.Min(line.Left, box.Left), Math.Min(line.Bottom, box.Bottom), Math.Max(line.Right, box.Right), Math.Max(line.Top, box.Top));
    }

    /// <summary>두 번 누른 자리의 낱말 범위.</summary>
    public (int Start, int End) WordAt(int index) => Spread(index, IsWord(index) ? IsWord : at => at == index);

    /// <summary>세 번 누른 자리의 줄 범위.</summary>
    public (int Start, int End) LineAt(int index) => Spread(index, at => Text[at] != '\r' && Text[at] != '\n');

    private bool IsWord(int index) => char.IsLetterOrDigit(Text[index]) || char.IsSurrogate(Text[index]) || Text[index] == '_';

    private (int Start, int End) Spread(int index, Func<int, bool> includes)
    {
        int start = index;
        int end = index + 1;
        while (start > 0 && includes(start - 1)) start--;
        while (end < Text.Length && includes(end)) end++;
        return (start, end);
    }

    /// <summary>
    /// 띄어쓰기, 줄바꿈, 대소문자를 무시하고 찾는다. 글자마다 공백이 들어간 한글 PDF("박 길 호")가 많기 때문이다.
    /// </summary>
    public IReadOnlyList<(int Start, int End)> Find(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        string needle = Normalize(query, null);
        if (needle.Length == 0) return [];
        List<int> origins = [];
        string text = Normalize(Text, origins);
        List<(int, int)> found = [];
        int from = text.IndexOf(needle, StringComparison.Ordinal);
        while (from >= 0)
        {
            found.Add((origins[from], origins[from + needle.Length - 1] + 1));
            from = text.IndexOf(needle, from + needle.Length, StringComparison.Ordinal);
        }
        return found;
    }

    /// <param name="origins">남은 글자마다 원문에서의 위치를 담는다.</param>
    private static string Normalize(string text, List<int>? origins)
    {
        var result = new StringBuilder(text.Length);
        for (int index = 0; index < text.Length; index++)
        {
            // PDFium은 줄 끝의 붙임표를 제어 문자로 알려 준다.
            if (char.IsWhiteSpace(text[index]) || char.IsControl(text[index])) continue;
            result.Append(char.ToLowerInvariant(text[index]));
            origins?.Add(index);
        }
        return result.ToString();
    }
}

/// <summary>본문 글자 읽기.</summary>
public sealed partial class PdfDocument
{
    private const uint CopyBit = 1 << 4;

    /// <summary>한 번 읽은 글자. 메모리가 부족하면 버리고 다시 읽는다.</summary>
    private readonly WeakReference<PageText>?[] _texts;

    /// <summary>본문을 복사할 수 있는가.</summary>
    public bool CanCopy => (Permissions & CopyBit) != 0;

    /// <summary>이미 읽은 글자. 아직이면 null.</summary>
    public PageText? FindText(int index) => Volatile.Read(ref _texts[index]) is { } known && known.TryGetTarget(out var text) ? text : null;

    /// <exception cref="InvalidDataException">페이지를 읽을 수 없다.</exception>
    public Task<PageText> ReadTextAsync(int index) => FindText(index) is { } known ? Task.FromResult(known) : Task.Run(() => ReadText(index));

    internal unsafe PageText ReadText(int index)
    {
        lock (PdfiumLibrary.Sync)
        {
            if (FindText(index) is { } known) return known;
            ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
            nint page = LoadPage(index);
            nint source = NativeMethods.FPDFText_LoadPage(page);
            try
            {
                int count = source == 0 ? 0 : NativeMethods.FPDFText_CountChars(source);
                var text = new StringBuilder(count);
                var boxes = new List<PdfRect>(count);
                var turns = new List<byte>(count);
                for (int at = 0; at < count; at++)
                {
                    uint code = NativeMethods.FPDFText_GetUnicode(source, at);
                    if (code == 0) continue;
                    NativeMethods.RectF native = default;
                    // 단어 사이에 끼워 넣은 공백은 자리가 정확하지 않다.
                    bool hasBox = NativeMethods.FPDFText_IsGenerated(source, at) != 1
                        && NativeMethods.FPDFText_GetLooseCharBox(source, at, &native) != 0;
                    var box = hasBox ? new PdfRect(Math.Min(native.Left, native.Right), Math.Min(native.Bottom, native.Top),
                        Math.Max(native.Left, native.Right), Math.Max(native.Bottom, native.Top)) : default;
                    // 큰 번호의 글자는 두 칸을 차지하고, 두 칸 모두 같은 자리를 가리킨다.
                    string part = code > char.MaxValue && Rune.IsValid(code) ? new Rune(code).ToString() : ((char)code).ToString();
                    text.Append(part);
                    double angle = NativeMethods.FPDFText_GetCharAngle(source, at);
                    // PDFium은 시계 방향의 각도를 돌려준다. 음수면 읽지 못한 것이다.
                    byte turn = angle > 0 ? (byte)(-(int)Math.Round(angle / (Math.PI / 2)) & 3) : (byte)0;
                    for (int unit = 0; unit < part.Length; unit++)
                    {
                        boxes.Add(box);
                        turns.Add(turn);
                    }
                }
                string content = text.ToString();
                var result = new PageText(content, [.. boxes], [.. turns])
                {
                    IsScan = string.IsNullOrWhiteSpace(content) && AnyImage(page, _ => true),
                };
                Volatile.Write(ref _texts[index], new WeakReference<PageText>(result));
                return result;
            }
            finally
            {
                if (source != 0) NativeMethods.FPDFText_ClosePage(source);
                NativeMethods.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>페이지에 조건에 맞는 이미지가 있는가. 묶음 안에 든 이미지도 본다. 잠금을 잡은 상태에서 부른다.</summary>
    private static bool AnyImage(nint page, Func<nint, bool> matches)
    {
        // 묶음이 자기 자신을 담은 손상된 파일에서 끝없이 돌지 않게 깊이를 제한한다.
        const int maximumDepth = 4;
        return Enumerable.Range(0, NativeMethods.FPDFPage_CountObjects(page)).Any(index => Check(NativeMethods.FPDFPage_GetObject(page, index), 0));

        bool Check(nint item, int depth)
        {
            if (item == 0) return false;
            return NativeMethods.FPDFPageObj_GetType(item) switch
            {
                NativeMethods.ImageObject => matches(item),
                NativeMethods.FormObject when depth < maximumDepth => Enumerable.Range(0, Math.Max(NativeMethods.FPDFFormObj_CountObjects(item), 0))
                    .Any(index => Check(NativeMethods.FPDFFormObj_GetObject(item, (uint)index), depth + 1)),
                _ => false,
            };
        }
    }
}
