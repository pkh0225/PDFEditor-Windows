using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PDFEditor.Services;
using SharpDocument = PdfSharp.Pdf.PdfDocument;

namespace PDFEditor.Tests;

/// <summary>실제 창을 화면 밖에 띄워 메뉴와 끌어 놓기를 확인한다.</summary>
public sealed class WindowTests
{
    private static PdfDocument MakeDocument(params int[] widths)
    {
        using var document = new SharpDocument();
        foreach (int width in widths)
        {
            var page = document.AddPage();
            page.Width = PdfSharp.Drawing.XUnit.FromPoint(width);
            page.Height = PdfSharp.Drawing.XUnit.FromPoint(200);
        }
        using var stream = new MemoryStream();
        document.Save(stream, false);
        return PdfDocument.Open(stream.ToArray());
    }

    private static int[] Widths(DocumentViewModel model) => [.. model.Pages.Select(page => (int)Math.Round(page.Content.Size.Width))];

    private static T Named<T>(DocumentView view, string name) where T : class =>
        view.FindName(name) as T ?? throw new InvalidOperationException(name);

    /// <summary>UI 스레드의 작업을 처리하며 조건이 맞을 때까지 기다린다.</summary>
    private static async Task Until(Func<bool> condition)
    {
        for (int attempt = 0; attempt < 200 && !condition(); attempt++) await Task.Delay(20);
        Assert.True(condition());
    }

    /// <summary>끌어 놓기 이벤트는 공개 생성자가 없어 리플렉션으로 만든다.</summary>
    private static DragEventArgs Drag(RoutedEvent routedEvent, DocumentView.PageDrag drag, ListBox target, Point position, DragDropKeyStates keys)
    {
        var data = new DataObject();
        data.SetData(DocumentView.PageDrag.Format, drag, false);
        var constructor = typeof(DragEventArgs).GetConstructors(BindingFlags.Instance | BindingFlags.NonPublic).Single();
        var args = (DragEventArgs)constructor.Invoke([data, keys, DragDropEffects.Copy | DragDropEffects.Move, target, position]);
        args.RoutedEvent = routedEvent;
        return args;
    }

    private static Point Middle(ListBox list, int index, double part)
    {
        var item = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(index));
        return item.TranslatePoint(new Point(20, item.ActualHeight * part), list);
    }

    private static async Task CheckAsync(WindowManager manager)
    {
        var first = new DocumentViewModel();
        first.Load(MakeDocument(300, 310, 320, 330), @"C:\첫째_문서.pdf");
        var second = new DocumentViewModel();
        second.Load(MakeDocument(400, 410), @"C:\둘째.pdf");
        var firstView = new DocumentView(first, manager);
        var secondView = new DocumentView(second, manager);
        foreach (var window in new[] { manager.CreateWindow(first, firstView), manager.CreateWindow(second, secondView) })
        {
            window.WindowStartupLocation = WindowStartupLocation.Manual;
            window.Left = -20_000;
            window.ShowActivated = false;
            window.Show();
        }
        var list = Named<ListBox>(firstView, "Thumbnails");
        var line = Named<FrameworkElement>(firstView, "DropLine");
        await Until(() => list.ItemContainerGenerator.ContainerFromIndex(1) is ListBoxItem { ActualHeight: > 20 });

        // 같은 문서 안에서 두 장을 끌어 첫 페이지 앞에 놓는다.
        PageItem[] picked = [first.Pages[1], first.Pages[2]];
        var drag = new DocumentView.PageDrag(first, picked);
        var over = Drag(DragDrop.DragOverEvent, drag, list, Middle(list, 0, 0.2), DragDropKeyStates.LeftMouseButton);
        list.RaiseEvent(over);
        Assert.Equal(DragDropEffects.Move, over.Effects);
        Assert.Equal(Visibility.Visible, line.Visibility);
        list.RaiseEvent(Drag(DragDrop.DropEvent, drag, list, Middle(list, 0, 0.2), DragDropKeyStates.None));
        Assert.Equal([310, 320, 300, 330], Widths(first));
        Assert.Equal(Visibility.Collapsed, line.Visibility);
        Assert.Equal(picked, list.SelectedItems.Cast<PageItem>().OrderBy(page => page.Index));

        // 다른 문서에 놓으면 복사하고, Shift를 누르면 옮긴다.
        var target = Named<ListBox>(secondView, "Thumbnails");
        drag = new DocumentView.PageDrag(first, [first.Pages[0]]);
        over = Drag(DragDrop.DragOverEvent, drag, target, Middle(target, 0, 0.8), DragDropKeyStates.LeftMouseButton);
        target.RaiseEvent(over);
        Assert.Equal(DragDropEffects.Copy, over.Effects);
        target.RaiseEvent(Drag(DragDrop.DropEvent, drag, target, Middle(target, 0, 0.8), DragDropKeyStates.None));
        await Until(() => second.Pages.Count == 3 && !second.IsBusy);
        Assert.Equal([400, 310, 410], Widths(second));
        Assert.Equal(4, first.Pages.Count);
        target.UpdateLayout();
        target.RaiseEvent(Drag(DragDrop.DropEvent, drag, target, Middle(target, 0, 0.2), DragDropKeyStates.ShiftKey));
        await Until(() => second.Pages.Count == 4 && !second.IsBusy);
        Assert.Equal([310, 400, 310, 410], Widths(second));
        Assert.Equal([320, 300, 330], Widths(first));

        // 우클릭 메뉴는 고른 페이지 수에 따라 문구와 대상이 바뀐다.
        var menu = list.ContextMenu;
        Assert.NotNull(menu);
        var fill = typeof(DocumentView).GetMethod("FillMenu", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(fill);
        PageItem[] both = [first.Pages[0], first.Pages[1]];
        fill.Invoke(firstView, [menu, first.Pages[0], both]);
        MenuItem Item(string text) => menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, text));
        Assert.False(Item("선택한 페이지 위로 이동").IsEnabled);
        Assert.True(Item("선택한 페이지 삭제").IsEnabled);
        Item("선택한 페이지 오른쪽으로 90° 회전").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal([200, 200, 330], Widths(first));
        Assert.Equal(both, list.SelectedItems.Cast<PageItem>().OrderBy(page => page.Index));
        Item("선택한 페이지 맨 뒤로 이동").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal([330, 200, 200], Widths(first));
        Item("선택한 페이지 복제").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Until(() => first.Pages.Count == 5 && !first.IsBusy);
        // 새로 생긴 페이지가 선택되고 화면도 그리로 간다.
        Assert.Equal([3, 4], list.SelectedItems.Cast<PageItem>().Select(page => page.Index).Order());
        Assert.Equal(3, firstView.PdfView.CurrentPageIndex);
        var send = Assert.IsType<MenuItem>(Item("다른 문서로 복사").Items[0]);
        Assert.Equal("둘째.pdf — 편집됨", Assert.IsType<TextBlock>(send.Header).Text);

        // Delete 키는 확인을 받은 뒤 고른 페이지를 모두 지운다.
        foreach (var (button, remaining) in new[] { ("취소", 5), ("삭제", 3) })
        {
            var source = PresentationSource.FromVisual(list);
            Assert.NotNull(source);
            // 확인 창은 닫힐 때까지 다음 줄로 넘어가지 않으므로 누를 일을 먼저 예약한다.
            var click = list.Dispatcher.InvokeAsync(() =>
            {
                var dialog = Application.Current.Windows.OfType<MessageWindow>().Single();
                Assert.Equal("선택한 2페이지를 삭제하시겠습니까?", Assert.IsType<TextBlock>(dialog.FindName("Heading")).Text);
                var buttons = Assert.IsType<StackPanel>(dialog.FindName("Buttons")).Children.OfType<Button>();
                buttons.Single(item => Equals(item.Content, button)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            }, DispatcherPriority.ApplicationIdle);
            list.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Delete) { RoutedEvent = Keyboard.KeyDownEvent });
            await click;
            Assert.Equal(remaining, first.Pages.Count);
        }

        // 화면에서 보는 페이지와 목록의 현재 페이지가 되돌린 뒤에도 맞아야 한다.
        while (first.CanUndo) first.Undo();
        Assert.Equal([300, 310, 320, 330], Widths(first));
        Assert.Equal(firstView.PdfView.CurrentPageIndex, first.CurrentPage?.Index);
        Assert.Equal(4, firstView.PdfView.Pages.Count);
        Assert.False(first.IsEdited);
        while (second.CanUndo) second.Undo();
        Assert.True(ApplicationCommands.Redo.CanExecute(null, Window.GetWindow(firstView)));
    }

    [Fact]
    public void 끌어_놓기와_우클릭_메뉴로_편집한다()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            // App을 만들면 설정을 읽고 창을 띄우는 시작 코드까지 실행되므로 화면 자원만 가져온다.
            var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            foreach (string source in new[] { "/PresentationFramework.Fluent;component/Themes/Fluent.xaml", "/PDFEditor;component/Theme.xaml" })
            {
                app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(source, UriKind.Relative) });
            }
            var dispatcher = Dispatcher.CurrentDispatcher;
            dispatcher.InvokeAsync(async () =>
            {
                try
                {
                    await CheckAsync(new WindowManager(AppSettings.Load(Path.Combine(folder, "settings.json"))));
                }
                catch (Exception ex)
                {
                    failure = ExceptionDispatchInfo.Capture(ex);
                }
                foreach (var window in app.Windows.OfType<MainWindow>().ToArray())
                {
                    // 편집한 문서가 남아 있어도 확인 창 없이 정리한다.
                    foreach (var tab in window.Tabs) tab.Dispose();
                }
                dispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(20)), "창 테스트가 끝나지 않았습니다.");
        Directory.Delete(folder, true);
        failure?.Throw();
    }
}
