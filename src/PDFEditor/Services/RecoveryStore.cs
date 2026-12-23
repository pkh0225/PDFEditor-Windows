using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace PDFEditor.Services;

/// <summary>저장하지 않은 편집의 사본. 원본과 따로 문서마다 한 폴더에 보관한다.</summary>
public sealed class RecoveryStore(string folder)
{
    private const string DocumentName = "Document.pdf";
    private const string DetailsName = "Details.json";

    private sealed record Details(string? Source, DateTime Date);

    /// <param name="Source">원본 파일. 저장한 적 없는 새 문서면 null이다.</param>
    public sealed record Entry(Guid Id, string? Source, DateTime Date)
    {
        public string Name => Source is null ? "제목 없음.pdf" : Path.GetFileName(Source);
    }

    private string FolderOf(Guid id) => Path.Combine(folder, id.ToString("N"));

    public async Task SaveAsync(Guid id, byte[] data, string? source)
    {
        string own = FolderOf(id);
        Directory.CreateDirectory(own);
        await FileStore.WriteAtomicAsync(Path.Combine(own, DocumentName), data);
        // 정보 파일이 있어야 온전한 사본으로 보므로 문서를 다 쓴 뒤에 쓴다.
        await FileStore.WriteAtomicAsync(Path.Combine(own, DetailsName), JsonSerializer.SerializeToUtf8Bytes(new Details(source, DateTime.Now)));
    }

    /// <summary>남아 있는 사본. 오래된 것이 앞에 온다.</summary>
    public IReadOnlyList<Entry> List()
    {
        List<Entry> entries = [];
        try
        {
            if (!Directory.Exists(folder)) return [];
            foreach (string own in Directory.GetDirectories(folder))
            {
                if (!Guid.TryParseExact(Path.GetFileName(own), "N", out var id)) continue;
                // 쓰다가 꺼져 온전하지 않은 사본은 열 수 없으므로 문서 내용이 남지 않게 지운다.
                if (!File.Exists(Path.Combine(own, DetailsName))) Clear(id);
                else if (Read(own) is { } details) entries.Add(new Entry(id, details.Source, details.Date));
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"복구 사본을 찾지 못했습니다: {ex.Message}");
        }
        return [.. entries.OrderBy(entry => entry.Date)];
    }

    private static Details? Read(string own)
    {
        try
        {
            string path = Path.Combine(own, DetailsName);
            return File.Exists(path) && File.Exists(Path.Combine(own, DocumentName)) ? JsonSerializer.Deserialize<Details>(File.ReadAllText(path)) : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // 쓰다가 만 사본은 복구할 수 없다.
            Trace.TraceWarning($"복구 사본을 읽지 못했습니다: {ex.Message}");
            return null;
        }
    }

    public Task<byte[]> ReadAsync(Guid id) => File.ReadAllBytesAsync(Path.Combine(FolderOf(id), DocumentName));

    public void Clear(Guid id)
    {
        try
        {
            string own = FolderOf(id);
            if (!Directory.Exists(own)) return;
            // 문서를 쓰는 중이라 폴더를 지우지 못하더라도, 정보 파일이 없으면 복구할 사본으로 치지 않는다.
            File.Delete(Path.Combine(own, DetailsName));
            Directory.Delete(own, true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 지우지 못하면 다음에 켤 때 복구할지 다시 묻게 된다.
            Trace.TraceWarning($"복구 사본을 지우지 못했습니다: {ex.Message}");
        }
    }
}
