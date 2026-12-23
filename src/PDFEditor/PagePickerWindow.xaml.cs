using System.Windows;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor;

/// <summary>여러 장짜리 PDF에서 넣을 페이지를 미리 보며 고르는 창. 처음에는 모든 페이지가 선택되어 있다.</summary>
public partial class PagePickerWindow : Window
{
    public sealed class Choice(PageContent page, Action onChanged) : ObservableObject
    {
        private bool _isChosen = true;

        public PageContent Page { get; } = page;
        public int Number => Page.Index + 1;
        public string Name => $"{Number}페이지";

        public bool IsChosen
        {
            get => _isChosen;
            set
            {
                if (Set(ref _isChosen, value)) onChanged();
            }
        }
    }

    private readonly Choice[] _choices;

    private PagePickerWindow(PdfDocument document, string fileName)
    {
        InitializeComponent();
        Description.Text = $"“{fileName}” — 총 {document.PageCount}페이지. 기본으로 전체가 선택되어 있습니다.";
        _choices = [.. document.Pages.Select(page => new Choice(page, ShowCount))];
        Rows.ItemsSource = _choices.Chunk(4).ToArray();
        ShowCount();
    }

    public ThumbnailCache Thumbnails { get; } = new();

    /// <summary>고른 페이지의 위치(0부터, 오름차순). 취소하면 null.</summary>
    public static int[]? Ask(Window? owner, PdfDocument document, string fileName)
    {
        var window = new PagePickerWindow(document, fileName) { Owner = owner };
        if (window.ShowDialog() != true) return null;
        return [.. window._choices.Where(choice => choice.IsChosen).Select(choice => choice.Page.Index)];
    }

    private void ShowCount()
    {
        int count = _choices.Count(choice => choice.IsChosen);
        CountText.Text = $"{count} / {_choices.Length} 페이지 선택됨";
        AllButton.IsEnabled = count < _choices.Length;
        ClearButton.IsEnabled = count > 0;
        AddButton.IsEnabled = count > 0;
    }

    private void ChooseAll(bool isChosen)
    {
        foreach (var choice in _choices) choice.IsChosen = isChosen;
    }

    private void OnSelectAll(object sender, RoutedEventArgs e) => ChooseAll(true);

    private void OnClear(object sender, RoutedEventArgs e) => ChooseAll(false);

    private void OnAdd(object sender, RoutedEventArgs e) => DialogResult = true;
}
