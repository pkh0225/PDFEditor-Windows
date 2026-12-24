using System.IO;
using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Controls;
using PDFEditor.Controls;
using PDFEditor.Documents;
using PDFEditor.Pdfium;
using SharpDocument = PdfSharp.Pdf.PdfDocument;

namespace PDFEditor.Tests;

public sealed class ViewTests
{
    /// <summary>WPF 컨트롤은 STA 스레드에서만 만들 수 있다.</summary>
    private static void RunOnSta(Action action)
    {
        ExceptionDispatchInfo? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                failure = ExceptionDispatchInfo.Capture(ex);
            }
            finally
            {
                StaThread.CleanUp();
            }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        failure?.Throw();
    }

    private static PdfDocument MakeDocument(params (double Width, double Height)[] sizes)
    {
        using var document = new SharpDocument();
        foreach (var (width, height) in sizes)
        {
            var page = document.AddPage();
            page.Width = PdfSharp.Drawing.XUnit.FromPoint(width);
            page.Height = PdfSharp.Drawing.XUnit.FromPoint(height);
        }
        using var stream = new MemoryStream();
        document.Save(stream, false);
        return PdfDocument.Open(stream.ToArray());
    }

    private static void Resize(PdfView view, double width, double height)
    {
        view.Measure(new Size(width, height));
        view.Arrange(new Rect(0, 0, width, height));
    }

    [Fact]
    public void 처음에는_창_너비에_맞추고_창을_따라간다() => RunOnSta(() =>
    {
        using var document = MakeDocument((600, 800), (600, 800));
        var view = new PdfView { Pages = document.Pages };
        Resize(view, 856, 500);
        Assert.True(view.IsFitToWidth);
        // 600pt는 100%에서 800 DIP이고 좌우 여백은 28 DIP씩이다.
        Assert.Equal(100, view.ZoomPercent);
        Assert.Equal(view.ViewportWidth, view.ExtentWidth);
        Resize(view, 456, 500);
        Assert.Equal(50, view.ZoomPercent);
    });

    [Fact]
    public void 크기가_다른_페이지도_넘어가기_전부터_저마다_너비에_맞는다() => RunOnSta(() =>
    {
        using var document = MakeDocument((600, 800), (1200, 800), (300, 800));
        var view = new PdfView { Pages = document.Pages };
        Resize(view, 856, 500);
        // 800pt 높이의 페이지가 저마다 100%, 50%, 200%로 보인다. 어느 페이지를 보고 있어도 배치는 같다.
        double unit = 800 * 96 / 72.0;
        double height = 12 + (unit + 12) + (unit / 2 + 12) + (unit * 2 + 12);
        Assert.Equal(height, view.ExtentHeight, 2.0);
        Assert.Equal(view.ViewportWidth, view.ExtentWidth);
        List<int> percents = [];
        for (double y = 0; y <= view.ExtentHeight - 500; y += 50)
        {
            view.SetVerticalOffset(y);
            // 현재 페이지가 바뀌어도 보던 자리가 튀지 않는다.
            Assert.Equal(y, view.VerticalOffset, 1.0);
            Assert.Equal(height, view.ExtentHeight, 2.0);
            if (percents.LastOrDefault() != view.ZoomPercent) percents.Add(view.ZoomPercent);
        }
        Assert.Equal([100, 50, 200], percents);
        // 직접 확대하면 모든 페이지가 같은 배율이 되고, 다시 맞추면 저마다 맞는다.
        view.ZoomTo(1);
        Assert.Equal(12 * 4 + unit * 3, view.ExtentHeight, 2.0);
        Assert.True(view.ExtentWidth > view.ViewportWidth);
        view.FitToWidth();
        Assert.Equal(height, view.ExtentHeight, 2.0);
        Assert.Equal(0, view.HorizontalOffset);
    });

    [Fact]
    public void 페이지로_이동하면_그_페이지가_현재_페이지다() => RunOnSta(() =>
    {
        using var document = MakeDocument((600, 800), (600, 100), (600, 100));
        var view = new PdfView { Pages = document.Pages };
        Resize(view, 856, 900);
        // 마지막 두 페이지는 짧아서 화면 맨 위까지 올라오지 못한다.
        view.GoToPage(1);
        Assert.Equal(1, view.CurrentPageIndex);
        view.GoToPage(2);
        Assert.Equal(2, view.CurrentPageIndex);
        view.GoToPage(99);
        Assert.Equal(2, view.CurrentPageIndex);
        view.SetVerticalOffset(0);
        Assert.Equal(0, view.CurrentPageIndex);
    });

    [Fact]
    public void 확대해도_화면_가운데의_내용이_그대로_있다() => RunOnSta(() =>
    {
        using var document = MakeDocument((600, 800), (600, 800), (600, 800));
        var view = new PdfView { Pages = document.Pages };
        Resize(view, 856, 600);
        view.GoToPage(1);
        view.SetVerticalOffset(view.VerticalOffset + 300);
        double pageTop = 12 + 800 * 96 / 72.0 + 12;
        double before = (view.VerticalOffset + 300 - pageTop) / (800 * 96 / 72.0);
        view.ZoomTo(2);
        double doubledTop = 12 + 800 * 96 / 72.0 * 2 + 12;
        double after = (view.VerticalOffset + 300 - doubledTop) / (800 * 96 / 72.0 * 2);
        Assert.Equal(before, after, 2);
        Assert.Equal(200, view.ZoomPercent);
        Assert.False(view.IsFitToWidth);
        Assert.Equal(1, view.CurrentPageIndex);
    });

    [Fact]
    public void 배율은_정해진_단계와_범위_안에서_바뀐다() => RunOnSta(() =>
    {
        using var document = MakeDocument((600, 800));
        var view = new PdfView { Pages = document.Pages };
        Resize(view, 856, 600);
        view.ZoomIn();
        Assert.Equal(125, view.ZoomPercent);
        view.ZoomOut();
        view.ZoomOut();
        Assert.Equal(75, view.ZoomPercent);
        view.ZoomTo(100);
        Assert.Equal(800, view.ZoomPercent);
        view.ZoomIn();
        Assert.Equal(800, view.ZoomPercent);
    });

    [Fact]
    public void 문서를_바꾸면_처음_상태로_돌아간다() => RunOnSta(() =>
    {
        using var first = MakeDocument((600, 800), (600, 800));
        using var second = MakeDocument((300, 400));
        var view = new PdfView { Pages = first.Pages };
        Resize(view, 856, 600);
        view.GoToPage(1);
        view.ZoomTo(3);
        view.Pages = second.Pages;
        Assert.Equal(0, view.CurrentPageIndex);
        Assert.Equal(0, view.VerticalOffset);
        Assert.Equal(200, view.ZoomPercent);
        view.Pages = [];
        view.GoToPage(3);
        view.ZoomIn();
        Assert.Equal(0, view.ExtentHeight);
    });

    [Fact]
    public async Task 새_문서는_저장하면_파일_이름을_갖는다()
    {
        string folder = Directory.CreateTempSubdirectory().FullName;
        try
        {
            using var model = new DocumentViewModel();
            Assert.False(model.CanSave);
            model.Load(PdfDocument.CreateBlank(), null);
            Assert.True(model.CanSave);
            Assert.Equal("제목 없음.pdf", model.Title);

            string path = Path.Combine(folder, "저장.pdf");
            await model.SaveAsync(path);
            Assert.False(model.CanSave);
            Assert.Equal("저장.pdf", model.Title);
            Assert.Equal("저장_편집.pdf", model.SuggestedFileName);
            // 같은 파일에 다시 저장해도 안전하다.
            await model.SaveAsync(path);
            using var reopened = PdfDocument.Open(await File.ReadAllBytesAsync(path));
            Assert.Equal(1, reopened.PageCount);

            // 저장하지 못하면 원래 상태가 남는다.
            await Assert.ThrowsAnyAsync<IOException>(() => model.SaveAsync(Path.Combine(folder, "없는 폴더", "a.pdf")));
            Assert.Equal(path, model.FilePath);
            Assert.False(model.IsBusy);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
