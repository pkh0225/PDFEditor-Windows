using System.Windows.Threading;

namespace PDFEditor.Tests;

/// <summary>WPF를 쓴 STA 스레드의 뒷정리.</summary>
internal static class StaThread
{
    /// <summary>
    /// 스레드를 끝내기 직전에 그 스레드에서 부른다. WPF가 만든 숨은 창을 없애고 글자 입력 서비스(TSF)와의 연결을 끊는다.
    /// 연결이 남은 채 스레드가 끝나면 Windows가 이미 정리된 스레드에서 .NET 코드를 불러 테스트 프로세스가 중단될 수 있다.
    /// </summary>
    public static void CleanUp()
    {
        Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
        // 남은 COM 참조는 만든 스레드가 살아 있는 동안 놓아야 한다.
        GC.Collect();
        GC.WaitForPendingFinalizers();
    }
}
