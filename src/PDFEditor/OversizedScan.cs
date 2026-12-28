using System.IO;
using System.Windows;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor;

/// <summary>스캔 해상도가 용지 크기로 잘못 저장된 페이지를 찾아 A4로 맞출지 묻는다.</summary>
internal static class OversizedScan
{
    private const double PointsPerMillimeter = 72 / 25.4;
    /// <summary>안내에 번호를 적을 페이지 수.</summary>
    private const int MaximumNumbers = 5;

    /// <summary>보이는 방향이 가로면 가로로 놓은 A4(pt).</summary>
    public static Size PaperFor(Size shown)
    {
        double shorter = 210 * PointsPerMillimeter;
        double longer = 297 * PointsPerMillimeter;
        return shown.Width > shown.Height ? new Size(longer, shorter) : new Size(shorter, longer);
    }

    /// <summary>A3보다 크고 그림의 픽셀 수와 용지 크기(pt)가 같은가. 스캔 앱이 픽셀 수를 용지 크기로 적은 경우다.</summary>
    public static bool Matches(PageContent page) =>
        Math.Max(page.Size.Width, page.Size.Height) > 420 * PointsPerMillimeter + 1 && page.Source.HasPixelSizedImage(page);

    /// <summary><paramref name="pages"/>에 지나치게 큰 스캔이 있으면 A4로 맞출지 묻는다.</summary>
    public static async Task OfferAsync(Window? owner, DocumentViewModel model, IReadOnlyList<PageItem> pages)
    {
        // 맞추면 페이지를 다시 만들므로, 편집을 제한한 문서에는 묻지 않는다.
        if (model.Document is not { CanModify: true }) return;
        try
        {
            (PageItem Item, PageContent Content)[] candidates = [.. pages.Select(page => (page, page.Content))];
            var (found, hasAnnotations) = await Task.Run(() =>
            {
                PageItem[] matched = [.. candidates.Where(page => Matches(page.Content)).Select(page => page.Item)];
                return (matched, candidates.Any(page => matched.Contains(page.Item) && HasAnnotations(page.Content)));
            });
            // 확인하는 동안 페이지를 지웠을 수 있다.
            PageItem[] targets = [.. found.Where(model.Pages.Contains)];
            if (targets.Length == 0 || model.IsBusy) return;
            if (MessageWindow.AskWith(owner, Heading(targets), Explain(targets, hasAnnotations), null, "그대로 두기", "A4로 맞추기") is null) return;
            await model.FitToA4Async(targets);
        }
        catch (ObjectDisposedException)
        {
            // 확인하는 동안 탭을 닫았다.
        }
        catch (Exception ex) when (ex is EditException or InvalidDataException or InvalidOperationException)
        {
            MessageWindow.ShowError(owner, $"페이지를 A4로 맞추지 못했습니다.\n{ex.Message}");
        }
    }

    private static bool HasAnnotations(PageContent page) => (page.Annotations?.Count ?? page.Source.ReadFacts(page.Index).Entries.Count) > 0;

    internal static string Heading(IReadOnlyList<PageItem> pages)
    {
        string numbers = string.Join(", ", pages.Take(MaximumNumbers).Select(page => page.Number));
        string rest = pages.Count > MaximumNumbers ? $" 외 {pages.Count - MaximumNumbers}페이지" : "페이지";
        return $"{numbers}{rest}가 일반 용지보다 훨씬 큽니다";
    }

    private static string Explain(IReadOnlyList<PageItem> pages, bool hasAnnotations)
    {
        var size = pages[0].Content.Size;
        string current = pages.Count == 1 ? $"현재 크기: {size.Width / PointsPerMillimeter:0} × {size.Height / PointsPerMillimeter:0} mm\n" : "";
        string merged = hasAnnotations ? "\n주석과 양식은 페이지 내용에 합쳐져 따로 고칠 수 없게 됩니다." : "";
        return $"{current}스캔 해상도가 용지 크기로 잘못 저장된 것 같습니다. A4 크기로 맞출까요?\n\n맞춘 뒤에도 Ctrl+Z로 되돌릴 수 있습니다.{merged}";
    }
}
