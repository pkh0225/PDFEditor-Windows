using System.IO;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PDFEditor.Pdfium;

/// <summary>페이지를 복사하고 고쳐 새 문서를 만드는 기능.</summary>
public sealed partial class PdfDocument
{
    /// <summary>파일에 적힌 원래 값. 처음 필요할 때 읽는다.</summary>
    private readonly PageBoxes?[] _originalBoxes;
    private readonly int?[] _originalTurns;
    /// <summary>PDFium 문서에 지금 적용되어 있는 변경.</summary>
    private readonly PageGeometry[] _applied;

    // ---- 회전과 영역 ----

    /// <summary>원본의 용지·표시 영역과 회전을 읽는다.</summary>
    internal unsafe PageBoxes ReadBoxes(int index)
    {
        lock (PdfiumLibrary.Sync)
        {
            ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
            if (_originalBoxes[index] is { } known) return known;
            nint page = LoadPage(index);
            try
            {
                int turns = _originalTurns[index] ??= NativeMethods.FPDFPage_GetRotation(page);
                var crop = BoundingBox(page);
                // 용지 영역은 상위 노드에서 물려받을 수 있어 직접 읽히지 않을 때가 있다.
                // 표시 영역을 아주 크게 잡으면 겹치는 부분이 곧 용지 영역이다.
                NativeMethods.FPDFPage_SetCropBox(page, -1_000_000, -1_000_000, 1_000_000, 1_000_000);
                var media = BoundingBox(page);
                SetCropBox(page, crop);
                return _originalBoxes[index] = new PageBoxes(media, crop, turns);
            }
            finally
            {
                NativeMethods.FPDF_ClosePage(page);
            }
        }
    }

    private nint LoadPage(int index)
    {
        nint page = NativeMethods.FPDF_LoadPage(_handle.Document, index);
        return page != 0 ? page : throw new InvalidDataException($"{index + 1}번 페이지를 읽을 수 없습니다.");
    }

    private static unsafe PdfRect BoundingBox(nint page)
    {
        NativeMethods.RectF box;
        if (NativeMethods.FPDF_GetPageBoundingBox(page, &box) == 0) throw new InvalidDataException("페이지 크기를 읽을 수 없습니다.");
        return new PdfRect(box.Left, box.Bottom, box.Right, box.Top);
    }

    private static void SetCropBox(nint page, PdfRect box) =>
        NativeMethods.FPDFPage_SetCropBox(page, (float)box.Left, (float)box.Bottom, (float)box.Right, (float)box.Top);

    private static void SetMediaBox(nint page, PdfRect box) =>
        NativeMethods.FPDFPage_SetMediaBox(page, (float)box.Left, (float)box.Bottom, (float)box.Right, (float)box.Top);

    /// <summary>그리거나 저장하기 전에 페이지의 회전과 영역을 요청한 상태로 맞춘다. 잠금을 잡은 상태에서 부른다.</summary>
    private void Apply(int index, PageGeometry geometry)
    {
        var current = _applied[index];
        if (current == geometry) return;
        bool changesBoxes = current.Media != geometry.Media || current.Crop != geometry.Crop;
        var original = changesBoxes ? ReadBoxes(index) : null;
        nint page = LoadPage(index);
        try
        {
            int turns = _originalTurns[index] ??= NativeMethods.FPDFPage_GetRotation(page);
            NativeMethods.FPDFPage_SetRotation(page, (turns + geometry.Turns) & 3);
            if (original is not null)
            {
                SetMediaBox(page, geometry.Media ?? original.Media);
                SetCropBox(page, geometry.Crop ?? original.Crop);
            }
            _applied[index] = geometry;
        }
        finally
        {
            NativeMethods.FPDF_ClosePage(page);
        }
    }

    // ---- 조립 ----

    /// <summary>
    /// <paramref name="basis"/>의 목차·양식·암호를 유지하면서 페이지 구성을 <paramref name="pages"/>로 바꾼 PDF를 만든다.
    /// 열려 있는 문서는 바뀌지 않는다.
    /// </summary>
    /// <param name="outline">새 목차. null이면 원본의 목차를 그대로 둔다.</param>
    /// <param name="password">새 암호. null이면 원본의 암호를 그대로 둔다.</param>
    /// <exception cref="InvalidDataException">만든 결과가 요청과 다르다.</exception>
    public static byte[] Assemble(
        PdfDocument basis, IReadOnlyList<PageContent> pages, IReadOnlyList<OutlineTarget>? outline = null, PasswordChange? password = null)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(pages);
        if (pages.Count == 0) throw new ArgumentException("페이지가 하나 이상 있어야 합니다.", nameof(pages));
        if (password is not null && basis.IsOwnerRequired) throw new InvalidDataException("암호를 바꾸려면 소유자 암호가 필요합니다.");
        byte[] data = Arrange(basis, pages, password is not null);
        if (outline is null && password is null) return data;

        // PDFium은 목차를 쓰거나 암호를 걸 수 없으므로 저장한 데이터를 직접 고친다.
        if (outline is not null || password?.New is not null)
        {
            var file = new PdfFile(data);
            var current = password is null && basis.IsEncrypted ? PdfSecurity.Open(file, basis._password) : null;
            if (outline is not null) WriteOutline(file, outline, current);
            data = file.Write(password?.New is { } secret ? PdfSecurity.Create(secret) : null);
        }
        Check(data, basis, pages.Count, outline, password);
        return data;
    }

    /// <summary>편집한 내용을 모두 담은 사본을 연다.</summary>
    public static PdfDocument Copy(PdfDocument basis, IReadOnlyList<PageContent> pages) => Open(Assemble(basis, pages), basis._password);

    /// <summary>직접 고친 데이터를 다시 열어 암호, 제한, 페이지, 목차가 요청한 대로인지 확인한다.</summary>
    private static void Check(byte[] data, PdfDocument basis, int pageCount, IReadOnlyList<OutlineTarget>? outline, PasswordChange? password)
    {
        try
        {
            using var saved = Open(data, password is null ? basis._password : password.New);
            bool isExpected = saved.PageCount == pageCount
                && (outline is null || saved.Outline.Select(entry => (entry.Depth, entry.Title)).SequenceEqual(outline.Select(item => (item.Depth, item.Title))))
                && (password is null ? saved.IsEncrypted == basis.IsEncrypted && saved.Permissions == basis.Permissions
                    : saved.IsEncrypted == (password.New is not null) && !saved.IsOwnerRequired);
            if (isExpected && password?.New is not null)
            {
                try
                {
                    Open(data).Dispose();
                    isExpected = false;
                }
                catch (PdfPasswordException)
                {
                    // 암호 없이는 열리지 않아야 맞다.
                }
            }
            if (!isExpected) throw new InvalidDataException("저장할 내용을 확인하지 못해 저장하지 않았습니다.");
        }
        catch (PdfPasswordException ex)
        {
            throw new InvalidDataException("암호가 올바르게 걸리지 않아 저장하지 않았습니다.", ex);
        }
    }

    /// <summary>페이지 구성을 바꾼 데이터를 만든다.</summary>
    private static byte[] Arrange(PdfDocument basis, IReadOnlyList<PageContent> pages, bool removesSecurity)
    {
        lock (PdfiumLibrary.Sync)
        {
            if (basis._isFormTouched)
            {
                using var fresh = basis.Reopen();
                return Arrange(fresh, [.. pages.Select(page => page.Source == basis ? page with { Source = fresh } : page)], removesSecurity);
            }
            foreach (var page in pages) page.Source.Prepare(page);
            bool isSameOrder = pages.Count == basis.PageCount
                && pages.Select((page, index) => page.Source == basis && page.Index == index).All(isSame => isSame);
            byte[] data = basis.ToBytes(removesSecurity);
            if (isSameOrder && pages.All(page => page.Annotations is null)) return data;

            using var work = Open(data, removesSecurity ? null : basis._password);
            // 다른 문서의 페이지는 문서별로 한 번에 가져와야 글꼴 같은 공통 자원이 중복되지 않는다.
            var positions = new int[pages.Count];
            int count = basis.PageCount;
            foreach (var group in pages.Select((page, order) => (page, order)).GroupBy(item => item.page.Source))
            {
                if (group.Key == basis)
                {
                    foreach (var (page, order) in group) positions[order] = page.Index;
                    continue;
                }
                Import(work._handle.Document, group.Key, [.. group.Select(item => item.page.Index)], count);
                foreach (var (_, order) in group) positions[order] = count++;
            }
            for (int order = 0; order < pages.Count; order++) WriteAnnotations(work._handle.Document, positions[order], pages[order]);
            if (isSameOrder) return work.ToBytes();
            MoveToFront(work._handle.Document, positions);
            for (int index = count - 1; index >= pages.Count; index--) RemovePage(work._handle.Document, index);
            return work.ToBytes();
        }
    }

    /// <summary>페이지들을 주석과 함께 복사해, 원본과 관계없이 쓸 수 있는 새 문서로 만든다.</summary>
    public static PdfDocument Copy(IReadOnlyList<PageContent> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);
        var copy = Create(document => CopyInto(document, pages));
        if (pages.All(page => page.Annotations is null)) return copy;
        // 새로 쓴 주석의 숫자 값은 저장한 데이터에서만 바로잡을 수 있으므로 다시 연다.
        using (copy) return Open(copy.ToBytes());
    }

    private static void CopyInto(nint document, IReadOnlyList<PageContent> pages)
    {
        for (int start = 0; start < pages.Count;)
        {
            var source = pages[start].Source;
            int end = start;
            while (end < pages.Count && pages[end].Source == source) source.Prepare(pages[end++]);
            Import(document, source, [.. pages.Skip(start).Take(end - start).Select(page => page.Index)], start);
            start = end;
        }
        for (int order = 0; order < pages.Count; order++) WriteAnnotations(document, order, pages[order]);
    }

    /// <summary>회전·영역을 적용하고, 모양이 없는 양식 칸은 모양을 만들어 둔다. 다른 문서로 옮기면 만들 수 없기 때문이다.</summary>
    private void Prepare(PageContent content)
    {
        ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
        Apply(content.Index, content.Geometry);
        ShowAnnotations(content.Index, null);
        Fill(content.Index, content.Fields);
        if (_handle.Form == 0) return;
        nint page = LoadPage(content.Index);
        NativeMethods.FORM_OnAfterLoadPage(page, _handle.Form);
        NativeMethods.FORM_OnBeforeClosePage(page, _handle.Form);
        NativeMethods.FPDF_ClosePage(page);
    }

    private static unsafe void Import(nint target, PdfDocument source, int[] indices, int insertAt)
    {
        fixed (int* first = indices)
        {
            if (NativeMethods.FPDF_ImportPagesByIndex(target, source._handle.Document, first, (uint)indices.Length, insertAt) == 0)
            {
                throw new InvalidDataException("페이지를 복사하지 못했습니다.");
            }
        }
    }

    private static unsafe void MoveToFront(nint document, int[] positions)
    {
        fixed (int* first = positions)
        {
            if (NativeMethods.FPDF_MovePages(document, first, (uint)positions.Length, 0) == 0)
            {
                throw new InvalidDataException("페이지 순서를 바꾸지 못했습니다.");
            }
        }
    }

    private static void RemovePage(nint document, int index) => NativeMethods.FPDFPage_Delete(document, index);

    /// <summary>빈 PDFium 문서를 만들고 <paramref name="fill"/>로 채운다.</summary>
    private static PdfDocument Create(Action<nint> fill)
    {
        lock (PdfiumLibrary.Sync)
        {
            PdfiumLibrary.EnsureInitialized();
            var handle = PdfDocumentHandle.CreateNew() ?? throw new InvalidOperationException("새 PDF를 만들 수 없습니다.");
            try
            {
                fill(handle.Document);
                return new PdfDocument(handle, null);
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
    }

    // ---- 새 페이지 ----

    /// <summary>흰색 한 장짜리 문서를 만든다. 크기를 주지 않으면 A4다.</summary>
    public static PdfDocument CreateBlank(Size? size = null)
    {
        var paper = size ?? BlankPageSize;
        return Create(document => NativeMethods.FPDF_ClosePage(NewPage(document, paper)));
    }

    private static nint NewPage(nint document, Size size)
    {
        nint page = NativeMethods.FPDFPage_New(document, 0, size.Width, size.Height);
        return page != 0 ? page : throw new InvalidOperationException("새 페이지를 만들 수 없습니다.");
    }

    /// <summary>
    /// 페이지 내용을 비율에 맞춰 새 용지 가운데에 놓는다. 주석은 내용에 합쳐지고 회전 값은 0이 된다.
    /// <paramref name="paper"/>는 보이는 방향의 크기다.
    /// </summary>
    public static PdfDocument FitContent(PageContent content, Size paper) => Create(document => Redraw(document, content, page => FitPage(page, paper)));

    /// <summary>
    /// 페이지를 시계 반대 방향으로 <paramref name="degrees"/>만큼 돌리고 용지를 그만큼 넓힌다.
    /// 글자와 그림은 그대로 남고, 주석은 내용에 합쳐진다.
    /// </summary>
    internal static PdfDocument Straighten(PageContent content, double degrees) => Create(document => Redraw(document, content, page =>
    {
        // 먼저 똑바로 세우면서 보이지 않던 부분을 잘라 낸다. 그러지 않으면 돌린 뒤 모서리에 드러난다.
        FitPage(page, content.Size);
        var (width, height) = (content.Size.Width, content.Size.Height);
        var (sine, cosine) = Math.SinCos(degrees * Math.PI / 180);
        var paper = new Size(Math.Abs(width * cosine) + Math.Abs(height * sine), Math.Abs(width * sine) + Math.Abs(height * cosine));
        TransformPage(page, new Matrix(cosine, sine, -sine, cosine,
            (paper.Width - width * cosine + height * sine) / 2, (paper.Height - width * sine - height * cosine) / 2), new PdfRect(0, 0, paper.Width, paper.Height), paper);
    }));

    /// <summary>픽셀 수가 용지 크기(pt)와 같은 이미지가 있는가. 읽을 수 없는 페이지면 false.</summary>
    internal unsafe bool HasPixelSizedImage(PageContent content)
    {
        lock (PdfiumLibrary.Sync)
        {
            nint page = 0;
            try
            {
                ObjectDisposedException.ThrowIf(_handle.IsClosed, this);
                var media = content.Geometry.Media ?? ReadBoxes(content.Index).Media;
                page = LoadPage(content.Index);
                return AnyImage(page, image =>
                {
                    uint width, height;
                    return NativeMethods.FPDFImageObj_GetImagePixelSize(image, &width, &height) != 0
                        && Math.Abs(width - media.Width) <= 1 && Math.Abs(height - media.Height) <= 1;
                });
            }
            catch (InvalidDataException)
            {
                return false;
            }
            finally
            {
                if (page != 0) NativeMethods.FPDF_ClosePage(page);
            }
        }
    }

    /// <summary>글줄의 기울기(도). 글자가 없으면 null.</summary>
    internal static double? MeasureSkew(PageContent content)
    {
        double scale = PageSkew.ImageSide / Math.Max(content.Size.Width, content.Size.Height);
        var image = content.Render(Math.Max((int)(content.Size.Width * scale), 1), Math.Max((int)(content.Size.Height * scale), 1))
            ?? throw new InvalidDataException("페이지를 읽을 수 없습니다.");
        return PageSkew.Measure(image, !string.IsNullOrWhiteSpace(content.Source.ReadText(content.Index).Text));
    }

    /// <summary>페이지를 복사해 주석을 내용에 합친 뒤 고친다.</summary>
    private static void Redraw(nint document, PageContent content, Action<nint> change)
    {
        CopyInto(document, [content]);
        nint page = LoadFirst(document);
        int flattened = NativeMethods.FPDFPage_Flatten(page, 0);
        NativeMethods.FPDF_ClosePage(page);
        if (flattened == 0) throw new InvalidDataException("페이지 내용을 용지에 맞출 수 없습니다.");
        // 합쳐진 내용을 읽도록 페이지를 다시 연다.
        page = LoadFirst(document);
        try
        {
            change(page);
        }
        finally
        {
            NativeMethods.FPDF_ClosePage(page);
        }
    }

    private static nint LoadFirst(nint document)
    {
        nint page = NativeMethods.FPDF_LoadPage(document, 0);
        return page != 0 ? page : throw new InvalidDataException("페이지를 읽을 수 없습니다.");
    }

    private static void FitPage(nint page, Size paper)
    {
        var box = BoundingBox(page);
        int turns = NativeMethods.FPDFPage_GetRotation(page);
        var shown = (turns & 1) == 0 ? new Size(box.Width, box.Height) : new Size(box.Height, box.Width);
        double scale = Math.Min(paper.Width / shown.Width, paper.Height / shown.Height);
        double x = (paper.Width - shown.Width * scale) / 2;
        double y = (paper.Height - shown.Height * scale) / 2;
        // 회전한 페이지를 보이는 방향으로 세우고 원점을 왼쪽 아래로 옮기는 변환.
        var (a, b, c, d, e, f) = (turns & 3) switch
        {
            0 => (1.0, 0.0, 0.0, 1.0, -box.Left, -box.Bottom),
            1 => (0.0, -1.0, 1.0, 0.0, -box.Bottom, box.Right),
            2 => (-1.0, 0.0, 0.0, -1.0, box.Right, box.Top),
            _ => (0.0, 1.0, -1.0, 0.0, box.Top, -box.Left),
        };
        TransformPage(page, new Matrix(a * scale, b * scale, c * scale, d * scale, e * scale + x, f * scale + y),
            new PdfRect(x, y, x + shown.Width * scale, y + shown.Height * scale), paper);
    }

    /// <summary>내용을 옮기고, 옮긴 자리에서 <paramref name="visible"/> 밖을 가린 뒤 용지 크기를 정한다.</summary>
    private static unsafe void TransformPage(nint page, Matrix transform, PdfRect visible, Size paper)
    {
        var matrix = new NativeMethods.Matrix
        {
            A = (float)transform.M11,
            B = (float)transform.M12,
            C = (float)transform.M21,
            D = (float)transform.M22,
            E = (float)transform.OffsetX,
            F = (float)transform.OffsetY,
        };
        var clip = new NativeMethods.RectF
        {
            Left = (float)visible.Left,
            Bottom = (float)visible.Bottom,
            Right = (float)visible.Right,
            Top = (float)visible.Top,
        };
        // 내용이 없는 빈 페이지는 옮길 것이 없어 실패로 돌아온다. 크기만 바꾸면 된다.
        if (NativeMethods.FPDFPage_TransFormWithClip(page, &matrix, &clip) == 0 && NativeMethods.FPDFPage_CountObjects(page) > 0)
        {
            throw new InvalidDataException("페이지 내용을 용지에 맞출 수 없습니다.");
        }
        NativeMethods.FPDFPage_SetRotation(page, 0);
        var full = new PdfRect(0, 0, paper.Width, paper.Height);
        SetMediaBox(page, full);
        SetCropBox(page, full);
    }

    /// <summary>이미지 한 장을 너비 <paramref name="width"/>pt의 페이지로 만든다. 높이는 이미지 비율을 따른다.</summary>
    /// <exception cref="InvalidDataException">읽을 수 없는 이미지다.</exception>
    public static PdfDocument FromImage(byte[] file, double width)
    {
        ArgumentNullException.ThrowIfNull(file);
        BitmapDecoder decoder;
        BitmapSource image;
        try
        {
            (decoder, image) = Decode(file);
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException or OverflowException or COMException)
        {
            throw new InvalidDataException("이미지를 읽을 수 없습니다.", ex);
        }

        int orientation = ReadOrientation(image);
        double imageWidth = image.PixelWidth / Math.Max(image.DpiX, 1);
        double imageHeight = image.PixelHeight / Math.Max(image.DpiY, 1);
        double aspect = orientation >= 5 ? imageWidth / imageHeight : imageHeight / imageWidth;
        var size = new Size(width, Math.Max(Math.Round(width * aspect), 1));
        return Create(document =>
        {
            nint page = NewPage(document, size);
            try
            {
                nint picture = NativeMethods.FPDFPageObj_NewImageObj(document);
                // JPEG은 다시 압축하지 않고 원래 데이터를 그대로 넣어 화질과 용량을 유지한다.
                bool isLoaded = (decoder is JpegBitmapDecoder && LoadJpeg(picture, file)) || LoadPixels(picture, image);
                if (!isLoaded)
                {
                    NativeMethods.FPDFPageObj_Destroy(picture);
                    throw new InvalidDataException("이미지를 페이지에 넣지 못했습니다.");
                }
                Place(picture, orientation, size);
                if (NativeMethods.FPDFPage_InsertObject(page, picture) == 0 || NativeMethods.FPDFPage_GenerateContent(page) == 0)
                {
                    throw new InvalidDataException("이미지를 페이지에 넣지 못했습니다.");
                }
            }
            finally
            {
                NativeMethods.FPDF_ClosePage(page);
            }
        });
    }

    internal static (BitmapDecoder Decoder, BitmapFrame Frame) Decode(byte[] file)
    {
        var decoder = BitmapDecoder.Create(new MemoryStream(file),
            BitmapCreateOptions.PreservePixelFormat | BitmapCreateOptions.IgnoreColorProfile, BitmapCacheOption.OnLoad);
        return (decoder, decoder.Frames[0]);
    }

    /// <summary>카메라가 기록한 방향(EXIF 1~8). 없으면 1이다.</summary>
    internal static int ReadOrientation(BitmapSource image)
    {
        try
        {
            return image.Metadata is BitmapMetadata metadata && metadata.GetQuery("System.Photo.Orientation") is ushort value and >= 1 and <= 8
                ? value : 1;
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException or InvalidOperationException or COMException)
        {
            // BMP처럼 방향 정보를 담을 수 없는 형식이다.
            return 1;
        }
    }

    /// <summary>1 × 1 크기의 이미지를 방향에 맞게 돌리거나 뒤집어 페이지를 채운다.</summary>
    private static void Place(nint picture, int orientation, Size size)
    {
        double w = size.Width;
        double h = size.Height;
        var (a, b, c, d, e, f) = orientation switch
        {
            2 => (-w, 0.0, 0.0, h, w, 0.0),
            3 => (-w, 0.0, 0.0, -h, w, h),
            4 => (w, 0.0, 0.0, -h, 0.0, h),
            5 => (0.0, -h, -w, 0.0, w, h),
            6 => (0.0, -h, w, 0.0, 0.0, h),
            7 => (0.0, h, w, 0.0, 0.0, 0.0),
            8 => (0.0, h, -w, 0.0, w, 0.0),
            _ => (w, 0.0, 0.0, h, 0.0, 0.0),
        };
        NativeMethods.FPDFImageObj_SetMatrix(picture, a, b, c, d, e, f);
    }

    private static unsafe bool LoadJpeg(nint picture, byte[] file)
    {
        fixed (byte* data = file)
        {
            var access = new NativeMethods.FileAccess { Length = (uint)file.Length, GetBlock = &ReadBlock, Parameter = data };
            return NativeMethods.FPDFImageObj_LoadJpegFileInline(null, 0, picture, &access) != 0;
        }
    }

    [UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]
    private static unsafe int ReadBlock(void* data, uint position, byte* buffer, uint size)
    {
        Buffer.MemoryCopy((byte*)data + position, buffer, size, size);
        return 1;
    }

    private static unsafe bool LoadPixels(nint picture, BitmapSource image)
    {
        var converted = new FormatConvertedBitmap(image, PixelFormats.Bgra32, null, 0);
        int stride = checked(converted.PixelWidth * 4);
        var pixels = new byte[checked(stride * converted.PixelHeight)];
        converted.CopyPixels(pixels, stride, 0);
        int format = NativeMethods.BitmapBgra;
        if (IsOpaque(pixels))
        {
            // 투명한 곳이 없으면 투명도 정보를 빼 파일을 작게 만든다.
            var opaque = new FormatConvertedBitmap(converted, PixelFormats.Bgr24, null, 0);
            stride = (converted.PixelWidth * 3 + 3) & ~3;
            opaque.CopyPixels(pixels, stride, 0);
            format = NativeMethods.BitmapBgr;
        }
        fixed (byte* first = pixels)
        {
            nint bitmap = NativeMethods.FPDFBitmap_CreateEx(converted.PixelWidth, converted.PixelHeight, format, first, stride);
            if (bitmap == 0) return false;
            bool isSet = NativeMethods.FPDFImageObj_SetBitmap(null, 0, picture, bitmap) != 0;
            NativeMethods.FPDFBitmap_Destroy(bitmap);
            return isSet;
        }
    }

    private static bool IsOpaque(byte[] pixels)
    {
        for (int index = 3; index < pixels.Length; index += 4)
        {
            if (pixels[index] != 255) return false;
        }
        return true;
    }
}
