using System.Runtime.InteropServices;

namespace PDFEditor.Pdfium;

/// <summary>PDFium 문서와, 문서가 살아 있는 동안 유지해야 하는 메모리·양식 환경을 함께 소유한다.</summary>
internal sealed unsafe class PdfDocumentHandle : SafeHandle
{
    /// <summary>FPDF_FORMFILLINFO보다 넉넉한 크기. 콜백은 모두 비워 둔다.</summary>
    private const int FormInfoSize = 1024;

    private GCHandle _data;
    private void* _formInfo;

    private PdfDocumentHandle(nint document, GCHandle data) : base(0, true)
    {
        SetHandle(document);
        _data = data;
        _formInfo = NativeMemory.AllocZeroed(FormInfoSize);
        *(int*)_formInfo = 1;
        // 양식 환경이 없으면 입력된 양식 값이 화면에 그려지지 않는다.
        Form = NativeMethods.FPDFDOC_InitFormFillEnvironment(document, _formInfo);
        if (Form != 0) NativeMethods.FPDF_SetFormFieldHighlightAlpha(Form, 0);
    }

    public override bool IsInvalid => handle == 0;

    internal nint Document => handle;

    /// <summary>문서를 연 원본 데이터. 새로 만든 문서에는 없다.</summary>
    internal byte[]? Data => _data.IsAllocated ? _data.Target as byte[] : null;

    /// <summary>양식 환경. 만들지 못했으면 0이다.</summary>
    internal nint Form { get; private set; }

    /// <summary>메모리에서 문서를 연다. 실패하면 null과 PDFium 오류 번호를 돌려준다.</summary>
    internal static PdfDocumentHandle? Load(byte[] data, string? password, out uint error)
    {
        // PDFium은 필요할 때마다 원본 데이터를 읽으므로 문서를 닫을 때까지 고정한다.
        var pinned = GCHandle.Alloc(data, GCHandleType.Pinned);
        nint document = NativeMethods.FPDF_LoadMemDocument64(
            (void*)pinned.AddrOfPinnedObject(), (nuint)data.Length, password);
        error = document == 0 ? NativeMethods.FPDF_GetLastError() : 0;
        if (document != 0) return new PdfDocumentHandle(document, pinned);
        pinned.Free();
        return null;
    }

    internal static PdfDocumentHandle? CreateNew()
    {
        nint document = NativeMethods.FPDF_CreateNewDocument();
        return document == 0 ? null : new PdfDocumentHandle(document, default);
    }

    protected override bool ReleaseHandle()
    {
        lock (PdfiumLibrary.Sync)
        {
            if (Form != 0) NativeMethods.FPDFDOC_ExitFormFillEnvironment(Form);
            Form = 0;
            NativeMethods.FPDF_CloseDocument(handle);
        }
        NativeMemory.Free(_formInfo);
        _formInfo = null;
        if (_data.IsAllocated) _data.Free();
        return true;
    }
}
