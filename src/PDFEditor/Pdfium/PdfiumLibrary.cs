namespace PDFEditor.Pdfium;

/// <summary>PDFium 초기화와 호출 순서를 관리한다.</summary>
internal static class PdfiumLibrary
{
    /// <summary>PDFium은 문서가 달라도 동시에 부를 수 없으므로 모든 호출이 이 잠금을 공유한다.</summary>
    internal static readonly Lock Sync = new();

    private static bool _isInitialized;

    /// <summary>처음 한 번만 초기화한다. <see cref="Sync"/>를 잡은 상태에서 부른다.</summary>
    internal static void EnsureInitialized()
    {
        if (_isInitialized) return;
        NativeMethods.FPDF_InitLibrary();
        _isInitialized = true;
    }
}
