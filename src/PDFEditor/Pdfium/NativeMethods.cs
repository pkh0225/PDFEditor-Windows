using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace PDFEditor.Pdfium;

/// <summary>PDFium C API 중 이 앱이 쓰는 함수. PDFium은 스레드 안전하지 않으므로 <see cref="PdfiumLibrary.Sync"/>를 잡고 부른다.</summary>
internal static unsafe partial class NativeMethods
{
    private const string Library = "pdfium";

    internal const uint ErrorPassword = 4;
    /// <summary>주석을 함께 그린다. (FPDF_ANNOT)</summary>
    internal const int RenderAnnotations = 0x01;
    /// <summary>픽셀당 4바이트 BGRx. (FPDFBitmap_BGRx)</summary>
    internal const int BitmapBgrx = 3;

    [StructLayout(LayoutKind.Sequential)]
    internal struct SizeF
    {
        public float Width;
        public float Height;
    }

    /// <summary>FPDF_FILEWRITE 뒤에 관리 스트림 핸들을 덧붙인 구조체.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FileWrite
    {
        public int Version;
        public delegate* unmanaged[Cdecl]<FileWrite*, void*, uint, int> WriteBlock;
        public nint Target;
    }

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDF_InitLibrary();

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDF_LoadMemDocument64(void* data, nuint size, string? password);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDF_CreateNewDocument();

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDF_CloseDocument(nint document);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint FPDF_GetLastError();

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint FPDF_GetDocPermissions(nint document);

    /// <summary>암호화되지 않은 문서는 -1을 돌려준다.</summary>
    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDF_GetSecurityHandlerRevision(nint document);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDF_GetPageCount(nint document);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDF_GetPageSizeByIndexF(nint document, int index, SizeF* size);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDF_LoadPage(nint document, int index);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDF_ClosePage(nint page);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFPage_New(nint document, int index, double width, double height);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFBitmap_CreateEx(int width, int height, int format, void* firstScan, int stride);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFBitmap_FillRect(nint bitmap, int left, int top, int width, int height, uint color);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDFBitmap_Destroy(nint bitmap);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDF_RenderPageBitmap(
        nint bitmap, nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFDOC_InitFormFillEnvironment(nint document, void* formInfo);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDFDOC_ExitFormFillEnvironment(nint form);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDF_SetFormFieldHighlightAlpha(nint form, byte alpha);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FORM_OnAfterLoadPage(nint page, nint form);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FORM_OnBeforeClosePage(nint page, nint form);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDF_FFLDraw(
        nint form, nint bitmap, nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDF_SaveAsCopy(nint document, FileWrite* writer, uint flags);

    // ---- 페이지 편집 ----

    /// <summary>픽셀당 3바이트 BGR. (FPDFBitmap_BGR)</summary>
    internal const int BitmapBgr = 2;
    /// <summary>픽셀당 4바이트 BGRA. (FPDFBitmap_BGRA)</summary>
    internal const int BitmapBgra = 4;

    /// <summary>FS_RECTF. 필드 순서가 왼쪽, 위, 오른쪽, 아래다.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct RectF
    {
        public float Left;
        public float Top;
        public float Right;
        public float Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct Matrix
    {
        public float A;
        public float B;
        public float C;
        public float D;
        public float E;
        public float F;
    }

    /// <summary>FPDF_FILEACCESS. 메모리에 있는 데이터를 읽게 한다.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct FileAccess
    {
        public uint Length;
        public delegate* unmanaged[Cdecl]<void*, uint, byte*, uint, int> GetBlock;
        public void* Parameter;
    }

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDF_ImportPagesByIndex(nint target, nint source, int* indices, uint count, int insertAt);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDF_MovePages(nint document, int* indices, uint count, int destination);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDFPage_Delete(nint document, int index);

    /// <summary>시계 방향으로 90°씩 돌린 횟수(0~3).</summary>
    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPage_GetRotation(nint page);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDFPage_SetRotation(nint page, int rotation);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDFPage_SetMediaBox(nint page, float left, float bottom, float right, float top);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDFPage_SetCropBox(nint page, float left, float bottom, float right, float top);

    /// <summary>용지 영역과 표시 영역이 겹치는 부분. 상위 노드에서 물려받은 값도 반영된다.</summary>
    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDF_GetPageBoundingBox(nint page, RectF* box);

    /// <summary>주석과 양식을 페이지 내용으로 합친다. 0이면 실패다.</summary>
    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPage_Flatten(nint page, int usage);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPage_TransFormWithClip(nint page, Matrix* matrix, RectF* clip);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPage_GenerateContent(nint page);

    /// <summary>성공하든 실패하든 개체의 소유권이 넘어간다.</summary>
    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPage_InsertObject(nint page, nint pageObject);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFPageObj_NewImageObj(nint document);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDFPageObj_Destroy(nint pageObject);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFImageObj_LoadJpegFileInline(nint* pages, int count, nint image, FileAccess* file);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFImageObj_SetBitmap(nint* pages, int count, nint image, nint bitmap);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFImageObj_SetMatrix(nint image, double a, double b, double c, double d, double e, double f);
}
