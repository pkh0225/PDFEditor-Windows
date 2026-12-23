using System.ComponentModel;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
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

/// <summary>썸네일 목록의 한 페이지.</summary>
public sealed class PageItem(DocumentViewModel owner, int index, Size size) : ObservableObject
{
    private bool _isCurrent;

    public DocumentViewModel Owner { get; } = owner;

    /// <summary>0부터 시작하는 위치.</summary>
    public int Index { get; } = index;

    /// <summary>화면에 표시할 1부터 시작하는 번호.</summary>
    public int Number => Index + 1;

    /// <summary>보이는 방향의 크기(pt).</summary>
    public Size Size { get; } = size;

    /// <summary>지금 보고 있는 페이지인가.</summary>
    public bool IsCurrent
    {
        get => _isCurrent;
        internal set => Set(ref _isCurrent, value);
    }

    public string AccessibleName => $"{Number}페이지";
}

/// <summary>탭 하나의 문서 상태. UI 스레드에서만 사용한다.</summary>
public sealed class DocumentViewModel : ObservableObject, IDisposable
{
    private const string UntitledName = "제목 없음.pdf";

    private PdfDocument? _document;
    private string? _filePath;
    private PageItem? _currentPage;

    public PdfDocument? Document => _document;

    /// <summary>아직 저장하지 않은 새 문서는 null이다.</summary>
    public string? FilePath => _filePath;

    public IReadOnlyList<PageItem> Pages { get; private set; } = [];

    internal ThumbnailCache Thumbnails { get; } = new();

    public bool HasDocument => _document is not null;

    /// <summary>저장 명령을 쓸 수 있는가. 편집 기능이 생기기 전까지는 새 문서만 해당한다.</summary>
    public bool CanSave => HasDocument && _filePath is null && !IsSaving;

    public bool IsSaving { get; private set; }

    /// <summary>탭과 창에 표시할 이름.</summary>
    public string Title
    {
        get
        {
            if (_document is null) return "새 탭";
            string name = _filePath is null ? UntitledName : Path.GetFileName(_filePath);
            return _document.IsEditingRestricted ? $"{name} — 편집 제한됨" : name;
        }
    }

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
    public void Load(PdfDocument document, string? filePath)
    {
        ArgumentNullException.ThrowIfNull(document);
        var previous = _document;
        _document = document;
        _filePath = filePath;
        Thumbnails.Clear();
        Pages = [.. document.PageSizes.Select((size, index) => new PageItem(this, index, size))];
        Notify(nameof(Pages));
        CurrentPage = Pages[0];
        Notify(nameof(Document));
        Notify(nameof(HasDocument));
        NotifyFile();
        previous?.Dispose();
    }

    /// <summary>문서를 파일에 저장하고, 이후 그 파일을 편집하는 상태로 바꾼다.</summary>
    public async Task SaveAsync(string path)
    {
        if (IsSaving) throw new InvalidOperationException("이미 저장하는 중입니다.");
        var document = _document ?? throw new InvalidOperationException("저장할 문서가 없습니다.");
        IsSaving = true;
        try
        {
            byte[] data = await Task.Run(document.ToBytes);
            await FileStore.WriteAtomicAsync(path, data);
            _filePath = path;
        }
        finally
        {
            IsSaving = false;
            NotifyFile();
        }
    }

    private void NotifyFile()
    {
        Notify(nameof(FilePath));
        Notify(nameof(Title));
        Notify(nameof(CanSave));
    }

    public void Dispose()
    {
        _document?.Dispose();
        Thumbnails.Clear();
    }
}
