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

        // 문서 전체의 사본이므로 다른 PC로 동기화되는 Roaming이 아니라 Local에 둔다.
        string recovery = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "PDFEditor", "Recovery");
        var windows = new WindowManager(AppSettings.Load(AppSettings.DefaultPath), recovery);
        var window = windows.CreateWindow();
        window.Show();
        _instance?.Listen(received => Dispatcher.InvokeAsync(() => windows.ActivateAndOpenAsync(received)));
        // 먼저 켜진 앱에 연결하지 못한 채 켜졌으면, 그 앱이 쓰고 있는 사본을 건드리지 않는다.
        if (_instance is not null) await windows.OfferRecoveryAsync(window);
        await windows.OpenAllAsync(paths, window);
        DefaultPdfApp.OfferOnLaunch(windows.ActiveWindow, windows.Settings);
        await windows.Updates.CheckOnLaunchAsync(() => windows.ActiveWindow);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _instance?.Dispose();
        base.OnExit(e);
    }
}
