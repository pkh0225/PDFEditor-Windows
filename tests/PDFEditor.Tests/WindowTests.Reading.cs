using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PDFEditor.Services;

namespace PDFEditor.Tests;

/// <summary>찾기, 글자 선택, 목차 화면.</summary>
public sealed partial class WindowTests
{
    private static (DocumentView View, Window Window) Show(WindowManager manager, DocumentViewModel model)
    {
        var view = new DocumentView(model, manager);
        var window = manager.CreateWindow(model, view);
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20_000;
        window.ShowActivated = false;
        window.Show();
        return (view, window);
    }

    private static void PressKey(UIElement target, Key key)
    {
        var source = PresentationSource.FromVisual(target);
        Assert.NotNull(source);
        foreach (var routed in new[] { Keyboard.PreviewKeyDownEvent, Keyboard.KeyDownEvent })
        {
            var args = new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, key) { RoutedEvent = routed };
            target.RaiseEvent(args);
            if (args.Handled) return;
        }
    }

    /// <summary>글자 정보가 없는 페이지에서도 찾아 자리를 표시한다. 읽는 중에 Enter를 눌러도 끝나면 첫 자리를 보여 준다.</summary>
    private static async Task CheckScannedFindAsync(WindowManager manager)
    {
        var model = new DocumentViewModel();
        model.Load(RecognitionTests.MakeScan(0), @"C:\스캔.pdf");
        var (view, window) = Show(manager, model);
        await Until(() => view.PdfView.ActualWidth > 0);
        AppCommands.Find.Execute(null, window);
        var box = Named<TextBox>(view, "FindBox");
        var count = Named<TextBlock>(view, "FindCount");
        box.Text = "홍길동";
        await Until(() => count.Text.StartsWith("스캔한 글자 읽는 중", StringComparison.Ordinal));
        PressKey(box, Key.Enter);
        await Until(() => count.Text == "1/1");
        Assert.False(model.IsEdited);
        // 읽는 도중에 바꾼 낱말로 다시 찾는다.
        box.Text = "없는 이름";
        await Until(() => count.Text == "결과 없음");
    }

    private static async Task CheckReadingAsync(WindowManager manager)
    {
        // 300×200인 두 페이지와, 상위-하위로 된 목차 두 개.
        var model = new DocumentViewModel();
        model.Load(PdfDocument.Open(TextTests.Build(
            "<</Type/Catalog/Pages 2 0 R/Outlines 7 0 R>>",
            "<</Type/Pages/Kids[3 0 R 4 0 R]/Count 2/Resources<</Font<</F1 6 0 R>>>>/MediaBox[0 0 300 200]>>",
            "<</Type/Page/Parent 2 0 R/Contents 5 0 R>>",
            "<</Type/Page/Parent 2 0 R/Contents 5 0 R>>",
            TextTests.Stream("BT /F1 20 Tf 40 150 Td (Hello World) Tj 0 -40 Td (second line) Tj ET"),
            "<</Type/Font/Subtype/Type1/BaseFont/Helvetica>>",
            "<</First 8 0 R/Last 8 0 R/Count 1>>",
            "<</Title(Top)/Parent 7 0 R/First 9 0 R/Last 9 0 R/Count -1/Dest[3 0 R/Fit]>>",
            "<</Title(Inner)/Parent 8 0 R/Dest[4 0 R/XYZ 0 60 null]>>")), @"C:\읽기.pdf");
        var (view, window) = Show(manager, model);
        var viewer = view.PdfView;
        await Until(() => model.Pages[0].Content.Source.FindFacts(0) is not null && viewer.ActualWidth > 0);

        // 찾기: 입력하고 Enter를 누르면 첫 자리부터 차례로 돌아간다.
        var bar = Named<FrameworkElement>(view, "FindBar");
        var box = Named<TextBox>(view, "FindBox");
        var count = Named<TextBlock>(view, "FindCount");
        Assert.Equal(Visibility.Collapsed, bar.Visibility);
        AppCommands.Find.Execute(null, window);
        Assert.Equal(Visibility.Visible, bar.Visibility);
        // 찾기 막대는 본문 너비를 채우고, 남는 자리는 입력 칸이 차지한다.
        window.UpdateLayout();
        double barWidth = Named<ColumnDefinition>(view, "PageColumn").ActualWidth - bar.Margin.Left - bar.Margin.Right;
        Assert.Equal(barWidth, bar.ActualWidth, 1.0);
        Assert.True(box.ActualWidth > barWidth / 2, $"입력 칸 {box.ActualWidth}, 막대 {barWidth}");
        box.Text = "HELLOworld";
        await Until(() => count.Text == "1/2");
        PressKey(box, Key.Enter);
        await Until(() => count.Text == "1/2" && viewer.IsPageVisible(0));
        AppCommands.FindNext.Execute(null, window);
        await Until(() => count.Text == "2/2" && viewer.IsPageVisible(1));
        AppCommands.FindPrevious.Execute(null, window);
        await Until(() => count.Text == "1/2");
        box.Text = "없는 글";
        await Until(() => count.Text == "결과 없음");
        PressKey(box, Key.Escape);
        Assert.Equal(Visibility.Collapsed, bar.Visibility);

        // 글자 선택: 끌어서 고르고, 더블클릭으로 단어를 고른다. 두 페이지에 걸쳐서도 고를 수 있다.
        viewer.ZoomTo(1);
        viewer.GoToPage(0);
        double left = Math.Round((viewer.ActualWidth - 300 / 0.75) / 2);
        Point At(double x, double y, int page = 0) => new(left + x / 0.75, 12 - viewer.VerticalOffset + page * (Math.Round(200 / 0.75) + 12) + y / 0.75);
        await Until(() => viewer.Press(At(60, 45), 2) && viewer.HasTextSelection);
        await viewer.ReleaseAsync(At(60, 45));
        Assert.Equal("Hello", await viewer.ReadSelectedTextAsync());
        await Drag(viewer, At(41, 45), At(290, 85));
        Assert.Equal("Hello World\r\nsecond line", await viewer.ReadSelectedTextAsync());
        await Until(() => viewer.IsPageVisible(1));
        await Drag(viewer, At(41, 85), At(88, 45, 1));
        Assert.Equal("second line\r\nHello", (await viewer.ReadSelectedTextAsync()).Trim());
        Assert.True(ApplicationCommands.Copy.CanExecute(null, viewer));
        viewer.Press(At(20, 190), 1);
        await viewer.ReleaseAsync(At(20, 190));
        Assert.False(viewer.HasTextSelection);
        ApplicationCommands.SelectAll.Execute(null, viewer);
        Assert.Equal(2, (await viewer.ReadSelectedTextAsync()).Split("World").Length - 1);
        PressKey(viewer, Key.Escape);
        Assert.False(viewer.HasTextSelection);

        // 목차: 접힌 항목을 펼치고, 고르면 그 페이지로 간다.
        Named<RadioButton>(view, "OutlineTab").IsChecked = true;
        Assert.Equal(Visibility.Collapsed, Named<FrameworkElement>(view, "PagesPanel").Visibility);
        var panel = Named<OutlinePanel>(view, "Outline");
        var rows = Assert.IsType<ListBox>(panel.FindName("Rows"));
        string[] Labels() => [.. rows.Items.OfType<OutlineRow>().Select(row => $"{row.Item.Depth}{row.Label}:{row.Target}")];
        Assert.Equal(["0Top:1"], Labels());
        rows.SelectedIndex = 0;
        rows.UpdateLayout();
        PressKey(rows, Key.Right);
        Assert.Equal(["0Top:1", "1Inner:2"], Labels());
        window.Height = 420;
        window.UpdateLayout();
        rows.SelectedIndex = 1;
        await Until(() => viewer.CurrentPageIndex == 1);

        // 현재 페이지 추가, 이름 변경, 들여쓰기, 삭제.
        await Answer<NameWindow>(() => view.Dispatcher.InvokeAsync(() => Click(panel, "AddButton")), dialog =>
        {
            var input = Assert.IsType<TextBox>(dialog.FindName("Input"));
            Assert.Equal("2페이지", input.Text);
            input.Text = " ";
            Assert.False(Assert.IsType<Button>(dialog.FindName("ConfirmButton")).IsEnabled);
            input.Text = " 새 항목 ";
            Click(dialog, "ConfirmButton");
        });
        Assert.Equal(["0Top:1", "1Inner:2", "1새 항목:2"], Labels());
        Assert.Equal(2, rows.SelectedIndex);
        await Answer<NameWindow>(() => view.Dispatcher.InvokeAsync(() => PressKey(rows, Key.F2)), dialog =>
        {
            Assert.IsType<TextBox>(dialog.FindName("Input")).Text = "바꾼 이름";
            Click(dialog, "ConfirmButton");
        });
        var fill = typeof(OutlinePanel).GetMethod("FillMenu", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        Assert.NotNull(fill);
        MenuItem Item(string text)
        {
            var menu = new ContextMenu();
            fill.Invoke(panel, [menu, rows.SelectedItem]);
            return menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, text));
        }
        Assert.False(Item("아래로 이동").IsEnabled);
        Item("들여쓰기").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(["0Top:1", "1Inner:2", "2바꾼 이름:2"], Labels());
        Item("내어쓰기").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Item("위로 이동").RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
        Assert.Equal(["0Top:1", "1바꾼 이름:2", "1Inner:2"], Labels());
        // 페이지를 지우면 번호가 따라 바뀐다.
        model.Delete([model.Pages[0]]);
        Assert.Equal(["0Top:대상 없음", "1바꾼 이름:1", "1Inner:1"], Labels());
        model.Undo();
        rows.SelectedIndex = 0;
        PressKey(rows, Key.Delete);
        Assert.Empty(model.Outline);
        Assert.Equal(Visibility.Visible, Assert.IsType<TextBlock>(panel.FindName("EmptyText")).Visibility);
        while (model.CanUndo) model.Undo();
        Assert.False(model.IsEdited);
        Assert.Equal(["0Top:1", "1Inner:2"], Labels());
    }
}
