using System.IO;
using System.Windows;
using PDFEditor.Pdfium;

namespace PDFEditor.Documents;

/// <summary>할 수 없는 편집이다. 메시지를 사용자에게 그대로 보여 준다.</summary>
public sealed class EditException(string message) : Exception(message);

/// <summary>페이지를 옮길 위치.</summary>
public enum PagePlacement
{
    Up,
    Down,
    First,
    Last,
}

/// <param name="Focus">보여 줄 페이지. null이면 보던 곳에 그대로 있는다.</param>
/// <param name="Selection">새로 고를 페이지들. null이면 고른 페이지를 유지한다.</param>
/// <param name="Annotated">주석만 바뀐 페이지들. 비어 있지 않으면 순서와 크기는 그대로다.</param>
public sealed record PagesChange(PageItem? Focus, IReadOnlyList<PageItem>? Selection, IReadOnlyList<PageItem> Annotated);

/// <summary>페이지 편집과 실행 취소.</summary>
public sealed partial class DocumentViewModel
{
    private readonly record struct PageState(PageItem Item, PageContent Content);

    /// <summary>실행 취소로 되돌리는 문서 상태 전체.</summary>
    private sealed record DocumentState(PageState[] Pages, IReadOnlyList<OutlineItem> Outline);

    /// <summary>편집 전후의 상태. 되돌리기는 이전 상태를 다시 적용하는 것이다.</summary>
    private sealed record Edit(DocumentState Before, DocumentState After);

    private readonly List<Edit> _undo = [];
    private readonly List<Edit> _redo = [];
    /// <summary>다른 파일이나 복제로 들어온 페이지의 원본. 되돌리면 다시 필요하므로 탭을 닫을 때까지 갖고 있는다.</summary>
    private readonly List<PdfDocument> _added = [];
    /// <summary>마지막으로 저장했을 때의 편집. 이것과 다르면 저장하지 않은 내용이 있다.</summary>
    private Edit? _savedEdit;

    /// <summary>페이지 구성이 바뀐 뒤 발생한다.</summary>
    public event Action<PagesChange>? PagesChanged;

    /// <summary>목록을 고치는 중인가. 그동안 화면은 선택 변경을 무시해야 한다.</summary>
    public bool IsUpdatingPages { get; private set; }

    public bool IsEdited => HasDocument
        && (_isRecovered || !ReferenceEquals(_undo.LastOrDefault(), _savedEdit) || !ReferenceEquals(_password, _savedPassword) || _pendingInput is not null);

    public bool CanUndo => _undo.Count > 0 && !IsBusy;

    public bool CanRedo => _redo.Count > 0 && !IsBusy;

    public void Undo()
    {
        if (!CanUndo) return;
        var edit = _undo[^1];
        _undo.RemoveAt(_undo.Count - 1);
        _redo.Add(edit);
        Show(edit.Before, null);
    }

    public void Redo()
    {
        if (!CanRedo) return;
        var edit = _redo[^1];
        _redo.RemoveAt(_redo.Count - 1);
        _undo.Add(edit);
        Show(edit.After, null);
    }

    // ---- 규칙 ----

    /// <summary>페이지를 넣고 빼고 옮길 수 있는지 창을 열기 전에 확인한다.</summary>
    public void RequireAssembly()
    {
        if (_document is not { CanAssemble: true }) throw Restricted();
    }

    /// <summary>삭제할 수 있는지 확인 창을 띄우기 전에 확인한다.</summary>
    public void RequireDeletable(IReadOnlyCollection<PageItem> targets)
    {
        RequireAssembly();
        if (targets.Count >= Pages.Count) throw new EditException("마지막 한 페이지는 삭제할 수 없습니다.");
    }

    private static EditException Restricted() => new("이 PDF는 작성자가 편집을 제한해 이 작업을 할 수 없습니다.");

    /// <summary>자르기와 크기 변경을 할 수 있는지 창을 열기 전에 확인한다.</summary>
    public void RequireModification()
    {
        if (_document is not { CanModify: true }) throw Restricted();
    }

    private List<PageItem> InOrder(IEnumerable<PageItem> targets)
    {
        var chosen = targets.ToHashSet();
        return [.. Pages.Where(chosen.Contains)];
    }

    // ---- 회전, 자르기, 크기 ----

    public void Rotate(IReadOnlyCollection<PageItem> targets, bool left)
    {
        RequireAssembly();
        Replace(targets.ToDictionary(page => page, page => page.Content.Rotate(left ? -1 : 1)));
    }

    /// <summary>화면에서 고른 영역(왼쪽 위 원점, 0~1)만 보이게 자른다. null이면 원래 용지 전체를 보인다.</summary>
    public async Task CropAsync(PageItem page, Rect? unit)
    {
        RequireModification();
        await RunBusyAsync(async () =>
        {
            var content = page.Content;
            var original = await content.ReadBoxesAsync();
            var crop = unit is { } area ? content.ToPageRect(original, area) : content.Geometry.Media ?? original.Media;
            if (crop.Width <= 1 || crop.Height <= 1) throw new EditException("남길 영역이 너무 작습니다.");
            if (crop == content.VisibleBox(original)) return;
            Replace(new Dictionary<PageItem, PageContent> { [page] = content.WithBoxes(original, null, crop) });
        });
    }

    /// <summary>용지 크기를 바꾼다. <paramref name="paper"/>는 보이는 방향의 크기(pt)다.</summary>
    public async Task ResizeAsync(IReadOnlyCollection<PageItem> targets, Size paper, bool fitsContent)
    {
        RequireModification();
        await RunBusyAsync(async () =>
        {
            (PageItem Item, PageContent Content)[] pages = [.. InOrder(targets).Select(page => (page, page.Content))];
            var changes = await Task.Run(() => pages.ToDictionary(
                page => page.Item, page => fitsContent ? PdfDocument.FitContent(page.Content, paper).Pages[0] : Center(page.Content, paper)));
            if (fitsContent) _added.AddRange(changes.Values.Select(content => content.Source));
            Replace(changes);
        });
    }

    /// <summary>스캔 해상도가 용지 크기로 잘못 저장된 페이지들을 보이는 방향의 A4에 맞춘다. 보던 페이지는 그대로 있는다.</summary>
    public async Task FitToA4Async(IReadOnlyCollection<PageItem> targets)
    {
        RequireModification();
        await RunBusyAsync(async () =>
        {
            (PageItem Item, PageContent Content)[] pages = [.. InOrder(targets).Select(page => (page, page.Content))];
            var changes = await Task.Run(() => pages.ToDictionary(page => page.Item, page => PdfDocument.FitContent(page.Content, OversizedScan.PaperFor(page.Content.Size)).Pages[0]));
            _added.AddRange(changes.Values.Select(content => content.Source));
            Replace(changes, CurrentPage);
        });
    }

    /// <summary>내용 크기는 그대로 두고, 보이던 부분의 가운데를 기준으로 용지만 바꾼다.</summary>
    private static PageContent Center(PageContent content, Size paper)
    {
        var original = content.Source.ReadBoxes(content.Index);
        var visible = content.VisibleBox(original);
        bool isSideways = ((original.Turns + content.Geometry.Turns) & 1) != 0;
        double width = isSideways ? paper.Height : paper.Width;
        double height = isSideways ? paper.Width : paper.Height;
        double left = (visible.Left + visible.Right - width) / 2;
        double bottom = (visible.Bottom + visible.Top - height) / 2;
        var box = new PdfRect(left, bottom, left + width, bottom + height);
        return content.WithBoxes(original, box, box);
    }

    // ---- 순서와 삭제 ----

    /// <summary>한 칸 위/아래, 또는 맨 앞/맨 뒤로 옮긴다. 서로의 순서는 유지한다.</summary>
    public void Move(IReadOnlyCollection<PageItem> targets, PagePlacement placement)
    {
        if (!CanMove(targets, placement)) return;
        var picked = InOrder(targets);
        MoveTo(picked, placement switch
        {
            PagePlacement.Up => picked[0].Index - 1,
            PagePlacement.Down => picked[^1].Index + 2,
            PagePlacement.First => 0,
            _ => Pages.Count,
        });
    }

    public bool CanMove(IReadOnlyCollection<PageItem> targets, PagePlacement placement)
    {
        if (targets.Count == 0 || targets.Count >= Pages.Count) return false;
        return placement is PagePlacement.Up or PagePlacement.First
            ? targets.Min(page => page.Index) > 0
            : targets.Max(page => page.Index) < Pages.Count - 1;
    }

    /// <summary>페이지들을 지금 <paramref name="index"/>번째에 있는 페이지 앞으로 옮긴다. 끝으로 옮기려면 페이지 수를 준다.</summary>
    public void MoveTo(IReadOnlyCollection<PageItem> targets, int index)
    {
        RequireAssembly();
        var picked = InOrder(targets);
        var chosen = picked.ToHashSet();
        PageItem[] order =
        [
            .. Pages.Take(index).Where(page => !chosen.Contains(page)),
            .. picked,
            .. Pages.Skip(index).Where(page => !chosen.Contains(page)),
        ];
        if (order.SequenceEqual(Pages)) return;
        Perform([.. order.Select(page => new PageState(page, page.Content))], picked);
    }

    public void Delete(IReadOnlyCollection<PageItem> targets)
    {
        RequireDeletable(targets);
        if (targets.Count == 0) return;
        var removed = targets.ToHashSet();
        Perform([.. Snapshot().Where(state => !removed.Contains(state.Item))], null);
    }

    // ---- 추가 ----

    /// <summary>기준 페이지의 앞이나 뒤에 같은 크기의 빈 페이지를 넣는다.</summary>
    public void InsertBlank(PageItem anchor, bool below)
    {
        RequireAssembly();
        Insert(PdfDocument.CreateBlank(anchor.Content.Size), null, below ? anchor.Index + 1 : anchor.Index, false);
    }

    /// <summary>페이지를 주석과 함께 복제해 고른 페이지 중 마지막 페이지 뒤에 넣는다.</summary>
    public async Task DuplicateAsync(IReadOnlyCollection<PageItem> targets)
    {
        RequireAssembly();
        await RunBusyAsync(async () =>
        {
            var picked = InOrder(targets);
            PageContent[] contents = [.. picked.Select(page => page.Content)];
            Insert(await Task.Run(() => PdfDocument.Copy(contents)), null, picked[^1].Index + 1, true);
        });
    }

    /// <summary>문서들의 고른 페이지를 기준 페이지의 앞이나 뒤에 넣는다. 문서의 수명은 이 객체가 넘겨받는다.</summary>
    public void InsertDocuments(PageItem anchor, bool below, IReadOnlyList<(PdfDocument Document, IReadOnlyList<int>? Indices)> documents)
    {
        RequireAssembly();
        if (!Pages.Contains(anchor)) throw new EditException("기준 페이지가 없어져 추가하지 못했습니다.");
        _added.AddRange(documents.Select(item => item.Document));
        Insert([.. documents.SelectMany(item =>
            item.Indices is null ? item.Document.Pages : item.Indices.Select(index => item.Document.Pages[index]))],
            below ? anchor.Index + 1 : anchor.Index, false);
    }

    private void Insert(PdfDocument document, IReadOnlyList<int>? indices, int at, bool selects)
    {
        _added.Add(document);
        Insert(indices is null ? document.Pages : [.. indices.Select(index => document.Pages[index])], at, selects);
    }

    private void Insert(IReadOnlyList<PageContent> contents, int at, bool selects)
    {
        if (contents.Count == 0) return;
        PageState[] added = [.. contents.Select(content => new PageState(new PageItem(content), content))];
        var current = Snapshot();
        at = Math.Clamp(at, 0, current.Length);
        Perform([.. current.Take(at), .. added, .. current.Skip(at)], selects ? [.. added.Select(state => state.Item)] : [added[0].Item]);
    }

    /// <summary>
    /// 다른 문서의 페이지를 복사해 넣는다. <paramref name="moves"/>이면 원래 문서에서는 지운다.
    /// 실행 취소 기록은 문서마다 따로 남는다.
    /// </summary>
    public async Task ReceiveAsync(DocumentViewModel source, IReadOnlyCollection<PageItem> targets, int index, bool moves)
    {
        ArgumentNullException.ThrowIfNull(source);
        RequireAssembly();
        // 제한된 문서의 페이지를 옮기면 제한이 풀린 사본이 생긴다.
        if (source.Document is not { IsEditingRestricted: false })
        {
            throw new EditException($"“{source.Name}”은(는) 작성자가 편집을 제한해 다른 문서로 페이지를 보낼 수 없습니다.");
        }
        if (moves && targets.Count >= source.Pages.Count)
        {
            throw new EditException("문서의 모든 페이지를 옮길 수는 없습니다. 한 페이지 이상 남기거나 복사하세요.");
        }
        if (targets.Count == 0) return;
        await RunBusyAsync(() => source.RunBusyAsync(async () =>
        {
            var picked = source.InOrder(targets);
            PageContent[] contents = [.. picked.Select(page => page.Content)];
            Insert(await Task.Run(() => PdfDocument.Copy(contents)), null, index, true);
            if (moves) source.Delete(picked);
        }));
    }

    // ---- 적용 ----

    private PageState[] Snapshot() => [.. Pages.Select(page => new PageState(page, page.Content))];

    /// <summary>순서는 그대로 두고 일부 페이지의 내용만 바꾼다.</summary>
    /// <param name="focus">바꾼 뒤 보여 줄 페이지. 주지 않으면 처음으로 바뀐 페이지다.</param>
    private void Replace(IReadOnlyDictionary<PageItem, PageContent> changes, PageItem? focus = null)
    {
        PageState[] after = [.. Snapshot().Select(state => changes.TryGetValue(state.Item, out var changed) ? state with { Content = changed } : state)];
        if (after.SequenceEqual(Snapshot())) return;
        Perform(after, focus is null ? null : [focus], focus);
    }

    private void Perform(PageState[] after, IReadOnlyList<PageItem>? selection, PageItem? focus = null) =>
        Perform(new DocumentState(after, _outline), selection, focus);

    private void Perform(DocumentState after, IReadOnlyList<PageItem>? selection, PageItem? focus = null)
    {
        _undo.Add(new Edit(new DocumentState(Snapshot(), _outline), after));
        _redo.Clear();
        Show(after, selection, focus);
    }

    private void Show(DocumentState target, IReadOnlyList<PageItem>? selection, PageItem? focus = null)
    {
        _outline = target.Outline;
        if (!target.Pages.SequenceEqual(Snapshot())) Show(target.Pages, selection, focus);
        NotifyState();
        OutlineChanged?.Invoke();
    }

    /// <summary>목록을 <paramref name="target"/>과 같게 만들고, 바뀐 곳을 보여 주도록 알린다.</summary>
    private void Show(PageState[] target, IReadOnlyList<PageItem>? selection, PageItem? focus)
    {
        var existing = Pages.ToHashSet();
        var kept = target.Select(state => state.Item).ToHashSet();
        List<PageItem> changed = [.. target.Where(state => !existing.Contains(state.Item) || state.Item.Content != state.Content).Select(state => state.Item)];
        int firstRemoved = Pages.TakeWhile(kept.Contains).Count();
        bool hasRemoved = firstRemoved < Pages.Count;
        bool isAnnotation = changed.Count > 0 && target.Select(state => state.Item).SequenceEqual(Pages)
            && target.All(state => state.Item.Content.IsSamePage(state.Content));

        IsUpdatingPages = true;
        try
        {
            foreach (var state in target) state.Item.Content = state.Content;
            for (int index = Pages.Count - 1; index >= 0; index--)
            {
                if (!kept.Contains(Pages[index])) Pages.RemoveAt(index);
            }
            for (int index = 0; index < target.Length; index++)
            {
                var item = target[index].Item;
                if (index < Pages.Count && Pages[index] == item) continue;
                if (existing.Contains(item)) Pages.Move(Pages.IndexOf(item), index);
                else Pages.Insert(index, item);
            }
            for (int index = 0; index < Pages.Count; index++) Pages[index].Index = index;

            if (isAnnotation)
            {
                PagesChanged?.Invoke(new PagesChange(null, null, changed));
            }
            else
            {
                if (focus is null && changed.Count > 0) focus = changed[0];
                else if (focus is null && hasRemoved) focus = Pages[Math.Min(firstRemoved, Pages.Count - 1)];
                CurrentPage = focus ?? CurrentPage;
                PagesChanged?.Invoke(new PagesChange(focus, selection ?? (changed.Count > 0 ? changed : focus is null ? null : [focus]), []));
            }
        }
        finally
        {
            IsUpdatingPages = false;
        }
    }
}
