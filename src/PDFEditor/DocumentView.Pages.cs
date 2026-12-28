using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using Microsoft.Win32;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor;

/// <summary>페이지 편집: 도구 막대, 우클릭 메뉴, 썸네일 끌어 옮기기.</summary>
public partial class DocumentView
{
    /// <summary>끌고 있는 페이지. 이 앱 안에서만 뜻이 있다.</summary>
    internal sealed record PageDrag(DocumentViewModel Source, IReadOnlyList<PageItem> Pages)
    {
        public const string Format = "PDFEditor.Pages";

        public static PageDrag? From(DragEventArgs e) => e.Data.GetDataPresent(Format) ? e.Data.GetData(Format) as PageDrag : null;
    }

    internal static readonly string[] ImageExtensions =
        [".jpg", ".jpeg", ".jfif", ".png", ".bmp", ".gif", ".tif", ".tiff", ".heic", ".heif", ".webp"];

    private Point? _dragStart;
    /// <summary>여러 장을 고른 채 누른 페이지. 끌지 않고 떼면 이 페이지만 고른다.</summary>
    private PageItem? _pressed;

    private Window? OwnerWindow => Window.GetWindow(this);

    private IReadOnlyList<PageItem> SelectedPages => [.. _selection.OrderBy(page => page.Index)];

    /// <summary>편집을 실행하고, 할 수 없는 이유를 사용자에게 알린다.</summary>
    private async Task RunAsync(Func<Task> edit)
    {
        // 양식 칸에 적던 내용을 먼저 넣어야 편집 순서가 맞는다.
        if (Viewer.HasPendingInput) Viewer.CommitField();
        Cursor = Cursors.AppStarting;
        try
        {
            await edit();
        }
        catch (Exception ex) when (ex is EditException or InvalidDataException or InvalidOperationException or IOException
            or UnauthorizedAccessException or OverflowException)
        {
            MessageWindow.ShowError(OwnerWindow, ex.Message);
        }
        finally
        {
            Cursor = null;
            CommandManager.InvalidateRequerySuggested();
        }
    }

    private Task RunAsync(Action edit) => RunAsync(() =>
    {
        if (_model.IsBusy) throw new EditException("이미 다른 작업을 하고 있습니다. 잠시 뒤 다시 시도하세요.");
        edit();
        return Task.CompletedTask;
    });

    // ---- 도구 막대 ----

    private async void OnRotateLeft(object sender, RoutedEventArgs e) => await RunAsync(() => _model.Rotate(SelectedPages, true));

    private async void OnRotateRight(object sender, RoutedEventArgs e) => await RunAsync(() => _model.Rotate(SelectedPages, false));

    private async void OnCrop(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        if (_model.CurrentPage is not { } page) return;
        _model.RequireModification();
        var (area, isConfirmed) = CropWindow.Ask(OwnerWindow, page.Content);
        if (isConfirmed) await _model.CropAsync(page, area);
    });

    private async void OnResize(object sender, RoutedEventArgs e) => await RunAsync(async () =>
    {
        var targets = SelectedPages;
        if (targets.Count == 0) return;
        _model.RequireModification();
        if (PageSizeWindow.Ask(OwnerWindow, [.. targets.Select(page => page.Content.Size)]) is not { } choice) return;
        await _model.ResizeAsync(targets, choice.Paper, choice.FitsContent);
    });

    private async void OnStraighten(object sender, RoutedEventArgs e) => await RunAsync(() =>
    {
        var targets = SelectedPages;
        if (targets.Count == 0) return Task.CompletedTask;
        _model.RequireModification();
        string? problem = null;
        try
        {
            ProgressWindow.Run(OwnerWindow, "기울기를 맞추는 중…", async (progress, token) => problem = await _model.StraightenAsync(targets, progress, token));
        }
        catch (OperationCanceledException)
        {
            // 취소하면 아무 페이지도 바꾸지 않는다.
            return Task.CompletedTask;
        }
        return problem is null ? Task.CompletedTask : throw new EditException(problem);
    });

    // ---- 우클릭 메뉴 ----

    private void OnPagesContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var anchor = PageUnder(e.OriginalSource) ?? _model.CurrentPage;
        if (anchor is null || Thumbnails.ContextMenu is not { } menu)
        {
            e.Handled = true;
            return;
        }
        var targets = _selection.Count > 1 && _selection.Contains(anchor) ? SelectedPages : [anchor];
        FillMenu(menu, anchor, targets);
    }

    private void FillMenu(ContextMenu menu, PageItem anchor, IReadOnlyList<PageItem> targets)
    {
        bool isMany = targets.Count > 1;
        string many = isMany ? "선택한 페이지 " : "";
        menu.Items.Clear();

        Add("위에 이미지/PDF 추가…", () => AddFilesAsync(anchor, false));
        Add("아래에 이미지/PDF 추가…", () => AddFilesAsync(anchor, true));
        menu.Items.Add(new Separator());
        AddAction("위에 빈 페이지 추가", () => _model.InsertBlank(anchor, false));
        AddAction("아래에 빈 페이지 추가", () => _model.InsertBlank(anchor, true));
        Add(isMany ? "선택한 페이지 복제" : "이 페이지 복제", () => _model.DuplicateAsync(targets));
        menu.Items.Add(new Separator());
        AddAction($"{many}오른쪽으로 90° 회전", () => _model.Rotate(targets, false));
        AddAction($"{many}왼쪽으로 90° 회전", () => _model.Rotate(targets, true));
        menu.Items.Add(new Separator());
        AddMove($"{many}위로 이동", PagePlacement.Up);
        AddMove($"{many}아래로 이동", PagePlacement.Down);
        AddMove($"{many}맨 앞으로 이동", PagePlacement.First);
        AddMove($"{many}맨 뒤로 이동", PagePlacement.Last);
        menu.Items.Add(new Separator());
        AddTransfer("다른 문서로 복사", false);
        AddTransfer("다른 문서로 이동", true);
        menu.Items.Add(new Separator());
        var delete = Add($"{many}삭제", () => DeleteAsync(targets), targets.Count < _model.Pages.Count);
        delete.InputGestureText = "Delete";

        MenuItem Add(string text, Func<Task> edit, bool isEnabled = true)
        {
            var item = new MenuItem { Header = text, IsEnabled = isEnabled };
            item.Click += async (_, _) => await RunAsync(edit);
            menu.Items.Add(item);
            return item;
        }

        void AddAction(string text, Action edit)
        {
            var item = new MenuItem { Header = text };
            item.Click += async (_, _) => await RunAsync(edit);
            menu.Items.Add(item);
        }

        void AddMove(string text, PagePlacement placement)
        {
            var item = new MenuItem { Header = text, IsEnabled = _model.CanMove(targets, placement) };
            item.Click += async (_, _) => await RunAsync(() => _model.Move(targets, placement));
            menu.Items.Add(item);
        }

        void AddTransfer(string text, bool moves)
        {
            var others = _manager.OtherDocuments(_model);
            var parent = new MenuItem { Header = text, IsEnabled = others.Count > 0 && (!moves || targets.Count < _model.Pages.Count) };
            foreach (var other in others)
            {
                // 파일 이름의 밑줄이 단축키 표시로 사라지지 않게 글자 그대로 넣는다.
                var item = new MenuItem { Header = new TextBlock { Text = other.Title } };
                item.Click += async (_, _) => await RunAsync(async () =>
                {
                    if (await TransferAsync(_model, targets, other, other.Pages.Count, moves)) _manager.Reveal(other);
                });
                parent.Items.Add(item);
            }
            menu.Items.Add(parent);
        }
    }

    private async Task<bool> TransferAsync(
        DocumentViewModel source, IReadOnlyList<PageItem> pages, DocumentViewModel target, int index, bool moves)
    {
        if (source is { RequiresPassword: true, Document.IsEditingRestricted: false } && !target.RequiresPassword
            && !MessageWindow.Confirm(OwnerWindow, "암호가 없는 문서로 페이지를 보냅니다",
                "암호로 보호된 문서의 페이지지만, 받는 문서에는 암호가 없어 저장하면 누구나 볼 수 있습니다.", "계속"))
        {
            return false;
        }
        await target.ReceiveAsync(source, pages, index, moves);
        return true;
    }

    private Task DeleteAsync(IReadOnlyList<PageItem> targets)
    {
        _model.RequireDeletable(targets);
        string heading = targets.Count == 1
            ? $"{targets[0].Number}번 페이지를 삭제하시겠습니까?"
            : $"선택한 {targets.Count}페이지를 삭제하시겠습니까?";
        if (MessageWindow.Confirm(OwnerWindow, heading, "삭제한 뒤에도 Ctrl+Z로 되돌릴 수 있습니다.", "삭제")) _model.Delete(targets);
        return Task.CompletedTask;
    }

    private async Task AddFilesAsync(PageItem anchor, bool below)
    {
        _model.RequireAssembly();
        string images = string.Join(";", ImageExtensions.Select(extension => $"*{extension}"));
        var dialog = new OpenFileDialog
        {
            Title = below ? "아래에 추가할 이미지/PDF를 선택하세요" : "위에 추가할 이미지/PDF를 선택하세요",
            Filter = $"이미지와 PDF|*.pdf;{images}|PDF 문서|*.pdf|이미지|{images}",
            Multiselect = true,
        };
        if (dialog.ShowDialog(OwnerWindow) != true) return;

        double width = Math.Max(PageWidths.Common(_model.Pages.Select(page => page.Content.Size.Width)), 100);
        List<(PdfDocument Document, IReadOnlyList<int>? Indices)> added = [];
        List<string> failed = [];
        // 이미지로 만든 페이지는 이미 문서 너비에 맞춰져 있다.
        HashSet<PdfDocument> files = [];
        bool isKept = false;
        try
        {
            foreach (string path in dialog.FileNames)
            {
                string name = Path.GetFileName(path);
                try
                {
                    byte[] data = await File.ReadAllBytesAsync(path);
                    if (!string.Equals(Path.GetExtension(path), ".pdf", StringComparison.OrdinalIgnoreCase))
                    {
                        added.Add((await Task.Run(() => PdfDocument.FromImage(data, width)), null));
                        continue;
                    }
                    // 암호 입력이나 페이지 선택을 취소하면 아무것도 추가하지 않는다.
                    if (await WindowManager.UnlockAsync(data, name, OwnerWindow) is not { } document) return;
                    added.Add((document, null));
                    files.Add(document);
                    if (document.PageCount == 1) continue;
                    if (PagePickerWindow.Ask(OwnerWindow, document.Pages, name, "추가할 페이지를 선택하세요", "추가") is not { } indices) return;
                    added[^1] = (document, indices);
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or OverflowException)
                {
                    failed.Add($"{name} — {ex.Message}");
                }
            }
            if (failed.Count > 0) MessageWindow.ShowError(OwnerWindow, "다음 파일을 추가하지 못했습니다:\n" + string.Join("\n", failed));
            if (added.Count == 0) return;
            // 파일을 고르는 동안 다른 작업이 시작됐을 수 있다.
            if (_model.IsBusy) throw new EditException("이미 다른 작업을 하고 있습니다. 잠시 뒤 다시 시도하세요.");
            _model.InsertDocuments(anchor, below, added);
            isKept = true;
        }
        finally
        {
            if (!isKept)
            {
                foreach (var (document, _) in added) document.Dispose();
            }
        }
        await OversizedScan.OfferAsync(OwnerWindow, _model, [.. _model.Pages.Where(page => files.Contains(page.Content.Source))]);
    }

    // ---- 키보드 ----

    private async void OnPagesKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Delete || SelectedPages.Count == 0) return;
        e.Handled = true;
        await RunAsync(() => DeleteAsync(SelectedPages));
    }

    // ---- 끌어 옮기기 ----

    private static PageItem? PageUnder(object source)
    {
        for (var element = source as DependencyObject; element is not null and not ListBox;
            element = element is Visual ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is ListBoxItem { DataContext: PageItem page }) return page;
        }
        return null;
    }

    private void OnPagesMouseDown(object sender, MouseButtonEventArgs e)
    {
        _pressed = null;
        _dragStart = null;
        if (PageUnder(e.OriginalSource) is not { } page) return;
        _dragStart = e.GetPosition(Thumbnails);
        if (Keyboard.Modifiers != ModifierKeys.None || _selection.Count < 2 || !_selection.Contains(page)) return;
        // 목록이 바로 한 장만 고르면 여러 장을 함께 끌 수 없으므로, 떼거나 끌 때까지 미룬다.
        _pressed = page;
        e.Handled = true;
    }

    private void OnPagesMouseUp(object sender, MouseButtonEventArgs e)
    {
        _dragStart = null;
        if (_pressed is not { } page) return;
        _pressed = null;
        SelectOnly(page);
        Viewer.GoToPage(page.Index);
    }

    private void OnPagesMouseMove(object sender, MouseEventArgs e)
    {
        if (_dragStart is not { } start || e.LeftButton != MouseButtonState.Pressed || _model.IsBusy) return;
        var moved = e.GetPosition(Thumbnails) - start;
        if (Math.Abs(moved.X) < SystemParameters.MinimumHorizontalDragDistance
            && Math.Abs(moved.Y) < SystemParameters.MinimumVerticalDragDistance) return;
        _dragStart = null;
        _pressed = null;
        var data = new DataObject();
        data.SetData(PageDrag.Format, new PageDrag(_model, SelectedPages), false);
        DragDrop.DoDragDrop(Thumbnails, data, DragDropEffects.Copy | DragDropEffects.Move);
        DropLine.Visibility = Visibility.Collapsed;
    }

    /// <summary>마우스 위치에 놓았을 때 들어갈 자리와, 그 자리를 표시할 높이.</summary>
    private (int Index, double Y) DropPlace(DragEventArgs e)
    {
        double y = e.GetPosition(Thumbnails).Y;
        (int Index, double Y) place = (_model.Pages.Count, 0);
        for (int index = 0; index < _model.Pages.Count; index++)
        {
            if (Thumbnails.ItemContainerGenerator.ContainerFromIndex(index) is not ListBoxItem { IsVisible: true } item) continue;
            double top = item.TranslatePoint(default, Thumbnails).Y;
            if (y < top + item.ActualHeight / 2) return (index, top);
            place = (index + 1, top + item.ActualHeight);
        }
        return place;
    }

    private static DragDropEffects EffectOf(PageDrag drag, DocumentViewModel target, DragEventArgs e) =>
        drag.Source == target || e.KeyStates.HasFlag(DragDropKeyStates.ShiftKey) ? DragDropEffects.Move : DragDropEffects.Copy;

    private void OnPagesDragOver(object sender, DragEventArgs e)
    {
        if (PageDrag.From(e) is not { } drag) return;
        e.Handled = true;
        e.Effects = EffectOf(drag, _model, e);
        ScrollNearEdge(e.GetPosition(Thumbnails).Y);
        double y = DropPlace(e).Y;
        DropLine.Margin = new Thickness(8, Math.Clamp(y - 1, 0, Math.Max(Thumbnails.ActualHeight - 3, 0)), 8, 0);
        DropLine.Visibility = Visibility.Visible;
    }

    private void ScrollNearEdge(double y)
    {
        const double edge = 36;
        if (y >= edge && y <= Thumbnails.ActualHeight - edge) return;
        if (FindScrollViewer(Thumbnails) is not { } scroll) return;
        scroll.ScrollToVerticalOffset(scroll.VerticalOffset + (y < edge ? -24 : 24));
    }

    private static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index);
            if ((child as ScrollViewer ?? FindScrollViewer(child)) is { } found) return found;
        }
        return null;
    }

    private void OnPagesDragLeave(object sender, DragEventArgs e) => DropLine.Visibility = Visibility.Collapsed;

    private async void OnPagesDrop(object sender, DragEventArgs e)
    {
        DropLine.Visibility = Visibility.Collapsed;
        if (PageDrag.From(e) is not { } drag) return;
        e.Handled = true;
        int index = DropPlace(e).Index;
        bool moves = EffectOf(drag, _model, e) == DragDropEffects.Move;
        if (drag.Source == _model) await RunAsync(() => _model.MoveTo(drag.Pages, index));
        else await RunAsync(() => TransferAsync(drag.Source, drag.Pages, _model, index, moves));
    }
}
