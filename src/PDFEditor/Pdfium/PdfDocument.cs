using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PDFEditor.Pdfium;

/// <summary>암호가 없거나 틀려서 문서를 열 수 없다.</summary>
public sealed class PdfPasswordException() : Exception("PDF를 열려면 암호가 필요합니다.");

/// <summary>다음에 저장할 때 적용할 암호 변경.</summary>
/// <param name="New">새 암호. null이면 암호와 제한을 푼다.</param>
public sealed record PasswordChange(string? New)
{
    public const int MaximumLength = 32;

    /// <summary>어느 앱에서나 똑같이 입력할 수 있는 암호인가. 한글은 앱마다 다르게 저장해 열리지 않을 수 있다.</summary>
    public static bool IsAllowed(string password) => password.Length is > 0 and <= MaximumLength && password.All(letter => letter is >= ' ' and <= '~');

    /// <summary>기록이나 오류 메시지에 암호가 남지 않게 한다.</summary>
    public override string ToString() => New is null ? "암호 해제" : "암호 변경";
}

/// <summary>PDFium으로 연 문서. 모든 메서드는 어느 스레드에서나 부를 수 있다.</summary>
public sealed partial class PdfDocument : IDisposable
{
    /// <summary>새 문서의 용지 크기(A4, pt). 맥용과 같은 값이다.</summary>
    public static readonly Size BlankPageSize = new(595, 842);

    /// <summary>화면용 그리기는 한 번에 하나만 실행한다. 기다리는 동안 취소된 요청은 그리지 않고 버려진다.</summary>
    private static readonly SemaphoreSlim RenderGate = new(1, 1);

    private PdfDocumentHandle _handle;

    /// <summary>저장할 때 사본을 다시 열기 위해 문서가 열려 있는 동안만 메모리에 둔다.</summary>
    private string? _password;

    private PdfDocument(PdfDocumentHandle handle, string? password)
    {
        _handle = handle;
        _password = password;
        IsEncrypted = NativeMethods.FPDF_GetSecurityHandlerRevision(handle.Document) >= 0;
        // 새로 만든 문서는 PDFium이 권한을 0으로 알려 주므로 암호화된 문서에서만 읽는다.
        Permissions = IsEncrypted ? NativeMethods.FPDF_GetDocPermissions(handle.Document) : uint.MaxValue;
        PageSizes = ReadPageSizes(handle.Document);
        Outline = ReadOutline(handle.Document);
        Pages = [.. PageSizes.Select((size, index) => new PageContent(this, index, default, size))];
        _originalBoxes = new PageBoxes?[PageCount];
        _originalTurns = new int?[PageCount];
        _applied = new PageGeometry[PageCount];
        _facts = new PageFacts?[PageCount];
        _texts = new WeakReference<PageText>?[PageCount];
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
    public uint Permissions { get; private set; }

    private const uint PrintBit = 1 << 2;
    private const uint ModifyBit = 1 << 3;
    private const uint AnnotateBit = 1 << 5;
    private const uint AssembleBit = 1 << 10;
    /// <summary>표준이 정한 권한 비트 전체(3~6, 9, 11, 12). 10번은 이제 쓰지 않는다.</summary>
    private const uint AllBits = 0xD3C;

    public bool CanPrint => (Permissions & PrintBit) != 0;

    /// <summary>페이지를 넣고 빼고 돌리고 옮길 수 있는가.</summary>
    public bool CanAssemble => (Permissions & (ModifyBit | AssembleBit)) != 0;

    /// <summary>자르기처럼 페이지 자체를 바꿀 수 있는가.</summary>
    public bool CanModify => (Permissions & ModifyBit) != 0;

    /// <summary>제한이 하나라도 있어, 암호를 바꾸거나 풀려면 소유자 암호를 확인해야 하는가.</summary>
    public bool IsOwnerRequired => IsEncrypted && (Permissions & AllBits) != AllBits;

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

    /// <summary>소유자 암호로 다시 열어 제한을 푼다. 이미 만든 페이지와 읽어 둔 정보는 그대로 쓸 수 있다.</summary>
    /// <returns>소유자 암호가 아니면 false.</returns>
    internal bool Unlock(string ownerPassword)
    {
        lock (PdfiumLibrary.Sync)
        {
            ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
            if (_handle.Data is not { } data || PdfDocumentHandle.Load(data, ownerPassword, out _) is not { } opened) return false;
            uint permissions = NativeMethods.FPDF_GetDocPermissions(opened.Document);
            if ((permissions & AllBits) != AllBits)
            {
                opened.Dispose();
                return false;
            }
            var previous = _handle;
            _handle = opened;
            _password = ownerPassword;
            Permissions = permissions;
            // 새로 연 문서에는 화면용 변경이 아직 적용되지 않았다.
            Array.Clear(_applied);
            Array.Clear(_shownAnnotations);
            _filled.Clear();
            _isFormTouched = false;
            previous.Dispose();
            return true;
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
        int pageIndex, int fullWidth, int fullHeight, Int32Rect region, PageGeometry geometry = default,
        IReadOnlyList<Annotation>? annotations = null, IReadOnlyDictionary<string, FieldValue>? fields = null)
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
                Fill(pageIndex, fields);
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
        PageGeometry geometry = default, IReadOnlyList<Annotation>? annotations = null, IReadOnlyDictionary<string, FieldValue>? fields = null)
    {
        await RenderGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            return await Task.Run(() => Render(pageIndex, fullWidth, fullHeight, region, geometry, annotations, fields), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            RenderGate.Release();
        }
    }

    /// <summary>프린터 같은 Windows 그리기 대상(HDC)에 페이지를 그린다. 주석과 양식 값도 함께 그린다.</summary>
    /// <param name="turns">시계 방향으로 돌릴 횟수(90° 단위). 너비와 높이는 돌린 뒤의 크기다.</param>
    internal void DrawOn(nint device, int pageIndex, int x, int y, int width, int height, int turns)
    {
        lock (PdfiumLibrary.Sync)
        {
            ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
            nint page = NativeMethods.FPDF_LoadPage(_handle.Document, pageIndex);
            // 읽을 수 없는 페이지는 화면처럼 빈 종이로 둔다.
            if (page == 0) return;
            NativeMethods.FPDF_RenderPage(device, page, x, y, width, height, turns, NativeMethods.RenderAnnotations | NativeMethods.RenderForPrinting);
            NativeMethods.FPDF_ClosePage(page);
        }
    }

    /// <summary>저장할 PDF 데이터를 만든다. 암호로 보호된 문서는 원래 암호와 제한을 그대로 유지한다.</summary>
    /// <param name="removesSecurity">암호와 제한을 풀어 저장한다.</param>
    public unsafe byte[] ToBytes(bool removesSecurity = false)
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
                if (NativeMethods.FPDF_SaveAsCopy(_handle.Document, &writer, removesSecurity ? NativeMethods.SaveWithoutSecurity : 0) == 0)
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
