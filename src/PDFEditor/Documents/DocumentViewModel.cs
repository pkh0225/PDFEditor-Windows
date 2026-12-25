using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using PDFEditor.Pdfium;
using PDFEditor.Services;

namespace PDFEditor.Documents;

public abstract class ObservableObject : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;

    protected bool Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return false;
        field = value;
        Notify(name);
        return true;
    }

    protected void Notify([CallerMemberName] string? name = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
}

/// <summary>썸네일 목록의 한 페이지. 내용이 바뀌거나 자리를 옮겨도 같은 객체를 유지한다.</summary>
public sealed class PageItem(PageContent content) : ObservableObject
{
    private PageContent _content = content;
    private int _index;
    private bool _isCurrent;

    public PageContent Content
    {
        get => _content;
        internal set => Set(ref _content, value);
    }

    /// <summary>0부터 시작하는 위치.</summary>
    public int Index
    {
        get => _index;
        internal set
        {
            if (!Set(ref _index, value)) return;
            Notify(nameof(Number));
            Notify(nameof(AccessibleName));
        }
    }

    /// <summary>화면에 표시할 1부터 시작하는 번호.</summary>
    public int Number => Index + 1;

    /// <summary>지금 보고 있는 페이지인가.</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        internal set => Set(ref _isCurrent, value);
    }

    public string AccessibleName => $"{Number}페이지";
}

/// <summary>탭 하나의 문서 상태. UI 스레드에서만 사용한다.</summary>
public sealed partial class DocumentViewModel : ObservableObject, IDisposable
{
    private const string UntitledName = "제목 없음.pdf";

    private PdfDocument? _document;
    private string? _filePath;
    private PageItem? _currentPage;
    private double _widestPage;

    /// <summary>파일에서 연 원본. 편집해도 바뀌지 않고, 저장할 때 목차·양식·암호의 바탕이 된다.</summary>
    public PdfDocument? Document => _document;

    /// <summary>아직 저장하지 않은 새 문서는 null이다.</summary>
    public string? FilePath => _filePath;

    public ObservableCollection<PageItem> Pages { get; } = [];

    public ThumbnailCache Thumbnails { get; } = new();

    /// <summary>가장 넓은 페이지의 너비(pt). 썸네일의 크기를 서로 맞추는 기준이다.</summary>
    public double WidestPage
    {
        get => _widestPage;
        private set => Set(ref _widestPage, value);
    }

    public bool HasDocument => _document is not null;

    /// <summary>저장 명령을 쓸 수 있는가. 새 문서이거나 편집한 문서일 때다.</summary>
    public bool CanSave => HasDocument && (_filePath is null || IsEdited) && !IsBusy;

    /// <summary>저장하거나 페이지를 만드는 중인가. 그동안은 편집하거나 닫을 수 없다.</summary>
    public bool IsBusy { get; private set; }

    /// <summary>탭과 창에 표시할 이름.</summary>
    public string Title
    {
        get
        {
            if (_document is null) return "새 탭";
            return Name + (_document.IsEditingRestricted ? " — 편집 제한됨" : "") + (IsEdited ? " — 편집됨" : "");
        }
    }

    /// <summary>상태 표시를 뺀 파일 이름.</summary>
    public string Name => _filePath is null ? UntitledName : Path.GetFileName(_filePath);

    /// <summary>새 이름으로 저장할 때 제안할 파일 이름.</summary>
    public string SuggestedFileName =>
        _filePath is null ? UntitledName : $"{Path.GetFileNameWithoutExtension(_filePath)}_편집.pdf";

    public PageItem? CurrentPage
    {
        get => _currentPage;
        set
        {
            var previous = _currentPage;
            if (!Set(ref _currentPage, value)) return;
            if (previous is not null) previous.IsCurrent = false;
            if (value is not null) value.IsCurrent = true;
        }
    }

    /// <summary>문서를 넘겨받아 표시한다. 이후 문서의 수명은 이 객체가 관리한다.</summary>
    /// <param name="isRecovered">복구 사본에서 열었는가. 저장할 때까지 편집한 문서로 본다.</param>
    public void Load(PdfDocument document, string? filePath, bool isRecovered = false)
    {
        ArgumentNullException.ThrowIfNull(document);
        CurrentPage = null;
        ReleaseDocuments();
        _isRecovered = isRecovered;
        _document = document;
        _filePath = filePath;
        for (int index = 0; index < document.PageCount; index++) Pages.Add(new PageItem(document.Pages[index]) { Index = index });
        LoadOutline(document);
        CurrentPage = Pages[0];
        Notify(nameof(Document));
        Notify(nameof(HasDocument));
        NotifyState();
    }

    /// <summary>문서를 파일에 저장하고, 이후 그 파일을 편집하는 상태로 바꾼다. <paramref name="strength"/>를 주면 용량을 줄인다.</summary>
    public async Task<SavedSize> SaveAsync(
        string path, CompressionStrength? strength = null, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        var document = _document ?? throw new InvalidOperationException("저장할 문서가 없습니다.");
        PendingInput?.Invoke();
        var saved = new SavedSize(0, 0);
        await RunBusyAsync(async () =>
        {
            var lastEdit = _undo.LastOrDefault();
            var password = _password;
            (byte[] data, saved) = await BuildAsync(document, strength, progress, cancellationToken);
            await FileStore.WriteAtomicAsync(path, data);
            _filePath = path;
            _savedEdit = lastEdit;
            _savedPassword = password;
            _isRecovered = false;
        });
        return saved;
    }

    /// <summary>편집한 내용까지 담은 사본을 백그라운드에서 사용한다. 끝날 때까지는 편집하거나 닫을 수 없다.</summary>
    public async Task UseCopyAsync(Action<PdfDocument> use)
    {
        var document = _document ?? throw new InvalidOperationException("열린 문서가 없습니다.");
        PendingInput?.Invoke();
        await RunBusyAsync(async () =>
        {
            PageContent[] pages = [.. Pages.Select(page => page.Content)];
            await Task.Run(() =>
            {
                using var copy = PdfDocument.Copy(document, pages);
                use(copy);
            });
        });
    }

    /// <summary>시간이 걸리는 작업을 한 번에 하나만 실행한다.</summary>
    private async Task RunBusyAsync(Func<Task> work)
    {
        if (IsBusy) throw new EditException("이미 다른 작업을 하고 있습니다. 잠시 뒤 다시 시도하세요.");
        IsBusy = true;
        NotifyState();
        try
        {
            await work();
        }
        finally
        {
            IsBusy = false;
            NotifyState();
        }
    }

    private void NotifyState()
    {
        WidestPage = Pages.Select(page => page.Content.Size.Width).DefaultIfEmpty().Max();
        Notify(nameof(IsBusy));
        Notify(nameof(FilePath));
        Notify(nameof(IsEdited));
        Notify(nameof(Title));
        Notify(nameof(CanSave));
        Notify(nameof(CanUndo));
        Notify(nameof(CanRedo));
    }

    private void ReleaseDocuments()
    {
        Pages.Clear();
        Thumbnails.Clear();
        _undo.Clear();
        _redo.Clear();
        _savedEdit = null;
        _isRecovered = false;
        _outline = _originalOutline = [];
        _pendingInput = null;
        _password = _savedPassword = null;
        foreach (var added in _added) added.Dispose();
        _added.Clear();
        _document?.Dispose();
    }

    public void Dispose() => ReleaseDocuments();
}
