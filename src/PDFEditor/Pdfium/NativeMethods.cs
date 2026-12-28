using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace PDFEditor.Pdfium;

/// <summary>PDFium C API 중 이 앱이 쓰는 함수. PDFium은 스레드 안전하지 않으므로 <see cref="PdfiumLibrary.Sync"/>를 잡고 부른다.</summary>
internal static unsafe partial class NativeMethods
{
    private const string Library = "pdfium";

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPage_CountObjects(nint page);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFPage_GetObject(nint page, int index);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFFormObj_CountObjects(nint formObject);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFFormObj_GetObject(nint formObject, uint index);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDF_GetFormType(nint document);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_GetFontSize(nint form, nint annotation, float* value);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FORM_OnChar(nint form, nint page, int character, int modifiers);

    internal const uint ErrorPassword = 4;
    internal const uint SaveWithoutSecurity = 3;
    /// <summary>주석을 함께 그린다. (FPDF_ANNOT)</summary>
    internal const int RenderAnnotations = 0x01;
    internal const int RenderForPrinting = 0x800;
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

    // ---- 주석 ----

    internal const int AnnotationText = 1;
    internal const int AnnotationLink = 2;
    internal const int AnnotationFreeText = 3;
    internal const int AnnotationSquare = 5;
    internal const int AnnotationCircle = 6;
    internal const int AnnotationHighlight = 9;
    internal const int AnnotationUnderline = 10;
    internal const int AnnotationSquiggly = 11;
    internal const int AnnotationStrikeOut = 12;
    internal const int AnnotationStamp = 13;
    internal const int AnnotationInk = 15;
    internal const int AnnotationPopup = 16;
    internal const int AnnotationWidget = 20;

    internal const int AnnotationHidden = 1 << 1;
    internal const int AnnotationPrint = 1 << 2;

    internal const int PathObject = 2;
    internal const int ImageObject = 3;
    /// <summary>다른 개체들을 담은 개체. (FPDF_PAGEOBJ_FORM)</summary>
    internal const int FormObject = 5;
    /// <summary>알파를 미리 곱한 BGRA. (FPDFBitmap_BGRA_Premul)</summary>
    internal const int BitmapBgraPremultiplied = 5;

    [StructLayout(LayoutKind.Sequential)]
    internal struct PointF
    {
        public float X;
        public float Y;
    }

    /// <summary>FS_QUADPOINTSF.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct QuadF
    {
        public float X1;
        public float Y1;
        public float X2;
        public float Y2;
        public float X3;
        public float Y3;
        public float X4;
        public float Y4;
    }
    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPage_GetAnnotCount(nint page);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFPage_GetAnnot(nint page, int index);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPage_GetAnnotIndex(nint page, nint annotation);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFPage_CreateAnnot(nint page, int subtype);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDFPage_CloseAnnot(nint annotation);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPage_RemoveAnnot(nint page, int index);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_GetSubtype(nint annotation);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_GetFlags(nint annotation);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_SetFlags(nint annotation, int flags);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_GetRect(nint annotation, RectF* rect);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_SetRect(nint annotation, RectF* rect);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_HasKey(nint annotation, string key);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFAnnot_GetLinkedAnnot(nint annotation, string key);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint FPDFAnnot_GetStringValue(nint annotation, string key, char* buffer, uint bytes);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_SetStringValue(nint annotation, string key, [MarshalAs(UnmanagedType.LPWStr)] string value);

    [LibraryImport(Library, StringMarshalling = StringMarshalling.Utf8)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_GetNumberValue(nint annotation, string key, float* value);

    /// <summary>주석의 모양을 그리기 명령으로 지정한다. null이면 모양을 지운다.</summary>
    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_SetAP(nint annotation, int mode, [MarshalAs(UnmanagedType.LPWStr)] string? operators);

    /// <summary>type은 0이 테두리, 1이 안쪽이다. 모양이 있는 주석에서는 실패한다.</summary>
    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_GetColor(nint annotation, int type, uint* r, uint* g, uint* b, uint* a);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_SetColor(nint annotation, int type, uint r, uint g, uint b, uint a);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_GetBorder(nint annotation, float* horizontalRadius, float* verticalRadius, float* width);

    /// <summary>선 굵기를 바꾸고 모양을 지운다.</summary>
    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_SetBorder(nint annotation, float horizontalRadius, float verticalRadius, float width);

    /// <summary>손글씨와 스탬프의 모양에 개체를 더한다. 성공하면 개체의 소유권이 넘어간다.</summary>
    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_AppendObject(nint annotation, nint pageObject);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_GetObjectCount(nint annotation);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFAnnot_GetObject(nint annotation, int index);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_AddInkStroke(nint annotation, PointF* points, nuint count);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint FPDFAnnot_GetInkListCount(nint annotation);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint FPDFAnnot_GetInkListPath(nint annotation, uint index, PointF* points, uint count);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nuint FPDFAnnot_CountAttachmentPoints(nint annotation);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_GetAttachmentPoints(nint annotation, nuint index, QuadF* quad);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_AppendAttachmentPoints(nint annotation, QuadF* quad);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFPageObj_CreateNewPath(float x, float y);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPageObj_GetType(nint pageObject);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPageObj_GetMatrix(nint pageObject, Matrix* matrix);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPageObj_SetMatrix(nint pageObject, Matrix* matrix);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPageObj_GetStrokeWidth(nint pageObject, float* width);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPageObj_SetStrokeWidth(nint pageObject, float width);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPageObj_SetStrokeColor(nint pageObject, uint r, uint g, uint b, uint a);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPageObj_SetFillColor(nint pageObject, uint r, uint g, uint b, uint a);

    /// <summary>0은 자른 끝, 1은 둥근 끝이다.</summary>
    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPageObj_SetLineCap(nint pageObject, int cap);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPageObj_SetLineJoin(nint pageObject, int join);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPath_MoveTo(nint path, float x, float y);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPath_LineTo(nint path, float x, float y);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPath_BezierTo(nint path, float x1, float y1, float x2, float y2, float x3, float y3);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPath_Close(nint path);

    /// <summary>fillMode는 0이 없음, 2가 겹친 곳도 채움이다.</summary>
    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFPath_SetDrawMode(nint path, int fillMode, int stroke);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFImageObj_GetImagePixelSize(nint image, uint* width, uint* height);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFImageObj_GetRenderedBitmap(nint document, nint page, nint image);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFBitmap_GetFormat(nint bitmap);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFBitmap_GetWidth(nint bitmap);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFBitmap_GetHeight(nint bitmap);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFBitmap_GetStride(nint bitmap);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFBitmap_GetBuffer(nint bitmap);

    // ---- 본문 글자 ----

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFText_CountChars(nint text);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDFText_ClosePage(nint text);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFText_LoadPage(nint page);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint FPDFText_GetUnicode(nint text, int index);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFText_GetLooseCharBox(nint text, int index, RectF* box);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFText_IsGenerated(nint text, int index);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial float FPDFText_GetCharAngle(nint text, int index);

    // ---- 목차 ----

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFBookmark_GetFirstChild(nint document, nint bookmark);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFBookmark_GetNextSibling(nint document, nint bookmark);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint FPDFBookmark_GetTitle(nint bookmark, char* buffer, uint bytes);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFBookmark_GetCount(nint bookmark);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFBookmark_GetDest(nint document, nint bookmark);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFBookmark_GetAction(nint bookmark);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial nint FPDFAction_GetDest(nint document, nint action);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint FPDFAction_GetURIPath(nint document, nint action, byte* buffer, uint bytes);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFDest_GetDestPageIndex(nint document, nint destination);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFDest_GetLocationInPage(nint destination, int* hasX, int* hasY, int* hasZoom, float* x, float* y, float* zoom);

    // ---- 양식 ----

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_GetFormFieldType(nint form, nint annotation);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_GetFormFieldFlags(nint form, nint annotation);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint FPDFAnnot_GetFormFieldName(nint form, nint annotation, char* buffer, uint bytes);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint FPDFAnnot_GetFormFieldAlternateName(nint form, nint annotation, char* buffer, uint bytes);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint FPDFAnnot_GetFormFieldValue(nint form, nint annotation, char* buffer, uint bytes);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_GetOptionCount(nint form, nint annotation);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial uint FPDFAnnot_GetOptionLabel(nint form, nint annotation, int index, char* buffer, uint bytes);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_IsOptionSelected(nint form, nint annotation, int index);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FPDFAnnot_IsChecked(nint form, nint annotation);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FORM_SetFocusedAnnot(nint form, nint annotation);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FORM_SelectAllText(nint form, nint page);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FORM_ReplaceSelection(nint form, nint page, [MarshalAs(UnmanagedType.LPWStr)] string text);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FORM_ForceToKillFocus(nint form);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FORM_SetIndexSelected(nint form, nint page, int index, int selected);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FORM_OnLButtonDown(nint form, nint page, int modifiers, double x, double y);

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial int FORM_OnLButtonUp(nint form, nint page, int modifiers, double x, double y);

    // ---- 인쇄 ----

    [LibraryImport(Library)]
    [UnmanagedCallConv(CallConvs = [typeof(CallConvCdecl)])]
    internal static partial void FPDF_RenderPage(nint deviceContext, nint page, int startX, int startY, int sizeX, int sizeY, int rotate, int flags);
}
