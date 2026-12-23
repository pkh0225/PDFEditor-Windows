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
public sealed class WindowManager(AppSettings settings)
{
    private const string Filter = "PDF 문서 (*.pdf)|*.pdf";

    private readonly List<MainWindow> _windows = [];
    /// <summary>읽는 중인 파일. 같은 파일을 연달아 열어도 탭이 두 개 생기지 않게 한다.</summary>
    private readonly HashSet<string> _opening = new(StringComparer.OrdinalIgnoreCase);

    public AppSettings Settings { get; } = settings;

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

    private MainWindow? ActiveWindow => _windows.FirstOrDefault(window => window.IsActive) ?? _windows.LastOrDefault();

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
        window.Cursor = Cursors.AppStarting;
        try
        {
            byte[] data = await File.ReadAllBytesAsync(path);
            if (await UnlockAsync(data, Path.GetFileName(path), window) is not { } document) return;
            Settings.AddRecentFile(path);
            Show(document, path, window, target);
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

    private void Show(PdfDocument document, string? path, MainWindow window, DocumentViewModel? target)
    {
        // 파일을 읽는 동안 창을 닫았을 수 있다.
        if (!_windows.Contains(window))
        {
            if (ActiveWindow is not { } other)
            {
                document.Dispose();
                return;
            }
            window = other;
        }
        if (target is not { HasDocument: false } || !window.Tabs.Contains(target))
        {
            target = new DocumentViewModel();
            window.AddTab(target);
        }
        target.Load(document, path);
        window.SelectedTab = target;
        CommandManager.InvalidateRequerySuggested();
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
        int? choice = MessageWindow.Ask(window, "편집된 내용이 있습니다",
            $"원본 파일을 보존하려면 새 이름으로 저장하세요.\n“{tab.Name}”", "새 이름으로 저장…", "원본에 덮어쓰기");
        if (choice == 0) await SaveAsAsync(window, tab);
        else if (choice == 1) await WriteAsync(window, tab, path);
    }

    /// <summary>저장할 이름을 물어 저장한다. 저장했으면 true.</summary>
    public async Task<bool> SaveAsAsync(MainWindow window, DocumentViewModel tab)
    {
        if (!tab.HasDocument || tab.IsBusy) return false;
        var dialog = new SaveFileDialog
        {
            Filter = Filter,
            DefaultExt = ".pdf",
            AddExtension = true,
            Title = "편집한 PDF를 저장할 이름을 입력하세요",
            FileName = tab.SuggestedFileName,
            InitialDirectory = Path.GetDirectoryName(tab.FilePath)
                ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
        };
        if (dialog.ShowDialog(window) != true) return false;

        string path = dialog.FileName;
        if (FindOpen(path) is { } open && open.Tab != tab)
        {
            ShowError(window, $"“{Path.GetFileName(path)}” 파일이 다른 탭에 열려 있어 저장하지 않았습니다.\n"
                + "다른 이름으로 저장하거나 그 탭을 닫은 뒤 다시 시도하세요.");
            return false;
        }
        return await WriteAsync(window, tab, path);
    }

    private async Task<bool> WriteAsync(MainWindow window, DocumentViewModel tab, string path)
    {
        try
        {
            await tab.SaveAsync(path);
            Settings.AddRecentFile(path);
            return true;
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
    }

    private static void ShowError(Window owner, string message) => MessageWindow.ShowError(owner, message);
}
