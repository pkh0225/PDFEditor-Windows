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
        Assert.Equal(PageFit.Width, view.Fit);
        // 600pt는 100%에서 800 DIP이고 좌우 여백은 28 DIP씩이다.
        Assert.Equal(100, view.ZoomPercent);
        Assert.Equal(view.ViewportWidth, view.ExtentWidth);
        Resize(view, 456, 500);
        Assert.Equal(50, view.ZoomPercent);
    });

    [Fact]
    public void 크기가_다른_페이지는_가장_넓은_페이지에_맞춘_같은_배율로_보인다() => RunOnSta(() =>
    {
        using var document = MakeDocument((600, 800), (1200, 800), (300, 800));
        var view = new PdfView { Pages = document.Pages };
        Resize(view, 856, 500);
        // 가장 넓은 1200pt가 창을 채우는 50%가 모든 페이지에 쓰인다. 어느 페이지를 보고 있어도 배치는 같다.
        double unit = 800 * 96 / 72.0;
        double height = 12 * 4 + unit / 2 * 3;
        Assert.Equal(height, view.ExtentHeight, 2.0);
        Assert.Equal(view.ViewportWidth, view.ExtentWidth);
        for (double y = 0; y <= view.ExtentHeight - 500; y += 50)
        {
            view.SetVerticalOffset(y);
            Assert.Equal(y, view.VerticalOffset, 1.0);
            Assert.Equal(height, view.ExtentHeight, 2.0);
            Assert.Equal(50, view.ZoomPercent);
        }
        view.ZoomTo(1);
        Assert.Equal(12 * 4 + unit * 3, view.ExtentHeight, 2.0);
        Assert.True(view.ExtentWidth > view.ViewportWidth);
        view.FitToWidth();
        Assert.Equal(height, view.ExtentHeight, 2.0);
        Assert.Equal(0, view.HorizontalOffset);

        // 넓은 페이지가 없어지면 남은 페이지에 다시 맞추고, 보던 자리를 지킨다.
        view.GoToPage(0);
        view.SetVerticalOffset(12 + unit / 4);
        view.Update([document.Pages[0], document.Pages[2]], 0, false);
        Assert.Equal(100, view.ZoomPercent);
        Assert.Equal(12 + unit / 2, view.VerticalOffset, 2.0);
    });

    [Fact]
    public void 맞춤을_누를_때마다_페이지_맞춤과_너비_맞춤이_번갈아_적용된다() => RunOnSta(() =>
    {
        using var document = MakeDocument((600, 800), (900, 600), (600, 800), (600, 800));
        var view = new PdfView { Pages = document.Pages };
        Resize(view, 1256, 825);
        double unit = 96 / 72.0;
        Assert.Equal(PageFit.Width, view.Fit);
        Assert.Equal(100, view.ZoomPercent);
        Assert.True(view.IsNextFitPage);

        // 세로 페이지의 높이가 창에 들어오고, 보던 페이지의 맨 위로 옮겨진다.
        view.GoToPage(2);
        double top = view.VerticalOffset;
        view.SetVerticalOffset(top + 100);
        view.ToggleFit();
        Assert.Equal(PageFit.Page, view.Fit);
        Assert.False(view.IsNextFitPage);
        Assert.Equal(75, view.ZoomPercent);
        Assert.Equal(2, view.CurrentPageIndex);
        Assert.Equal(24 + (800 + 600) * unit * 0.75, view.VerticalOffset, 2.0);

        // 스크롤이나 주석처럼 크기가 그대로인 편집으로는 배율이 바뀌지 않는다.
        view.GoToPage(1);
        view.Update(document.Pages, 1, false);
        Assert.Equal(75, view.ZoomPercent);
        // 창 크기가 바뀌면 보고 있는 가로 페이지에 다시 맞춘다. 높이는 남으므로 너비가 기준이 된다.
        Resize(view, 1256, 826);
        Assert.Equal(100, view.ZoomPercent);

        // 직접 확대하면 맞춤만 풀리고 다음에 적용할 맞춤은 그대로다.
        view.ZoomTo(2);
        Assert.Equal(PageFit.None, view.Fit);
        Assert.False(view.IsNextFitPage);
        view.ToggleFit();
        Assert.Equal(PageFit.Width, view.Fit);
        Assert.True(view.IsNextFitPage);

        // 두 쪽 보기에서는 두 쪽이 모두 들어온다.
        view.GoToPage(3);
        view.FitToPage();
        view.IsTwoPage = true;
        Assert.Equal(PageFit.Page, view.Fit);
        Assert.True(view.IsPageVisible(2) && view.IsPageVisible(3));
        Assert.Equal((1256 - 56 - 12) / (1500 * unit) * 100, view.ZoomPercent, 1.0);
        Assert.Equal(view.ViewportWidth, view.ExtentWidth);
    });

    [Fact]
    public void 한_쪽인_문서는_페이지_맞춤에서_스크롤이_생기지_않는다() => RunOnSta(() =>
    {
        using var document = MakeDocument((595, 842));
        var view = new PdfView { Pages = document.Pages };
        view.FitToPage();
        for (double height = 300; height < 320; height += 0.7)
        {
            Resize(view, 1000, height);
            Assert.True(view.ExtentHeight <= view.ViewportHeight);
        }
    });

    [Fact]
    public void 두_쪽_보기에서는_가장_넓은_줄에_맞춘다() => RunOnSta(() =>
    {
        using var document = MakeDocument((600, 800), (600, 800), (900, 600));
        var view = new PdfView { Pages = document.Pages, IsTwoPage = true };
        Resize(view, 1668, 500);
        // 혼자 남은 가로 페이지는 두 쪽보다 좁으므로 배율에 영향을 주지 않는다.
        Assert.Equal(100, view.ZoomPercent);
        Assert.Equal(view.ViewportWidth, view.ExtentWidth);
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
        Assert.Equal(PageFit.None, view.Fit);
        Assert.Equal(1, view.CurrentPageIndex);
    });

    [Fact]
    public void 두_쪽씩_나란히_놓고_함께_너비에_맞춘다() => RunOnSta(() =>
    {
        using var document = MakeDocument((600, 800), (600, 800), (600, 800), (600, 800), (600, 800));
        var view = new PdfView { Pages = document.Pages };
        // 800 DIP 너비의 페이지 두 장, 사이 12, 양옆 28씩.
        Resize(view, 1668, 500);
        view.IsTwoPage = true;
        double height = 800 * 96 / 72.0;
        Assert.Equal(PageFit.Width, view.Fit);
        Assert.Equal(100, view.ZoomPercent);
        Assert.Equal(12 + 3 * (height + 12), view.ExtentHeight, 2.0);
        Assert.Equal(view.ViewportWidth, view.ExtentWidth);
        Assert.True(view.IsPageVisible(0) && view.IsPageVisible(1));
        Assert.False(view.IsPageVisible(2));

        // 같은 줄의 두 쪽은 세로 위치가 같고, 조금 움직여도 고른 쪽이 유지된다.
        view.GoToPage(2);
        double row = view.VerticalOffset;
        view.GoToPage(3);
        Assert.Equal(row, view.VerticalOffset);
        view.SetVerticalOffset(row + 20);
        Assert.Equal(3, view.CurrentPageIndex);
        view.SetVerticalOffset(0);
        Assert.Equal(0, view.CurrentPageIndex);
        // 혼자 남은 마지막 쪽도 커지지 않는다.
        view.GoToPage(4);
        Assert.Equal(100, view.ZoomPercent);

        // 한 쪽 보기로 돌아가도 보던 쪽에 머문다.
        view.GoToPage(3);
        view.IsTwoPage = false;
        Assert.Equal(3, view.CurrentPageIndex);
        Assert.Equal(12 + 3 * (height * 2.015 + 12) - 12, view.VerticalOffset, 3.0);
        view.IsTwoPage = true;
        Assert.Equal(row, view.VerticalOffset, 2.0);
    });

    [Fact]
    public void 두_쪽_보기에서_확대해도_오른쪽_쪽으로_이동한다() => RunOnSta(() =>
    {
        using var document = MakeDocument((600, 800), (600, 400), (600, 800));
        var view = new PdfView { Pages = document.Pages, IsTwoPage = true };
        Resize(view, 1000, 500);
        view.ZoomTo(2);
        view.GoToPage(0);
        Assert.False(view.IsPageVisible(1));
        view.GoToPage(1);
        Assert.True(view.IsPageVisible(1));
        Assert.Equal(1, view.CurrentPageIndex);
        // 줄의 높이는 더 긴 쪽을 따른다.
        Assert.Equal(12 * 3 + 800 * 96 / 72.0 * 2 * 2, view.ExtentHeight, 2.0);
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
