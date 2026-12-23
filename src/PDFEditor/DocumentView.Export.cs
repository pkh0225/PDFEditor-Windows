using System.IO;
using Microsoft.Win32;
using PDFEditor.Documents;
using PDFEditor.Services;

namespace PDFEditor;

/// <summary>고른 페이지를 PDF나 이미지로 저장하고, 문서를 여러 파일로 나눈다.</summary>
public partial class DocumentView
{
    private string ExportFolder =>
        Path.GetDirectoryName(_model.FilePath) ?? Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);

    /// <summary>미리 보며 페이지를 고르게 한다. 여러 장을 골라 두었으면 그 페이지들이 처음부터 선택되어 있다.</summary>
    private PageItem[]? PickPages(string heading)
    {
        if (_model.IsBusy) throw new EditException("이미 다른 작업을 하고 있습니다. 잠시 뒤 다시 시도하세요.");
        PageItem[] pages = [.. _model.Pages];
        var chosen = _selection.Count > 1 ? SelectedPages.Select(page => page.Index).ToHashSet() : null;
        var indices = PagePickerWindow.Ask(OwnerWindow, [.. pages.Select(page => page.Content)], _model.Name, heading, "저장", chosen);
        return indices is null ? null : [.. indices.Select(index => pages[index])];
    }

    /// <summary>고른 페이지만 새 PDF로 저장한다.</summary>
    public Task ExportPdfAsync() => RunAsync(async () =>
    {
        if (PickPages("PDF로 저장할 페이지를 선택하세요") is not { } pages) return;
        var dialog = new SaveFileDialog
        {
            Filter = WindowManager.Filter,
            DefaultExt = ".pdf",
            AddExtension = true,
            Title = $"선택한 {pages.Length}페이지를 새 PDF로 저장",
            FileName = $"{_model.BaseName}_발췌.pdf",
            InitialDirectory = ExportFolder,
        };
        if (dialog.ShowDialog(OwnerWindow) != true) return;
        _manager.RequireNotOpen(dialog.FileName, null);
        await _model.ExportPdfAsync(pages, dialog.FileName);
        Explorer.ShowFile(dialog.FileName);
    });

    /// <summary>고른 페이지를 JPG로 저장한다.</summary>
    public Task ExportImagesAsync() => RunAsync(() =>
    {
        if (_model.RequiresPassword && !MessageWindow.Confirm(OwnerWindow, "이미지에는 암호가 걸리지 않습니다",
            "암호로 보호된 문서지만, 저장한 JPG 파일은 누구나 열 수 있습니다.", "계속")) return Task.CompletedTask;
        if (PickPages("이미지로 저장할 페이지를 선택하세요") is not { } pages) return Task.CompletedTask;
        var dialog = new OpenFolderDialog { Title = $"선택한 {pages.Length}페이지를 JPG로 저장할 폴더를 선택하세요", InitialDirectory = ExportFolder };
        if (dialog.ShowDialog(OwnerWindow) != true) return Task.CompletedTask;
        string folder = dialog.FolderName;

        (PageItem Page, string Path)[] files = [.. pages.Select(page => (page, Path.Combine(folder, $"{_model.BaseName}_{page.Number}.jpg")))];
        int skipped = 0;
        int conflicts = files.Count(file => File.Exists(file.Path));
        if (conflicts > 0)
        {
            int? choice = MessageWindow.Ask(OwnerWindow, "같은 이름의 이미지가 있습니다",
                $"기존 파일 {conflicts}개를 어떻게 처리할까요? 선택은 이번 저장에 적용됩니다.", "이름 자동 변경", "덮어쓰기", "건너뛰기");
            if (choice is null) return Task.CompletedTask;
            if (choice == 0) files = [.. files.Select(file => (file.Page, FreePath(file.Path, ".jpg")))];
            if (choice == 2)
            {
                files = [.. files.Where(file => !File.Exists(file.Path))];
                skipped = pages.Length - files.Length;
            }
        }

        (int Saved, IReadOnlyList<int> Failed) result = (0, []);
        ProgressWindow.Run(OwnerWindow, "이미지로 저장하는 중…", async (progress, token) =>
            result = await _model.ExportImagesAsync(files, progress, token));
        ShowSaved(result.Saved, folder, result.Saved + result.Failed.Count == files.Length ? "이미지 저장이 완료되었습니다" : "이미지 저장을 멈췄습니다",
            (skipped > 0 ? $"\n{skipped}개 파일을 건너뛰었습니다." : "")
            + (result.Failed.Count > 0 ? $"\n저장하지 못한 페이지: {string.Join(", ", result.Failed)}" : ""));
        return Task.CompletedTask;
    });

    /// <summary>정한 페이지 수마다 새 PDF를 만든다.</summary>
    public Task SplitAsync() => RunAsync(() =>
    {
        if (_model.IsBusy) throw new EditException("이미 다른 작업을 하고 있습니다. 잠시 뒤 다시 시도하세요.");
        int total = _model.Pages.Count;
        if (SplitWindow.Ask(OwnerWindow, total) is not { } count) return Task.CompletedTask;
        var dialog = new OpenFolderDialog { Title = "나눈 파일을 저장할 위치를 선택하세요", InitialDirectory = ExportFolder };
        if (dialog.ShowDialog(OwnerWindow) != true) return Task.CompletedTask;

        string folder = FreePath(Path.Combine(dialog.FolderName, $"{_model.BaseName}_분할"), "");
        Directory.CreateDirectory(folder);
        int files = (total - 1) / count + 1;
        int saved = 0;
        string heading = "PDF를 나눠 저장했습니다";
        string detail = "";
        try
        {
            ProgressWindow.Run(OwnerWindow, "PDF를 나누는 중…", (progress, token) => _model.SplitAsync(count, folder, done =>
            {
                saved = done;
                progress.Report((double)done / files);
            }, token));
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException or UnauthorizedAccessException or InvalidDataException)
        {
            heading = "작업이 중단되었습니다";
            if (ex is not OperationCanceledException) detail = $"\n{ex.Message}";
        }
        ShowSaved(saved, folder, heading, detail);
        return Task.CompletedTask;
    });

    private void ShowSaved(int count, string folder, string heading, string detail)
    {
        if (MessageWindow.Tell(OwnerWindow, heading, $"{count}개 파일을 저장했습니다.\n{folder}{detail}", "폴더 열기")) Explorer.Open(folder);
    }

    /// <summary>같은 이름이 있으면 확장자 앞에 번호를 붙인다. 폴더 이름의 점은 확장자가 아니므로 확장자를 따로 받는다.</summary>
    internal static string FreePath(string path, string extension)
    {
        string stem = path[..^extension.Length];
        for (int suffix = 2; Path.Exists(path); suffix++) path = $"{stem}_{suffix}{extension}";
        return path;
    }
}
