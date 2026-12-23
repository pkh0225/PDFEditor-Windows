using System.IO;
using PDFEditor.Pdfium;
using PDFEditor.Services;

namespace PDFEditor.Documents;

/// <summary>용량을 줄여 저장한 결과.</summary>
/// <param name="Before">줄이지 않았을 때의 크기(바이트).</param>
public sealed record SavedSize(int Before, int After);

/// <summary>고른 페이지를 다른 파일로 내보내기. 지금 문서와 원본 파일은 바뀌지 않는다.</summary>
public sealed partial class DocumentViewModel
{
    /// <summary>확장자를 뺀 파일 이름. 내보내는 파일 이름의 앞부분으로 쓴다.</summary>
    public string BaseName => Path.GetFileNameWithoutExtension(Name);

    /// <summary>고른 페이지들을 새 PDF로 저장한다. 암호는 이 문서와 같게 건다.</summary>
    public Task ExportPdfAsync(IReadOnlyCollection<PageItem> targets, string path) => ExportAsync(async document =>
    {
        PageContent[] pages = [.. InOrder(targets).Select(page => page.Content)];
        var password = _password;
        byte[] data = await Task.Run(() => PdfDocument.Extract(document, [pages], password).Single());
        await FileStore.WriteAtomicAsync(path, data);
    });

    /// <summary>
    /// 정한 페이지 수마다 PDF를 하나씩 만들어 폴더에 저장한다. 중간에 멈춰도 이미 저장한 파일은 남는다.
    /// </summary>
    /// <param name="saved">파일을 하나 저장할 때마다 지금까지 저장한 수를 알린다.</param>
    public Task SplitAsync(int pagesPerFile, string folder, Action<int> saved, CancellationToken cancellationToken) => ExportAsync(async document =>
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(pagesPerFile);
        PageContent[][] groups = [.. Pages.Select(page => page.Content).Chunk(pagesPerFile)];
        string name = BaseName;
        using var files = PdfDocument.Extract(document, groups, _password).GetEnumerator();
        int first = 1;
        for (int index = 0; index < groups.Length; index++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.Run(files.MoveNext, CancellationToken.None);
            int last = first + groups[index].Length - 1;
            await FileStore.WriteAtomicAsync(Path.Combine(folder, $"{name}_{first}-{last}.pdf"), files.Current);
            first = last + 1;
            saved(index + 1);
        }
    });

    /// <summary>페이지를 JPG로 저장한다.</summary>
    /// <param name="files">페이지와 저장할 경로.</param>
    /// <param name="progress">처리한 비율(0~1).</param>
    /// <returns>저장한 페이지와 저장하지 못한 페이지의 번호.</returns>
    public async Task<(int Saved, IReadOnlyList<int> Failed)> ExportImagesAsync(
        IReadOnlyList<(PageItem Page, string Path)> files, IProgress<double> progress, CancellationToken cancellationToken)
    {
        int saved = 0;
        List<int> failed = [];
        await ExportAsync(async _ =>
        {
            for (int index = 0; index < files.Count && !cancellationToken.IsCancellationRequested; index++)
            {
                var (page, path) = files[index];
                var content = page.Content;
                try
                {
                    byte[] data = await Task.Run(() => PdfDocument.ToJpeg(content), CancellationToken.None)
                        ?? throw new InvalidDataException("페이지를 읽을 수 없습니다.");
                    await FileStore.WriteAtomicAsync(path, data);
                    saved++;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException)
                {
                    // 나머지 페이지는 계속 저장하고, 실패한 페이지는 끝난 뒤 알린다.
                    failed.Add(page.Number);
                }
                progress.Report((index + 1.0) / files.Count);
            }
        });
        return (saved, failed);
    }

    private async Task ExportAsync(Func<PdfDocument, Task> work)
    {
        var document = _document ?? throw new InvalidOperationException("열린 문서가 없습니다.");
        PendingInput?.Invoke();
        await RunBusyAsync(() => work(document));
    }

    /// <summary>용량을 줄인 사본을 저장한다.</summary>
    public async Task<SavedSize> SaveCompressedAsync(
        string path, CompressionStrength strength, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        SavedSize? size = null;
        await ExportAsync(async document =>
        {
            (byte[] data, size) = await BuildAsync(document, strength, progress, cancellationToken);
            await FileStore.WriteAtomicAsync(path, data);
        });
        return size ?? new SavedSize(0, 0);
    }

    /// <summary>지금 상태를 저장할 데이터로 만든다. 강도를 주면 용량을 줄인다.</summary>
    private async Task<(byte[] Data, SavedSize Size)> BuildAsync(
        PdfDocument document, CompressionStrength? strength, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        PageContent[] pages = [.. Pages.Select(page => page.Content)];
        var outline = OutlineToSave();
        var password = _password;
        return await Task.Run(() =>
        {
            if (strength is { } chosen)
            {
                var (reduced, before) = PdfDocument.Compress(document, pages, outline, password, chosen, progress, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                return (reduced, new SavedSize(before, reduced.Length));
            }
            byte[] data = PdfDocument.Assemble(document, pages, outline, password);
            return (data, new SavedSize(data.Length, data.Length));
        }, CancellationToken.None);
    }
}
