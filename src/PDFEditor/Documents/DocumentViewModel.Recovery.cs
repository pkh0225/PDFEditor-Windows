using PDFEditor.Pdfium;

namespace PDFEditor.Documents;

/// <summary>비정상 종료에 대비한 복구 사본.</summary>
public sealed partial class DocumentViewModel
{
    /// <summary>복구한 뒤 아직 저장하지 않았는가. 원본 파일과 내용이 다르므로 편집한 문서로 본다.</summary>
    private bool _isRecovered;

    /// <summary>
    /// 지금 상태를 파일 데이터로 만든다. 자동으로 실행되므로 편집을 막지 않는다.
    /// 암호를 풀기로 했더라도 저장하기 전까지는 사본에 원래 암호를 유지한다.
    /// </summary>
    internal async Task<byte[]> BuildRecoveryAsync()
    {
        var document = _document ?? throw new InvalidOperationException("열린 문서가 없습니다.");
        PageContent[] pages = [.. Pages.Select(page => page.Content)];
        var outline = OutlineToSave();
        var password = _password?.New is null ? null : _password;
        return await Task.Run(() => PdfDocument.Assemble(document, pages, outline, password));
    }
}
