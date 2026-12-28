using System.IO;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using PDFEditor.Services;

namespace PDFEditor.Tests;

/// <summary>복구 사본 보관과 업데이트 확인.</summary>
public sealed class ServiceTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory().FullName;

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public async Task 온전한_사본만_찾고_쓰다_만_것은_지운다()
    {
        string root = Path.Combine(_folder, "Recovery");
        var store = new RecoveryStore(root);
        Assert.Empty(store.List());
        var (first, second) = (Guid.NewGuid(), Guid.NewGuid());
        await store.SaveAsync(first, [1, 2, 3], @"C:\문서\보고서.pdf");
        await store.SaveAsync(second, [4], null);
        await store.SaveAsync(first, [5, 6], @"C:\문서\보고서.pdf");
        string broken = Directory.CreateDirectory(Path.Combine(root, Guid.NewGuid().ToString("N"))).FullName;
        await File.WriteAllTextAsync(Path.Combine(broken, "Document.pdf"), "쓰다 만 사본");
        string other = Directory.CreateDirectory(Path.Combine(root, "다른 폴더")).FullName;

        Assert.Equal([(second, "제목 없음.pdf"), (first, "보고서.pdf")], store.List().Select(entry => (entry.Id, entry.Name)));
        // 조회만으로는 쓰는 중일 수 있는 사본을 지우지 않는다.
        Assert.True(Directory.Exists(broken));
        store.RemoveIncomplete();
        Assert.Equal(2, store.List().Count);
        Assert.False(Directory.Exists(broken));
        Assert.True(Directory.Exists(other));
        Assert.Equal([5, 6], await store.ReadAsync(first));
        store.Clear(first);
        store.Clear(first);
        Assert.Equal(second, store.List().Single().Id);
    }

    [Fact]
    public async Task 복구_사본에도_암호를_유지한다()
    {
        using var model = new DocumentViewModel();
        model.Load(PdfDocument.Open(FormTests.MakePdf()), null);
        model.SetPassword(new PasswordChange("secret"));
        byte[] data = await model.BuildRecoveryAsync();
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(data));

        // 암호를 풀기로 했어도 저장하기 전까지는 원래 암호가 남는다.
        using var locked = new DocumentViewModel();
        locked.Load(PdfDocument.Open(data, "secret"), null);
        locked.SetPassword(new PasswordChange(null));
        byte[] copy = await locked.BuildRecoveryAsync();
        Assert.Throws<PdfPasswordException>(() => PdfDocument.Open(copy));
        using var opened = PdfDocument.Open(copy, "secret");
        Assert.Equal(model.Pages.Count, opened.PageCount);
    }

    [Theory]
    [InlineData("releases/tag/1.2.0", UpdateChecker.Status.Available)]
    [InlineData("releases/tag/v1.10", UpdateChecker.Status.Available)]
    [InlineData("releases/tag/1.1", UpdateChecker.Status.Latest)]
    [InlineData("releases/tag/v1.0.9-beta", UpdateChecker.Status.Latest)]
    [InlineData("releases/tag/latest", UpdateChecker.Status.Unavailable)]
    [InlineData("releases", UpdateChecker.Status.NoRelease)]
    [InlineData("issues", UpdateChecker.Status.Unavailable)]
    public void 릴리스_주소에서_새_버전을_알아낸다(string path, object expected) =>
        Assert.Equal(expected, UpdateChecker.Compare("1.1.0", new Uri($"{UpdateChecker.RepositoryUrl}/{path}")).Status);

    [Fact]
    public void 다른_곳으로_넘어간_주소는_믿지_않는다() =>
        Assert.Equal(UpdateChecker.Status.Unavailable, UpdateChecker.Compare("1.0", new Uri("https://example.com/releases/tag/9.0")).Status);

    [Fact]
    public void 업데이트_확인_설정이_남고_옛_설정_파일도_읽는다()
    {
        string path = Path.Combine(_folder, "settings.json");
        File.WriteAllText(path, """{"RecentFiles":["C:\\a.pdf"],"Window":null}""");
        var settings = AppSettings.Load(path);
        Assert.True(settings.ChecksForUpdates);
        Assert.Single(settings.RecentFiles);
        var until = DateTime.Now.AddDays(7);
        settings.SetChecksForUpdates(false);
        settings.SnoozeUpdates(until);
        var reloaded = AppSettings.Load(path);
        Assert.False(reloaded.ChecksForUpdates);
        Assert.Equal(until, reloaded.UpdateSnoozedUntil);
        Assert.True(reloaded.OffersDefaultApp);
        reloaded.StopOfferingDefaultApp();
        Assert.False(AppSettings.Load(path).OffersDefaultApp);
        Assert.Equal(until, AppSettings.Load(path).UpdateSnoozedUntil);
    }

    [Theory]
    [InlineData(@"""C:\앱\PDFEditor.exe"" ""%1""", true)]
    [InlineData(@"""c:\앱\pdfeditor.exe"" ""%1""", true)]
    [InlineData(@"""D:\개발\PDFEditor.exe"" ""%1""", false)]
    [InlineData("", false)]
    public void 등록된_실행_파일이_지금_앱인지_구분한다(string command, bool expected) =>
        Assert.Equal(expected, DefaultPdfApp.Opens(command, @"C:\앱\PDFEditor.exe"));

    [Fact]
    public void 기본_앱_이름이_설치_프로그램과_같다()
    {
        // 다른 PDF 앱이 기본 앱이어도, 기본 앱이 없어도 오류 없이 확인한다.
        _ = DefaultPdfApp.IsDefault;
        Assert.True(DefaultPdfApp.IsOurs("PDFEditor.Document.pdf"));
        Assert.False(DefaultPdfApp.IsOurs("MSEdgePDF"));
    }
}
