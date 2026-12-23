using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using PDFEditor.Controls;
using PDFEditor.Documents;

namespace PDFEditor;

/// <summary>왼쪽 패널의 페이지/목차 전환과 목차 이동.</summary>
public partial class DocumentView
{
    private void StartOutline()
    {
        Outline.Attach(_model, RunAsync);
        Outline.GoToRequested += async (_, item) => await RunAsync(() => GoToAsync(item));
    }

    private void OnSidebarChanged(object sender, RoutedEventArgs e)
    {
        // XAML을 읽는 동안에도 불리므로 다른 컨트롤이 아직 없을 수 있다.
        if (!IsInitialized) return;
        bool showsOutline = OutlineTab.IsChecked == true;
        Outline.Visibility = showsOutline ? Visibility.Visible : Visibility.Collapsed;
        PagesPanel.Visibility = showsOutline ? Visibility.Collapsed : Visibility.Visible;
    }

    private async Task GoToAsync(OutlineItem item)
    {
        if (_model.TargetOf(item) is not { } page)
        {
            OpenLink(item.Uri);
            return;
        }
        var content = page.Content;
        // 용지에 맞춘 페이지는 좌표가 달라져 항목에 적힌 위치를 쓸 수 없다.
        if (content.Source != _model.Document || (double.IsNaN(item.Position.X) && double.IsNaN(item.Position.Y)))
        {
            Viewer.GoToPage(page.Index);
            return;
        }
        await content.Source.ReadFactsAsync(content.Index);
        Viewer.GoTo(page.Index, item.Position);
    }

    /// <summary>문서에 적힌 주소는 믿을 수 없으므로 보여 주고 확인을 받은 뒤 연다.</summary>
    private void OpenLink(string address)
    {
        if (address.Length == 0) return;
        if (!Uri.TryCreate(address, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https" or "mailto"))
        {
            throw new EditException($"이 링크는 열 수 없습니다.\n{address}");
        }
        if (!MessageWindow.Confirm(OwnerWindow, "링크를 여시겠습니까?", uri.AbsoluteUri, "열기")) return;
        try
        {
            using var process = Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        }
        catch (Win32Exception ex)
        {
            throw new EditException($"링크를 열지 못했습니다.\n{ex.Message}");
        }
    }
}
