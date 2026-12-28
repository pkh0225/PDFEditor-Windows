using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;

namespace PDFEditor.Services;

/// <summary>PDF 기본 앱 안내. Windows는 앱이 기본 앱을 직접 바꾸지 못하게 하므로 설정 화면을 열어 준다.</summary>
internal static partial class DefaultPdfApp
{
    /// <summary>설치 프로그램(PDFEditor.iss)이 등록하는 이름들이다. 함께 바꿔야 한다.</summary>
    private const string ProgId = "PDFEditor.Document.pdf";
    private const string RegisteredName = "PDFEditor";

    private const uint AssociatedProgId = 20;

    /// <summary>탐색기에서 PDF를 두 번 누르면 이 앱이 열리는가.</summary>
    public static unsafe bool IsDefault
    {
        get
        {
            const int capacity = 260;
            char* name = stackalloc char[capacity];
            uint length = capacity;
            return AssocQueryString(0, AssociatedProgId, ".pdf", null, name, &length) == 0 && IsOurs(new string(name));
        }
    }

    internal static bool IsOurs(string progId) => string.Equals(progId, ProgId, StringComparison.OrdinalIgnoreCase);

    /// <summary>지금 실행한 앱이 설치되어 있으면 그 등록 정보가 있는 곳. 압축만 풀어 쓰거나 개발 중이면 null.</summary>
    private static RegistryKey? InstalledRoot => Environment.ProcessPath is { } path
        ? new[] { Registry.CurrentUser, Registry.LocalMachine }.FirstOrDefault(root => IsRegistered(root, path)) : null;

    private static bool IsRegistered(RegistryKey root, string path)
    {
        using var applications = root.OpenSubKey(@"Software\RegisteredApplications");
        using var command = root.OpenSubKey($@"Software\Classes\{ProgId}\shell\open\command");
        return applications?.GetValue(RegisteredName) is string && command?.GetValue(null) is string text && Opens(text, path);
    }

    /// <summary>등록된 실행 명령("경로" "%1")이 이 실행 파일을 가리키는가.</summary>
    internal static bool Opens(string command, string path) => command.StartsWith($"\"{path}\"", StringComparison.OrdinalIgnoreCase);

    /// <summary>앱을 켤 때 기본 앱이 아니면 기본 앱으로 쓸지 묻는다.</summary>
    public static void OfferOnLaunch(Window? owner, AppSettings settings)
    {
        if (owner is null || !settings.OffersDefaultApp || IsDefault || InstalledRoot is not { } root) return;
        if (Ask(owner, settings)) OpenSettings(root);
    }

    /// <returns>기본 앱으로 쓰겠다고 했으면 true.</returns>
    internal static bool Ask(Window owner, AppSettings settings)
    {
        var never = new CheckBox { Content = "다시 보지 않기" };
        bool isAccepted = MessageWindow.AskWith(owner, "PDF 기본 앱으로 사용할까요?",
            "탐색기에서 PDF를 두 번 누르면 PDF 편집기로 열립니다.\nWindows 설정이 열리면 .pdf 항목에서 PDF 편집기를 고르세요.", never, "나중에", "기본 앱으로 사용") is not null;
        if (never.IsChecked == true) settings.StopOfferingDefaultApp();
        return isAccepted;
    }

    /// <summary>메뉴에서 직접 고른다.</summary>
    public static void Choose(Window owner)
    {
        if (InstalledRoot is { } root) OpenSettings(root);
        else MessageWindow.AskWith(owner, "설치한 앱만 기본 앱으로 쓸 수 있습니다", "설치 프로그램으로 PDF 편집기를 설치한 뒤 다시 시도하세요.", null, "닫기");
    }

    private static void OpenSettings(RegistryKey root) =>
        Explorer.Open($"ms-settings:defaultapps?{(root == Registry.LocalMachine ? "registeredAppMachine" : "registeredAppUser")}={RegisteredName}");

    [LibraryImport("shlwapi.dll", EntryPoint = "AssocQueryStringW", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial int AssocQueryString(uint flags, uint kind, string association, string? extra, char* result, uint* length);
}
