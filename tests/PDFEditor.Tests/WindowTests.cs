using System.IO;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PDFEditor.Services;
using SharpDocument = PdfSharp.Pdf.PdfDocument;

namespace PDFEditor.Tests;

/// <summary>실제 창을 화면 밖에 띄워 메뉴와 끌어 놓기를 확인한다.</summary>
public sealed partial class WindowTests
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

    private static async Task Drag(PdfView viewer, Point from, Point to)
    {
        Assert.True(viewer.Press(from, 1));
        viewer.MoveTo(from + (to - from) / 2);
        viewer.MoveTo(to);
        await viewer.ReleaseAsync(to);
    }

    /// <summary>창이 뜨면 할 일을 예약하고 <paramref name="open"/>을 실행한다.</summary>
    private static async Task Answer<T>(Action open, Action<T> answer) where T : Window
    {
        open();
        await Until(() => Application.Current.Windows.OfType<T>().Any(window => window.IsLoaded));
        answer(Application.Current.Windows.OfType<T>().Single());
        await Until(() => !Application.Current.Windows.OfType<T>().Any());
        await Task.Delay(30);
    }

    private static void Click(FrameworkElement root, string name) =>
        Assert.IsAssignableFrom<System.Windows.Controls.Primitives.ButtonBase>(root.FindName(name))
            .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private static async Task CheckAnnotationsAsync(WindowManager manager)
    {
        var model = new DocumentViewModel();
        model.Load(MakeDocument(400, 400, 400), @"C:\주석.pdf");
        var view = new DocumentView(model, manager);
        var window = manager.CreateWindow(model, view);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20_000;
        window.ShowActivated = false;
        window.Show();
        var viewer = view.PdfView;
        var tools = Named<Panel>(view, "Tools").Children.OfType<System.Windows.Controls.Primitives.ToggleButton>().Where(button => button.Tag is EditTool).ToArray();
        Assert.Equal(Enum.GetValues<EditTool>().Skip(1).Order(), tools.Select(button => Assert.IsType<EditTool>(button.Tag)).Order());
        await Until(() => model.Pages[1].Content.Source.FindFacts(1) is not null && viewer.ActualWidth > 0);
        viewer.ZoomTo(1);
        // 100%에서 1pt는 4/3 DIP다. 페이지는 가운데에 놓인다.
        double left = Math.Round((viewer.ActualWidth - 400 / 0.75) / 2);
        Point At(double x, double y, int page = 0) => new(left + x / 0.75, 12 - viewer.VerticalOffset + page * (Math.Round(200 / 0.75) + 12) + y / 0.75);
        IReadOnlyList<Annotation> On(int page) => model.Pages[page].Content.Annotations ?? [];
        // 접근성 도구가 누르는 것과 같은 경로로 켜고 끈다.
        static void Toggle(System.Windows.Controls.Primitives.ToggleButton button) => Assert.IsAssignableFrom<System.Windows.Automation.Provider.IToggleProvider>(
            new System.Windows.Automation.Peers.ToggleButtonAutomationPeer(button).GetPattern(System.Windows.Automation.Peers.PatternInterface.Toggle)).Toggle();
        void Press(EditTool tool) => Toggle(tools.Single(button => Equals(button.Tag, tool)));

        // 도구로 그린다. 한 번 그려도 도구는 켜져 있다.
        Press(EditTool.Rectangle);
        Assert.Equal(EditTool.Rectangle, viewer.Tool);
        await Drag(viewer, At(50, 50), At(110, 90));
        var shape = Assert.IsType<ShapeAnnotation>(Assert.Single(On(0)));
        Assert.Equal(50, shape.Bounds.Left, 1.0);
        Assert.Equal(150, shape.Bounds.Top, 1.0);
        Assert.Equal(60, shape.Size.Width, 1.0);
        Assert.Equal(EditTool.Rectangle, viewer.Tool);
        Press(EditTool.Rectangle);
        Assert.Equal(EditTool.Select, viewer.Tool);
        Assert.All(tools, button => Assert.False(button.IsChecked));

        // 골라서 옮기고, 모서리로 키우고, 위쪽 손잡이로 돌린다.
        await Drag(viewer, At(80, 70), At(120, 100));
        shape = Assert.IsType<ShapeAnnotation>(Assert.Single(On(0)));
        Assert.Same(shape, viewer.SelectedAnnotation);
        Assert.Equal(90, shape.Bounds.Left, 1.0);
        Assert.Equal(120, shape.Bounds.Top, 1.0);
        var center = At(120, 100);
        var corner = At(150, 120);
        await Drag(viewer, corner, center + (corner - center) * 1.5);
        shape = Assert.IsType<ShapeAnnotation>(Assert.Single(On(0)));
        Assert.Equal(90, shape.Size.Width, 1.5);
        Assert.Equal(60, shape.Size.Height, 1.5);
        await Drag(viewer, At(120, 70) - new Vector(0, 22), center + new Vector(80, 0));
        shape = Assert.IsType<ShapeAnnotation>(Assert.Single(On(0)));
        Assert.Equal(-Math.PI / 2, shape.Rotation, 0.05);

        // 다른 페이지로 끌어 옮기고, 되돌리면 원래 페이지로 돌아온다. 보던 자리는 그대로다.
        double offset = viewer.VerticalOffset;
        await Drag(viewer, center, At(200, 60, 1));
        Assert.Empty(On(0));
        Assert.Equal(200, Assert.IsType<ShapeAnnotation>(Assert.Single(On(1))).Center.X, 1.5);
        Assert.Equal(offset, viewer.VerticalOffset);
        model.Undo();
        Assert.Single(On(0));
        Assert.Empty(On(1));
        Assert.Null(viewer.SelectedAnnotation);

        // 움직이지 않은 클릭은 편집으로 남지 않는다. 빈 곳을 누르면 선택이 풀린다.
        var before = model.Pages[0].Content;
        Assert.True(viewer.Press(center, 1));
        await viewer.ReleaseAsync(center);
        Assert.Same(before, model.Pages[0].Content);
        Assert.NotNull(viewer.SelectedAnnotation);
        viewer.Press(At(20, 190), 1);
        Assert.Null(viewer.SelectedAnnotation);

        // 끄는 도중 Esc를 누르면 원래대로 남는다.
        var source = PresentationSource.FromVisual(viewer);
        Assert.NotNull(source);
        void Key(Key key) => viewer.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = Keyboard.KeyDownEvent });
        viewer.Press(center, 1);
        viewer.MoveTo(center + new Vector(60, 0));
        Key(System.Windows.Input.Key.Escape);
        await viewer.ReleaseAsync(center + new Vector(60, 0));
        Assert.Same(before, model.Pages[0].Content);

        // 더블클릭하면 도형 창이 뜨고 고른 색이 적용된다.
        await Answer<AnnotationWindow>(() => viewer.Press(center, 2), dialog =>
        {
            Assert.Equal("도형 수정", dialog.Title);
            var fill = Assert.IsType<ColorPicker>(dialog.FindName("FillBox"));
            Assert.Null(fill.SelectedColor);
            fill.SelectedColor = Palette.Find("노랑");
            Click(dialog, "ConfirmButton");
        });
        Assert.Equal(Palette.Find("노랑"), Assert.IsType<ShapeAnnotation>(Assert.Single(On(0))).Fill);

        // 텍스트와 메모는 누른 자리에 놓이고, 도구는 선택으로 돌아간다.
        Press(EditTool.Text);
        await Answer<AnnotationWindow>(() => viewer.Press(At(200, 20), 1), dialog =>
        {
            var button = Assert.IsType<Button>(dialog.FindName("ConfirmButton"));
            Assert.False(button.IsEnabled);
            Assert.IsType<TextBox>(dialog.FindName("ContentBox")).Text = "첫 줄\r\n둘째 줄";
            Assert.True(button.IsEnabled);
            Click(dialog, "ConfirmButton");
        });
        var text = Assert.IsType<TextAnnotation>(On(0)[^1]);
        Assert.Equal(("첫 줄\n둘째 줄", 16), (text.Content, text.FontSize));
        Assert.Equal(200, text.Bounds.Left, 1.0);
        Assert.Equal(180, text.Bounds.Top, 1.0);
        Assert.Same(text, viewer.SelectedAnnotation);
        Assert.Equal(EditTool.Select, viewer.Tool);
        Press(EditTool.Note);
        await Answer<AnnotationWindow>(() => viewer.Press(At(395, 195), 1), dialog =>
        {
            Assert.IsType<TextBox>(dialog.FindName("ContentBox")).Text = "확인할 것";
            Click(dialog, "ConfirmButton");
        });
        // 페이지 끝을 눌러도 밖으로 나가지 않는다.
        Assert.Equal(new PdfRect(372, 0, 400, 28), Assert.IsType<NoteAnnotation>(On(0)[^1]).Bounds);

        // 서명은 암호화해 저장하고 다시 읽는다.
        System.Windows.Ink.StrokeCollection strokes = [new System.Windows.Ink.Stroke(new StylusPointCollection([new Point(10, 10), new Point(110, 40)]))];
        var signature = manager.Signatures.Save(SignatureWindow.Render(strokes));
        string file = Path.Combine(manager.Settings.Folder, "signature.dat");
        Assert.DoesNotContain("PNG", System.Text.Encoding.Latin1.GetString(File.ReadAllBytes(file)), StringComparison.Ordinal);
        var loaded = new SignatureStore(file).Load();
        Assert.NotNull(loaded);
        Assert.Equal(signature.Image.PixelWidth, loaded.Image.PixelWidth);
        var menu = tools.Single(button => Equals(button.Tag, EditTool.Signature)).ContextMenu;
        Assert.NotNull(menu);
        menu.Items.OfType<MenuItem>().First().RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        await Until(() => viewer.Tool == EditTool.Signature);
        viewer.Press(At(20, 20, 1), 1);
        await Until(() => On(1).Count == 1);
        Assert.Equal(180, Assert.IsType<ImageAnnotation>(On(1)[0]).Size.Width);

        // 목록에서 찾고, 고르고, 지운다.
        Toggle(Named<System.Windows.Controls.Primitives.ToggleButton>(view, "AnnotationListButton"));
        var panel = Named<AnnotationPanel>(view, "AnnotationList");
        var rows = Assert.IsType<ListBox>(panel.FindName("Rows"));
        await Until(() => rows.Items.Count == 4);
        Assert.Equal("4개 주석", Assert.IsType<TextBlock>(panel.FindName("CountText")).Text);
        var search = Assert.IsType<TextBox>(panel.FindName("SearchBox"));
        search.Text = "둘째";
        var row = Assert.IsType<AnnotationRow>(Assert.Single(rows.Items));
        Assert.Equal("1페이지 · 텍스트", row.Heading);
        search.Text = "";
        var pages = Assert.IsType<ComboBox>(panel.FindName("PageBox"));
        pages.SelectedIndex = 2;
        Assert.Equal("2페이지 · 이미지", Assert.IsType<AnnotationRow>(Assert.Single(rows.Items)).Heading);
        pages.SelectedIndex = 0;
        rows.SelectedItem = rows.Items[0];
        rows.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, System.Windows.Input.Key.Delete) { RoutedEvent = Keyboard.KeyDownEvent });
        await Until(() => On(0).Count == 2 && rows.Items.Count == 3);

        // 멀리 있는 주석을 되돌리면 그 페이지로 간다.
        viewer.GoToPage(2);
        viewer.SetVerticalOffset(double.MaxValue);
        if (!viewer.IsPageVisible(0))
        {
            model.Undo();
            Assert.True(viewer.IsPageVisible(0));
        }
        else
        {
            model.Undo();
        }

        // 고른 주석은 Delete로 지운다. 페이지는 지우지 않는다.
        viewer.GoToPage(0);
        Assert.Equal(3, On(0).Count);
        viewer.Select(0, On(0)[^1]);
        Key(System.Windows.Input.Key.Delete);
        await Until(() => On(0).Count == 2);
        Assert.Equal(3, model.Pages.Count);
        while (model.CanUndo) model.Undo();
        Assert.False(model.IsEdited);
        Assert.All(model.Pages, page => Assert.Null(page.Content.Annotations));
    }

    [Fact]
    public void 끌어_놓기와_우클릭_메뉴와_주석_도구로_편집한다()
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
                    var manager = new WindowManager(AppSettings.Load(Path.Combine(folder, "settings.json")));
                    await CheckAsync(manager);
                    await CheckAnnotationsAsync(manager);
                    await CheckReadingAsync(manager);
                    await CheckScannedFindAsync(manager);
                    await CheckMarkingAsync(manager);
                    await CheckScannedTextAsync(manager);
                    await CheckOffersAsync(manager, folder);
                    await CheckFormAsync(manager);
                    await CheckThumbnailsAsync(manager);
                    await CheckLayoutAsync(manager);
                    await CheckDialogsAsync();
                    await CheckRecoveryAsync(folder);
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
                // 입력 상자가 있는 창을 열어 둔 채 끝내지 않는다.
                foreach (var window in app.Windows.OfType<Window>().ToArray()) window.Close();
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                dispatcher.InvokeShutdown();
            });
            Dispatcher.Run();
            StaThread.CleanUp();
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(60)), "창 테스트가 끝나지 않았습니다.");
        Directory.Delete(folder, true);
        failure?.Throw();
    }
}
