using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using PDFEditor.Documents;
using PDFEditor.Pdfium;

namespace PDFEditor.Tests;

/// <summary>양식 칸을 눌러 입력하기.</summary>
public sealed partial class WindowTests
{
    /// <summary>접근성 이름으로 단추를 찾아 누른다.</summary>
    private static void Press(DependencyObject root, string name)
    {
        var waiting = new Stack<DependencyObject>([root]);
        while (waiting.TryPop(out var element))
        {
            if (element is ButtonBase button && AutomationProperties.GetName(button) == name)
            {
                button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
                return;
            }
            foreach (var child in LogicalTreeHelper.GetChildren(element).OfType<DependencyObject>()) waiting.Push(child);
        }
        Assert.Fail(name);
    }

    private static async Task CheckFormAsync(WindowManager manager)
    {
        var model = new DocumentViewModel();
        model.Load(PdfDocument.Open(FormTests.MakePdf()), @"C:\양식.pdf");
        var (view, _) = Show(manager, model);
        var viewer = view.PdfView;
        await Until(() => model.Document?.FindForm() is not null && model.Document.FindFacts(0) is not null && viewer.ActualWidth > 0);
        viewer.ZoomTo(1);
        viewer.GoToPage(0);
        double left = Math.Round((viewer.ActualWidth - 300 / 0.75) / 2);
        // 양식 좌표(왼쪽 아래 원점)를 화면 좌표로 바꾼다.
        Point At(double x, double y) => new(left + x / 0.75, 12 - viewer.VerticalOffset + (300 - y) / 0.75);
        FieldValue? Value(string name) => model.Pages[0].Content.Fields?.GetValueOrDefault(name);
        async Task<T> Open<T>(double x, double y) where T : Control
        {
            // 테스트 중에 다른 창이 앞으로 나오면 초점을 잃어 바로 닫힐 수 있으므로 열릴 때까지 다시 누른다.
            await Until(() => viewer.EditingControl is T || (viewer.Press(At(x, y), 1) && false));
            return Assert.IsAssignableFrom<T>(viewer.EditingControl);
        }

        // 글자: 입력 상자가 칸 위에 정확히 놓이고, 적는 동안은 저장하지 않은 문서로 보인다.
        var box = await Open<TextBox>(100, 270);
        Assert.Equal("Kim", box.Text);
        Assert.Equal("Full name", AutomationProperties.GetName(box));
        var place = box.TransformToAncestor(viewer).TransformBounds(new Rect(box.RenderSize));
        Assert.Equal(At(20, 280).X, place.X, 1.0);
        Assert.Equal(At(20, 280).Y, place.Y, 1.0);
        Assert.Equal(260 / 0.75, place.Width, 1.5);
        Assert.False(model.IsEdited);
        box.Text = "박지훈";
        Assert.True(model.IsEdited);
        Assert.Null(Value("name"));
        viewer.ZoomTo(1.5);
        viewer.UpdateLayout();
        Assert.Equal(260 * 2, box.ActualWidth, 2.0);
        viewer.ZoomTo(1);
        PressKey(box, Key.Enter);
        Assert.Equal("박지훈", Value("name")?.Text);
        Assert.Null(viewer.EditingControl);

        // Esc는 버리고, 여러 줄 칸의 Enter는 줄을 바꾸므로 칸을 닫지 않는다.
        box = await Open<TextBox>(100, 270);
        box.Text = "버릴 글";
        PressKey(box, Key.Escape);
        Assert.Equal("박지훈", Value("name")?.Text);
        box = await Open<TextBox>(100, 210);
        Assert.True(box.AcceptsReturn);
        box.Text = "메모";
        PressKey(box, Key.Tab);
        // Tab을 누르면 메모를 넣고 다음 칸인 체크 상자로 간다.
        Assert.Equal("메모", Value("memo")?.Text);
        var toggle = Assert.IsType<ToggleButton>(viewer.EditingControl);
        toggle.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Equal((0, 2), Value("agree")?.Checked);
        Assert.Same(toggle, viewer.EditingControl);

        // 체크 상자와 라디오 단추는 누르면 바로 바뀐다.
        viewer.Press(At(30, 160), 1);
        await Until(() => Value("agree") is null);
        viewer.Press(At(110, 160), 1);
        await Until(() => Value("sex")?.Checked == (0, 4));
        viewer.Press(At(70, 160), 1);
        await Until(() => Value("sex")?.Checked == (0, 3));

        // 콤보 상자와 목록.
        var combo = await Open<ComboBox>(60, 110);
        Assert.Equal(0, combo.SelectedIndex);
        // 활성화하지 않은 창에서는 펼친 목록이 바로 닫히므로 다시 펼친다.
        combo.IsDropDownOpen = true;
        combo.SelectedIndex = 1;
        combo.IsDropDownOpen = false;
        await Until(() => Value("city")?.Text == "Busan");
        Assert.Null(viewer.EditingControl);
        var list = await Open<ListBox>(200, 100);
        foreach (int index in new[] { 0, 2 }) Assert.IsType<ListBoxItem>(list.Items[index]).IsSelected = true;
        viewer.CommitField();
        Assert.Equal([0, 2], Value("hobby")?.Selected);

        // 읽기 전용 칸은 열리지 않는다. 적던 내용은 다른 편집을 하면 먼저 들어간다.
        viewer.Press(At(60, 50), 1);
        await Task.Delay(50);
        Assert.Null(viewer.EditingControl);
        box = await Open<TextBox>(100, 270);
        box.Text = "마지막";
        Press(view, "오른쪽 회전");
        await Until(() => model.Pages[0].Content.Geometry.Turns == 1);
        Assert.Equal("마지막", Value("name")?.Text);
        Assert.Null(viewer.EditingControl);
        while (model.CanUndo) model.Undo();
        Assert.False(model.IsEdited);
    }
}
