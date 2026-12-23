using System.Windows;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor;

/// <summary>추가하거나 내보낼 페이지를 미리 보며 고르는 창.</summary>
public partial class PagePickerWindow : Window
{
    public sealed class Choice(PageContent page, int index, bool isChosen, Action onChanged) : ObservableObject
    {
        private bool _isChosen = isChosen;

        public PageContent Page { get; } = page;
        /// <summary>목록에서의 위치. 편집한 문서에서는 원본의 페이지 번호와 다를 수 있다.</summary>
        public int Index { get; } = index;
        public int Number => Index + 1;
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

    private PagePickerWindow(IReadOnlyList<PageContent> pages, string fileName, string heading, string button, IReadOnlySet<int>? chosen)
    {
        InitializeComponent();
        Heading.Text = heading;
        AddButton.Content = button;
        Description.Text = $"“{fileName}” — 총 {pages.Count}페이지. "
            + (chosen is null ? "기본으로 전체가 선택되어 있습니다." : "썸네일에서 고른 페이지가 선택되어 있습니다.");
        _choices = [.. pages.Select((page, index) => new Choice(page, index, chosen?.Contains(index) ?? true, ShowCount))];
        Rows.ItemsSource = _choices.Chunk(4).ToArray();
        ShowCount();
    }

    public ThumbnailCache Thumbnails { get; } = new();

    /// <summary>고른 페이지의 위치(0부터, 오름차순). 취소하면 null.</summary>
    /// <param name="button">확인 단추의 이름.</param>
    /// <param name="chosen">처음에 선택할 위치. null이면 모두 선택한다.</param>
    public static int[]? Ask(
        Window? owner, IReadOnlyList<PageContent> pages, string fileName, string heading, string button, IReadOnlySet<int>? chosen = null)
    {
        var window = new PagePickerWindow(pages, fileName, heading, button, chosen) { Owner = owner };
        if (window.ShowDialog() != true) return null;
        return [.. window._choices.Where(choice => choice.IsChosen).Select(choice => choice.Index)];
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
