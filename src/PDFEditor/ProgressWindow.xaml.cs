using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Windows;

namespace PDFEditor;

/// <summary>오래 걸리는 작업의 진행률을 보여 준다. 작업이 끝날 때까지 다른 편집을 할 수 없다.</summary>
public partial class ProgressWindow : Window
{
    private readonly CancellationTokenSource _cancellation = new();
    private bool _isFinished;

    private ProgressWindow(string heading, string cancel)
    {
        InitializeComponent();
        Heading.Text = heading;
        CancelButton.Content = cancel;
    }

    /// <summary>창을 띄우고 작업이 끝날 때까지 기다린다. 작업에서 생긴 예외는 그대로 다시 던진다.</summary>
    /// <param name="cancel">취소 단추의 이름.</param>
    /// <param name="describe">진행률(0~1)에 맞춰 바꿀 제목. 주지 않으면 그대로 둔다.</param>
    /// <exception cref="OperationCanceledException">사용자가 취소했다.</exception>
    public static void Run(Window? owner, string heading, Func<IProgress<double>, CancellationToken, Task> work,
        string cancel = "취소", Func<double, string>? describe = null)
    {
        var window = new ProgressWindow(heading, cancel);
        if (owner is { IsVisible: true }) window.Owner = owner;
        ExceptionDispatchInfo? failure = null;
        window.Loaded += async (_, _) =>
        {
            try
            {
                await work(new Progress<double>(value =>
                {
                    window.Bar.Value = value;
                    if (describe is not null) window.Heading.Text = describe(value);
                }), window._cancellation.Token);
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            window._isFinished = true;
            window.Close();
        };
        window.ShowDialog();
        window._cancellation.Dispose();
        failure?.Throw();
    }

    private void OnCancel(object sender, RoutedEventArgs e) => Cancel();

    private void Cancel()
    {
        CancelButton.IsEnabled = false;
        _cancellation.Cancel();
    }

    /// <summary>작업이 멈추기 전에는 창을 닫지 않고 취소만 요청한다.</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_isFinished) return;
        e.Cancel = true;
        Cancel();
    }
}
