using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PDFEditor.Pdfium;

/// <summary>암호가 없거나 틀려서 문서를 열 수 없다.</summary>
public sealed class PdfPasswordException() : Exception("PDF를 열려면 암호가 필요합니다.");

/// <summary>PDFium으로 연 문서. 모든 메서드는 어느 스레드에서나 부를 수 있다.</summary>
public sealed partial class PdfDocument : IDisposable
{
    /// <summary>새 문서의 용지 크기(A4, pt). 맥용과 같은 값이다.</summary>
    public static readonly Size BlankPageSize = new(595, 842);

    /// <summary>화면용 그리기는 한 번에 하나만 실행한다. 기다리는 동안 취소된 요청은 그리지 않고 버려진다.</summary>
    private static readonly SemaphoreSlim RenderGate = new(1, 1);

    private readonly PdfDocumentHandle _handle;

    /// <summary>저장할 때 사본을 다시 열기 위해 문서가 열려 있는 동안만 메모리에 둔다.</summary>
    private readonly string? _password;

    private PdfDocument(PdfDocumentHandle handle, string? password)
    {
        _handle = handle;
        _password = password;
        IsEncrypted = NativeMethods.FPDF_GetSecurityHandlerRevision(handle.Document) >= 0;
        // 새로 만든 문서는 PDFium이 권한을 0으로 알려 주므로 암호화된 문서에서만 읽는다.
        Permissions = IsEncrypted ? NativeMethods.FPDF_GetDocPermissions(handle.Document) : uint.MaxValue;
        PageSizes = ReadPageSizes(handle.Document);
        Pages = [.. PageSizes.Select((size, index) => new PageContent(this, index, default, size))];
        _originalBoxes = new PageBoxes?[PageCount];
        _originalTurns = new int?[PageCount];
        _applied = new PageGeometry[PageCount];
        _facts = new PageFacts?[PageCount];
        _shownAnnotations = new IReadOnlyList<Annotation>?[PageCount];
    }

    /// <summary>화면에 보이는 방향(회전·자르기 반영)의 페이지 크기(pt).</summary>
    public IReadOnlyList<Size> PageSizes { get; }

    public int PageCount => PageSizes.Count;

    /// <summary>파일에 있는 그대로의 페이지들.</summary>
    public IReadOnlyList<PageContent> Pages { get; }

    /// <summary>암호를 입력해야 열 수 있는 문서인가.</summary>
    public bool RequiresPassword => !string.IsNullOrEmpty(_password);

    public bool IsEncrypted { get; }

    /// <summary>PDF 표준의 권한 비트. 제한이 없거나 소유자 암호로 열었으면 모든 비트가 켜져 있다.</summary>
    public uint Permissions { get; }

    private const uint ModifyBit = 1 << 3;
    private const uint AnnotateBit = 1 << 5;
    private const uint AssembleBit = 1 << 10;

    /// <summary>페이지를 넣고 빼고 돌리고 옮길 수 있는가.</summary>
    public bool CanAssemble => (Permissions & (ModifyBit | AssembleBit)) != 0;

    /// <summary>자르기처럼 페이지 자체를 바꿀 수 있는가.</summary>
    public bool CanModify => (Permissions & ModifyBit) != 0;

    /// <summary>페이지 구성이나 주석을 바꿀 수 없게 제한된 문서인가.</summary>
    public bool IsEditingRestricted => !CanAssemble || (Permissions & AnnotateBit) == 0;

    /// <exception cref="PdfPasswordException">암호가 필요하거나 틀렸다.</exception>
    /// <exception cref="InvalidDataException">PDF가 아니거나 손상됐거나 페이지가 없다.</exception>
    public static PdfDocument Open(byte[] data, string? password = null)
    {
        ArgumentNullException.ThrowIfNull(data);
        lock (PdfiumLibrary.Sync)
        {
            PdfiumLibrary.EnsureInitialized();
            if (PdfDocumentHandle.Load(data, password, out uint error) is not { } handle)
            {
                if (error == NativeMethods.ErrorPassword) throw new PdfPasswordException();
                throw new InvalidDataException("PDF 파일을 열 수 없습니다.");
            }
            var document = new PdfDocument(handle, password);
            if (document.PageCount > 0) return document;
            document.Dispose();
            throw new InvalidDataException("페이지가 없는 PDF입니다.");
        }
    }

    private static unsafe Size[] ReadPageSizes(nint document)
    {
        var sizes = new Size[Math.Max(NativeMethods.FPDF_GetPageCount(document), 0)];
        for (int index = 0; index < sizes.Length; index++)
        {
            NativeMethods.SizeF size;
            bool isRead = NativeMethods.FPDF_GetPageSizeByIndexF(document, index, &size) != 0;
            // 손상된 페이지도 자리를 차지해야 페이지 번호가 밀리지 않는다.
            sizes[index] = isRead && size.Width > 0 && size.Height > 0 ? new Size(size.Width, size.Height) : BlankPageSize;
        }
        return sizes;
    }

    /// <summary>
    /// 페이지를 <paramref name="fullWidth"/> × <paramref name="fullHeight"/> 픽셀로 봤을 때의 <paramref name="region"/> 부분을 그린다.
    /// 문서가 닫혔거나 페이지를 읽을 수 없으면 null.
    /// </summary>
    public unsafe BitmapSource? Render(
        int pageIndex, int fullWidth, int fullHeight, Int32Rect region, PageGeometry geometry = default, IReadOnlyList<Annotation>? annotations = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(region.Width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(region.Height);
        int stride = checked(region.Width * 4);
        var pixels = GC.AllocateUninitializedArray<byte>(checked(stride * region.Height));
        lock (PdfiumLibrary.Sync)
        {
            if (_handle.IsClosed) return null;
            try
            {
                Apply(pageIndex, geometry);
                ShowAnnotations(pageIndex, annotations);
            }
            catch (InvalidDataException)
            {
                // 손상되어 읽을 수 없는 페이지는 빈 종이로 보인다.
                return null;
            }
            nint page = NativeMethods.FPDF_LoadPage(_handle.Document, pageIndex);
            if (page == 0) return null;
            nint form = _handle.Form;
            if (form != 0) NativeMethods.FORM_OnAfterLoadPage(page, form);
            try
            {
                fixed (byte* buffer = pixels)
                {
                    nint bitmap = NativeMethods.FPDFBitmap_CreateEx(
                        region.Width, region.Height, NativeMethods.BitmapBgrx, buffer, stride);
                    if (bitmap == 0) return null;
                    NativeMethods.FPDFBitmap_FillRect(bitmap, 0, 0, region.Width, region.Height, 0xFFFFFFFF);
                    NativeMethods.FPDF_RenderPageBitmap(
                        bitmap, page, -region.X, -region.Y, fullWidth, fullHeight, 0, NativeMethods.RenderAnnotations);
                    if (form != 0)
                    {
                        NativeMethods.FPDF_FFLDraw(
                            form, bitmap, page, -region.X, -region.Y, fullWidth, fullHeight, 0, NativeMethods.RenderAnnotations);
                    }
                    NativeMethods.FPDFBitmap_Destroy(bitmap);
                }
            }
            finally
            {
                if (form != 0) NativeMethods.FORM_OnBeforeClosePage(page, form);
                NativeMethods.FPDF_ClosePage(page);
            }
        }
        var image = BitmapSource.Create(region.Width, region.Height, 96, 96, PixelFormats.Bgr32, null, pixels, stride);
        // 고정(Freeze)해야 만든 스레드가 아닌 UI 스레드에서 쓸 수 있다.
        image.Freeze();
        return image;
    }

    /// <summary>백그라운드에서 그린다. 취소하면 <see cref="OperationCanceledException"/>이 발생한다.</summary>
    public async Task<BitmapSource?> RenderAsync(
        int pageIndex, int fullWidth, int fullHeight, Int32Rect region, CancellationToken cancellationToken,
        PageGeometry geometry = default, IReadOnlyList<Annotation>? annotations = null)
    {
        await RenderGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Render(pageIndex, fullWidth, fullHeight, region, geometry, annotations), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            RenderGate.Release();
        }
    }

    /// <summary>저장할 PDF 데이터를 만든다. 암호로 보호된 문서는 원래 암호와 제한을 그대로 유지한다.</summary>
    public unsafe byte[] ToBytes()
    {
        using var stream = new MemoryStream();
        var target = GCHandle.Alloc(stream);
        try
        {
            var writer = new NativeMethods.FileWrite
            {
                Version = 1,
                WriteBlock = &WriteBlock,
                Target = GCHandle.ToIntPtr(target),
            };
            lock (PdfiumLibrary.Sync)
            {
                ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
                if (NativeMethods.FPDF_SaveAsCopy(_handle.Document, &writer, 0) == 0)
                {
                    throw new IOException("PDF 데이터를 만들 수 없습니다.");
                }
            }
        }
        finally
        {
            target.Free();
        }
        byte[] result = stream.ToArray();
        FixValues(result);
        return result;
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int WriteBlock(NativeMethods.FileWrite* self, void* data, uint size)
    {
        try
        {
            if (GCHandle.FromIntPtr(self->Target).Target is not Stream stream) return 0;
            stream.Write(new ReadOnlySpan<byte>(data, checked((int)size)));
            return 1;
        }
        catch (Exception)
        {
            // 예외가 네이티브 코드로 넘어가면 프로세스가 종료된다. 0을 돌려주면 저장 실패로 처리된다.
            return 0;
        }
    }

    public void Dispose() => _handle.Dispose();
}
