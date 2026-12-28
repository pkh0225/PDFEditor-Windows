using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace PDFEditor.Services;

/// <summary>창 위치. 단위는 DIP다.</summary>
public sealed record WindowPlacement(double Left, double Top, double Width, double Height, bool IsMaximized);

/// <summary>다음 실행까지 남기는 설정. %APPDATA%\PDFEditor\settings.json에 저장한다.</summary>
public sealed class AppSettings
{
    private const int MaximumRecentFiles = 10;

    private readonly string _path;

    private AppSettings(string path) => _path = path;

    private sealed record Stored(List<string>? RecentFiles, WindowPlacement? Window, bool? ChecksForUpdates = null, DateTime? UpdateSnoozedUntil = null,
        bool? OffersDefaultApp = null);

    /// <summary>설정 파일이 있는 폴더.</summary>
    public string Folder => Path.GetDirectoryName(_path) ?? "";

    /// <summary>최근 연 파일. 가장 최근 것이 앞에 온다.</summary>
    public IReadOnlyList<string> RecentFiles { get; private set; } = [];

    public WindowPlacement? Window { get; set; }

    /// <summary>앱을 켤 때 새 버전이 있는지 확인하는가.</summary>
    public bool ChecksForUpdates { get; private set; } = true;

    /// <summary>이때까지는 새 버전을 저절로 알리지 않는다.</summary>
    public DateTime? UpdateSnoozedUntil { get; private set; }

    /// <summary>앱을 켤 때 PDF 기본 앱이 아니면 기본 앱으로 쓸지 묻는가.</summary>
    public bool OffersDefaultApp { get; private set; } = true;

    public static string DefaultPath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PDFEditor", "settings.json");

    public static AppSettings Load(string path)
    {
        var settings = new AppSettings(path);
        try
        {
            if (!File.Exists(path)) return settings;
            if (JsonSerializer.Deserialize<Stored>(File.ReadAllText(path)) is not { } stored) return settings;
            settings.RecentFiles = stored.RecentFiles ?? [];
            settings.Window = stored.Window;
            settings.ChecksForUpdates = stored.ChecksForUpdates ?? true;
            settings.UpdateSnoozedUntil = stored.UpdateSnoozedUntil;
            settings.OffersDefaultApp = stored.OffersDefaultApp ?? true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // 설정을 읽지 못해도 기본값으로 계속 쓸 수 있다.
            Trace.TraceWarning($"설정을 읽지 못했습니다: {ex.Message}");
        }
        return settings;
    }

    public void AddRecentFile(string path)
    {
        RecentFiles = [path, .. Without(path).Take(MaximumRecentFiles - 1)];
        Save();
    }

    public void RemoveRecentFile(string path)
    {
        RecentFiles = [.. Without(path)];
        Save();
    }

    public void ClearRecentFiles()
    {
        RecentFiles = [];
        Save();
    }

    public void SetChecksForUpdates(bool isOn)
    {
        ChecksForUpdates = isOn;
        Save();
    }

    public void SnoozeUpdates(DateTime until)
    {
        UpdateSnoozedUntil = until;
        Save();
    }

    public void StopOfferingDefaultApp()
    {
        OffersDefaultApp = false;
        Save();
    }

    private IEnumerable<string> Without(string path) =>
        RecentFiles.Where(item => !string.Equals(item, path, StringComparison.OrdinalIgnoreCase));

    public void Save()
    {
        try
        {
            if (Path.GetDirectoryName(_path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            File.WriteAllText(_path, JsonSerializer.Serialize(new Stored([.. RecentFiles], Window, ChecksForUpdates, UpdateSnoozedUntil, OffersDefaultApp)));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // 설정 저장 실패가 문서 작업을 막지 않게 한다.
            Trace.TraceWarning($"설정을 저장하지 못했습니다: {ex.Message}");
        }
    }
}
