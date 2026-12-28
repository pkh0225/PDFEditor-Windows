using System.IO;
using System.Windows;
using System.Windows.Input;
using Microsoft.Win32;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PDFEditor.Services;

namespace PDFEditor;

/// <summary>모든 문서 창과 탭을 알고, 파일을 열고 저장한다. UI 스레드에서만 사용한다.</summary>
/// <param name="recoveryFolder">복구 사본을 둘 폴더. 주지 않으면 설정 폴더 아래에 둔다.</param>
/// <param name="recoveryDelay">편집한 뒤 사본을 만들 때까지의 시간. 주지 않으면 10초다.</param>
public sealed class WindowManager(AppSettings settings, string? recoveryFolder = null, TimeSpan? recoveryDelay = null)
{
    internal const string Filter = "PDF 문서 (*.pdf)|*.pdf";
    /// <summary>저장 창의 파일 형식에서 용량 줄이기를 고르게 한다. 순서는 <see cref="CompressionStrength"/>와 같다.</summary>
    private const string CompressionFilters = "|PDF 문서 - 용량 약하게 줄이기 (*.pdf)|*.pdf|PDF 문서 - 용량 보통으로 줄이기 (*.pdf)|*.pdf|PDF 문서 - 용량 강하게 줄이기 (*.pdf)|*.pdf";

    private readonly RecoveryStore _recovery = new(recoveryFolder ?? Path.Combine(settings.Folder, "Recovery"));
    private RecoveryKeeper? _keeper;
    private readonly List<MainWindow> _windows = [];
    /// <summary>읽는 중인 파일. 같은 파일을 연달아 열어도 탭이 두 개 생기지 않게 한다.</summary>
    private readonly HashSet<string> _opening = new(StringComparer.OrdinalIgnoreCase);

    public AppSettings Settings { get; } = settings;

    internal UpdateChecker Updates { get; } = new(settings);

    private RecoveryKeeper Keeper => _keeper ??= new RecoveryKeeper(_recovery, recoveryDelay ?? TimeSpan.FromSeconds(10));

    /// <summary>새 주석의 기본 스타일. 앱을 끄면 처음 값으로 돌아간다.</summary>
    public AnnotationStyle AnnotationStyle { get; } = new();

    public SignatureStore Signatures { get; } = new(Path.Combine(settings.Folder, "signature.dat"));

    /// <summary>창을 만든다. <paramref name="tab"/>이 없으면 빈 탭 하나로 시작한다.</summary>
    public MainWindow CreateWindow(DocumentViewModel? tab = null, DocumentView? view = null)
    {
        var window = new MainWindow(this, tab ?? new DocumentViewModel(), view);
        PlaceWindow(window);
        _windows.Add(window);
        window.Closed += (_, _) => _windows.Remove(window);
        return window;
    }

    private void PlaceWindow(MainWindow window)
    {
        if (Settings.Window is not { } saved) return;
        // 여러 창이 정확히 겹치지 않게 조금씩 비켜 놓는다.
        double shift = _windows.Count * 28;
        var bounds = new Rect(saved.Left + shift, saved.Top + shift,
            Math.Max(saved.Width, window.MinWidth), Math.Max(saved.Height, window.MinHeight));
        var screens = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop,
            SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        window.Width = bounds.Width;
        window.Height = bounds.Height;
        // 분리한 모니터 쪽에 저장된 창은 기본 위치(가운데)에 둔다.
        var titleBar = new Rect(bounds.Left + 80, bounds.Top, Math.Max(bounds.Width - 160, 1), 30);
        if (screens.Contains(titleBar))
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = bounds.Left;
            window.Top = bounds.Top;
        }
        if (saved.IsMaximized) window.WindowState = WindowState.Maximized;
    }

    internal MainWindow? ActiveWindow => _windows.FirstOrDefault(window => window.IsActive) ?? _windows.LastOrDefault();

    /// <summary>나중에 실행한 앱이 넘긴 파일을 열고 창을 앞으로 가져온다.</summary>
    public async Task ActivateAndOpenAsync(string[] paths)
    {
        if (ActiveWindow is not { } window) return;
        window.BringToFront();
        await OpenAllAsync(paths, window);
    }

    public async Task OpenAllAsync(IEnumerable<string> paths, MainWindow window)
    {
        foreach (string path in paths) await OpenAsync(path, window);
    }

    public async Task OpenWithDialogAsync(MainWindow window)
    {
        var dialog = new OpenFileDialog { Filter = Filter, Multiselect = true, Title = "열 PDF 파일을 선택하세요" };
        if (dialog.ShowDialog(window) == true) await OpenAllAsync(dialog.FileNames, window);
    }

    /// <summary>페이지를 보낼 수 있는 다른 문서들.</summary>
    internal IReadOnlyList<DocumentViewModel> OtherDocuments(DocumentViewModel document) =>
        [.. _windows.SelectMany(window => window.Tabs).Where(tab => tab != document && tab.HasDocument)];

    /// <summary>문서의 탭을 앞으로 가져온다.</summary>
    internal void Reveal(DocumentViewModel document)
    {
        if (_windows.FirstOrDefault(window => window.Tabs.Contains(document)) is not { } window) return;
        window.SelectedTab = document;
        window.BringToFront();
    }

    private (MainWindow Window, DocumentViewModel Tab)? FindOpen(string path)
    {
        foreach (var window in _windows)
        {
            foreach (var tab in window.Tabs)
            {
                if (tab.FilePath is { } opened && FileStore.IsSameFile(opened, path)) return (window, tab);
            }
        }
        return null;
    }

    /// <summary>파일을 연다. 이미 열려 있으면 그 탭을 보여 주고, 현재 탭이 비어 있으면 그 탭에 연다.</summary>
    public async Task OpenAsync(string path, MainWindow window)
    {
        if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
        {
            ShowError(window, "PDF 파일만 열 수 있습니다.");
            return;
        }
        if (FindOpen(path) is { } open)
        {
            open.Window.SelectedTab = open.Tab;
            open.Window.BringToFront();
            return;
        }
        if (!_opening.Add(path)) return;

        var target = window.SelectedTab;
        DocumentViewModel? opened = null;
        window.Cursor = Cursors.AppStarting;
        try
        {
            byte[] data = await File.ReadAllBytesAsync(path);
            if (await UnlockAsync(data, Path.GetFileName(path), window) is not { } document) return;
            Settings.AddRecentFile(path);
            opened = Show(document, path, window, target);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            Settings.RemoveRecentFile(path);
            ShowError(window, $"파일을 찾을 수 없습니다.\n{path}");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            ShowError(window, $"“{Path.GetFileName(path)}” 파일을 열지 못했습니다.\n{ex.Message}");
        }
        finally
        {
            _opening.Remove(path);
            window.Cursor = null;
        }
        if (opened is not null) await OversizedScan.OfferAsync(_windows.FirstOrDefault(item => item.Tabs.Contains(opened)), opened, [.. opened.Pages]);
    }

    /// <summary>필요하면 맞을 때까지 암호를 물어 문서를 연다. 취소하면 null.</summary>
    internal static async Task<PdfDocument?> UnlockAsync(byte[] data, string name, Window? window)
    {
        string? password = null;
        string message = "이 PDF를 열려면 암호를 입력하세요.";
        while (true)
        {
            try
            {
                return await Task.Run(() => PdfDocument.Open(data, password));
            }
            catch (PdfPasswordException)
            {
                password = PasswordWindow.Ask(window, $"“{name}”은(는) 암호로 보호되어 있습니다", message);
                if (password is null) return null;
                message = "암호가 맞지 않습니다. 다시 입력하세요.";
            }
        }
    }

    public void NewDocument(MainWindow window)
    {
        try
        {
            Show(PdfDocument.CreateBlank(), null, window, window.SelectedTab);
        }
        catch (InvalidOperationException ex)
        {
            ShowError(window, ex.Message);
        }
    }

    /// <summary>지난번에 저장하지 못하고 꺼진 편집이 있으면 복구할지 묻는다.</summary>
    public async Task OfferRecoveryAsync(MainWindow window)
    {
        _recovery.RemoveIncomplete();
        foreach (var entry in _recovery.List())
        {
            int? choice = MessageWindow.AskWith(window, "저장되지 않은 편집 사본이 있습니다",
                $"{entry.Date:g}에 자동 저장한 사본을 복구할까요?\n“{entry.Name}”", null, "나중에", "복구", "사본 삭제");
            if (choice == 1) _recovery.Clear(entry.Id);
            if (choice != 0) continue;
            try
            {
                byte[] data = await _recovery.ReadAsync(entry.Id);
                // 암호 입력을 취소하면 사본을 그대로 두고 다음에 다시 묻는다.
                if (await UnlockAsync(data, entry.Name, window) is { } document) Show(document, entry.Source, window, window.SelectedTab, entry.Id);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException)
            {
                ShowError(window, $"복구 사본을 열 수 없습니다.\n{ex.Message}");
            }
        }
    }

    /// <summary>닫은 문서의 복구 사본을 지운다.</summary>
    internal void Forget(DocumentViewModel tab) => Keeper.Forget(tab);

    /// <returns>문서를 연 탭. 그동안 모든 창을 닫았으면 null.</returns>
    private DocumentViewModel? Show(PdfDocument document, string? path, MainWindow window, DocumentViewModel? target, Guid? recovered = null)
    {
        // 파일을 읽는 동안 창을 닫았을 수 있다.
        if (!_windows.Contains(window))
        {
            if (ActiveWindow is not { } other)
            {
                document.Dispose();
                return null;
            }
            window = other;
        }
        if (target is not { HasDocument: false } || !window.Tabs.Contains(target))
        {
            target = new DocumentViewModel();
            window.AddTab(target);
        }
        target.Load(document, path, recovered is not null);
        Keeper.Watch(target, recovered);
        window.SelectedTab = target;
        CommandManager.InvalidateRequerySuggested();
        return target;
    }

    /// <summary>새 문서는 저장할 곳을 고르게 하고, 편집한 파일은 원본을 덮어쓸지 묻는다.</summary>
    public async Task SaveAsync(MainWindow window, DocumentViewModel tab)
    {
        if (!tab.CanSave) return;
        if (tab.FilePath is not { } path)
        {
            await SaveAsAsync(window, tab);
            return;
        }
        var compression = new CompressionPanel(true);
        int? choice = MessageWindow.AskWith(window, "편집된 내용이 있습니다",
            $"원본 파일을 보존하려면 새 이름으로 저장하세요.\n“{tab.Name}”", compression, "취소", "새 이름으로 저장…", "원본에 덮어쓰기");
        if (choice == 0)
        {
            if (AskPath(window, tab, "편집한 PDF를 저장할 이름을 입력하세요", tab.SuggestedFileName, false) is { } target)
            {
                await WriteAsync(window, tab, target.Path, compression.Strength);
            }
        }
        else if (choice == 1)
        {
            await WriteAsync(window, tab, path, compression.Strength);
        }
    }

    /// <summary>저장할 이름을 물어 저장한다. 저장했으면 true.</summary>
    public async Task<bool> SaveAsAsync(MainWindow window, DocumentViewModel tab)
    {
        if (!tab.HasDocument || tab.IsBusy) return false;
        return AskPath(window, tab, "편집한 PDF를 저장할 이름을 입력하세요", tab.SuggestedFileName, true) is { } target
            && await WriteAsync(window, tab, target.Path, target.Strength);
    }

    /// <summary>용량을 줄인 사본을 새 파일로 저장한다. 지금 열린 문서와 원본 파일은 바뀌지 않는다.</summary>
    public Task SaveCompressedAsync(MainWindow window, DocumentViewModel tab)
    {
        if (!tab.HasDocument || tab.IsBusy) return Task.CompletedTask;
        var panel = new CompressionPanel(false);
        int? choice = MessageWindow.AskWith(window, "용량 줄여 저장",
            "사진과 스캔 이미지를 다시 압축합니다. 글자는 그대로 남아 검색할 수 있습니다.\n원본은 바뀌지 않고 새 파일로 저장합니다.", panel, "취소", "저장…");
        if (choice is null || panel.Strength is not { } strength) return Task.CompletedTask;
        if (AskPath(window, null, "용량을 줄인 PDF를 저장할 이름을 입력하세요", $"{tab.BaseName}_축소.pdf", false, tab.FilePath) is not { } target) return Task.CompletedTask;
        return WriteAsync(window, tab, target.Path, strength, true);
    }

    /// <summary>저장할 위치를 묻는다. 취소했거나 저장할 수 없는 위치면 null.</summary>
    /// <param name="allowed">이미 열려 있어도 덮어쓸 수 있는 탭.</param>
    /// <param name="offersCompression">용량 줄이기를 파일 형식에서 고르게 한다.</param>
    /// <param name="nearby">처음에 보여 줄 폴더에 있는 파일.</param>
    private (string Path, CompressionStrength? Strength)? AskPath(
        MainWindow window, DocumentViewModel? allowed, string title, string name, bool offersCompression, string? nearby = null)
    {
        var dialog = new SaveFileDialog
        {
            Filter = offersCompression ? Filter + CompressionFilters : Filter,
            DefaultExt = ".pdf",
            AddExtension = true,
            Title = title,
            FileName = name,
            InitialDirectory = Path.GetDirectoryName(allowed?.FilePath ?? nearby)
                ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(window) != true) return null;
        try
        {
            RequireNotOpen(dialog.FileName, allowed);
        }
        catch (EditException ex)
        {
            ShowError(window, ex.Message);
            return null;
        }
        return (dialog.FileName, dialog.FilterIndex > 1 ? (CompressionStrength)(dialog.FilterIndex - 2) : null);
    }

    /// <summary>열려 있는 문서의 파일을 다른 내용으로 덮어쓰지 않게 한다.</summary>
    internal void RequireNotOpen(string path, DocumentViewModel? allowed)
    {
        if (FindOpen(path) is not { } open || open.Tab == allowed) return;
        throw new EditException($"“{Path.GetFileName(path)}” 파일이 탭에 열려 있어 저장하지 않았습니다.\n"
            + "다른 이름으로 저장하거나 그 탭을 닫은 뒤 다시 시도하세요.");
    }

    /// <param name="isCopy">사본만 만들고, 열려 있는 문서는 저장한 것으로 치지 않는다.</param>
    private async Task<bool> WriteAsync(MainWindow window, DocumentViewModel tab, string path, CompressionStrength? strength, bool isCopy = false)
    {
        SavedSize? size = null;
        try
        {
            if (strength is { } chosen)
            {
                ProgressWindow.Run(window, "용량을 줄이는 중…", async (progress, token) => size = isCopy
                    ? await tab.SaveCompressedAsync(path, chosen, progress, token) : await tab.SaveAsync(path, chosen, progress, token));
            }
            else
            {
                await tab.SaveAsync(path);
            }
        }
        catch (OperationCanceledException)
        {
            // 진행률 창에서 취소하면 아무 파일도 만들지 않는다.
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or EditException)
        {
            ShowError(window, $"저장하지 못했습니다.\n{ex.Message}");
            return false;
        }
        finally
        {
            CommandManager.InvalidateRequerySuggested();
        }
        if (!isCopy) Settings.AddRecentFile(path);
        if (size is not null) ShowSize(window, size, path);
        return true;
    }

    private static void ShowSize(MainWindow window, SavedSize size, string path)
    {
        string name = Path.GetFileName(path);
        bool isSmaller = size.After < size.Before;
        string message = isSmaller
            ? $"{SizeText(size.Before)} → {SizeText(size.After)} ({(size.Before - size.After) * 100.0 / size.Before:0}% 감소)\n“{name}”"
            : $"줄일 수 있는 이미지가 없거나 이미 충분히 압축되어 있어, 줄이지 않은 채로 저장했습니다. ({SizeText(size.Before)})\n“{name}”";
        if (MessageWindow.Tell(window, isSmaller ? "용량을 줄여 저장했습니다" : "이 문서는 용량이 줄지 않았습니다", message, "폴더에서 보기")) Explorer.ShowFile(path);
    }

    internal static string SizeText(int bytes) => bytes >= 1024 * 1024 ? $"{bytes / 1048576.0:0.0} MB" : $"{Math.Max(bytes / 1024.0, 1):0} KB";

    private static void ShowError(Window owner, string message) => MessageWindow.ShowError(owner, message);
}
