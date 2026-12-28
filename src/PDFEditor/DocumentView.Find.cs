using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor;

/// <summary>본문 찾기와 복사.</summary>
public partial class DocumentView
{
    private readonly DispatcherTimer _findTimer = new() { Interval = TimeSpan.FromMilliseconds(180) };
    private CancellationTokenSource? _finding;
    /// <summary>마지막으로 시작한 찾기. 스캔한 페이지는 오래 걸리므로, 그동안 Enter를 누르면 끝나기를 기다린다.</summary>
    private Task _findRun = Task.CompletedTask;
    private IReadOnlyList<FindMatch> _found = [];
    private int _foundIndex;
    /// <summary>찾은 자리를 한 번이라도 보여 주었는가. 처음에는 넘기지 않고 첫 자리부터 보여 준다.</summary>
    private bool _isFoundRevealed;
    /// <summary>고른 글자로 찾을 때 그 글자의 자리. 다른 자리로 넘어가지 않고 여기를 현재 결과로 삼는다.</summary>
    private (int Page, int Start)? _findFrom;

    private void StartFind()
    {
        _findTimer.Tick += async (_, _) => await StartFindingAsync();
        Unloaded += (_, _) =>
        {
            _findTimer.Stop();
            _finding?.Cancel();
        };
        Loaded += (_, _) => RestartFind();
    }

    public void OpenFind()
    {
        FindBar.Visibility = Visibility.Visible;
        FindBox.Focus();
        FindBox.SelectAll();
        RestartFind();
    }

    private void CloseFind()
    {
        FindBar.Visibility = Visibility.Collapsed;
        ClearFound();
        Viewer.Focus();
    }

    private void ClearFound()
    {
        _findTimer.Stop();
        _finding?.Cancel();
        _found = [];
        _foundIndex = 0;
        _isFoundRevealed = false;
        FindCount.Text = "";
        FindCount.ToolTip = null;
        Viewer.ShowMatches(_found, null);
    }

    /// <summary>입력이 멈추면 다시 찾는다.</summary>
    private void RestartFind()
    {
        ClearFound();
        if (FindBar.Visibility == Visibility.Visible && FindBox.Text.Trim().Length > 0) _findTimer.Start();
    }

    private Task StartFindingAsync() => _findRun = FindAsync();

    private async Task FindAsync()
    {
        _findTimer.Stop();
        _finding?.Cancel();
        string query = FindBox.Text;
        using var finding = new CancellationTokenSource();
        _finding = finding;
        PageContent[] pages = PageContents();
        List<FindMatch> found = [];
        int? chosen = null;
        // 글자 정보가 없는데 Windows에 문자 인식이 없어 읽지 못한 페이지가 있는가.
        bool isUnreadable = false;
        FindCount.Text = "찾는 중…";
        try
        {
            for (int page = 0; page < pages.Length; page++)
            {
                try
                {
                    var (source, index) = (pages[page].Source, pages[page].Index);
                    var text = await source.ReadTextAsync(index);
                    if (finding.IsCancellationRequested) return;
                    if (string.IsNullOrWhiteSpace(text.Text))
                    {
                        if (!PdfDocument.CanRecognize)
                        {
                            isUnreadable = true;
                            continue;
                        }
                        FindCount.Text = $"스캔한 글자 읽는 중… {page + 1}/{pages.Length}";
                        text = await PdfDocument.RecognizeTextAsync(pages[page], finding.Token);
                    }
                    var ranges = text.Find(query);
                    if (ranges.Count > 0)
                    {
                        // 찾은 자리로 옮기려면 페이지의 회전과 영역이 필요하다.
                        await source.ReadFactsAsync(index);
                        if (_findFrom is { } from && from.Page == page && ranges.ToList().FindIndex(range => range.Start >= from.Start) is >= 0 and var order)
                        {
                            chosen = found.Count + order;
                        }
                        found.AddRange(ranges.Select(range => new FindMatch(page, text.RectsOf(range.Start, range.End))));
                    }
                }
                catch (InvalidDataException)
                {
                    // 손상된 페이지는 건너뛰고 나머지에서 찾는다.
                    continue;
                }
                if (finding.IsCancellationRequested) return;
            }
            _found = found;
            _foundIndex = chosen ?? Math.Max(found.FindIndex(match => match.Page >= Viewer.CurrentPageIndex), 0);
            // 고른 글자는 이미 보고 있으므로 Enter를 누르면 바로 다음 자리로 간다.
            _isFoundRevealed = chosen is not null;
            _findFrom = null;
            ShowFound();
            if (isUnreadable)
            {
                if (found.Count == 0) FindCount.Text = "스캔 문서: 한국어 OCR 설치 필요";
                FindCount.ToolTip = "글자 정보가 없는 스캔 페이지가 있습니다. Windows 설정의 언어 및 지역에서 한국어의 광학 문자 인식(OCR)을 설치하면 찾을 수 있습니다.";
            }
        }
        catch (OperationCanceledException)
        {
            // 찾는 동안 입력이 바뀌었거나 찾기를 닫았다.
        }
        catch (ObjectDisposedException)
        {
            // 찾는 동안 탭을 닫았다.
        }
        finally
        {
            if (ReferenceEquals(_finding, finding)) _finding = null;
        }
    }

    private void ShowFound()
    {
        FindCount.Text = _found.Count == 0 ? "결과 없음" : $"{_foundIndex + 1}/{_found.Count}";
        Viewer.ShowMatches(_found, _found.Count == 0 ? null : _found[_foundIndex]);
    }

    /// <summary>다음(1)이나 이전(-1) 자리로 간다. 끝까지 가면 처음으로 돌아온다.</summary>
    public async Task FindNextAsync(int direction)
    {
        if (FindBar.Visibility != Visibility.Visible)
        {
            OpenFind();
            if (FindBox.Text.Trim().Length == 0) return;
        }
        // 입력하자마자 Enter를 누르면 기다리지 않고 바로 찾는다.
        if (_findTimer.IsEnabled) await StartFindingAsync();
        else await _findRun;
        if (_found.Count == 0) return;
        if (_isFoundRevealed) _foundIndex = (_foundIndex + direction + _found.Count) % _found.Count;
        _isFoundRevealed = true;
        ShowFound();
        Viewer.Reveal(_found[_foundIndex]);
    }

    /// <summary>고른 글자를 문서 전체에서 찾는다.</summary>
    private void FindSelection((int Page, int Start, string Text) selection)
    {
        FindBox.Text = selection.Text;
        _findFrom = (selection.Page, selection.Start);
        OpenFind();
    }

    private void OnFindTextChanged(object sender, TextChangedEventArgs e)
    {
        _findFrom = null;
        RestartFind();
    }

    private async void OnFindKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Enter or Key.Escape)) return;
        e.Handled = true;
        if (e.Key == Key.Escape) CloseFind();
        else await FindNextAsync(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
    }

    private void OnFindClose(object sender, RoutedEventArgs e) => CloseFind();

    /// <summary>고른 본문을 클립보드에 넣는다.</summary>
    public Task CopyTextAsync() => RunAsync(async () =>
    {
        if (_model.Document is not { CanCopy: true }) throw new EditException("이 PDF는 작성자가 내용 복사를 제한했습니다.");
        string text = await Viewer.ReadSelectedTextAsync();
        if (text.Length == 0) return;
        try
        {
            Clipboard.SetText(text);
        }
        catch (ExternalException ex)
        {
            throw new IOException("다른 프로그램이 클립보드를 쓰고 있어 복사하지 못했습니다. 잠시 뒤 다시 시도하세요.", ex);
        }
    });
}
