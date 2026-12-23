using System.IO;
using PDFEditor.Pdfium;

namespace PDFEditor.Documents;

/// <summary>스캔한 페이지의 기울기 맞추기.</summary>
public sealed partial class DocumentViewModel
{
    /// <summary>페이지에서 글자를 찾아 기울어져 있으면 수평이 되게 돌린다. 여러 장도 한 번에 되돌릴 수 있다.</summary>
    /// <returns>알려 줄 문제. 모두 맞췄으면 null.</returns>
    public async Task<string?> StraightenAsync(
        IReadOnlyCollection<PageItem> targets, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        RequireModification();
        string? problem = null;
        await RunBusyAsync(async () =>
        {
            var pages = InOrder(targets);
            Dictionary<PageItem, PageContent> changes = [];
            int withoutText = 0, level = 0, tilted = 0, failed = 0;
            bool isKept = false;
            try
            {
                for (int index = 0; index < pages.Count; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var content = pages[index].Content;
                    try
                    {
                        double? angle = await Task.Run(() => PdfDocument.MeasureSkew(content), CancellationToken.None);
                        if (angle is not { } degrees) withoutText++;
                        else if (Math.Abs(degrees) < PageSkew.Minimum) level++;
                        else if (Math.Abs(degrees) >= PageSkew.Maximum - 0.2) tilted++;
                        else changes[pages[index]] = (await Task.Run(() => PdfDocument.Straighten(content, degrees), CancellationToken.None)).Pages[0];
                    }
                    catch (InvalidDataException)
                    {
                        // 읽을 수 없는 페이지는 건너뛰고 끝난 뒤 알린다.
                        failed++;
                    }
                    progress?.Report((index + 1.0) / pages.Count);
                }
                _added.AddRange(changes.Values.Select(content => content.Source));
                isKept = true;
            }
            finally
            {
                if (!isKept)
                {
                    foreach (var content in changes.Values) content.Source.Dispose();
                }
            }
            Replace(changes);
            problem = Explain(pages.Count, changes.Count, withoutText, level, tilted, failed);
        });
        return problem;
    }

    private static string? Explain(int total, int straightened, int withoutText, int level, int tilted, int failed)
    {
        if (straightened > 0) return withoutText + tilted + failed > 0 ? "일부 페이지는 글자가 없거나 기울기를 맞추지 못했습니다." : null;
        if (withoutText == total) return "글자를 찾지 못해 기울기를 맞출 수 없습니다.";
        if (tilted == total) return "기울기가 너무 커서 이 기능으로는 맞출 수 없습니다. 90° 회전을 사용해 주세요.";
        return level == total ? "글자가 이미 수평입니다." : "기울기를 맞추지 못했습니다.";
    }
}
