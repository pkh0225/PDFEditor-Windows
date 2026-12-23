using System.IO;
using System.Windows;
using PDFEditor.Services;

namespace PDFEditor;

public partial class App : Application
{
    private SingleInstance? _instance;

    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string[] paths = [.. e.Args.Select(Path.GetFullPath)];

        // 앱이 두 번 실행되면 같은 파일을 양쪽에서 편집해 서로 덮어쓸 수 있으므로 먼저 켜진 앱에 넘긴다.
        _instance = SingleInstance.TryClaim();
        if (_instance is null && await SingleInstance.SendAsync(paths))
        {
            Shutdown();
            return;
        }

        var windows = new WindowManager(AppSettings.Load(AppSettings.DefaultPath));
        var window = windows.CreateWindow();
        window.Show();
        _instance?.Listen(received => Dispatcher.InvokeAsync(() => windows.ActivateAndOpenAsync(received)));
        await windows.OpenAllAsync(paths, window);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}
