using System.IO;
using System.Reflection;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PDFEditor.Services;

namespace PDFEditor.Tests;

/// <summary>글자를 따라 칠하기, 고른 글자의 우클릭 메뉴, 스캔한 글자 선택, 큰 스캔과 기본 앱 안내.</summary>
public sealed partial class WindowTests
{
    private static MenuItem[] TextMenu(DocumentView view)
    {
        var menu = view.PdfView.ContextMenu;
        Assert.NotNull(menu);
        var fill = typeof(DocumentView).GetMethod("FillTextMenu", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(fill);
        fill.Invoke(view, [menu]);
        return [.. menu.Items.OfType<MenuItem>()];
    }

    private static string Label(MenuItem item) => Assert.IsType<TextBlock>(item.Header).Text;

    private static void Choose(IEnumerable<MenuItem> menu, string label) =>
        menu.Single(item => Label(item) == label).RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));

    private static void ClickButton(MessageWindow dialog, string text) => Assert.IsType<StackPanel>(dialog.FindName("Buttons")).Children.OfType<Button>()
        .Single(button => Equals(button.Content, text)).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));

    private static string HeadingOf(MessageWindow dialog) => Assert.IsType<TextBlock>(dialog.FindName("Heading")).Text;

    /// <summary>300 × 200인 두 페이지. 글줄은 화면 위에서 50과 90에 있다.</summary>
    private static PdfDocument MakeText() => PdfDocument.Open(TextTests.Build(
        "<</Type/Catalog/Pages 2 0 R>>",
        "<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2/Resources<</Font<</F1 6 0 R>>>>/MediaBox[0 0 300 200]>>",
        "<</Type/Page/Parent 2 0 R/Contents 5 0 R>>",
        "<</Type/Page/Parent 2 0 R/Contents 5 0 R>>",
        TextTests.Stream("BT /F1 20 Tf 40 150 Td (Hello World) Tj 0 -40 Td (second line) Tj ET"),
        "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>"));

    private static async Task CheckMarkingAsync(WindowManager manager)
    {
        var model = new DocumentViewModel();
        model.Load(MakeText(), @"C:\칠하기.pdf");
        var (view, window) = Show(manager, model);
        var viewer = view.PdfView;
        await Until(() => model.Pages[0].Content.Source.FindFacts(0) is not null && viewer.ActualWidth > 0);
        viewer.ZoomTo(1);
        viewer.GoToPage(0);
        double left = Math.Round((viewer.ActualWidth - 300 / 0.75) / 2);
        Point At(double x, double y, int page = 0) => new(left + x / 0.75, 12 - viewer.VerticalOffset + page * (Math.Round(200 / 0.75) + 12) + y / 0.75);
        IReadOnlyList<Annotation> On(int page) => model.Pages[page].Content.Annotations ?? [];
        await Until(() => viewer.Press(At(60, 45), 2) && viewer.HasTextSelection);
        await viewer.ReleaseAsync(At(60, 45));

        // 글자 바로 앞에서 끌면 줄마다 글자를 따라 칠한다. 도구는 켜진 채로 있고 선택은 남지 않는다.
        viewer.Tool = EditTool.Highlight;
        await Drag(viewer, At(32, 45), At(290, 85));
        var mark = Assert.IsType<MarkupAnnotation>(Assert.Single(On(0)));
        Assert.Equal(2, mark.Quads.Count);
        Assert.Equal(AnnotationFactory.Soften(manager.AnnotationStyle.MarkupColor), mark.Color);
        Assert.InRange(mark.Bounds.Left, 38, 43);
        Assert.False(viewer.HasTextSelection);
        Assert.Equal(EditTool.Highlight, viewer.Tool);
        // 글자가 없는 곳에서는 직선으로 칠한다.
        await Drag(viewer, At(40, 150), At(200, 150));
        Assert.Equal(InkRole.Highlight, Assert.IsType<InkAnnotation>(On(0)[^1]).Role);
        // 끄는 도중 Esc를 누르면 칠하지 않고 도구는 켜 둔다. 누르기만 해도 칠하지 않는다.
        viewer.Press(At(41, 45), 1);
        viewer.MoveTo(At(100, 45));
        PressKey(viewer, Key.Escape);
        await viewer.ReleaseAsync(At(100, 45));
        viewer.Press(At(41, 45), 1);
        await viewer.ReleaseAsync(At(41, 45));
        Assert.Equal(2, On(0).Count);
        Assert.Equal(EditTool.Highlight, viewer.Tool);
        model.Undo();
        model.Undo();

        // 두 페이지에 걸친 밑줄을 한 번에 되돌린다.
        await Until(() => viewer.IsPageVisible(1));
        viewer.Tool = EditTool.Underline;
        await Drag(viewer, At(41, 85), At(88, 45, 1));
        Assert.Single(On(0));
        Assert.Single(On(1));
        model.Undo();
        Assert.Empty(On(0));
        Assert.False(model.IsEdited);

        // 고른 글자의 우클릭 메뉴.
        viewer.Tool = EditTool.Select;
        viewer.Press(At(60, 45), 2);
        await viewer.ReleaseAsync(At(60, 45));
        Assert.Equal(["형광펜 칠하기", "밑줄 칠하기", "문서에서 “Hello” 찾기", "복사"], TextMenu(view).Select(Label));
        Choose(TextMenu(view), "밑줄 칠하기");
        await Until(() => On(0).Count == 1);
        Assert.False(viewer.HasTextSelection);
        // 글자에 붙은 표시는 끌어도 옮겨지지 않는다.
        var underline = On(0)[0];
        await Drag(viewer, At(60, 45), At(120, 120));
        Assert.Same(underline, Assert.Single(On(0)));
        // 색을 바꾸지 않고 확인하면 편집으로 남지 않는다.
        await Answer<AnnotationWindow>(() => viewer.Press(At(60, 45), 2), dialog => Click(dialog, "ConfirmButton"));
        Assert.Same(underline, Assert.Single(On(0)));
        model.Undo();

        // 두 번째 페이지의 글자를 찾으면 그 자리가 현재 결과다. 다음은 처음으로 돌아간다.
        viewer.GoToPage(1);
        await Until(() => viewer.Press(At(60, 85, 1), 2) && viewer.HasTextSelection);
        await viewer.ReleaseAsync(At(60, 85, 1));
        Choose(TextMenu(view), "문서에서 “second” 찾기");
        var count = Named<TextBlock>(view, "FindCount");
        await Until(() => count.Text == "2/2");
        Assert.Equal("second", Named<TextBox>(view, "FindBox").Text);
        AppCommands.FindNext.Execute(null, window);
        await Until(() => count.Text == "1/2");
        // 긴 글은 줄여 보여 주고, 두 페이지에 걸치면 찾기는 없다.
        viewer.GoToPage(0);
        await Until(() => viewer.Press(At(41, 45), 1));
        viewer.MoveTo(At(290, 85));
        await viewer.ReleaseAsync(At(290, 85));
        Assert.Contains("문서에서 “Hello World second l…” 찾기", TextMenu(view).Select(Label));
        ApplicationCommands.SelectAll.Execute(null, viewer);
        Assert.Equal(["형광펜 칠하기", "밑줄 칠하기", "복사"], TextMenu(view).Select(Label));
        Assert.False(model.IsEdited);
    }

    private static async Task CheckScannedTextAsync(WindowManager manager)
    {
        var model = new DocumentViewModel();
        model.Load(RecognitionTests.MakeScan(0), @"C:\스캔 글자.pdf");
        var (view, window) = Show(manager, model);
        var viewer = view.PdfView;
        await Until(() => model.Pages[0].Content.Source.FindFacts(0) is not null && viewer.ActualWidth > 0);
        viewer.ZoomTo(1);
        viewer.GoToPage(0);
        double left = Math.Round((viewer.ActualWidth - 500 / 0.75) / 2);
        Point At(double x, double y) => new(left + x / 0.75, 12 - viewer.VerticalOffset + y / 0.75);
        // "홍길동"은 화면의 (250~298, 150~172)에 있다.
        Point from = At(256, 161), to = At(290, 161);
        await Until(() => viewer.Press(from, 1));
        await viewer.ReleaseAsync(from);

        // 처음 끌면 읽을지 묻는다. 거절하면 다시 묻지 않고, 형광펜은 직선으로 칠한다.
        Task Pull()
        {
            viewer.Press(from, 1);
            viewer.MoveTo(to);
            return viewer.ReleaseAsync(to);
        }
        await Answer<MessageWindow>(() => view.Dispatcher.InvokeAsync(Pull), dialog =>
        {
            Assert.Equal("스캔한 페이지가 1쪽 있습니다", HeadingOf(dialog));
            ClickButton(dialog, "취소");
        });
        await Pull();
        Assert.False(viewer.HasTextSelection);
        viewer.Tool = EditTool.Highlight;
        await Pull();
        Assert.IsType<InkAnnotation>(Assert.Single(model.Pages[0].Content.Annotations ?? []));
        model.Undo();
        viewer.Tool = EditTool.Select;

        // 메뉴에서 읽고 나면 낱말째 고르고, 복사하고, 글자를 따라 칠한다.
        await Answer<MessageWindow>(() => view.Dispatcher.InvokeAsync(() => AppCommands.ReadScans.Execute(null, window)), dialog => ClickButton(dialog, "글자 읽기"));
        await Until(() => model.Pages[0].Content.Source.FindRecognized(0, default) is not null && !Application.Current.Windows.OfType<ProgressWindow>().Any());
        Assert.False(model.IsEdited);
        await Pull();
        Assert.Equal("홍길동", await viewer.ReadSelectedTextAsync());
        viewer.Press(from, 1);
        viewer.MoveTo(from + new Vector(1, 0));
        await viewer.ReleaseAsync(from);
        Assert.False(viewer.HasTextSelection);
        viewer.Tool = EditTool.Highlight;
        await Pull();
        var mark = Assert.IsType<MarkupAnnotation>(Assert.Single(model.Pages[0].Content.Annotations ?? []));
        Assert.InRange(mark.Bounds.Left, 245, 255);
        Assert.InRange(mark.Bounds.Right, 293, 303);
        model.Undo();
        await Answer<MessageWindow>(() => view.Dispatcher.InvokeAsync(() => AppCommands.ReadScans.Execute(null, window)), dialog =>
        {
            Assert.Equal("글자를 더 읽을 스캔 페이지가 없습니다", HeadingOf(dialog));
            ClickButton(dialog, "닫기");
        });

        // 형광펜으로 처음 끌어도 읽은 뒤 바로 글자를 따라 칠한다.
        model.Load(RecognitionTests.MakeScan(0), @"C:\다른 스캔.pdf");
        await Until(() => model.Pages[0].Content.Source.FindFacts(0) is not null);
        viewer.ZoomTo(1);
        viewer.GoToPage(0);
        await Until(() => viewer.Press(from, 1));
        await viewer.ReleaseAsync(from);
        viewer.Tool = EditTool.Highlight;
        await Answer<MessageWindow>(() => view.Dispatcher.InvokeAsync(Pull), dialog => ClickButton(dialog, "글자 읽기"));
        await Until(() => model.Pages[0].Content.Annotations is { Count: 1 });
        Assert.IsType<MarkupAnnotation>(model.Pages[0].Content.Annotations?[0]);
    }

    private static async Task CheckOffersAsync(WindowManager manager, string folder)
    {
        // 큰 스캔을 열면 A4로 맞출지 묻는다.
        string path = Path.Combine(folder, "큰 스캔.pdf");
        var image = System.Windows.Media.Imaging.BitmapSource.Create(1240, 1754, 96, 96, System.Windows.Media.PixelFormats.Gray8, null, new byte[1240 * 1754], 1240);
        using (var document = PdfDocument.FromImage(StraightenTests.Encode(image), 1240)) await File.WriteAllBytesAsync(path, document.ToBytes());
        var window = manager.CreateWindow();
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20_000;
        window.ShowActivated = false;
        window.Show();
        await Answer<MessageWindow>(() => window.Dispatcher.InvokeAsync(() => manager.OpenAsync(path, window)), dialog =>
        {
            Assert.Equal("1페이지가 일반 용지보다 훨씬 큽니다", HeadingOf(dialog));
            Assert.Contains("437 × 619 mm", Assert.IsType<TextBlock>(dialog.FindName("Message")).Text, StringComparison.Ordinal);
            ClickButton(dialog, "A4로 맞추기");
        });
        var model = window.SelectedTab;
        Assert.NotNull(model);
        await Until(() => model.CanUndo);
        Assert.Equal(595.3, model.Pages[0].Content.Size.Width, 0.1);
        model.Undo();
        Assert.Equal(1240, model.Pages[0].Content.Size.Width, 0.1);

        // 기본 앱 안내에서 다시 보지 않기를 고르면 설정에 남는다.
        bool? isAccepted = null;
        await Answer<MessageWindow>(() => window.Dispatcher.InvokeAsync(() => isAccepted = DefaultPdfApp.Ask(window, manager.Settings)), dialog =>
        {
            Assert.IsType<CheckBox>(Assert.IsType<ContentPresenter>(dialog.FindName("Extra")).Content).IsChecked = true;
            ClickButton(dialog, "나중에");
        });
        Assert.False(isAccepted);
        Assert.False(manager.Settings.OffersDefaultApp);
    }
}
