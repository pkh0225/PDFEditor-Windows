using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PDFEditor.Services;

namespace PDFEditor.Tests;

/// <summary>복구 사본, 내보내기 창, 정보 창.</summary>
public sealed partial class WindowTests
{
    /// <summary>다음에 뜨는 확인 창에서 단추를 누르도록 예약한다. 확인 창은 닫힐 때까지 다음 줄로 넘어가지 않는다.</summary>
    private static DispatcherOperation Press(string button, Action<MessageWindow>? check = null) => Dispatcher.CurrentDispatcher.InvokeAsync(() =>
    {
        var dialog = Application.Current.Windows.OfType<MessageWindow>().Single();
        check?.Invoke(dialog);
        Assert.IsType<StackPanel>(dialog.FindName("Buttons")).Children.OfType<Button>().Single(item => Equals(item.Content, button))
            .RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
    }, DispatcherPriority.ApplicationIdle);

    private static MainWindow OpenHidden(WindowManager manager)
    {
        var window = manager.CreateWindow();
        window.WindowStartupLocation = WindowStartupLocation.Manual;
        window.Left = -20_000;
        window.ShowActivated = false;
        window.Show();
        return window;
    }

    private static async Task CheckRecoveryAsync(string folder)
    {
        string path = Path.Combine(folder, "복구할 문서.pdf");
        string copies = Path.Combine(folder, "Recovery");
        using (var original = MakeDocument(300, 310, 320)) await File.WriteAllBytesAsync(path, original.ToBytes());
        var store = new RecoveryStore(copies);
        var delay = TimeSpan.FromMilliseconds(100);
        var manager = new WindowManager(AppSettings.Load(Path.Combine(folder, "first.json")), copies, delay);
        var window = OpenHidden(manager);
        await manager.OpenAsync(path, window);
        var model = Assert.IsType<DocumentViewModel>(window.SelectedTab);

        // 편집하면 사본이 생기고, 되돌려 원래대로 되면 사라진다.
        await Task.Delay(300);
        Assert.Empty(store.List());
        model.Delete([model.Pages[1]]);
        await Until(() => store.List().Count == 1);
        Assert.False(model.IsBusy);
        model.Undo();
        await Until(() => store.List().Count == 0);
        model.Redo();
        await Until(() => store.List().Count == 1);
        model.Rotate([model.Pages[0]], false);
        var first = store.List().Single();
        // 파일을 바꿔치기하는 순간에는 사본이 잠깐 보이지 않을 수 있다.
        await Until(() => store.List().SingleOrDefault() is { } latest && latest.Date > first.Date);
        Assert.Equal(path, first.Source);

        // 앱이 갑자기 꺼진 것처럼 창을 그대로 둔 채 새로 시작한다.
        var next = new WindowManager(AppSettings.Load(Path.Combine(folder, "second.json")), copies, delay);
        var fresh = OpenHidden(next);
        var press = Press("나중에", dialog => Assert.Contains("복구할 문서.pdf", Assert.IsType<TextBlock>(dialog.FindName("Message")).Text, StringComparison.Ordinal));
        await next.OfferRecoveryAsync(fresh);
        await press;
        Assert.Single(store.List());
        Assert.False(fresh.SelectedTab?.HasDocument);
        press = Press("복구");
        await next.OfferRecoveryAsync(fresh);
        await press;
        var recovered = Assert.IsType<DocumentViewModel>(fresh.SelectedTab);
        Assert.Equal([200, 320], Widths(recovered));
        Assert.Equal(path, recovered.FilePath);
        Assert.True(recovered.IsEdited);
        Assert.True(recovered.CanSave);
        Assert.False(recovered.CanUndo);

        // 저장하면 사본이 사라지고, 저장하지 않고 닫아도 사라진다.
        string saved = Path.Combine(folder, "저장.pdf");
        await recovered.SaveAsync(saved);
        Assert.False(recovered.IsEdited);
        Assert.Empty(store.List());
        recovered.Rotate([recovered.Pages[0]], false);
        await Until(() => store.List().Count == 1);
        // 닫기 전에 묻는 창은 닫기 요청이 끝난 다음에 뜬다.
        fresh.Close();
        await Press("저장 안 함");
        await Until(() => !fresh.IsLoaded);
        Assert.Empty(store.List());

        // 사본 삭제를 고르면 열지 않고 지운다.
        await store.SaveAsync(Guid.NewGuid(), await File.ReadAllBytesAsync(path), null);
        press = Press("사본 삭제", dialog => Assert.Contains("제목 없음.pdf", Assert.IsType<TextBlock>(dialog.FindName("Message")).Text, StringComparison.Ordinal));
        await next.OfferRecoveryAsync(window);
        await press;
        Assert.Empty(store.List());
        manager.Forget(model);
    }

    private static async Task CheckDialogsAsync()
    {
        var split = new SplitWindow(25);
        var box = Assert.IsType<TextBox>(split.FindName("CountBox"));
        var result = Assert.IsType<TextBlock>(split.FindName("ResultText"));
        var button = Assert.IsType<Button>(split.FindName("SplitButton"));
        Assert.Equal("예상 파일 수 3개", result.Text);
        foreach (string wrong in new[] { "", "0", "-3", "abc" })
        {
            box.Text = wrong;
            Assert.False(button.IsEnabled);
        }
        box.Text = "25";
        Assert.Equal("예상 파일 수 1개", result.Text);
        Assert.Equal(25, split.Read());
        split.Close();

        var panel = new CompressionPanel(true);
        Assert.Null(panel.Strength);
        var press = Press("보내기", dialog =>
        {
            var row = Assert.IsType<StackPanel>(panel.Children[0]);
            Assert.False(Assert.IsType<ComboBox>(row.Children[1]).IsEnabled);
            Assert.IsType<CheckBox>(row.Children[0]).IsChecked = true;
            Assert.IsType<ComboBox>(row.Children[1]).SelectedIndex = 2;
        });
        Assert.Equal(0, MessageWindow.AskWith(null, "제목", "내용", panel, "닫기", "보내기"));
        await press;
        Assert.Equal(CompressionStrength.High, panel.Strength);
        Assert.Equal(CompressionStrength.Medium, new CompressionPanel(false).Strength);

        // 내보낼 페이지는 편집한 순서의 번호로 고르고, 미리 고른 페이지만 선택되어 있다.
        using var document = MakeDocument(300, 310, 320);
        PageContent[] pages = [document.Pages[2], document.Pages[0], document.Pages[1]];
        press = Dispatcher.CurrentDispatcher.InvokeAsync(() =>
        {
            var picker = Application.Current.Windows.OfType<PagePickerWindow>().Single();
            Assert.Equal("2 / 3 페이지 선택됨", Assert.IsType<TextBlock>(picker.FindName("CountText")).Text);
            Assert.IsType<Button>(picker.FindName("AddButton")).RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
        }, DispatcherPriority.ApplicationIdle);
        Assert.Equal([0, 2], Assert.IsType<int[]>(PagePickerWindow.Ask(null, pages, "a.pdf", "고르세요", "저장", new HashSet<int> { 0, 2 })));
        await press;

        // 진행률 창은 작업의 오류와 취소를 그대로 전한다.
        Assert.Throws<IOException>(() => ProgressWindow.Run(null, "진행", (_, _) => throw new IOException()));
        Assert.ThrowsAny<OperationCanceledException>(() => ProgressWindow.Run(null, "진행", async (progress, token) =>
        {
            progress.Report(0.5);
            await Task.Yield();
            Application.Current.Windows.OfType<ProgressWindow>().Single().Close();
            await Task.Delay(Timeout.Infinite, token);
        }));

        var about = new AboutWindow();
        Assert.Equal(UpdateChecker.CurrentVersion, Assert.IsType<TextBlock>(about.FindName("VersionText")).Text);
        about.Close();
    }
}
