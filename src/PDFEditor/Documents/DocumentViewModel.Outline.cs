using System.Windows;
using PDFEditor.Pdfium;

namespace PDFEditor.Documents;

/// <summary>목차 항목을 옮길 방향.</summary>
public enum OutlineMove
{
    Up,
    Down,
    /// <summary>바로 위 항목의 하위 항목으로 넣는다.</summary>
    Indent,
    /// <summary>상위 항목과 같은 단계로 꺼낸다.</summary>
    Outdent,
}

/// <summary>목차 한 항목. 문서 순서로 늘어놓고, 다음 항목들의 단계가 더 깊으면 하위 항목이다.</summary>
/// <param name="Id">편집해도 바뀌지 않는 번호.</param>
/// <param name="Target">가리키는 페이지. 목록에서 지워졌으면 대상이 없는 것으로 본다.</param>
/// <param name="Origin">파일에 있던 항목이면 그 순서.</param>
/// <param name="IsRetargeted">가리키는 페이지를 새로 정했다.</param>
public sealed record OutlineItem(
    int Id, int Depth, string Title, PageItem? Target, Point Position, bool HasAction, string Uri, bool IsOpen, int? Origin, bool IsRetargeted);

/// <summary>목차 편집. 실행 취소는 페이지 편집과 같은 기록을 쓴다.</summary>
public sealed partial class DocumentViewModel
{
    private static readonly Point NoPosition = new(double.NaN, double.NaN);

    private IReadOnlyList<OutlineItem> _outline = [];
    /// <summary>파일에서 읽은 목차. 이것과 다를 때만 새로 저장한다.</summary>
    private IReadOnlyList<OutlineItem> _originalOutline = [];
    private int _nextOutlineId;

    /// <summary>목차나 목차가 가리키는 페이지의 번호가 바뀐 뒤 발생한다.</summary>
    public event Action? OutlineChanged;

    public IReadOnlyList<OutlineItem> Outline => _outline;

    private void LoadOutline(PdfDocument document)
    {
        _originalOutline =
        [
            .. document.Outline.Select((entry, index) => new OutlineItem(index, entry.Depth, entry.Title,
                entry.Page is { } page && page < Pages.Count ? Pages[page] : null, entry.Position, entry.HasAction, entry.Uri, entry.IsOpen, index, false)),
        ];
        _outline = _originalOutline;
        _nextOutlineId = _outline.Count;
    }

    private int Find(int id)
    {
        for (int index = 0; index < _outline.Count; index++)
        {
            if (_outline[index].Id == id) return index;
        }
        throw new EditException("목차 항목이 없어졌습니다.");
    }

    /// <summary>하위 항목까지 지난 다음 위치.</summary>
    private int EndOf(int index)
    {
        int end = index + 1;
        while (end < _outline.Count && _outline[end].Depth > _outline[index].Depth) end++;
        return end;
    }

    /// <summary>같은 상위 항목 아래에서 바로 앞에 있는 항목.</summary>
    private int? PreviousOf(int index)
    {
        for (int other = index - 1; other >= 0 && _outline[other].Depth >= _outline[index].Depth; other--)
        {
            if (_outline[other].Depth == _outline[index].Depth) return other;
        }
        return null;
    }

    public bool HasChildren(OutlineItem item) => Find(item.Id) is var index && EndOf(index) > index + 1;

    /// <summary>항목이 가리키는, 지금 문서에 있는 페이지.</summary>
    public PageItem? TargetOf(OutlineItem item) =>
        item.Target is { } page && page.Index < Pages.Count && Pages[page.Index] == page ? page : null;

    // ---- 편집 ----

    /// <summary>페이지를 목차에 넣는다. <paramref name="sibling"/>이 있으면 바로 아래에, 없으면 맨 끝에 넣는다.</summary>
    /// <returns>넣은 항목의 번호.</returns>
    public int AddOutline(string title, PageItem page, OutlineItem? sibling)
    {
        RequireAssembly();
        int at = sibling is null ? _outline.Count : EndOf(Find(sibling.Id));
        int id = _nextOutlineId++;
        var item = new OutlineItem(id, sibling?.Depth ?? 0, title, page, NoPosition, false, "", true, null, true);
        PerformOutline([.. _outline.Take(at), item, .. _outline.Skip(at)]);
        return id;
    }

    public void RenameOutline(OutlineItem item, string title)
    {
        RequireAssembly();
        if (item.Title != title) ReplaceOutline(item, item with { Title = title });
    }

    /// <summary>항목이 이 페이지를 가리키게 한다.</summary>
    public void RetargetOutline(OutlineItem item, PageItem page)
    {
        RequireAssembly();
        ReplaceOutline(item, item with { Target = page, Position = NoPosition, HasAction = false, Uri = "", IsRetargeted = true });
    }

    private void ReplaceOutline(OutlineItem item, OutlineItem changed)
    {
        int index = Find(item.Id);
        PerformOutline([.. _outline.Take(index), changed, .. _outline.Skip(index + 1)]);
    }

    /// <summary>항목을 하위 항목까지 지운다.</summary>
    public void DeleteOutline(OutlineItem item)
    {
        RequireAssembly();
        int index = Find(item.Id);
        PerformOutline([.. _outline.Take(index), .. _outline.Skip(EndOf(index))]);
    }

    public bool CanMove(OutlineItem item, OutlineMove move)
    {
        int index = Find(item.Id);
        return move switch
        {
            OutlineMove.Up or OutlineMove.Indent => PreviousOf(index) is not null,
            OutlineMove.Down => EndOf(index) is var end && end < _outline.Count && _outline[end].Depth == item.Depth,
            _ => item.Depth > 0,
        };
    }

    public void Move(OutlineItem item, OutlineMove move)
    {
        RequireAssembly();
        if (!CanMove(item, move)) return;
        int start = Find(item.Id);
        int end = EndOf(start);
        int shift = 0;
        int at = start;
        switch (move)
        {
            case OutlineMove.Up:
                at = PreviousOf(start) ?? start;
                break;
            case OutlineMove.Down:
                at = EndOf(end);
                break;
            case OutlineMove.Indent:
                // 바로 앞 항목의 마지막 하위 항목이 되므로 자리는 그대로고 단계만 깊어진다.
                shift = 1;
                break;
            case OutlineMove.Outdent:
                shift = -1;
                at = end;
                // 상위 항목의 나머지 하위 항목을 모두 지난 곳으로 간다.
                while (at < _outline.Count && _outline[at].Depth >= item.Depth) at++;
                break;
        }
        OutlineItem[] moved = [.. _outline.Skip(start).Take(end - start).Select(child => child with { Depth = child.Depth + shift })];
        var before = _outline.Take(at).Where((_, index) => index < start || index >= end);
        var after = _outline.Skip(at).Where((_, index) => index + at < start || index + at >= end);
        PerformOutline([.. before, .. moved, .. after]);
    }

    private void PerformOutline(OutlineItem[] after)
    {
        if (IsBusy) throw new EditException("이미 다른 작업을 하고 있습니다. 잠시 뒤 다시 시도하세요.");
        Perform(new DocumentState(Snapshot(), after), null);
    }

    // ---- 저장 ----

    /// <summary>저장할 목차. 파일에 있는 그대로 두면 되면 null이다.</summary>
    private IReadOnlyList<OutlineTarget>? OutlineToSave()
    {
        // 용지에 맞춘 페이지는 새 페이지로 바뀌어 저장되므로 원래 대상을 쓸 수 없다.
        bool IsReplaced(OutlineItem item) => TargetOf(item) is { } page && page.Content.Source != _document;
        if (ReferenceEquals(_outline, _originalOutline) && !_outline.Any(IsReplaced)) return null;
        return
        [
            .. _outline.Select(item => new OutlineTarget(item.Depth, item.Title, item.Origin,
                item.IsRetargeted || IsReplaced(item), TargetOf(item)?.Index, item.IsOpen)),
        ];
    }
}
