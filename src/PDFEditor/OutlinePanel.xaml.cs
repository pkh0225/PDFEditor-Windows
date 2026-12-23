using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PDFEditor.Documents;

namespace PDFEditor;

/// <summary>목차 패널의 한 줄.</summary>
public sealed record OutlineRow(OutlineItem Item, string Target, bool HasChildren, bool IsExpanded)
{
    public string Label => string.IsNullOrWhiteSpace(Item.Title) ? "이름 없음" : Item.Title;

    /// <summary>깊은 단계도 좁은 패널에서 이름이 보이도록 들여쓰기를 제한한다.</summary>
    public Thickness Indent => new(Math.Min(Item.Depth, 6) * 12, 0, 0, 0);

    public string AccessibleName => int.TryParse(Target, out _) ? $"{Label}, {Target}페이지" : $"{Label}, {Target}";
    public string Tip => $"{Label}\n클릭하면 이 위치로 이동합니다. 우클릭으로 편집합니다.";
}

/// <summary>문서 목차를 보고 편집하는 목록.</summary>
public partial class OutlinePanel : UserControl
{
    private readonly HashSet<int> _expanded = [];
    private DocumentViewModel? _model;
    private Func<Action, Task>? _run;
    private bool _isSyncing;

    public OutlinePanel()
    {
        InitializeComponent();
    }

    /// <summary>항목이 가리키는 곳으로 가 달라고 요청한다.</summary>
    public event EventHandler<OutlineItem>? GoToRequested;

    /// <param name="run">편집을 실행하고, 할 수 없는 이유를 사용자에게 알린다.</param>
    public void Attach(DocumentViewModel model, Func<Action, Task> run)
    {
        ArgumentNullException.ThrowIfNull(model);
        _model = model;
        _run = run;
        // 화면과 모델의 수명이 같으므로 구독을 따로 해제하지 않는다.
        model.OutlineChanged += Refresh;
        Reset();
    }

    /// <summary>새 문서의 목차를 파일에 적힌 대로 펼쳐 보여 준다.</summary>
    public void Reset()
    {
        _expanded.Clear();
        if (_model is not null) _expanded.UnionWith(_model.Outline.Where(item => item.IsOpen).Select(item => item.Id));
        Refresh();
    }

    private OutlineRow? Selected => Rows.SelectedItem as OutlineRow;

    private void Refresh()
    {
        if (_model is not { } model) return;
        int? selected = Selected?.Item.Id;
        List<OutlineRow> rows = [];
        var outline = model.Outline;
        int hidden = int.MaxValue;
        for (int index = 0; index < outline.Count; index++)
        {
            var item = outline[index];
            // 접힌 항목의 아래는 건너뛴다.
            if (item.Depth > hidden) continue;
            bool hasChildren = index + 1 < outline.Count && outline[index + 1].Depth > item.Depth;
            bool isExpanded = hasChildren && _expanded.Contains(item.Id);
            hidden = hasChildren && !isExpanded ? item.Depth : int.MaxValue;
            string target = model.TargetOf(item) is { } page ? $"{page.Number}" : item.HasAction ? "링크" : "대상 없음";
            rows.Add(new OutlineRow(item, target, hasChildren, isExpanded));
        }
        Rows.ItemsSource = rows;
        EmptyText.Visibility = outline.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        Select(selected);
    }

    private void Select(int? id)
    {
        _isSyncing = true;
        Rows.SelectedItem = Rows.Items.OfType<OutlineRow>().FirstOrDefault(row => row.Item.Id == id);
        _isSyncing = false;
        EditButton.IsEnabled = Selected is not null;
        if (Selected is not { } selected) return;
        Rows.ScrollIntoView(selected);
        // 목록을 새로 채우면 초점이 사라지므로 방향키로 계속 움직일 수 있게 되돌린다.
        if (!Rows.IsKeyboardFocusWithin) return;
        Rows.UpdateLayout();
        (Rows.ItemContainerGenerator.ContainerFromItem(selected) as ListBoxItem)?.Focus();
    }

    private static OutlineRow? RowOf(object sender) => (sender as FrameworkElement)?.DataContext as OutlineRow;

    private Task RunAsync(Action edit) => _run?.Invoke(edit) ?? Task.CompletedTask;

    // ---- 이동과 펼치기 ----

    private void OnSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        EditButton.IsEnabled = Selected is not null;
        // 마우스로 고를 때는 단추를 뗄 때 이동한다. 우클릭으로 메뉴만 열 때는 이동하지 않는다.
        if (_isSyncing || Mouse.LeftButton == MouseButtonState.Pressed || Mouse.RightButton == MouseButtonState.Pressed) return;
        if (Selected is { } row) GoToRequested?.Invoke(this, row.Item);
    }

    private void OnRowClick(object sender, MouseButtonEventArgs e)
    {
        // 이미 고른 항목도 다시 누르면 그 위치로 간다.
        if (e.OriginalSource is DependencyObject source && FindButton(source) is null && RowOf(sender) is { } row) GoToRequested?.Invoke(this, row.Item);
    }

    private static ButtonBase? FindButton(DependencyObject source)
    {
        for (DependencyObject? element = source; element is not null and not ListBoxItem; element = System.Windows.Media.VisualTreeHelper.GetParent(element))
        {
            if (element is ButtonBase button) return button;
        }
        return null;
    }

    private void OnToggle(object sender, RoutedEventArgs e)
    {
        if (RowOf(sender) is { } row) Expand(row, !row.IsExpanded);
    }

    private void Expand(OutlineRow row, bool isExpanded)
    {
        if (isExpanded) _expanded.Add(row.Item.Id);
        else _expanded.Remove(row.Item.Id);
        Refresh();
    }

    private async void OnRowsKeyDown(object sender, KeyEventArgs e)
    {
        if (Selected is not { } row) return;
        e.Handled = true;
        switch (e.Key)
        {
            case Key.Enter:
                GoToRequested?.Invoke(this, row.Item);
                break;
            case Key.Delete:
                await DeleteAsync(row);
                break;
            case Key.F2:
                await RenameAsync(row);
                break;
            case Key.Right when row.HasChildren && !row.IsExpanded:
                Expand(row, true);
                break;
            case Key.Left when row.IsExpanded:
                Expand(row, false);
                break;
            default:
                e.Handled = false;
                break;
        }
    }

    // ---- 편집 ----

    private void OnContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        if ((RowOf(e.OriginalSource) ?? Selected) is not { } row || Rows.ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }
        Select(row.Item.Id);
        FillMenu(menu, row);
    }

    private void OnEdit(object sender, RoutedEventArgs e)
    {
        if (Selected is not { } row) return;
        var menu = new ContextMenu { PlacementTarget = EditButton, Placement = PlacementMode.Top };
        FillMenu(menu, row);
        menu.IsOpen = true;
    }

    private void FillMenu(ContextMenu menu, OutlineRow row)
    {
        if (_model is not { } model) return;
        var item = row.Item;
        menu.Items.Clear();
        Add("이동", () =>
        {
            GoToRequested?.Invoke(this, item);
            return Task.CompletedTask;
        });
        Add("이름 변경…", () => RenameAsync(row)).InputGestureText = "F2";
        Add("현재 페이지로 연결", () => RunAsync(() =>
        {
            if (model.CurrentPage is { } page) model.RetargetOutline(item, page);
        }));
        menu.Items.Add(new Separator());
        Add("아래에 현재 페이지 추가…", () => AddAsync(item));
        menu.Items.Add(new Separator());
        AddMove("위로 이동", OutlineMove.Up);
        AddMove("아래로 이동", OutlineMove.Down);
        AddMove("들여쓰기", OutlineMove.Indent);
        AddMove("내어쓰기", OutlineMove.Outdent);
        menu.Items.Add(new Separator());
        Add(row.HasChildren ? "하위 항목까지 삭제" : "삭제", () => DeleteAsync(row)).InputGestureText = "Delete";

        MenuItem Add(string text, Func<Task> execute, bool isEnabled = true)
        {
            var entry = new MenuItem { Header = text, IsEnabled = isEnabled };
            entry.Click += async (_, _) => await execute();
            menu.Items.Add(entry);
            return entry;
        }

        void AddMove(string text, OutlineMove move) => Add(text, () => RunAsync(() =>
        {
            // 하위로 넣은 항목이 접힌 항목 안에 숨지 않게 한다.
            if (move == OutlineMove.Indent && ParentAfterIndent(model, item) is { } parent) _expanded.Add(parent);
            model.Move(item, move);
        }), model.CanMove(item, move));
    }

    private static int? ParentAfterIndent(DocumentViewModel model, OutlineItem item) =>
        model.Outline.TakeWhile(other => other.Id != item.Id).LastOrDefault(other => other.Depth <= item.Depth)?.Id;

    private async void OnAdd(object sender, RoutedEventArgs e) => await AddAsync(Selected?.Item);

    private Task AddAsync(OutlineItem? sibling) => RunAsync(() =>
    {
        if (_model is not { CurrentPage: { } page } model) return;
        model.RequireAssembly();
        if (NameWindow.Ask(Window.GetWindow(this), $"{page.Number}페이지를 목차에 추가", "목차 이름", $"{page.Number}페이지") is not { } title) return;
        Select(model.AddOutline(title, page, sibling));
    });

    private Task RenameAsync(OutlineRow row) => RunAsync(() =>
    {
        if (_model is not { } model) return;
        model.RequireAssembly();
        if (NameWindow.Ask(Window.GetWindow(this), "목차 이름 변경", "목차 이름", row.Item.Title) is { } title) model.RenameOutline(row.Item, title);
    });

    private Task DeleteAsync(OutlineRow row) => RunAsync(() => _model?.DeleteOutline(row.Item));
}
