using System.Reflection;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PDFEditor.Services;

namespace PDFEditor.Tests;

/// <summary>배율 바와 좁은 창의 배치.</summary>
public sealed partial class WindowTests
{
    private static async Task CheckLayoutAsync(WindowManager manager)
    {
        var model = new DocumentViewModel();
        model.Load(MakeDocument(300, 310), @"C:\배치.pdf");
        var (view, window) = Show(manager, model);
        await Until(() => view.PdfView.ActualWidth > 0 && view.PdfView.Fit == PageFit.Width);
        CheckZoomBar(view);
        await CheckMenuMarksAsync(manager, view, window);
        CheckBars(view, window);
        CheckTabStrip(view, Assert.IsType<MainWindow>(window));
        CheckToggleHover(view);
        CheckSidebarChoice(manager);
        CheckSidebarToggle(view, window);
        CheckHighContrast(view, window);
        await CheckNarrowWindowAsync(view, window);
        await CheckTwoPageAsync(manager);
    }

    /// <summary>주석 도구 막대는 단추로 여닫고, 접으면 켜 둔 도구도 꺼진다. 아래쪽 두 바는 높이가 같다.</summary>
    private static void CheckBars(DocumentView view, Window window)
    {
        var tools = Named<Panel>(view, "Tools");
        var button = Named<ToggleButton>(view, "ToolsButton");
        Assert.False(tools.IsVisible);
        button.IsChecked = true;
        Assert.True(tools.IsVisible);
        view.PdfView.Tool = EditTool.Highlight;
        button.IsChecked = false;
        Assert.False(tools.IsVisible);
        Assert.Equal(EditTool.Select, view.PdfView.Tool);

        window.UpdateLayout();
        foreach (string name in new[] { "PageNumberBar", "ZoomBar" })
        {
            var bar = Named<StackPanel>(view, name);
            Assert.Equal(30, bar.ActualHeight + bar.Margin.Top + bar.Margin.Bottom, 0.5);
        }
    }

    /// <summary>켜진 단추에 마우스를 올려도 배경이 투명해지지 않는다. 투명해지면 흰 아이콘이 사라져 깜빡이는 것처럼 보인다.</summary>
    private static void CheckToggleHover(DocumentView view)
    {
        var button = Named<ToggleButton>(view, "ToolsButton");
        // 마우스를 실제로 움직이지 않도록 읽기 전용 속성을 직접 바꾼다.
        var key = Assert.IsType<DependencyPropertyKey>(typeof(UIElement)
            .GetField("IsMouseOverPropertyKey", BindingFlags.Static | BindingFlags.NonPublic)?.GetValue(null));
        var root = Assert.IsType<Border>(button.Template.FindName("Root", button));
        button.IsChecked = true;
        button.SetValue(key, true);
        Assert.True(Assert.IsType<SolidColorBrush>(root.Background).Opacity * ((SolidColorBrush)root.Background).Color.A > 200);
        button.ClearValue(key);
        button.IsChecked = false;
    }

    /// <summary>두 쪽 보기에서 오른쪽 쪽을 누르면 그 쪽이 현재 페이지가 되고, 주석도 그 쪽에 들어간다.</summary>
    private static async Task CheckTwoPageAsync(WindowManager manager)
    {
        var model = new DocumentViewModel();
        model.Load(MakeDocument(400, 400, 400), @"C:\두 쪽.pdf");
        var (view, _) = Show(manager, model);
        var viewer = view.PdfView;
        await Until(() => viewer.ActualWidth > 0);
        Named<ToggleButton>(view, "TwoPageButton").IsChecked = true;
        Assert.True(viewer.IsTwoPage);
        await Until(() => model.Pages[1].Content.Source.FindFacts(1) is not null);
        double width = (viewer.ActualWidth - 28 * 2 - 12) / 2;
        Point At(double x, double y) => new(28 + width + 12 + x / 400 * width, 12 + y / 400 * width);
        viewer.Tool = EditTool.Rectangle;
        await Drag(viewer, At(100, 50), At(300, 150));
        await Until(() => model.Pages[1].Content.Annotations is { Count: 1 });
        Assert.Null(model.Pages[0].Content.Annotations);
        var shape = Assert.IsType<ShapeAnnotation>(model.Pages[1].Content.Annotations?[0]);
        Assert.Equal(100, shape.Bounds.Left, 2.0);
        Assert.Equal(300, shape.Bounds.Right, 2.0);
        Assert.Same(model.Pages[1], model.CurrentPage);
        while (model.CanUndo) model.Undo();
        viewer.Tool = EditTool.Select;
        CheckFitButton(view);
        CheckArrowKeys(view);
        CheckFocusReturn(view);
    }

    /// <summary>단추나 페이지 목록을 눌러 초점이 옮겨 가도 본문을 다시 누르지 않고 페이지를 넘길 수 있다. 글을 쓰는 칸은 그대로 둔다.</summary>
    private static void CheckPageKeys(DocumentView view, Button button)
    {
        var viewer = view.PdfView;
        var row = Assert.IsType<ListBoxItem>(Named<ListBox>(view, "Thumbnails").ItemContainerGenerator.ContainerFromIndex(0));
        var window = Window.GetWindow(view);
        Assert.NotNull(window);
        foreach (var focused in new UIElement[] { button, Named<ToggleButton>(view, "TwoPageButton"), Named<Slider>(view, "ZoomSlider"), row, window })
        {
            PressKey(focused, Key.PageDown);
            Assert.Equal(2, viewer.CurrentPageIndex);
            Assert.Equal(PageFit.Page, viewer.Fit);
            PressKey(focused, Key.PageUp);
            Assert.Equal(0, viewer.CurrentPageIndex);
        }
        PressKey(Named<TextBox>(view, "ZoomBox"), Key.PageDown);
        Assert.Equal(0, viewer.CurrentPageIndex);
    }

    /// <summary>방향키는 본문만 움직인다. 옆의 확대 슬라이더나 패널 너비 조절 막대로 초점이 옮겨 가면 안 된다.</summary>
    private static void CheckArrowKeys(DocumentView view)
    {
        var viewer = view.PdfView;
        double sidebar = Named<ColumnDefinition>(view, "SidebarColumn").ActualWidth;
        viewer.ZoomTo(4);
        viewer.GoToPage(0);
        view.UpdateLayout();
        // 가로로 스크롤할 수 있으면 네 방향 모두 스크롤한다.
        var (x, y) = (viewer.HorizontalOffset, viewer.VerticalOffset);
        PressKey(viewer, Key.Down);
        Assert.True(viewer.VerticalOffset > y);
        PressKey(viewer, Key.Up);
        Assert.Equal(y, viewer.VerticalOffset, 0.5);
        PressKey(viewer, Key.Right);
        Assert.True(viewer.HorizontalOffset > x);
        PressKey(viewer, Key.Left);
        Assert.Equal(x, viewer.HorizontalOffset, 0.5);
        Assert.Equal(400, viewer.ZoomPercent);

        // 가로로 스크롤할 것이 없으면 좌우로 페이지를 넘긴다. 두 쪽 보기에서는 한 줄씩이다.
        viewer.FitToWidth();
        viewer.GoToPage(0);
        view.UpdateLayout();
        PressKey(viewer, Key.Right);
        Assert.Equal(2, viewer.CurrentPageIndex);
        PressKey(viewer, Key.Right);
        Assert.Equal(2, viewer.CurrentPageIndex);
        PressKey(viewer, Key.Left);
        Assert.Equal(0, viewer.CurrentPageIndex);
        Named<ToggleButton>(view, "TwoPageButton").IsChecked = false;
        view.UpdateLayout();
        PressKey(viewer, Key.Right);
        Assert.Equal(1, viewer.CurrentPageIndex);
        PressKey(viewer, Key.Left);
        Assert.Equal(0, viewer.CurrentPageIndex);
        Assert.Equal(sidebar, Named<ColumnDefinition>(view, "SidebarColumn").ActualWidth, 0.5);
    }

    /// <summary>단추, 슬라이더, 조절 막대를 마우스로 쓰고 나면 초점이 본문으로 돌아온다. 입력 칸과 목록은 그대로 둔다.</summary>
    private static void CheckFocusReturn(DocumentView view)
    {
        var window = Window.GetWindow(view);
        Assert.NotNull(window);
        var row = Assert.IsType<ListBoxItem>(Named<ListBox>(view, "Thumbnails").ItemContainerGenerator.ContainerFromIndex(0));
        void Release(UIElement element, bool returns)
        {
            FocusManager.SetFocusedElement(window, element);
            element.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.MouseUpEvent });
            Assert.Same(returns ? view.PdfView : element, FocusManager.GetFocusedElement(window));
        }
        Release(Named<Button>(view, "FitButton"), true);
        Release(Named<ToggleButton>(view, "TwoPageButton"), true);
        Release(Named<Slider>(view, "ZoomSlider"), true);
        Release(Named<GridSplitter>(view, "SidebarSplitter"), true);
        Release(Named<TextBox>(view, "ZoomBox"), false);
        Release(row, false);
    }

    /// <summary>맞춤 단추는 다음에 적용할 맞춤을 이름으로 알리고, 페이지 맞춤에서만 글쇠로 한 줄씩 넘긴다.</summary>
    private static void CheckFitButton(DocumentView view)
    {
        var viewer = view.PdfView;
        var button = Named<Button>(view, "FitButton");
        viewer.GoToPage(0);
        Assert.Equal("페이지 맞춤", AutomationProperties.GetName(button));
        AppCommands.ToggleFit.Execute(null, button);
        Assert.Equal(PageFit.Page, viewer.Fit);
        Assert.Equal("너비 맞춤", AutomationProperties.GetName(button));
        // 두 쪽 보기이므로 1-2쪽 다음은 3쪽이다.
        PressKey(viewer, Key.PageDown);
        Assert.Equal(2, viewer.CurrentPageIndex);
        PressKey(viewer, Key.PageDown);
        Assert.Equal(2, viewer.CurrentPageIndex);
        PressKey(viewer, Key.PageUp);
        Assert.Equal(0, viewer.CurrentPageIndex);
        // 낮은 아래쪽 바에서도 아이콘의 위아래가 잘리지 않는다.
        foreach (var owner in new ContentControl[] { button, Named<ToggleButton>(view, "TwoPageButton") })
        {
            var icon = Assert.IsType<System.Windows.Shapes.Path>(owner.Content);
            Assert.Null(LayoutInformation.GetLayoutClip(icon));
        }
        CheckPageKeys(view, button);
        AppCommands.ToggleFit.Execute(null, button);
        Assert.Equal(PageFit.Width, viewer.Fit);
        Assert.Equal("페이지 맞춤", AutomationProperties.GetName(button));
        // 페이지 맞춤이 아니면 한 화면씩 움직인다.
        viewer.ZoomTo(4);
        viewer.GoToPage(0);
        double before = viewer.VerticalOffset;
        PressKey(button, Key.PageDown);
        Assert.Equal(before + viewer.ViewportHeight * 0.9, viewer.VerticalOffset, 1.0);
        viewer.FitToWidth();
        viewer.GoToPage(0);
    }

    /// <summary>왼쪽 패널을 닫으면 본문이 넓어지고 페이지 번호는 아래쪽 바로 옮겨진다. 다시 열면 원래 너비로 돌아온다.</summary>
    private static void CheckSidebarToggle(DocumentView view, Window window)
    {
        var editor = Named<Grid>(view, "Editor");
        var sidebar = Named<ColumnDefinition>(view, "SidebarColumn");
        var page = Named<ColumnDefinition>(view, "PageColumn");
        var number = Named<StackPanel>(view, "PageNumberBar");
        var button = Named<Button>(view, "SidebarButton");
        window.UpdateLayout();
        double width = sidebar.ActualWidth;
        double pageWidth = page.ActualWidth;
        Click(view, "SidebarButton");
        window.UpdateLayout();
        Assert.Equal(editor.ActualWidth, page.ActualWidth, 0.5);
        Assert.Same(Named<DockPanel>(view, "BottomBar"), number.Parent);
        Assert.True(number.IsVisible);
        Assert.Equal("왼쪽 패널 열기", AutomationProperties.GetName(button));
        Click(view, "SidebarButton");
        window.UpdateLayout();
        Assert.Equal(width, sidebar.ActualWidth, 0.5);
        Assert.Equal(pageWidth, page.ActualWidth, 0.5);
        Assert.Same(Named<DockPanel>(view, "Sidebar"), number.Parent);
        Assert.True(Named<ListBox>(view, "Thumbnails").ActualHeight > 100);
        Assert.True(editor.ActualWidth <= view.ActualWidth + 0.5);
        Assert.Equal("왼쪽 패널 닫기", AutomationProperties.GetName(button));
    }

    /// <summary>탭 줄은 탭이 둘 이상일 때만 보인다.</summary>
    private static void CheckTabStrip(DocumentView view, MainWindow window)
    {
        var strip = Assert.IsType<Border>(window.FindName("TabStrip"));
        Assert.Equal(Visibility.Collapsed, strip.Visibility);
        var first = window.SelectedTab;
        AppCommands.NewTab.Execute(null, window);
        Assert.Equal(2, window.Tabs.Count);
        Assert.Equal(Visibility.Visible, strip.Visibility);
        window.SelectedTab = first;
        CheckLayers(view, window);
        window.SelectedTab = window.Tabs[1];
        AppCommands.CloseTab.Execute(null, window);
        Assert.Same(first, Assert.Single(window.Tabs));
        Assert.Same(first, window.SelectedTab);
        Assert.Equal(Visibility.Collapsed, strip.Visibility);
    }

    /// <summary>메뉴, 탭 줄, 문서의 배경이 서로 다르고, 선택한 탭은 경계선 없이 문서와 이어진다.</summary>
    private static void CheckLayers(DocumentView view, Window window)
    {
        // 테스트 앱에는 테마 색이 없으므로 창에 직접 넣는다.
        window.Resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/PresentationFramework.Fluent;component/Themes/Fluent.Light.xaml", UriKind.Relative),
        });
        window.UpdateLayout();
        static Color ColorOf(Brush brush) => Assert.IsAssignableFrom<SolidColorBrush>(brush).Color;
        var strip = Assert.IsType<Border>(window.FindName("TabStrip"));
        var area = Assert.IsType<Border>(window.FindName("MenuArea"));
        var list = Assert.IsType<ListBox>(window.FindName("TabList"));
        var item = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromItem(list.SelectedItem));
        var tab = Assert.IsType<Border>(item.Template.FindName("Row", item));
        var document = ColorOf(Assert.IsType<Grid>(view.Content).Background);

        Assert.Equal(document, ColorOf(tab.Background));
        Assert.Equal(3, new[] { document, ColorOf(strip.Background), ColorOf(area.Background) }.Distinct().Count());
        // 선택하지 않은 탭은 테두리로 탭 줄과 구분되고, 배경과 글자색이 선택한 탭과 다르다.
        var otherItem = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(1));
        var other = Assert.IsType<Border>(otherItem.Template.FindName("Row", otherItem));
        Assert.NotEqual(document, ColorOf(other.Background));
        Assert.NotEqual(ColorOf(item.Foreground), ColorOf(otherItem.Foreground));
        Assert.True(ColorOf(other.BorderBrush).A > 0);
        double bottom = tab.TranslatePoint(new Point(0, tab.ActualHeight), strip).Y;
        Assert.Equal(strip.ActualHeight, bottom, 0.5);
    }

    /// <summary>가려진 탭이 있을 때 새 탭을 열어도 왼쪽 패널의 선택 표시가 풀리지 않고, 한 화면에서는 하나만 선택된다.</summary>
    private static void CheckSidebarChoice(WindowManager manager)
    {
        // 가려진 탭의 화면은 창에서 떨어져 있다.
        using var hiddenModel = new DocumentViewModel();
        using var newModel = new DocumentViewModel();
        var hidden = new DocumentView(hiddenModel, manager);
        var opened = new DocumentView(newModel, manager);
        var pages = Named<RadioButton>(hidden, "PagesTab");
        var outline = Named<RadioButton>(hidden, "OutlineTab");
        Assert.True(pages.IsChecked);
        Assert.True(Named<RadioButton>(opened, "PagesTab").IsChecked);
        outline.IsChecked = true;
        Assert.False(pages.IsChecked);
        pages.IsChecked = true;
        Assert.False(outline.IsChecked);
    }

    /// <summary>고대비 테마의 색은 고정(Freeze)할 수 없다. 그래도 페이지를 그릴 수 있어야 한다.</summary>
    private static void CheckHighContrast(DocumentView view, Window window)
    {
        var theme = new ResourceDictionary { Source = new Uri("/PresentationFramework.Fluent;component/Themes/Fluent.HC.xaml", UriKind.Relative) };
        window.Resources.MergedDictionaries.Add(theme);
        Assert.False(view.PdfView.PageBorderBrush?.CanFreeze);
        view.PdfView.InvalidateVisual();
        window.UpdateLayout();
        window.Resources.MergedDictionaries.Remove(theme);
        window.UpdateLayout();
    }

    /// <summary>켜고 끄는 메뉴는 지금 상태를 체크 표시로 보여 주고, 누르면 한 번만 바뀐다.</summary>
    private static async Task CheckMenuMarksAsync(WindowManager manager, DocumentView view, Window window)
    {
        async Task CheckAsync(string name, bool isOn)
        {
            var item = Assert.IsType<MenuItem>(window.FindName(name));
            var menu = Assert.IsType<MenuItem>(item.Parent);
            menu.IsSubmenuOpen = true;
            await Until(() => item.IsVisible);
            window.UpdateLayout();
            Assert.Equal(isOn, item.IsChecked);
            var mark = Assert.IsType<TextBlock>(item.Template.FindName("CheckBoxIcon", item));
            // 꺼져 있으면 자리는 두고 글자만 비운다.
            Assert.Equal(isOn, mark.IsVisible && mark.Text.Length > 0);
            menu.IsSubmenuOpen = false;
        }

        async Task PressAsync(string name, Func<bool> isDone)
        {
            var item = Assert.IsType<MenuItem>(window.FindName(name));
            var menu = Assert.IsType<MenuItem>(item.Parent);
            menu.IsSubmenuOpen = true;
            await Until(() => item.IsVisible);
            PressKey(item, Key.Enter);
            await Until(isDone);
            menu.IsSubmenuOpen = false;
        }

        var settings = manager.Settings;
        Assert.True(settings.ChecksForUpdates);
        await CheckAsync("UpdateMenu", true);
        await PressAsync("UpdateMenu", () => !settings.ChecksForUpdates);
        await CheckAsync("UpdateMenu", false);
        await PressAsync("UpdateMenu", () => settings.ChecksForUpdates);
        await CheckAsync("UpdateMenu", true);

        await CheckAsync("FitMenu", true);
        view.PdfView.ZoomTo(1);
        await CheckAsync("FitMenu", false);
        await PressAsync("FitMenu", () => view.PdfView.Fit == PageFit.Width);
        await CheckAsync("FitMenu", true);
        await CheckAsync("FitPageMenu", false);
        await PressAsync("FitPageMenu", () => view.PdfView.Fit == PageFit.Page);
        await CheckAsync("FitPageMenu", true);
        await CheckAsync("FitMenu", false);
        await PressAsync("FitMenu", () => view.PdfView.Fit == PageFit.Width);
        // 이미 켜져 있을 때 눌러도 꺼지지 않는다.
        await PressAsync("FitMenu", () => view.PdfView.Fit == PageFit.Width);
        await CheckAsync("FitMenu", true);
    }

    /// <summary>슬라이더는 10%~800%를 오가고, 100% 근처에서는 정확히 100%가 된다.</summary>
    private static void CheckZoomBar(DocumentView view)
    {
        var viewer = view.PdfView;
        var slider = Named<Slider>(view, "ZoomSlider");
        var box = Named<TextBox>(view, "ZoomBox");
        // 화면이 스스로 맞춘 배율을 보여 주는 것만으로 너비 맞춤이 풀리면 안 된다.
        Assert.Equal(viewer.ZoomPosition, slider.Value, 0.001);
        Assert.Equal(PageFit.Width, viewer.Fit);

        slider.Value = 0;
        Assert.Equal(10, viewer.ZoomPercent);
        Assert.Equal(PageFit.None, viewer.Fit);
        slider.Value = 1;
        Assert.Equal(800, viewer.ZoomPercent);
        Assert.Equal("800%", box.Text);
        viewer.ZoomPosition = -1;
        Assert.Equal(10, viewer.ZoomPercent);
        viewer.ZoomPosition = 2;
        Assert.Equal(800, viewer.ZoomPercent);

        viewer.ZoomTo(1);
        double actualSize = slider.Value;
        Assert.Equal(0.525, actualSize, 0.01);
        slider.Value = actualSize + 0.005;
        Assert.Equal(100, viewer.ZoomPercent);
        Assert.Equal(actualSize, slider.Value, 0.0001);
        // 방향키 한 번으로도 100%에서 벗어날 수 있어야 한다.
        foreach (int direction in new[] { 1, -1 })
        {
            slider.Value = actualSize + direction * slider.SmallChange;
            Assert.NotEqual(100, viewer.ZoomPercent);
            viewer.ZoomTo(1);
        }
        viewer.ZoomIn();
        Assert.True(slider.Value > actualSize);

        // 슬라이더 범위보다 작은 배율은 왼쪽 끝에 두고, 배율은 바꾸지 않는다.
        viewer.ZoomTo(0.05);
        Assert.Equal(0, slider.Value);
        Assert.Equal(5, viewer.ZoomPercent);
        viewer.FitToWidth();
        Assert.Equal(PageFit.Width, viewer.Fit);
    }

    private static async Task CheckNarrowWindowAsync(DocumentView view, Window window)
    {
        var editor = Named<Grid>(view, "Editor");
        var sidebar = Named<ColumnDefinition>(view, "SidebarColumn");
        var page = Named<ColumnDefinition>(view, "PageColumn");
        var list = Named<ToggleButton>(view, "AnnotationListButton");
        var zoomBar = Named<FrameworkElement>(view, "ZoomBar");
        void CheckFits()
        {
            window.UpdateLayout();
            Assert.True(editor.ColumnDefinitions.Sum(column => column.ActualWidth) <= editor.ActualWidth + 0.5, "화면이 창 밖으로 나갔습니다.");
            Assert.True(zoomBar.DesiredSize.Width <= page.ActualWidth, $"배율 바 {zoomBar.DesiredSize.Width}, 본문 {page.ActualWidth}");
        }

        // 창 크기가 바뀌어도 왼쪽 패널은 정해 둔 너비를 지킨다.
        sidebar.Width = new GridLength(250);
        foreach (double width in new[] { 1400.0, 900, 1100 })
        {
            window.Width = width;
            await Until(() => Math.Abs(window.ActualWidth - width) < 1);
            CheckFits();
            Assert.Equal(250, sidebar.ActualWidth, 1.0);
        }

        // 가장 좁은 창에서 패널을 끝까지 넓혀도 본문이 잘리지 않는다.
        double narrowest = window.MinWidth;
        window.Width = narrowest;
        sidebar.Width = new GridLength(420);
        await Until(() => Math.Abs(window.ActualWidth - narrowest) < 1);
        CheckFits();
        // 이미 좁아진 창에서 조절 막대로 넓힐 때도 마찬가지다.
        sidebar.Width = new GridLength(180);
        CheckFits();
        sidebar.Width = new GridLength(420);
        CheckFits();
        await Task.Delay(50);
        CheckFits();
        Assert.True(editor.ActualWidth <= view.ActualWidth + 0.5, $"편집 화면 {editor.ActualWidth}, 창 {view.ActualWidth}");
        Assert.True(sidebar.ActualWidth >= 180);
        CheckSidebarToggle(view, window);
        // 페이지 편집 바는 좁으면 줄을 바꿔 단추가 모두 보인다.
        var pageBar = Named<Panel>(view, "PageBar");
        Assert.All(pageBar.Children.OfType<Panel>().SelectMany(part => part.Children.OfType<FrameworkElement>()), button =>
            Assert.True(button.TranslatePoint(new Point(button.ActualWidth, 0), pageBar).X <= pageBar.ActualWidth + 0.5, "위쪽 단추가 잘렸습니다."));

        // 되돌리기 단추는 왼쪽 끝, 저장 쪽 단추는 오른쪽 끝에 붙는다.
        var right = Named<Panel>(view, "PageBarRight");
        Assert.Equal(0, Named<Panel>(view, "PageBarLeft").TranslatePoint(default, pageBar).X, 0.5);
        Assert.Equal(pageBar.ActualWidth, right.TranslatePoint(new Point(right.ActualWidth, 0), pageBar).X, 0.5);

        // 주석 목록을 열면 창이 넓어지고, 닫으면 다시 좁힐 수 있다.
        list.IsChecked = true;
        Assert.True(window.MinWidth > narrowest);
        await Until(() => window.ActualWidth >= window.MinWidth - 1);
        CheckFits();
        Assert.True(sidebar.ActualWidth >= 180, $"왼쪽 패널 {sidebar.ActualWidth}");
        list.IsChecked = false;
        Assert.Equal(narrowest, window.MinWidth);
        window.Width = narrowest + 1;
        window.Width = narrowest;
        await Until(() => Math.Abs(window.ActualWidth - narrowest) < 1);
        CheckFits();

        // 단추는 메뉴와 같은 명령을 쓴다.
        foreach (var (name, command) in new[]
        {
            ("워터마크", AppCommands.AddWatermark), ("페이지 번호 넣기", AppCommands.AddNumbers), ("자동 분할", AppCommands.Split), ("인쇄", AppCommands.Print),
            ("본문 찾기", AppCommands.Find),
        })
        {
            var button = FindButton(view, name);
            Assert.NotNull(button);
            Assert.Same(command, button.Command);
            Assert.True(command.CanExecute(null, button));
        }
    }

    private static Button? FindButton(DependencyObject root, string name)
    {
        if (root is Button button && AutomationProperties.GetName(button) == name) return button;
        return Enumerable.Range(0, VisualTreeHelper.GetChildrenCount(root))
            .Select(index => FindButton(VisualTreeHelper.GetChild(root, index), name)).FirstOrDefault(found => found is not null);
    }
}
