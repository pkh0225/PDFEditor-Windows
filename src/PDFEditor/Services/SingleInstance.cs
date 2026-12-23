using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace PDFEditor.Services;

/// <summary>사용자 세션마다 앱을 하나만 실행하고, 나중에 실행한 쪽의 파일 경로를 먼저 켜진 앱에 전달한다.</summary>
internal sealed partial class SingleInstance : IDisposable
{
    private const uint AnyProcess = uint.MaxValue;

    private static readonly string Name = $"PDFEditor.{Environment.UserName}.{Process.GetCurrentProcess().SessionId}";

    private readonly Mutex _mutex;
    private readonly CancellationTokenSource _stop = new();

    private SingleInstance(Mutex mutex) => _mutex = mutex;

    /// <summary>먼저 켜진 앱이 있으면 null.</summary>
    public static SingleInstance? TryClaim()
    {
        var mutex = new Mutex(false, $@"Local\{Name}", out bool isFirst);
        if (isFirst) return new SingleInstance(mutex);
        mutex.Dispose();
        return null;
    }

    /// <summary>먼저 켜진 앱에 경로를 보낸다. 응답이 없으면 false.</summary>
    public static async Task<bool> SendAsync(string[] paths)
    {
        try
        {
            // 넘겨받은 앱이 창을 앞으로 가져올 수 있게 한다.
            AllowSetForegroundWindow(AnyProcess);
            await using var pipe = new NamedPipeClientStream(".", Name, PipeDirection.Out, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(3000);
            await JsonSerializer.SerializeAsync(pipe, paths);
            return true;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"실행 중인 앱에 연결하지 못했습니다: {ex.Message}");
            return false;
        }
    }

    /// <summary>나중에 실행한 앱이 보낸 경로를 받는다. <paramref name="received"/>는 백그라운드 스레드에서 불린다.</summary>
    public void Listen(Action<string[]> received) => _ = Task.Run(async () =>
    {
        while (!_stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe = new NamedPipeServerStream(
                    Name, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await pipe.WaitForConnectionAsync(_stop.Token);
                if (await JsonSerializer.DeserializeAsync<string[]>(pipe, cancellationToken: _stop.Token) is { } paths) received(paths);
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
            {
                Trace.TraceWarning($"다른 실행의 요청을 받지 못했습니다: {ex.Message}");
                // 같은 오류가 이어질 때 CPU를 계속 쓰지 않게 한다.
                await Task.Delay(500);
            }
        }
    });

    public void Dispose()
    {
        _stop.Cancel();
        _mutex.Dispose();
    }

    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool AllowSetForegroundWindow(uint processId);
}
