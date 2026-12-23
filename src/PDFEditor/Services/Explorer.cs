using System.ComponentModel;
using System.Diagnostics;

namespace PDFEditor.Services;

/// <summary>파일 탐색기와 웹 브라우저를 연다. 열지 못해도 하던 일에는 영향이 없다.</summary>
internal static class Explorer
{
    /// <summary>파일이 있는 폴더를 열고 그 파일을 고른다.</summary>
    public static void ShowFile(string path) => Start(new ProcessStartInfo("explorer.exe", $"/select,\"{path}\""));

    /// <summary>폴더나 웹 주소를 연결된 앱으로 연다.</summary>
    public static void Open(string target) => Start(new ProcessStartInfo(target) { UseShellExecute = true });

    private static void Start(ProcessStartInfo info)
    {
        try
        {
            Process.Start(info)?.Dispose();
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or System.IO.FileNotFoundException)
        {
            Trace.TraceWarning($"{info.FileName}을(를) 열지 못했습니다: {ex.Message}");
        }
    }
}
