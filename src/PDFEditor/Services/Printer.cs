using System.ComponentModel;
using System.IO;
using System.Printing;
using System.Printing.Interop;
using System.Runtime.InteropServices;
using System.Windows.Controls;
using PDFEditor.Pdfium;

namespace PDFEditor.Services;

/// <summary>인쇄 창에서 고른 프린터와 설정.</summary>
/// <param name="DeviceMode">드라이버에 넘길 설정(DEVMODE).</param>
/// <param name="First">0부터 시작하는 첫 페이지.</param>
/// <param name="Output">인쇄 결과를 받을 파일. null이면 프린터가 정한 곳으로 보낸다.</param>
public sealed record PrintJob(string Printer, byte[] DeviceMode, string Title, int First, int Count, int Copies, bool IsCollated, string? Output = null);

/// <summary>PDFium이 프린터에 직접 그리게 해, 글자와 선을 그림으로 바꾸지 않고 인쇄한다.</summary>
public static unsafe partial class Printer
{
    private const int FieldsOffset = 72;
    private const int CopiesOffset = 86;
    private const int CopiesField = 0x100;

    /// <summary>프린터와 범위를 묻는다. 취소하면 null.</summary>
    /// <param name="isLandscape">첫 페이지가 가로로 긴가. 용지 방향의 처음 값이 된다.</param>
    /// <exception cref="PrintSystemException">프린터를 쓸 수 없다.</exception>
    public static PrintJob? Ask(string title, int pageCount, int currentPage, bool isLandscape)
    {
        var dialog = new PrintDialog
        {
            UserPageRangeEnabled = pageCount > 1,
            CurrentPageEnabled = true,
            MinPage = 1,
            MaxPage = (uint)pageCount,
        };
        dialog.PrintTicket.PageOrientation = isLandscape ? PageOrientation.Landscape : PageOrientation.Portrait;
        if (dialog.ShowDialog() != true) return null;
        var (first, last) = dialog.PageRangeSelection switch
        {
            PageRangeSelection.CurrentPage => (currentPage, currentPage),
            PageRangeSelection.UserPages => (dialog.PageRange.PageFrom - 1, dialog.PageRange.PageTo - 1),
            _ => (0, pageCount - 1),
        };
        first = Math.Clamp(first, 0, pageCount - 1);
        return CreateJob(dialog.PrintQueue, dialog.PrintTicket, title, first, Math.Clamp(last, first, pageCount - 1) - first + 1);
    }

    internal static PrintJob CreateJob(PrintQueue queue, PrintTicket ticket, string title, int first, int count, string? output = null)
    {
        using var converter = new PrintTicketConverter(queue.FullName, PrintTicketConverter.MaxPrintSchemaVersion);
        byte[] mode = converter.ConvertPrintTicketToDevMode(ticket, BaseDevModeType.UserDefault);
        int copies = Math.Max(ticket.CopyCount ?? 1, 1);
        // 드라이버가 여러 부를 직접 뽑지 못하면 그만큼 되풀이해 보낸다.
        if (copies > 1 && DeviceCapabilitiesW(queue.FullName, null, 18, 0, 0) < copies)
        {
            BitConverter.TryWriteBytes(mode.AsSpan(CopiesOffset), (short)1);
            BitConverter.TryWriteBytes(mode.AsSpan(FieldsOffset), BitConverter.ToInt32(mode, FieldsOffset) | CopiesField);
        }
        else
        {
            copies = 1;
        }
        return new PrintJob(queue.FullName, mode, title, first, count, copies, ticket.Collation != Collation.Uncollated, output);
    }

    /// <summary>인쇄를 마칠 때까지 기다린다. 시간이 걸리므로 UI 스레드에서 부르지 않는다.</summary>
    /// <returns>프린터가 띄운 창(PDF로 인쇄할 파일 이름 등)에서 취소하면 false.</returns>
    /// <exception cref="IOException">프린터가 거부했다.</exception>
    public static bool Print(PdfDocument document, PrintJob job)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(job);
        nint device;
        fixed (byte* mode = job.DeviceMode) device = CreateDCW(null, job.Printer, null, mode);
        if (device == 0) throw Failed();
        try
        {
            fixed (char* title = job.Title, output = job.Output)
            {
                var info = new DocumentInfo { Size = sizeof(DocumentInfo), Name = title, Output = output };
                if (StartDocW(device, &info) <= 0)
                {
                    const int cancelled = 1223;
                    return Marshal.GetLastPInvokeError() == cancelled ? false : throw Failed();
                }
            }
            try
            {
                foreach (int page in Sequence(job)) PrintPage(device, document, page);
            }
            catch
            {
                // 일부만 인쇄된 작업이 대기열에 남지 않게 한다.
                _ = AbortDoc(device);
                throw;
            }
            if (EndDoc(device) <= 0) throw Failed();
            return true;
        }
        finally
        {
            _ = DeleteDC(device);
        }
    }

    private static IOException Failed() => new($"인쇄하지 못했습니다.\n{new Win32Exception(Marshal.GetLastPInvokeError()).Message}");

    internal static IEnumerable<int> Sequence(PrintJob job)
    {
        var pages = Enumerable.Range(job.First, job.Count);
        return job.IsCollated
            ? Enumerable.Range(0, job.Copies).SelectMany(_ => pages)
            : pages.SelectMany(page => Enumerable.Repeat(page, job.Copies));
    }

    private static void PrintPage(nint device, PdfDocument document, int page)
    {
        if (StartPage(device) <= 0) throw Failed();
        double dpiX = GetDeviceCaps(device, 88), dpiY = GetDeviceCaps(device, 90);
        var printable = new System.Windows.Size(GetDeviceCaps(device, 8) / dpiX * 72, GetDeviceCaps(device, 10) / dpiY * 72);
        var (x, y, width, height, isTurned) = Place(document.PageSizes[page], printable);
        document.DrawOn(device, page, (int)Math.Round(x / 72 * dpiX), (int)Math.Round(y / 72 * dpiY),
            Math.Max((int)Math.Round(width / 72 * dpiX), 1), Math.Max((int)Math.Round(height / 72 * dpiY), 1), isTurned ? 1 : 0);
        if (EndPage(device) <= 0) throw Failed();
    }

    /// <summary>용지의 인쇄할 수 있는 영역 가운데에 놓는다. 방향이 다르면 돌리고, 크면 줄이고, 작으면 원래 크기로 둔다.</summary>
    internal static (double X, double Y, double Width, double Height, bool IsTurned) Place(System.Windows.Size page, System.Windows.Size printable)
    {
        bool isTurned = page.Width > page.Height != printable.Width > printable.Height && page.Width != page.Height;
        var (width, height) = isTurned ? (page.Height, page.Width) : (page.Width, page.Height);
        double scale = Math.Min(1, Math.Min(printable.Width / width, printable.Height / height));
        width *= scale;
        height *= scale;
        return ((printable.Width - width) / 2, (printable.Height - height) / 2, width, height, isTurned);
    }

    // ---- Win32 ----

    [StructLayout(LayoutKind.Sequential)]
    private struct DocumentInfo
    {
        public int Size;
        public char* Name;
        public char* Output;
        public char* DataType;
        public uint Type;
    }

    [LibraryImport("gdi32", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint CreateDCW(string? driver, string device, string? port, byte* mode);

    [LibraryImport("gdi32")]
    private static partial int DeleteDC(nint device);

    [LibraryImport("gdi32", SetLastError = true)]
    private static partial int StartDocW(nint device, DocumentInfo* info);

    [LibraryImport("gdi32", SetLastError = true)]
    private static partial int EndDoc(nint device);

    [LibraryImport("gdi32")]
    private static partial int AbortDoc(nint device);

    [LibraryImport("gdi32", SetLastError = true)]
    private static partial int StartPage(nint device);

    [LibraryImport("gdi32", SetLastError = true)]
    private static partial int EndPage(nint device);

    [LibraryImport("gdi32")]
    private static partial int GetDeviceCaps(nint device, int index);

    [LibraryImport("winspool.drv", StringMarshalling = StringMarshalling.Utf16)]
    private static partial int DeviceCapabilitiesW(string device, string? port, ushort capability, nint output, nint mode);
}
