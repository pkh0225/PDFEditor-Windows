using System.Diagnostics;
using System.Globalization;
using System.Net.Http;
using System.Reflection;
using System.Windows;
using System.Windows.Interop;

namespace PDFEditor.Services;

/// <summary>GitHub의 최신 릴리스와 앱 버전을 비교해 새 버전을 알린다.</summary>
internal sealed class UpdateChecker(AppSettings settings)
{
    public const string RepositoryUrl = "https://github.com/pkh0225/PDFEditor-Windows";

    internal enum Status
    {
        Available,
        Latest,
        /// <summary>아직 공개한 버전이 없다.</summary>
        NoRelease,
        Unavailable,
    }

    internal sealed record Result(Status Status, string Remote = "", string PageUrl = "");

    private const int SnoozeDays = 7;

    private static readonly HttpClient Client = CreateClient();

    private bool _isChecking;

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("PDFEditor");
        return client;
    }

    /// <summary>앱 버전. 예: 1.0.0</summary>
    public static string CurrentVersion => Assembly.GetExecutingAssembly().GetName().Version?.ToString(3) ?? "0";

    /// <summary>앱을 켤 때 확인한다. 새 버전이 있을 때만 안내한다.</summary>
    public async Task CheckOnLaunchAsync(Func<Window?> owner)
    {
        if (!settings.ChecksForUpdates || settings.UpdateSnoozedUntil > DateTime.Now || _isChecking) return;
        if (await FetchAsync() is not { Status: Status.Available } result) return;
        // 열기나 저장 창 위에 겹치지 않도록 닫힐 때까지 기다린다.
        while (ComponentDispatcher.IsThreadModal) await Task.Delay(500);
        // 확인하는 동안 앱을 닫았을 수 있다.
        if (owner() is not { } window) return;
        int? choice = MessageWindow.AskWith(window, "새 버전 안내", Describe(result), null, "나중에", "GitHub에서 받기", $"{SnoozeDays}일 동안 보지 않기");
        if (choice == 0) Explorer.Open(result.PageUrl);
        else if (choice == 1) settings.SnoozeUpdates(DateTime.Now.AddDays(SnoozeDays));
    }

    /// <summary>메뉴에서 직접 확인한다. 최신 버전이거나 실패해도 결과를 알려 준다.</summary>
    public async Task CheckAsync(Window owner)
    {
        if (_isChecking) return;
        var result = await FetchAsync();
        if (result.Status == Status.Available)
        {
            if (MessageWindow.AskWith(owner, "새 버전 안내", Describe(result), null, "나중에", "GitHub에서 받기") is not null) Explorer.Open(result.PageUrl);
            return;
        }
        var (heading, message) = result.Status switch
        {
            Status.Latest => ("최신 버전입니다", $"현재 버전 {CurrentVersion} · GitHub 최신 {result.Remote}"),
            Status.NoRelease => ("아직 공개된 버전이 없습니다", $"현재 버전 {CurrentVersion}"),
            _ => ("업데이트를 확인하지 못했습니다", "네트워크 상태를 확인한 뒤 다시 시도해 주세요."),
        };
        MessageWindow.AskWith(owner, heading, message, null, "닫기");
    }

    private static string Describe(Result result) =>
        $"GitHub에 새 버전 {result.Remote}이(가) 있습니다.\n현재 버전: {CurrentVersion}\n\nGitHub 릴리스에서 받아 설치해 주세요.";

    /// <summary>API 호출 횟수 제한을 피하려고, 최신 릴리스 페이지가 넘겨주는 주소에서 버전을 읽는다.</summary>
    private async Task<Result> FetchAsync()
    {
        _isChecking = true;
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Head, $"{RepositoryUrl}/releases/latest");
            using var response = await Client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead);
            return response.IsSuccessStatusCode && response.RequestMessage?.RequestUri is { } address
                ? Compare(CurrentVersion, address) : new Result(Status.Unavailable);
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            Trace.TraceInformation($"업데이트를 확인하지 못했습니다: {ex.Message}");
            return new Result(Status.Unavailable);
        }
        finally
        {
            _isChecking = false;
        }
    }

    /// <summary>앱 버전과 릴리스 주소(releases/tag/1.2.3)의 버전을 비교한다.</summary>
    internal static Result Compare(string local, Uri address)
    {
        string text = address.AbsoluteUri.TrimEnd('/');
        if (text.Equals(RepositoryUrl + "/releases", StringComparison.OrdinalIgnoreCase)) return new Result(Status.NoRelease);
        // 다른 곳으로 넘어간 주소는 열지 않는다.
        string prefix = RepositoryUrl + "/releases/tag/";
        if (!text.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return new Result(Status.Unavailable);
        string remote = Uri.UnescapeDataString(text[prefix.Length..]);
        if (ReadVersion(local) is not { } current || ReadVersion(remote) is not { } latest) return new Result(Status.Unavailable);
        return new Result(current < latest ? Status.Available : Status.Latest, remote, address.AbsoluteUri);
    }

    /// <summary>1.2.3이나 v1.2.3을 읽는다. 1.2와 1.2.0은 같은 버전이다.</summary>
    internal static Version? ReadVersion(string text)
    {
        string[] parts = text.Trim().TrimStart('v', 'V').Split('.');
        if (parts.Length > 4) return null;
        var numbers = new int[4];
        for (int index = 0; index < parts.Length; index++)
        {
            // 1.2.3-beta처럼 숫자 뒤에 붙은 글자는 무시한다.
            string digits = string.Concat(parts[index].TakeWhile(char.IsAsciiDigit));
            if (!int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out numbers[index])) return null;
        }
        return new Version(numbers[0], numbers[1], numbers[2], numbers[3]);
    }
}
