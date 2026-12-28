using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Services;

namespace PDFEditor;

/// <summary>문서 탭을 담는 창. 메뉴와 단축키 명령을 처리한다.</summary>
public partial class MainWindow : Window
{
    /// <summary>왼쪽 패널이 기본 너비일 때 도구 막대와 본문이 모두 들어가는 창 너비.</summary>
    private const double NarrowestWidth = 720;
    /// <summary>주석 목록까지 열었을 때 모두 들어가는 창 너비.</summary>
    private const double NarrowestWidthWithList = 860;

    private readonly WindowManager _manager;
    private readonly Dictionary<DocumentViewModel, DocumentView> _views = [];
    /// <summary>편집 내용을 버릴지 묻는 중인가. 그동안 다시 닫기를 눌러도 창이 두 번 뜨지 않게 한다.</summary>
    private bool _isClosing;
    private bool _isDiscardConfirmed;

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
    private DocumentView? ActiveView => SelectedTab is { HasDocument: true } tab && _views.TryGetValue(tab, out var view) ? view : null;

    private PdfView? ActiveViewer => ActiveView?.PdfView;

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
        BindAsync(AppCommands.CloseTab, () => CloseTabAsync(SelectedTab));
        BindAsync(AppCommands.Save, () => SelectedTab is { } tab ? _manager.SaveAsync(this, tab) : Task.CompletedTask, () => SelectedTab?.CanSave == true);
        BindAsync(AppCommands.SaveAs, () => SelectedTab is { } tab ? _manager.SaveAsAsync(this, tab) : Task.CompletedTask,
            () => SelectedTab is { HasDocument: true, IsBusy: false });
        BindAsync(AppCommands.SaveCompressed, () => SelectedTab is { } tab ? _manager.SaveCompressedAsync(this, tab) : Task.CompletedTask,
            () => SelectedTab is { HasDocument: true, IsBusy: false });
        BindAsync(AppCommands.ExportPdf, () => ActiveView?.ExportPdfAsync() ?? Task.CompletedTask, () => SelectedTab is { HasDocument: true, IsBusy: false });
        BindAsync(AppCommands.ExportImages, () => ActiveView?.ExportImagesAsync() ?? Task.CompletedTask, () => SelectedTab is { HasDocument: true, IsBusy: false });
        BindAsync(AppCommands.Split, () => ActiveView?.SplitAsync() ?? Task.CompletedTask, () => SelectedTab is { HasDocument: true, IsBusy: false });
        BindAsync(AppCommands.ChangePassword, () => ActiveView?.ChangePasswordAsync() ?? Task.CompletedTask,
            () => SelectedTab is { HasDocument: true, IsBusy: false });
        BindAsync(AppCommands.Print, () => ActiveView?.PrintAsync() ?? Task.CompletedTask, () => SelectedTab is { HasDocument: true, IsBusy: false });
        BindAsync(AppCommands.CheckUpdate, () => _manager.Updates.CheckAsync(this));
        Bind(AppCommands.ToggleUpdateCheck, () => _manager.Settings.SetChecksForUpdates(!_manager.Settings.ChecksForUpdates));
        Bind(AppCommands.UseAsDefault, () => DefaultPdfApp.Choose(this));
        Bind(AppCommands.About, () => new AboutWindow { Owner = this }.ShowDialog());
        BindAsync(AppCommands.Exit, async () =>
        {
            foreach (var window in Application.Current.Windows.OfType<MainWindow>().ToArray())
            {
                // 한 창에서 취소하면 나머지 창도 닫지 않는다.
                if (!await window.TryCloseAsync()) return;
            }
        });
        Bind(ApplicationCommands.Undo, () => SelectedTab?.Undo(), () => SelectedTab?.CanUndo == true);
        Bind(ApplicationCommands.Redo, () => SelectedTab?.Redo(), () => SelectedTab?.CanRedo == true);
        InputBindings.Add(new KeyBinding(ApplicationCommands.Redo, Key.Z, ModifierKeys.Control | ModifierKeys.Shift));
        // 글자 상자나 목록에 초점이 있으면 그 컨트롤이 먼저 처리한다.
        BindAsync(ApplicationCommands.Copy, () => ActiveView?.CopyTextAsync() ?? Task.CompletedTask, () => ActiveViewer?.HasTextSelection == true);
        Bind(ApplicationCommands.SelectAll, () => ActiveViewer?.SelectAllText(), HasViewer);
        Bind(AppCommands.Find, () => ActiveView?.OpenFind(), HasViewer);
        BindAsync(AppCommands.FindNext, () => ActiveView?.FindNextAsync(1) ?? Task.CompletedTask, HasViewer);
        BindAsync(AppCommands.FindPrevious, () => ActiveView?.FindNextAsync(-1) ?? Task.CompletedTask, HasViewer);
        BindAsync(AppCommands.ReadScans, () => ActiveView?.ReadScansAsync() ?? Task.CompletedTask, () => SelectedTab is { HasDocument: true, IsBusy: false });
        BindAsync(AppCommands.AddWatermark, () => ActiveView?.AddLabelsAsync(false) ?? Task.CompletedTask,
            () => SelectedTab is { HasDocument: true, IsBusy: false });
        BindAsync(AppCommands.AddNumbers, () => ActiveView?.AddLabelsAsync(true) ?? Task.CompletedTask,
            () => SelectedTab is { HasDocument: true, IsBusy: false });
        Bind(AppCommands.ZoomIn, () => ActiveViewer?.ZoomIn(), HasViewer);
        Bind(AppCommands.ZoomOut, () => ActiveViewer?.ZoomOut(), HasViewer);
        Bind(AppCommands.ActualSize, () => ActiveViewer?.ZoomTo(1), HasViewer);
        Bind(AppCommands.FitWidth, () => ActiveViewer?.FitToWidth(), HasViewer);
        Bind(AppCommands.FitPage, () => ActiveViewer?.FitToPage(), HasViewer);
        Bind(AppCommands.ToggleFit, () => ActiveViewer?.ToggleFit(), HasViewer);
        Bind(AppCommands.NextTab, () => CycleTab(1), () => Tabs.Count > 1);
        Bind(AppCommands.PreviousTab, () => CycleTab(-1), () => Tabs.Count > 1);
        Bind(AppCommands.DetachTab, DetachTab, () => Tabs.Count > 1);
    }

    private bool HasViewer() => ActiveViewer is not null;

    /// <summary>단추나 페이지 목록에 초점이 있어도 본문을 다시 누르지 않고 PageUp과 PageDown으로 넘길 수 있게 한다.</summary>
    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        base.OnPreviewKeyDown(e);
        if (e.Handled || e.Key is not (Key.PageUp or Key.PageDown) || Keyboard.Modifiers != ModifierKeys.None) return;
        if (ActiveViewer is not { } viewer || UsesPageKeys(e.OriginalSource as DependencyObject)) return;
        viewer.MovePage(e.Key == Key.PageUp ? -1 : 1);
        e.Handled = true;
    }

    /// <summary>PageUp과 PageDown을 스스로 쓰는 곳인가. 본문은 입력 상자가 열려 있는지 따져 직접 처리한다.</summary>
    private static bool UsesPageKeys(DependencyObject? source)
    {
        for (var item = source; item is not null; item = (item is Visual ? VisualTreeHelper.GetParent(item) : null) ?? LogicalTreeHelper.GetParent(item))
        {
            if (item is PdfView or TextBoxBase or ComboBox or MenuBase or OutlinePanel or AnnotationPanel) return true;
        }
        return false;
    }

    private void Bind(ICommand command, Action execute, Func<bool>? canExecute = null) =>
        CommandBindings.Add(new CommandBinding(command, (_, _) => execute(), (_, e) => e.CanExecute = canExecute?.Invoke() ?? true));

    private void BindAsync(ICommand command, Func<Task> execute, Func<bool>? canExecute = null) =>
        CommandBindings.Add(new CommandBinding(command, async (_, _) => await execute(), (_, e) => e.CanExecute = canExecute?.Invoke() ?? true));

    // ---- 탭 ----

    public void AddTab(DocumentViewModel tab, DocumentView? view = null)
    {
        view ??= new DocumentView(tab, _manager);
        // 화면은 다른 창으로 옮겨질 수 있으므로 탭을 뺄 때 구독을 해제한다.
        view.AnnotationListToggled += OnAnnotationListToggled;
        _views[tab] = view;
        Tabs.Add(tab);
        UpdateTabStrip();
    }

    /// <summary>목록에서 탭을 뺀다. 문서는 닫지 않는다.</summary>
    private void RemoveTab(DocumentViewModel tab)
    {
        int index = Tabs.IndexOf(tab);
        if (index < 0) return;
        if (SelectedTab == tab && Tabs.Count > 1) SelectedTab = Tabs[index == Tabs.Count - 1 ? index - 1 : index + 1];
        Tabs.Remove(tab);
        UpdateTabStrip();
        if (_views.Remove(tab, out var view)) view.AnnotationListToggled -= OnAnnotationListToggled;
    }

    /// <summary>탭이 하나면 창 제목으로 충분하므로 탭 줄을 숨긴다.</summary>
    private void UpdateTabStrip() => TabStrip.Visibility = Tabs.Count > 1 ? Visibility.Visible : Visibility.Collapsed;

    private void OnAnnotationListToggled(object? sender, EventArgs e) => UpdateMinimumWidth();

    /// <summary>주석 목록이 열린 탭을 볼 때는 창을 더 넓게 유지한다.</summary>
    private void UpdateMinimumWidth() =>
        MinWidth = ActiveView?.IsAnnotationListShown == true ? NarrowestWidthWithList : NarrowestWidth;

    private async Task CloseTabAsync(DocumentViewModel? tab)
    {
        // 저장이 끝나기 전에 닫으면 파일을 만들 수 없다.
        if (tab is null || tab.IsBusy || _isClosing) return;
        if (Tabs.Count == 1)
        {
            Close();
            return;
        }
        if (!await ConfirmDiscardAsync(tab) || !Tabs.Contains(tab)) return;
        RemoveTab(tab);
        _manager.Forget(tab);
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
        UpdateMinimumWidth();
        SetBinding(TitleProperty, new Binding(nameof(DocumentViewModel.Title)) { Source = tab, StringFormat = "{0} - PDF 편집기" });
        TabList.ScrollIntoView(tab);
        CommandManager.InvalidateRequerySuggested();
    }

    /// <summary>끌고 온 페이지를 다른 탭의 문서에 놓을 수 있도록, 탭 위로 오면 그 탭을 연다.</summary>
    private void OnTabDragEnter(object sender, DragEventArgs e)
    {
        if (DocumentView.PageDrag.From(e) is not null && sender is FrameworkElement { DataContext: DocumentViewModel tab }) SelectedTab = tab;
    }

    private async void OnTabMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Middle || sender is not FrameworkElement { DataContext: DocumentViewModel tab }) return;
        e.Handled = true;
        await CloseTabAsync(tab);
    }

    private async void OnTabCloseClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: DocumentViewModel tab }) await CloseTabAsync(tab);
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

    private void OnViewMenuOpened(object sender, RoutedEventArgs e)
    {
        FitMenu.IsChecked = ActiveViewer?.Fit == PageFit.Width;
        FitPageMenu.IsChecked = ActiveViewer?.Fit == PageFit.Page;
    }

    private void OnHelpMenuOpened(object sender, RoutedEventArgs e)
    {
        UpdateMenu.IsChecked = _manager.Settings.ChecksForUpdates;
        DefaultAppMenu.IsChecked = DefaultPdfApp.IsDefault;
    }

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

    /// <summary>저장하지 않은 편집이 있으면 확인을 받는다. 계속 진행해도 되면 true.</summary>
    private async Task<bool> ConfirmDiscardAsync(DocumentViewModel tab)
    {
        if (!tab.IsEdited) return true;
        SelectedTab = tab;
        return MessageWindow.Ask(this, "저장하지 않은 편집 내용이 있습니다",
            $"저장하지 않고 계속하면 편집한 내용이 사라집니다.\n“{tab.Name}”", "새 이름으로 저장…", "저장 안 함") switch
        {
            0 => await _manager.SaveAsAsync(this, tab),
            1 => true,
            _ => false,
        };
    }

    /// <summary>편집한 탭마다 확인을 받고 창을 닫는다. 취소하면 false.</summary>
    private async Task<bool> TryCloseAsync()
    {
        if (_isClosing || Tabs.Any(tab => tab.IsBusy)) return false;
        _isClosing = true;
        try
        {
            foreach (var tab in Tabs.ToArray())
            {
                if (!await ConfirmDiscardAsync(tab)) return false;
            }
        }
        finally
        {
            _isClosing = false;
        }
        _isDiscardConfirmed = true;
        Close();
        return true;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (e.Cancel) return;
        if (Tabs.Any(tab => tab.IsBusy) || _isClosing)
        {
            e.Cancel = true;
            return;
        }
        if (!_isDiscardConfirmed && Tabs.Any(tab => tab.IsEdited))
        {
            // 저장은 비동기로 하므로 일단 닫기를 멈추고, 확인이 끝나면 다시 닫는다.
            e.Cancel = true;
            Dispatcher.InvokeAsync(TryCloseAsync);
            return;
        }
        var bounds = RestoreBounds;
        if (bounds.IsEmpty) return;
        _manager.Settings.Window = new WindowPlacement(
            bounds.Left, bounds.Top, bounds.Width, bounds.Height, WindowState == WindowState.Maximized);
        _manager.Settings.Save();
    }

    protected override void OnClosed(EventArgs e)
    {
        base.OnClosed(e);
        foreach (var tab in Tabs)
        {
            _manager.Forget(tab);
            tab.Dispose();
        }
    }
}
