using PDFEditor.Pdfium;

namespace PDFEditor.Documents;

/// <summary>주석 편집. 실행 취소는 페이지 편집과 같은 기록을 쓴다.</summary>
public sealed partial class DocumentViewModel
{
    /// <summary>주석을 만들고 고칠 수 있는지 도구를 켜기 전에 확인한다.</summary>
    public void RequireAnnotating()
    {
        if (_document is not { CanAnnotate: true }) throw new EditException("이 PDF는 작성자가 주석 편집을 제한해 이 작업을 할 수 없습니다.");
    }

    public Task AddAnnotationAsync(PageItem page, Annotation annotation)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        return AddAnnotationsAsync([(page, annotation)]);
    }

    /// <summary>여러 페이지에 주석을 넣는다. 한 번에 되돌릴 수 있다.</summary>
    public Task AddAnnotationsAsync(IReadOnlyList<(PageItem Page, Annotation Annotation)> added)
    {
        ArgumentNullException.ThrowIfNull(added);
        return EditAnnotationsAsync(async () =>
        {
            List<(PageItem, IReadOnlyList<Annotation>)> changes = [];
            foreach (var group in added.GroupBy(item => item.Page, item => item.Annotation))
            {
                changes.Add((group.Key, [.. await group.Key.Content.ReadAnnotationsAsync(), .. group]));
            }
            ReplaceAnnotations([.. changes]);
        });
    }

    public Task RemoveAnnotationAsync(PageItem page, Annotation annotation) => EditAnnotationsAsync(async () =>
    {
        var current = await page.Content.ReadAnnotationsAsync();
        if (current.Any(item => ReferenceEquals(item, annotation)))
        {
            ReplaceAnnotations((page, [.. current.Where(item => !ReferenceEquals(item, annotation))]));
        }
    });

    /// <summary>주석을 고치거나 옮긴다. 다른 페이지로 옮기면 그 페이지의 맨 위에 놓인다.</summary>
    /// <returns>목록에 들어간 주석. 바뀐 것이 없으면 원래 주석이다.</returns>
    public async Task<Annotation> ChangeAnnotationAsync(PageItem page, Annotation annotation, PageItem target, Annotation changed)
    {
        ArgumentNullException.ThrowIfNull(annotation);
        ArgumentNullException.ThrowIfNull(changed);
        var result = annotation;
        if (page == target && annotation == changed) return result;
        await EditAnnotationsAsync(async () =>
        {
            if (!Pages.Contains(page) || !Pages.Contains(target)) throw new EditException("페이지가 없어져 주석을 바꾸지 못했습니다.");
            var current = await page.Content.ReadAnnotationsAsync();
            if (!current.Any(item => ReferenceEquals(item, annotation))) throw new EditException("주석이 없어져 바꾸지 못했습니다.");
            if (page != target || !changed.IsMovedFrom(annotation)) changed = await CompleteAsync(page.Content, changed);
            if (page == target)
            {
                ReplaceAnnotations((page, [.. current.Select(item => ReferenceEquals(item, annotation) ? changed : item)]));
            }
            else
            {
                changed = changed with { Origin = null };
                var others = await target.Content.ReadAnnotationsAsync();
                ReplaceAnnotations((page, [.. current.Where(item => !ReferenceEquals(item, annotation))]), (target, [.. others, changed]));
            }
            result = changed;
        });
        return result;
    }

    /// <summary>파일에서 읽은 주석을 새로 그려 저장할 수 있도록 글자 모양과 그림을 채운다.</summary>
    private static async Task<Annotation> CompleteAsync(PageContent content, Annotation annotation)
    {
        if (annotation is ImageAnnotation { Picture: null, Origin: { } order } image)
        {
            var picture = await Task.Run(() => content.Source.ReadPicture(content.Index, order));
            return image with { Picture = picture ?? throw new EditException("이 이미지는 옮기거나 지울 수만 있습니다.") };
        }
        return AnnotationFactory.Prepare(annotation);
    }

    private Task EditAnnotationsAsync(Func<Task> edit)
    {
        RequireAnnotating();
        return RunBusyAsync(edit);
    }

    private void ReplaceAnnotations(params (PageItem Page, IReadOnlyList<Annotation> Annotations)[] changes) =>
        Replace(changes.ToDictionary(change => change.Page, change => change.Page.Content with { Annotations = change.Annotations }));
}
