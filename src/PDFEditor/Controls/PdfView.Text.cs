using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using PDFEditor.Pdfium;

namespace PDFEditor.Controls;

/// <summary>본문에서 찾은 자리.</summary>
/// <param name="Rects">글자를 덮는 사각형들. 회전 전의 PDF 좌표다.</param>
public sealed record FindMatch(int Page, IReadOnlyList<PdfRect> Rects);

/// <summary>본문 글자 선택과 찾은 글자 표시.</summary>
public sealed partial class PdfView
{
    private static readonly Brush MatchBrush = Freeze(new SolidColorBrush(Color.FromArgb(90, 255, 214, 0)));
    private static readonly Brush CurrentMatchBrush = Freeze(new SolidColorBrush(Color.FromArgb(150, 255, 140, 0)));

    /// <summary>본문의 한 자리. 페이지 순서와 글자 사이의 위치로 나타낸다.</summary>
    private readonly record struct TextPosition(int Page, int Index) : IComparable<TextPosition>
    {
        public int CompareTo(TextPosition other) => Page != other.Page ? Page.CompareTo(other.Page) : Index.CompareTo(other.Index);
    }

    /// <summary>화면 근처 페이지의 글자. 문서는 약하게만 기억하므로 쓰는 동안 여기에서 붙잡는다.</summary>
    private readonly Dictionary<(PdfDocument Source, int Index), PageText> _texts = [];
    private readonly HashSet<(PdfDocument Source, int Index)> _loadingTexts = [];
    private readonly DispatcherTimer _textScrollTimer = new(DispatcherPriority.Input) { Interval = TimeSpan.FromMilliseconds(40) };
    private (TextPosition Start, TextPosition End)? _textSelection;
    /// <summary>끌기 시작한 글자, 낱말, 줄의 범위. 끌고 있지 않으면 null이다.</summary>
    private (TextPosition Start, TextPosition End)? _textAnchor;
    /// <summary>아직 읽지 않은 스캔 페이지에서 끌기 시작한 자리. 놓을 때 글자를 읽을지 묻는다.</summary>
    private (int Page, Point Start, Point Position)? _scanDrag;
    private Point _textStart;
    private Point _textPointer;
    private ILookup<int, FindMatch> _matches = Array.Empty<FindMatch>().ToLookup(match => match.Page);
    private FindMatch? _currentMatch;

    private static Brush Freeze(Brush brush)
    {
        brush.Freeze();
        return brush;
    }

    public bool HasTextSelection => _textSelection is { } selection && selection.Start != selection.End;

    /// <summary>글자를 끌어 고르는 중인가. 스캔 페이지에서 시작한 끌기도 포함한다.</summary>
    private bool IsPicking => _textAnchor is not null || _scanDrag is not null;

    /// <summary>글자를 따라 칠할 수 있는 도구인가.</summary>
    private bool IsMarking => Tool is EditTool.Highlight or EditTool.Underline;

    private void StartText() => _textScrollTimer.Tick += (_, _) =>
    {
        // 창 밖으로 끌고 있으면 그쪽으로 계속 넘긴다.
        double y = _textPointer.Y < 0 ? _textPointer.Y : Math.Max(_textPointer.Y - _viewport.Height, 0);
        double x = _textPointer.X < 0 ? _textPointer.X : Math.Max(_textPointer.X - _viewport.Width, 0);
        if (x == 0 && y == 0) return;
        ScrollByUser(_offset.X + Math.Clamp(x, -60, 60), _offset.Y + Math.Clamp(y, -60, 60));
        ExtendText(_textPointer);
    };

    // ---- 글자 읽기 ----

    private PageText? TextOf(int page) =>
        _texts.GetValueOrDefault((_pages[page].Source, _pages[page].Index)) is { } text ? _pages[page].WithRecognized(text) : null;

    private bool IsNearText(int page, Point position) => TextOf(page) is { } text && ToPage(page, position) is { } point && text.IsNear(point);

    /// <summary>보이는 페이지의 글자를 미리 읽어 둔다. 그래야 바로 고를 수 있다.</summary>
    private async void EnsureText(PageContent page)
    {
        var key = (page.Source, page.Index);
        if (_texts.ContainsKey(key) || !_loadingTexts.Add(key)) return;
        try
        {
            _texts[key] = await page.Source.ReadTextAsync(page.Index);
            if (_textSelection is not null) InvalidateVisual();
        }
        catch (Exception ex) when (ex is InvalidDataException or ObjectDisposedException)
        {
            // 글자를 읽지 못해도 페이지는 볼 수 있다. 탭을 닫는 중일 수도 있다.
            Trace.TraceWarning($"본문을 읽지 못했습니다: {ex.Message}");
        }
        finally
        {
            _loadingTexts.Remove(key);
        }
    }

    private void KeepTexts(int first, int last)
    {
        var nearby = Enumerable.Range(first, last - first + 1).Select(page => (_pages[page].Source, _pages[page].Index)).ToHashSet();
        foreach (var key in _texts.Keys.Where(key => !nearby.Contains(key)).ToArray()) _texts.Remove(key);
    }

    // ---- 선택 ----

    /// <summary>본문을 눌러 선택을 시작한다. 두 번 누르면 낱말, 세 번 누르면 줄을 고른다.</summary>
    /// <returns>본문이 있거나 문자 인식으로 읽을 수 있는 페이지면 true.</returns>
    private bool PressText(int page, Point position, int clickCount)
    {
        ClearTextSelection();
        if (TextOf(page) is not { } text || ToPage(page, position) is not { } point) return false;
        if (text.IsScan)
        {
            _scanDrag = (page, point, position);
            return true;
        }
        if (text.Text.Length == 0) return false;
        (int Start, int End) range;
        (int Start, int End)? shown = null;
        if (clickCount >= 2)
        {
            if (text.IndexAt(point) is not { } index) return false;
            range = clickCount == 2 ? text.WordAt(index) : text.LineAt(index);
        }
        else
        {
            range = text.SpanAt(point);
            // 누르기만 했을 때는 낱말도 고르지 않는다.
            shown = (range.Start, range.Start);
        }
        _textAnchor = (new TextPosition(page, range.Start), new TextPosition(page, range.End));
        var (start, end) = shown ?? range;
        _textSelection = (new TextPosition(page, start), new TextPosition(page, end));
        _textStart = position;
        _textPointer = position;
        _textScrollTimer.Start();
        InvalidateVisual();
        return true;
    }

    private void ExtendText(Point position)
    {
        if (_textAnchor is not { } anchor || PageCount == 0) return;
        _textPointer = position;
        int page = PageAt(new Point(position.X, Math.Clamp(position.Y, 0, _viewport.Height)));
        // 아직 읽지 않은 페이지는 읽은 뒤 다음 움직임에서 고른다.
        if (TextOf(page) is not { } text || ToPage(page, position) is not { } point) return;
        // 인식한 글자는 낱말째 고르므로, 누르다가 조금 흔들린 것은 끌기로 보지 않는다.
        if (text.IsRecognized && !HasTextSelection && !HasDragged(_textStart, position)) return;
        var focus = text.SpanAt(point);
        _textSelection = Union(anchor, (new TextPosition(page, focus.Start), new TextPosition(page, focus.End)));
        InvalidateVisual();
    }

    private static (TextPosition Start, TextPosition End) Union((TextPosition Start, TextPosition End) a, (TextPosition Start, TextPosition End) b) =>
        (a.Start.CompareTo(b.Start) <= 0 ? a.Start : b.Start, a.End.CompareTo(b.End) >= 0 ? a.End : b.End);

    private static bool HasDragged(Point from, Point to) => (to - from).Length >= 4;

    /// <returns>글자를 끌어 고르던 중이었으면 true.</returns>
    private bool EndTextDrag()
    {
        if (!IsPicking) return false;
        _textAnchor = null;
        _scanDrag = null;
        _textScrollTimer.Stop();
        if (IsMouseCaptured) ReleaseMouseCapture();
        CommandManager.InvalidateRequerySuggested();
        return true;
    }

    public void ClearTextSelection()
    {
        EndTextDrag();
        if (_textSelection is null) return;
        _textSelection = null;
        InvalidateVisual();
    }

    public void SelectAllText()
    {
        if (PageCount == 0) return;
        _selected = null;
        _textSelection = (default, new TextPosition(PageCount - 1, int.MaxValue));
        InvalidateVisual();
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>페이지에서 고른 글자의 범위.</summary>
    private (int Start, int End)? RangeOn(int page, PageText text) => _textSelection is { } selection ? RangeOn(selection, page, text) : null;

    private static (int Start, int End)? RangeOn((TextPosition Start, TextPosition End) selection, int page, PageText text)
    {
        if (page < selection.Start.Page || page > selection.End.Page) return null;
        int start = page == selection.Start.Page ? selection.Start.Index : 0;
        int end = page == selection.End.Page ? Math.Min(selection.End.Index, text.Text.Length) : text.Text.Length;
        return start < end ? (start, end) : null;
    }

    /// <summary>고른 본문. 여러 페이지에 걸치면 줄을 바꿔 잇는다.</summary>
    public async Task<string> ReadSelectedTextAsync()
    {
        if (_textSelection is not { } selection) return "";
        var pages = _pages;
        List<string> parts = [];
        for (int page = selection.Start.Page; page <= Math.Min(selection.End.Page, pages.Count - 1); page++)
        {
            var text = await pages[page].ReadTextAsync();
            if (RangeOn(selection, page, text) is not { } range) continue;
            string part = text.Text[range.Start..range.End];
            // 인식한 글자는 낱말마다 빈칸이 붙어 있으므로 줄 끝에 남은 것을 뺀다.
            parts.Add(text.IsRecognized ? string.Join("\r\n", part.TrimEnd().Split('\n').Select(line => line.TrimEnd())) : part);
        }
        var result = new StringBuilder();
        foreach (char letter in string.Join("\r\n", parts))
        {
            if (!char.IsControl(letter) || letter is '\r' or '\n' or '\t') result.Append(letter);
        }
        return result.ToString();
    }

    /// <summary>한 페이지 안에서 고른 글자와 그 자리. 여러 페이지에 걸쳤거나 고른 글자가 없으면 null.</summary>
    internal (int Page, int Start, string Text)? SelectionOnPage()
    {
        if (_textSelection is not { } selection || selection.Start.Page != selection.End.Page || selection.Start.Page >= PageCount) return null;
        if (TextOf(selection.Start.Page) is not { } text || RangeOn(selection.Start.Page, text) is not { } range) return null;
        string content = string.Join(' ', text.Text[range.Start..range.End].Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return content.Length == 0 ? null : (selection.Start.Page, range.Start, content);
    }

    /// <summary>고른 글자를 따라 형광펜이나 밑줄을 칠하고 선택을 푼다.</summary>
    public async Task MarkSelectionAsync(bool isUnderline)
    {
        if (Host is not { CanAnnotate: true } host || _textSelection is not { } selection) return;
        var pages = _pages;
        var color = host.Style.MarkupColor;
        List<(int, Annotation)> marks = [];
        for (int page = selection.Start.Page; page <= Math.Min(selection.End.Page, pages.Count - 1); page++)
        {
            try
            {
                var text = await pages[page].ReadTextAsync();
                if (RangeOn(selection, page, text) is { } range
                    && AnnotationFactory.Mark(text.LinesOf(range.Start, range.End), isUnderline, color) is { } mark) marks.Add((page, mark));
            }
            catch (Exception ex) when (ex is InvalidDataException or ObjectDisposedException)
            {
                // 손상된 페이지는 건너뛰고 나머지에 칠한다. 탭을 닫는 중일 수도 있다.
                Trace.TraceWarning($"본문을 읽지 못했습니다: {ex.Message}");
            }
        }
        // 읽는 동안 페이지가 바뀌었으면 엉뚱한 곳에 칠할 수 있다.
        if (!ReferenceEquals(pages, _pages)) return;
        ClearTextSelection();
        if (marks.Count > 0) await host.AddAsync(marks);
    }

    // ---- 스캔한 페이지 ----

    /// <summary>스캔 페이지에서 끌기를 놓으면 글자를 읽은 뒤 그 사이를 고른다.</summary>
    /// <param name="start">끌기 시작한 자리의 페이지 좌표.</param>
    private async Task<bool> SelectScanAsync(int page, Point start, Point position)
    {
        if (Host is not { } host || PageCount == 0) return false;
        // 묻는 동안 화면이 움직일 수 있으므로 놓은 자리를 먼저 페이지 좌표로 바꿔 둔다.
        int last = PageAt(new Point(position.X, Math.Clamp(position.Y, 0, _viewport.Height)));
        if (ToPage(page, position) is not { } end) return false;
        Point? endOnLast = last == page ? null : ToPage(last, position);
        var pages = _pages;
        if (!await host.ReadScanAsync(page) || !ReferenceEquals(pages, _pages)) return false;
        if (TextOf(page) is not { Text.Length: > 0 } text || (IsMarking && !text.IsNear(start))) return false;
        var from = SpanOn(page, text, start);
        var to = endOnLast is { } other && TextOf(last) is { Text.Length: > 0 } lastText ? SpanOn(last, lastText, other) : SpanOn(page, text, end);
        _selected = null;
        _textSelection = Union(from, to);
        InvalidateVisual();
        CommandManager.InvalidateRequerySuggested();
        return true;

        static (TextPosition, TextPosition) SpanOn(int page, PageText text, Point point)
        {
            var (from, to) = text.SpanAt(point);
            return (new TextPosition(page, from), new TextPosition(page, to));
        }
    }

    /// <summary>스캔 페이지에 형광펜이나 밑줄을 그으면 글자를 읽어 그 글자를 따라 칠한다.</summary>
    /// <returns>직선으로 칠해야 하면 false.</returns>
    private async Task<bool> MarkScanAsync(Drag drag, Point position)
    {
        if (TextOf(drag.Page) is not { IsScan: true } || !await SelectScanAsync(drag.Page, drag.Start, position)) return false;
        drag.Ghost = null;
        await MarkSelectionAsync(Tool == EditTool.Underline);
        return true;
    }

    // ---- 찾은 글자 ----

    /// <summary>찾은 자리를 모두 표시한다.</summary>
    public void ShowMatches(IReadOnlyList<FindMatch> matches, FindMatch? current)
    {
        ArgumentNullException.ThrowIfNull(matches);
        _matches = matches.ToLookup(match => match.Page);
        _currentMatch = current;
        InvalidateVisual();
    }

    /// <summary>찾은 자리가 보이도록 옮긴다. 페이지 정보를 읽은 뒤에 부른다.</summary>
    public void Reveal(FindMatch match)
    {
        ArgumentNullException.ThrowIfNull(match);
        if (match.Page >= PageCount) return;
        if (match.Rects.Count == 0) GoToPage(match.Page);
        else Reveal(match.Page, match.Rects[0]);
    }

    /// <summary>화면에 다 보이지 않으면 가운데로 옮긴다.</summary>
    private void Reveal(int page, PdfRect box)
    {
        if (ToScreen(page) is not { } toScreen) return;
        var bounds = Transform(toScreen, box);
        if (new Rect(_viewport).Contains(bounds)) return;
        SetCurrentPage(page);
        ScrollTo(_offset.X + bounds.X + bounds.Width / 2 - _viewport.Width / 2, _offset.Y + bounds.Y + bounds.Height / 2 - _viewport.Height / 2);
    }

    private void DrawTextMarks(DrawingContext context, int page)
    {
        bool hasMatches = _matches.Contains(page);
        if ((!hasMatches && _textSelection is null) || ToScreen(page) is not { } toScreen) return;
        foreach (var match in _matches[page])
        {
            var brush = ReferenceEquals(match, _currentMatch) ? CurrentMatchBrush : MatchBrush;
            foreach (var rect in match.Rects) context.DrawRectangle(brush, null, Transform(toScreen, rect));
        }
        if (TextOf(page) is not { } text || RangeOn(page, text) is not { } range) return;
        if (IsMarking)
        {
            if (Host is { } host && AnnotationFactory.Mark(text.LinesOf(range.Start, range.End), Tool == EditTool.Underline, host.Style.MarkupColor) is { } mark)
            {
                DrawAnnotation(context, page, mark);
            }
            return;
        }
        context.PushOpacity(0.35);
        foreach (var rect in text.RectsOf(range.Start, range.End)) context.DrawRectangle(SelectionBrush, null, Transform(toScreen, rect));
        context.Pop();
    }
}
