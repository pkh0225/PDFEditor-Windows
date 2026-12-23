using System.Globalization;
using PDFEditor.Pdfium;

namespace PDFEditor.Documents;

/// <summary>여러 페이지에 한 번에 넣는 글자.</summary>
/// <param name="Text">워터마크의 글자. 페이지 번호면 쓰지 않는다.</param>
/// <param name="Start">페이지 번호의 시작 값. null이면 워터마크다.</param>
/// <param name="Opacity">0보다 크고 1 이하인 불투명도.</param>
public sealed record PageLabel(string Text, int? Start, double FontSize, double Opacity);

/// <summary>워터마크와 페이지 번호.</summary>
public sealed partial class DocumentViewModel
{
    /// <summary>페이지마다 글자를 넣는다. 워터마크는 가운데, 번호는 아래쪽 가운데다. 한 번에 실행 취소된다.</summary>
    public Task AddLabelsAsync(IReadOnlyList<PageItem> pages, PageLabel label)
    {
        ArgumentNullException.ThrowIfNull(pages);
        ArgumentNullException.ThrowIfNull(label);
        return EditAnnotationsAsync(async () =>
        {
            var changes = new (PageItem Page, IReadOnlyList<Annotation> Annotations)[pages.Count];
            for (int order = 0; order < pages.Count; order++)
            {
                var content = pages[order].Content;
                var current = await content.ReadAnnotationsAsync();
                var facts = await content.Source.ReadFactsAsync(content.Index);
                string text = label.Start is { } start ? (start + order).ToString(CultureInfo.InvariantCulture) : label.Text;
                changes[order] = (pages[order], [.. current, AnnotationFactory.Label(
                    text, content.VisibleBox(facts.Boxes), content.TurnsFrom(facts.Boxes), label.FontSize, label.Opacity, label.Start is not null)]);
            }
            if (changes.Length > 0) ReplaceAnnotations(changes);
        });
    }
}
