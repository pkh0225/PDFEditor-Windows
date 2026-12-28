using System.IO;
using System.Windows.Controls;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor;

/// <summary>고른 글자의 우클릭 메뉴와 스캔한 페이지의 글자 읽기.</summary>
public partial class DocumentView
{
    /// <summary>찾기 메뉴에 보여 줄 글자 수.</summary>
    private const int MaximumLabelLength = 20;

    /// <summary>스캔한 글자를 읽을지에 대한 답. 문서를 새로 열면 다시 묻는다.</summary>
    private enum ScanAnswer
    {
        None,
        Accepted,
        /// <summary>메뉴에서 직접 시작할 때만 읽는다.</summary>
        Declined,
        /// <summary>읽다가 멈췄다. 그 뒤로는 쓰려는 페이지만 읽는다.</summary>
        Stopped,
    }

    private ScanAnswer _scanAnswer;
    /// <summary>읽을지 묻거나 읽는 중인가. 창이 두 번 뜨지 않게 한다.</summary>
    private bool _isReadingScans;

    // ---- 우클릭 메뉴 ----

    private void OnTextContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        // 양식 칸에 적는 중이면 그 칸의 메뉴를 쓴다.
        if (!ReferenceEquals(e.OriginalSource, Viewer)) return;
        if (Viewer.HasTextSelection && Viewer.ContextMenu is { } menu) FillTextMenu(menu);
        else e.Handled = true;
    }

    private void FillTextMenu(ContextMenu menu)
    {
        menu.Items.Clear();
        bool canCopy = _model.Document is { CanCopy: true };
        if (_model.Document is { CanAnnotate: true })
        {
            Add("형광펜 칠하기", () => Viewer.MarkSelectionAsync(false));
            Add("밑줄 칠하기", () => Viewer.MarkSelectionAsync(true));
            menu.Items.Add(new Separator());
        }
        if (canCopy && Viewer.SelectionOnPage() is { } selection)
        {
            string label = selection.Text.Length > MaximumLabelLength ? selection.Text[..MaximumLabelLength].TrimEnd() + "…" : selection.Text;
            Add($"문서에서 “{label}” 찾기", () =>
            {
                FindSelection(selection);
                return Task.CompletedTask;
            });
        }
        var copy = Add("복사", CopyTextAsync);
        copy.IsEnabled = canCopy;
        copy.InputGestureText = "Ctrl+C";

        MenuItem Add(string text, Func<Task> run)
        {
            // 본문의 밑줄이 단축키 표시로 사라지지 않게 글자 그대로 넣는다.
            var item = new MenuItem { Header = new TextBlock { Text = text } };
            System.Windows.Automation.AutomationProperties.SetName(item, text);
            item.Click += async (_, _) => await run();
            menu.Items.Add(item);
            return item;
        }
    }

    // ---- 스캔한 글자 ----

    async Task<bool> IAnnotationHost.ReadScanAsync(int page)
    {
        if (page >= _model.Pages.Count || _scanAnswer == ScanAnswer.Declined || _isReadingScans) return false;
        var item = _model.Pages[page];
        await ReadScansAsync(async () =>
        {
            if (_scanAnswer == ScanAnswer.Stopped)
            {
                ReadScans([item.Content]);
                return;
            }
            if (!PdfDocument.CanRecognize)
            {
                TellMissingRecognizer();
                _scanAnswer = ScanAnswer.Declined;
                return;
            }
            var scans = await FindScansAsync(page);
            if (scans.Count == 0) return;
            if (_scanAnswer == ScanAnswer.None)
            {
                _scanAnswer = ConfirmReading(scans.Count) ? ScanAnswer.Accepted : ScanAnswer.Declined;
                if (_scanAnswer == ScanAnswer.Declined) return;
            }
            ReadScans(scans);
        });
        return item.Content.Source.FindRecognized(item.Content.Index, item.Content.Geometry) is { Text.Length: > 0 };
    }

    /// <summary>메뉴에서 스캔한 페이지의 글자를 읽는다.</summary>
    public Task ReadScansAsync() => ReadScansAsync(async () =>
    {
        if (!PdfDocument.CanRecognize)
        {
            TellMissingRecognizer();
            return;
        }
        var scans = await FindScansAsync(_model.CurrentPage?.Index ?? 0);
        if (scans.Count == 0)
        {
            MessageWindow.AskWith(OwnerWindow, "글자를 더 읽을 스캔 페이지가 없습니다", "글자 정보가 있거나 이미 읽은 페이지뿐입니다.", null, "닫기");
            return;
        }
        if (!ConfirmReading(scans.Count)) return;
        _scanAnswer = ScanAnswer.Accepted;
        ReadScans(scans);
    });

    private async Task ReadScansAsync(Func<Task> read)
    {
        if (_isReadingScans) return;
        _isReadingScans = true;
        try
        {
            await RunAsync(read);
        }
        finally
        {
            _isReadingScans = false;
        }
    }

    private void TellMissingRecognizer() => MessageWindow.AskWith(OwnerWindow, "스캔한 글자를 읽을 수 없습니다",
        "Windows 설정의 언어 및 지역에서 한국어의 광학 문자 인식(OCR)을 설치한 뒤 다시 시도하세요.", null, "닫기");

    private bool ConfirmReading(int count) => MessageWindow.Confirm(OwnerWindow, $"스캔한 페이지가 {count}쪽 있습니다",
        "글자를 읽으면 고르고 복사하거나, 글자를 따라 형광펜과 밑줄을 칠할 수 있습니다. 이 PC 안에서만 처리하고 파일은 바뀌지 않습니다.\n\n"
        + "나중에 편집 메뉴의 ‘스캔 글자 읽기…’에서 시작할 수도 있습니다.", "글자 읽기");

    /// <summary>아직 읽지 않은 스캔 페이지들. <paramref name="first"/>부터 끝까지, 그다음 앞쪽 순서다.</summary>
    private async Task<IReadOnlyList<PageContent>> FindScansAsync(int first)
    {
        var pages = PageContents();
        List<PageContent> scans = [];
        try
        {
            foreach (var page in pages.Skip(first).Concat(pages.Take(first)))
            {
                try
                {
                    if ((await page.ReadTextAsync()).IsScan) scans.Add(page);
                }
                catch (InvalidDataException)
                {
                    // 손상된 페이지는 읽을 수 없으므로 건너뛴다.
                }
            }
        }
        catch (ObjectDisposedException)
        {
            // 확인하는 동안 탭을 닫았다.
            return [];
        }
        return scans;
    }

    /// <summary>페이지들의 글자를 읽는다. 멈추면 그때까지 읽은 것은 남는다.</summary>
    private void ReadScans(IReadOnlyList<PageContent> pages)
    {
        int failed = 0;
        string Describe(double done) => $"글자 읽는 중 {Math.Min((int)Math.Round(done * pages.Count) + 1, pages.Count)}/{pages.Count}";
        try
        {
            ProgressWindow.Run(OwnerWindow, Describe(0), async (progress, token) =>
            {
                for (int index = 0; index < pages.Count; index++)
                {
                    try
                    {
                        await PdfDocument.RecognizeTextAsync(pages[index], token);
                    }
                    catch (InvalidDataException)
                    {
                        // 읽지 못한 페이지는 건너뛰고 끝난 뒤 알린다.
                        failed++;
                    }
                    progress.Report((index + 1.0) / pages.Count);
                }
            }, "멈추기", Describe);
        }
        catch (OperationCanceledException)
        {
            _scanAnswer = ScanAnswer.Stopped;
        }
        if (failed > 0) MessageWindow.ShowError(OwnerWindow, $"{failed}쪽의 글자를 읽지 못했습니다.");
    }
}
