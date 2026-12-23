using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Services;

namespace PDFEditor;

/// <summary>문서 탭을 담는 창. 메뉴와 단축키 명령을 처리한다.</summary>
public partial class MainWindow : Window
{
    private readonly WindowManager _manager;
    private readonly Dictionary<DocumentViewModel, DocumentView> _views = [];

    public MainWindow(WindowManager manager, DocumentViewModel firstTab, DocumentView? firstView = null)
    {
        InitializeComponent();
        _manager = manager;
        BindCommands();
        AddTab(firstTab, firstView);
        SelectedTab = firstTab;
    }

    public ObservableCollection<DocumentViewModel> Tabs { get; } = [];

    public DocumentViewModel? SelectedTab
    {
        get => TabList.SelectedItem as DocumentViewModel;
        set => TabList.SelectedItem = value;
    }

    /// <summary>선택한 탭에 문서가 열려 있을 때의 문서 화면.</summary>
    private PdfView? ActiveViewer =>
        SelectedTab is { HasDocument: true } tab && _views.TryGetValue(tab, out var view) ? view.PdfView : null;

    private void BindCommands()
    {
        Bind(AppCommands.New, () => _manager.NewDocument(this));
        Bind(AppCommands.NewTab, () =>
        {
            var tab = new DocumentViewModel();
            AddTab(tab);
            SelectedTab = tab;
        });
        Bind(AppCommands.NewWindow, () => _manager.CreateWindow().Show());
        BindAsync(AppCommands.Open, () => _manager.OpenWithDialogAsync(this));
        Bind(AppCommands.CloseTab, () => CloseTab(SelectedTab));
        BindAsync(AppCommands.Save, SaveAsAsync, () => SelectedTab?.CanSave == true);
        BindAsync(AppCommands.SaveAs, SaveAsAsync, () => SelectedTab is { HasDocument: true, IsSaving: false });
        Bind(AppCommands.Exit, () =>
        {
            foreach (var window in Application.Current.Windows.OfType<MainWindow>().ToArray()) window.Close();
        });
        Bind(AppCommands.ZoomIn, () => ActiveViewer?.ZoomIn(), HasViewer);
        Bind(AppCommands.ZoomOut, () => ActiveViewer?.ZoomOut(), HasViewer);
        Bind(AppCommands.ActualSize, () => ActiveViewer?.ZoomTo(1), HasViewer);
        Bind(AppCommands.FitWidth, () => ActiveViewer?.FitToWidth(), HasViewer);
        Bind(AppCommands.NextTab, () => CycleTab(1), () => Tabs.Count > 1);
        Bind(AppCommands.PreviousTab, () => CycleTab(-1), () => Tabs.Count > 1);
        Bind(AppCommands.DetachTab, DetachTab, () => Tabs.Count > 1);
        Bind(AppCommands.ToggleTabStrip, () => TabStrip.Visibility =
            TabStrip.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible);
    }

    private bool HasViewer() => ActiveViewer is not null;

    private void Bind(ICommand command, Action execute, Func<bool>? canExecute = null) =>
        CommandBindings.Add(new CommandBinding(command, (_, _) => execute(), (_, e) => e.CanExecute = canExecute?.Invoke() ?? true));

    private void BindAsync(ICommand command, Func<Task> execute, Func<bool>? canExecute = null) =>
        CommandBindings.Add(new CommandBinding(command, async (_, _) => await execute(), (_, e) => e.CanExecute = canExecute?.Invoke() ?? true));

    private Task SaveAsAsync() => SelectedTab is { } tab ? _manager.SaveAsAsync(this, tab) : Task.CompletedTask;

    // ---- 탭 ----

    public void AddTab(DocumentViewModel tab, DocumentView? view = null)
    {
        _views[tab] = view ?? new DocumentView(tab);
        Tabs.Add(tab);
    }

    /// <summary>목록에서 탭을 뺀다. 문서는 닫지 않는다.</summary>
    private void RemoveTab(DocumentViewModel tab)
    {
        int index = Tabs.IndexOf(tab);
        if (index < 0) return;
        if (SelectedTab == tab && Tabs.Count > 1) SelectedTab = Tabs[index == Tabs.Count - 1 ? index - 1 : index + 1];
        Tabs.Remove(tab);
        _views.Remove(tab);
    }

    private void CloseTab(DocumentViewModel? tab)
    {
        // 저장이 끝나기 전에 닫으면 파일을 만들 수 없다.
        if (tab is null || tab.IsSaving) return;
        if (Tabs.Count == 1)
        {
            Close();
            return;
        }
        RemoveTab(tab);
        tab.Dispose();
    }

    private void CycleTab(int direction)
    {
        if (SelectedTab is not { } tab) return;
        SelectedTab = Tabs[(Tabs.IndexOf(tab) + direction + Tabs.Count) % Tabs.Count];
    }

    private void DetachTab()
    {
        if (SelectedTab is not { } tab || Tabs.Count < 2 || !_views.TryGetValue(tab, out var view)) return;
        RemoveTab(tab);
        // 화면을 그대로 넘겨 스크롤 위치와 배율을 유지한다.
        _manager.CreateWindow(tab, view).Show();
    }

    private void OnTabSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (SelectedTab is not { } tab || !_views.TryGetValue(tab, out var view)) return;
        Host.Content = view;
        SetBinding(TitleProperty, new Binding(nameof(DocumentViewModel.Title)) { Source = tab, StringFormat = "{0} - PDF 편집기" });
        TabList.ScrollIntoView(tab);
        CommandManager.InvalidateRequerySuggested();
    }

    private void OnTabMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || sender is not FrameworkElement { DataContext: DocumentViewModel tab }) return;
        e.Handled = true;
        CloseTab(tab);
    }

    private void OnTabCloseClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DocumentViewModel tab }) CloseTab(tab);
    }

    // ---- 메뉴 ----

    private void OnRecentMenuOpened(object sender, RoutedEventArgs e)
    {
        RecentMenu.Items.Clear();
        var paths = _manager.Settings.RecentFiles;
        foreach (string path in paths)
        {
            // 이름이 같은 파일은 폴더 이름으로 구분한다.
            string name = Path.GetFileName(path);
            bool isDuplicated = paths.Count(other => string.Equals(Path.GetFileName(other), name, StringComparison.OrdinalIgnoreCase)) > 1;
            string title = isDuplicated ? $"{name} — {Path.GetFileName(Path.GetDirectoryName(path))}" : name;
            // 파일 이름의 밑줄이 단축키 표시로 사라지지 않게 글자 그대로 넣는다.
            var item = new MenuItem { Header = new TextBlock { Text = title }, ToolTip = path };
            item.Click += async (_, _) => await _manager.OpenAsync(path, this);
            RecentMenu.Items.Add(item);
        }
        if (paths.Count > 0) RecentMenu.Items.Add(new Separator());
        var clear = new MenuItem { Header = "목록 지우기", IsEnabled = paths.Count > 0 };
        clear.Click += (_, _) => _manager.Settings.ClearRecentFiles();
        RecentMenu.Items.Add(clear);
    }

    private void OnViewMenuOpened(object sender, RoutedEventArgs e) => FitMenu.IsChecked = ActiveViewer?.IsFitToWidth == true;

    private void OnWindowMenuOpened(object sender, RoutedEventArgs e) => TabStripMenu.IsChecked = TabStrip.Visibility == Visibility.Visible;

    // ---- 창 ----

    public void BringToFront()
    {
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
    }

    private static string[] DroppedPdfs(DragEventArgs e) =>
        e.Data.GetData(DataFormats.FileDrop) is string[] paths
            ? [.. paths.Where(path => string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))]
            : [];

    protected override void OnDragOver(DragEventArgs e)
    {
        base.OnDragOver(e);
        e.Effects = DroppedPdfs(e).Length > 0 ? DragDropEffects.Copy : DragDropEffects.None;
        e.Handled = true;
    }

    protected override async void OnDrop(DragEventArgs e)
    {
        base.OnDrop(e);
        e.Handled = true;
        await _manager.OpenAllAsync(DroppedPdfs(e), this);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (Tabs.Any(tab => tab.IsSaving)) e.Cancel = true;
        if (e.Cancel) return;
        var bounds = RestoreBounds;
        if (bounds.IsEmpty) return;
        _manager.Settings.Window = new WindowPlacement(
            bounds.Left, bounds.Top, bounds.Width, bounds.Height, WindowState == WindowState.Maximized);
        _manager.Settings.Save();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        foreach (var tab in Tabs) tab.Dispose();
    }
}
