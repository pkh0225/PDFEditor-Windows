using System.IO;
using System.Printing;
using PDFEditor.Documents;
using PDFEditor.Services;

namespace PDFEditor;

/// <summary>인쇄.</summary>
public partial class DocumentView
{
    /// <summary>프린터와 범위를 물어, 저장하지 않은 편집까지 그대로 인쇄한다.</summary>
    public Task PrintAsync() => RunAsync(async () =>
    {
        if (_model.Document is not { } document) return;
        if (_model.IsBusy) throw new EditException("이미 다른 작업을 하고 있습니다. 잠시 뒤 다시 시도하세요.");
        if (!document.CanPrint) throw new EditException("이 PDF는 작성자가 인쇄를 제한했습니다.");
        try
        {
            var first = _model.Pages[0].Content.Size;
            if (Printer.Ask(_model.Name, _model.Pages.Count, _model.CurrentPage?.Index ?? 0, first.Width > first.Height) is not { } job) return;
            await _model.UseCopyAsync(copy => Printer.Print(copy, job));
        }
        catch (PrintSystemException ex)
        {
            throw new IOException($"프린터를 사용할 수 없습니다.\n{ex.Message}", ex);
        }
    });
}
