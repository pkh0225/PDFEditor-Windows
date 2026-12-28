using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PDFEditor.Pdfium;

/// <summary>파일에 적힌 주석의 자리와 표시 설정. 화면용 문서를 원래대로 되돌릴 때 쓴다.</summary>
/// <param name="Popup">딸린 메모 창의 순서. 없으면 -1이다.</param>
internal readonly record struct FileEntry(PdfRect Rect, int Flags, int Popup);

/// <summary>원본 페이지에서 한 번만 읽는 정보.</summary>
/// <param name="Annotations">화면에서 다룰 수 있는 주석들. 뒤에 있을수록 위에 그려진다.</param>
/// <param name="Entries">링크와 양식 칸까지 포함한 모든 주석.</param>
public sealed record PageFacts(PageBoxes Boxes, IReadOnlyList<Annotation> Annotations)
{
    internal IReadOnlyList<FileEntry> Entries { get; init; } = [];
}

/// <summary>주석 읽기와 쓰기.</summary>
public sealed partial class PdfDocument
{
    private const string KeyPrefix = "PDFEditor";
    private static readonly string[] ShapeNames = ["rectangle", "roundedRectangle", "circle", "ellipse", "arrow"];

    private readonly PageFacts?[] _facts;
    /// <summary>화면용 PDFium 문서에 지금 적용되어 있는 주석. null이면 파일 그대로다.</summary>
    private readonly IReadOnlyList<Annotation>?[] _shownAnnotations;

    /// <summary>주석을 만들고 고칠 수 있는가.</summary>
    public bool CanAnnotate => (Permissions & AnnotateBit) != 0;

    /// <summary>이미 읽은 페이지 정보. 아직이면 null.</summary>
    public PageFacts? FindFacts(int index) => Volatile.Read(ref _facts[index]);

    /// <exception cref="InvalidDataException">페이지를 읽을 수 없다.</exception>
    public Task<PageFacts> ReadFactsAsync(int index) =>
        FindFacts(index) is { } known ? Task.FromResult(known) : Task.Run(() => ReadFacts(index));

    internal PageFacts ReadFacts(int index)
    {
        lock (PdfiumLibrary.Sync)
        {
            if (_facts[index] is { } known) return known;
            var boxes = ReadBoxes(index);
            nint page = LoadPage(index);
            try
            {
                int count = NativeMethods.FPDFPage_GetAnnotCount(page);
                var entries = new FileEntry[count];
                List<Annotation> annotations = [];
                using var colors = count > 0 ? new ColorReader(this, index, count) : null;
                for (int order = 0; order < count; order++)
                {
                    nint annotation = NativeMethods.FPDFPage_GetAnnot(page, order);
                    if (annotation == 0) continue;
                    entries[order] = new FileEntry(ReadRect(annotation), NativeMethods.FPDFAnnot_GetFlags(annotation), FindPopup(page, annotation));
                    if (Parse(annotation, order, entries[order], colors) is { } parsed) annotations.Add(parsed with { Origin = order });
                    NativeMethods.FPDFPage_CloseAnnot(annotation);
                }
                var facts = new PageFacts(boxes, annotations) { Entries = entries };
                Volatile.Write(ref _facts[index], facts);
                return facts;
            }
            finally
            {
                NativeMethods.FPDF_ClosePage(page);
            }
        }
    }

    // ---- 읽기 ----

    /// <summary>
    /// PDFium은 모양(AP)이 있는 주석의 색을 알려 주지 않는다. 페이지 사본을 만들어 모양을 지운 뒤 읽는다.
    /// </summary>
    private sealed class ColorReader : IDisposable
    {
        private readonly PdfDocumentHandle? _copy;
        private readonly nint _page;

        public ColorReader(PdfDocument source, int index, int count)
        {
            if (PdfDocumentHandle.CreateNew() is not { } copy) return;
            _copy = copy;
            try
            {
                Import(copy.Document, source, [index], 0);
            }
            catch (InvalidDataException)
            {
                // 손상된 페이지다. 색은 기본값을 쓴다.
                return;
            }
            _page = NativeMethods.FPDF_LoadPage(copy.Document, 0);
            if (_page != 0 && NativeMethods.FPDFPage_GetAnnotCount(_page) == count) return;
            Close();
            _page = 0;
        }

        /// <param name="isInterior">테두리 대신 안쪽 색을 읽는다.</param>
        public unsafe Color? Read(int order, bool isInterior)
        {
            if (_page == 0) return null;
            nint annotation = NativeMethods.FPDFPage_GetAnnot(_page, order);
            if (annotation == 0) return null;
            try
            {
                if (NativeMethods.FPDFAnnot_HasKey(annotation, isInterior ? "IC" : "C") == 0) return null;
                NativeMethods.FPDFAnnot_SetAP(annotation, 0, null);
                uint r, g, b, a;
                return NativeMethods.FPDFAnnot_GetColor(annotation, isInterior ? 1 : 0, &r, &g, &b, &a) == 0
                    ? null : Color.FromArgb((byte)a, (byte)r, (byte)g, (byte)b);
            }
            finally
            {
                NativeMethods.FPDFPage_CloseAnnot(annotation);
            }
        }

        private void Close()
        {
            if (_page != 0) NativeMethods.FPDF_ClosePage(_page);
        }

        public void Dispose()
        {
            Close();
            _copy?.Dispose();
        }
    }

    private static unsafe PdfRect ReadRect(nint annotation)
    {
        NativeMethods.RectF rect;
        if (NativeMethods.FPDFAnnot_GetRect(annotation, &rect) == 0) return default;
        return new PdfRect(
            Math.Min(rect.Left, rect.Right), Math.Min(rect.Bottom, rect.Top), Math.Max(rect.Left, rect.Right), Math.Max(rect.Bottom, rect.Top));
    }

    private static int FindPopup(nint page, nint annotation)
    {
        nint popup = NativeMethods.FPDFAnnot_GetLinkedAnnot(annotation, "Popup");
        if (popup == 0) return -1;
        int order = NativeMethods.FPDFPage_GetAnnotIndex(page, popup);
        NativeMethods.FPDFPage_CloseAnnot(popup);
        return order;
    }

    private static unsafe string ReadString(nint annotation, string key)
    {
        uint bytes = NativeMethods.FPDFAnnot_GetStringValue(annotation, key, null, 0);
        if (bytes <= 2) return "";
        var buffer = new char[bytes / 2];
        fixed (char* first = buffer) NativeMethods.FPDFAnnot_GetStringValue(annotation, key, first, bytes);
        return new string(buffer, 0, buffer.Length - 1);
    }

    private static unsafe double? ReadNumber(nint annotation, string key)
    {
        float value;
        return NativeMethods.FPDFAnnot_GetNumberValue(annotation, key, &value) != 0 && float.IsFinite(value) ? value : null;
    }

    private static Annotation? Parse(nint annotation, int order, FileEntry entry, ColorReader? colors)
    {
        if ((entry.Flags & NativeMethods.AnnotationHidden) != 0 || entry.Rect.Width <= 0 || entry.Rect.Height <= 0) return null;
        // 답글은 부모 메모에 딸려 보이므로 따로 다루지 않는다.
        if (NativeMethods.FPDFAnnot_HasKey(annotation, "IRT") != 0) return null;
        int subtype = NativeMethods.FPDFAnnot_GetSubtype(annotation);
        string contents = ReadString(annotation, "Contents").ReplaceLineEndings("\n");
        Color Main(Color fallback) => colors?.Read(order, false) ?? fallback;
        switch (subtype)
        {
            case NativeMethods.AnnotationLink or NativeMethods.AnnotationPopup or NativeMethods.AnnotationWidget:
                return null;
            case NativeMethods.AnnotationFreeText:
                var (fontSize, textColor) = ReadTextStyle(ReadString(annotation, "DA"));
                return new TextAnnotation(entry.Rect, contents, textColor,
                    ReadNumber(annotation, KeyPrefix + "FontSize") ?? fontSize, (int)(ReadNumber(annotation, KeyPrefix + "TextTurns") ?? 0) & 3, null);
            case NativeMethods.AnnotationText:
                return new NoteAnnotation(entry.Rect, contents, Opaque(Main(Colors.Gold)), (int)(ReadNumber(annotation, KeyPrefix + "TextTurns") ?? 0) & 3);
            case NativeMethods.AnnotationInk:
                return ReadInk(annotation, entry.Rect, Main(Colors.Black)) ?? (Annotation)new FileAnnotation(entry.Rect, AnnotationKind.Ink, contents);
            case NativeMethods.AnnotationHighlight or NativeMethods.AnnotationUnderline
                or NativeMethods.AnnotationSquiggly or NativeMethods.AnnotationStrikeOut:
                return new MarkupAnnotation(subtype, entry.Rect, ReadQuads(annotation), Main(Colors.Gold), contents);
            case NativeMethods.AnnotationSquare or NativeMethods.AnnotationCircle:
                return new ShapeAnnotation(subtype == NativeMethods.AnnotationSquare ? ShapeKind.Rectangle : ShapeKind.Ellipse,
                    default, default, Main(Colors.Black), colors?.Read(order, true), ReadWidth(annotation) ?? 1)
                {
                    Center = Middle(entry.Rect),
                    Size = new Size(entry.Rect.Width, entry.Rect.Height),
                };
            case NativeMethods.AnnotationStamp:
                if (ReadShape(annotation, entry.Rect, Main(Colors.Black), colors?.Read(order, true)) is { } shape) return shape;
                if (contents.Trim().Length > 0 && ReadNumber(annotation, KeyPrefix + "LabelSize") is { } labelSize && labelSize > 0
                    && ReadNumber(annotation, KeyPrefix + "LabelOpacity") is { } opacity && ReadNumber(annotation, KeyPrefix + "LabelAngle") is { } angle)
                {
                    return new TextAnnotation(entry.Rect, contents, Opaque(Main(Colors.Black)), labelSize, (int)Math.Round(angle / 90) & 3, null)
                    {
                        LabelOpacity = opacity,
                    };
                }
                if (NativeMethods.FPDFAnnot_HasKey(annotation, KeyPrefix + "LabelSize") != 0) return new FileAnnotation(entry.Rect, AnnotationKind.Text, contents);
                return ReadImage(annotation, entry.Rect) ?? (Annotation)new FileAnnotation(entry.Rect, AnnotationKind.Image, contents);
            default:
                return new FileAnnotation(entry.Rect, AnnotationKind.Other, contents);
        }
    }

    private static Color Opaque(Color color) => Color.FromRgb(color.R, color.G, color.B);

    private static Point Middle(PdfRect box) => new((box.Left + box.Right) / 2, (box.Bottom + box.Top) / 2);

    [GeneratedRegex(@"(-?[\d.]+)\s+Tf\b")]
    private static partial Regex FontSizePattern();

    [GeneratedRegex(@"((?:-?[\d.]+\s+){1,4})(rg|g|k|sc|scn)\b")]
    private static partial Regex FillColorPattern();

    /// <summary>기본 모양 문자열(DA)에서 글자 크기와 색을 읽는다.</summary>
    internal static (double Size, Color Color) ReadTextStyle(string appearance)
    {
        double size = FontSizePattern().Match(appearance) is { Success: true } font
            && double.TryParse(font.Groups[1].Value, CultureInfo.InvariantCulture, out double parsed) && parsed is > 0 and < 1000 ? parsed : 12;
        if (FillColorPattern().Match(appearance) is not { Success: true } match) return (size, Colors.Black);
        double[] parts = [.. match.Groups[1].Value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            .Select(part => double.TryParse(part, CultureInfo.InvariantCulture, out double value) ? Math.Clamp(value, 0, 1) : 0)];
        static byte Channel(double value) => (byte)Math.Round(value * 255);
        return (size, parts switch
        {
            [var gray] => Color.FromRgb(Channel(gray), Channel(gray), Channel(gray)),
            [var r, var g, var b] => Color.FromRgb(Channel(r), Channel(g), Channel(b)),
            [var c, var m, var y, var k] => Color.FromRgb(Channel((1 - c) * (1 - k)), Channel((1 - m) * (1 - k)), Channel((1 - y) * (1 - k))),
            _ => Colors.Black,
        });
    }

    /// <summary>선 굵기. 모양에 그려진 굵기가 가장 정확하고, 없으면 테두리 값을 쓴다.</summary>
    private static unsafe double? ReadWidth(nint annotation)
    {
        float width;
        int count = NativeMethods.FPDFAnnot_GetObjectCount(annotation);
        for (int index = 0; index < count; index++)
        {
            nint item = NativeMethods.FPDFAnnot_GetObject(annotation, index);
            if (item != 0 && NativeMethods.FPDFPageObj_GetType(item) == NativeMethods.PathObject
                && NativeMethods.FPDFPageObj_GetStrokeWidth(item, &width) != 0 && width > 0) return width;
        }
        float horizontal, vertical;
        return NativeMethods.FPDFAnnot_GetBorder(annotation, &horizontal, &vertical, &width) != 0 && width > 0 ? width : null;
    }

    private static unsafe InkAnnotation? ReadInk(nint annotation, PdfRect rect, Color color)
    {
        List<IReadOnlyList<Point>> strokes = [];
        uint count = NativeMethods.FPDFAnnot_GetInkListCount(annotation);
        for (uint index = 0; index < count; index++)
        {
            uint length = NativeMethods.FPDFAnnot_GetInkListPath(annotation, index, null, 0);
            if (length == 0) continue;
            var points = new NativeMethods.PointF[length];
            fixed (NativeMethods.PointF* first = points) NativeMethods.FPDFAnnot_GetInkListPath(annotation, index, first, length);
            strokes.Add([.. points.Select(point => new Point(point.X, point.Y))]);
        }
        if (strokes.Count == 0) return null;
        // 역할을 적지 않은 예전 파일은 반투명한 선을 형광펜으로 본다. 맥용과 같은 규칙이다.
        var role = ReadString(annotation, KeyPrefix + "StrokeRole") switch
        {
            "highlight" => InkRole.Highlight,
            "underline" => InkRole.Underline,
            _ => color.A < 230 ? InkRole.Highlight : InkRole.Pen,
        };
        if (role == InkRole.Highlight) color.A = AnnotationFactory.HighlightAlpha;
        return new InkAnnotation(rect, strokes, color, ReadWidth(annotation) ?? 1, role);
    }

    private static unsafe IReadOnlyList<Point[]> ReadQuads(nint annotation)
    {
        List<Point[]> quads = [];
        nuint count = NativeMethods.FPDFAnnot_CountAttachmentPoints(annotation);
        for (nuint index = 0; index < count; index++)
        {
            NativeMethods.QuadF quad;
            if (NativeMethods.FPDFAnnot_GetAttachmentPoints(annotation, index, &quad) == 0) continue;
            quads.Add([new(quad.X1, quad.Y1), new(quad.X2, quad.Y2), new(quad.X3, quad.Y3), new(quad.X4, quad.Y4)]);
        }
        return quads;
    }

    private static ShapeAnnotation? ReadShape(nint annotation, PdfRect rect, Color color, Color? fill)
    {
        int kind = Array.IndexOf(ShapeNames, ReadString(annotation, KeyPrefix + "ShapeKind"));
        if (kind < 0) return null;
        double Read(string name, double fallback) => ReadNumber(annotation, $"{KeyPrefix}Shape{name}") ?? fallback;
        return new ShapeAnnotation((ShapeKind)kind, new Point(Read("StartX", 0), Read("StartY", 0)), new Point(Read("EndX", 0), Read("EndY", 0)),
            color, fill, Math.Max(Read("LineWidth", 2.5), 0.1))
        {
            Center = Middle(rect),
            Size = new Size(Math.Max(Read("Width", rect.Width), 1), Math.Max(Read("Height", rect.Height), 1)),
            Rotation = Read("Rotation", 0),
        };
    }

    /// <summary>그림 한 장만 들어 있는 스탬프면 회전과 크기를 읽는다.</summary>
    private static unsafe ImageAnnotation? ReadImage(nint annotation, PdfRect rect)
    {
        if (NativeMethods.FPDFAnnot_GetObjectCount(annotation) != 1) return null;
        nint item = NativeMethods.FPDFAnnot_GetObject(annotation, 0);
        if (item == 0 || NativeMethods.FPDFPageObj_GetType(item) != NativeMethods.ImageObject) return null;
        NativeMethods.Matrix matrix;
        if (NativeMethods.FPDFPageObj_GetMatrix(item, &matrix) == 0) return null;
        var across = new Vector(matrix.A, matrix.B);
        var up = new Vector(matrix.C, matrix.D);
        if (across.Length < 1 || up.Length < 1) return null;
        double angle = Math.Atan2(across.Y, across.X);
        // 기울어지거나 뒤집힌 그림은 회전만으로 나타낼 수 없다.
        double mismatch = Vector.CrossProduct(across, up) / (across.Length * up.Length);
        if (mismatch < 0.999) return null;
        // 모양이 주석 영역에 맞춰 늘어나 있으면 그 비율을 반영할 수 없으므로 크기가 맞을 때만 다룬다.
        var image = new ImageAnnotation((AnnotationPicture?)null) { Center = Middle(rect), Size = new Size(across.Length, up.Length), Rotation = angle };
        return Math.Abs(image.Bounds.Width - rect.Width) < 1 && Math.Abs(image.Bounds.Height - rect.Height) < 1 ? image : null;
    }

    /// <summary>파일에 있는 이미지 주석의 그림을 회전 없이 꺼낸다. 꺼낼 수 없으면 null.</summary>
    public unsafe AnnotationPicture? ReadPicture(int index, int order)
    {
        lock (PdfiumLibrary.Sync)
        {
            if (_handle.IsClosed) return null;
            using var copy = PdfDocumentHandle.CreateNew();
            if (copy is null) return null;
            // 화면에서 숨기거나 옮겼을 수 있지만 그림 자체는 그대로다.
            Import(copy.Document, this, [index], 0);
            nint page = LoadFirst(copy.Document);
            nint annotation = NativeMethods.FPDFPage_GetAnnot(page, order);
            try
            {
                nint item = annotation == 0 ? 0 : NativeMethods.FPDFAnnot_GetObject(annotation, 0);
                uint width, height;
                if (item == 0 || NativeMethods.FPDFImageObj_GetImagePixelSize(item, &width, &height) == 0 || width == 0 || height == 0) return null;
                var matrix = new NativeMethods.Matrix { A = width, D = height };
                if (NativeMethods.FPDFPageObj_SetMatrix(item, &matrix) == 0) return null;
                nint bitmap = NativeMethods.FPDFImageObj_GetRenderedBitmap(copy.Document, page, item);
                if (bitmap == 0) return null;
                var image = ToImage(bitmap);
                NativeMethods.FPDFBitmap_Destroy(bitmap);
                return image is null ? null : new AnnotationPicture(image, null);
            }
            finally
            {
                if (annotation != 0) NativeMethods.FPDFPage_CloseAnnot(annotation);
                NativeMethods.FPDF_ClosePage(page);
            }
        }
    }

    private static BitmapSource? ToImage(nint bitmap)
    {
        PixelFormat? format = NativeMethods.FPDFBitmap_GetFormat(bitmap) switch
        {
            NativeMethods.BitmapBgr => PixelFormats.Bgr24,
            NativeMethods.BitmapBgrx => PixelFormats.Bgr32,
            NativeMethods.BitmapBgra => PixelFormats.Bgra32,
            NativeMethods.BitmapBgraPremultiplied => PixelFormats.Pbgra32,
            _ => null,
        };
        if (format is not { } pixels) return null;
        int height = NativeMethods.FPDFBitmap_GetHeight(bitmap);
        int stride = NativeMethods.FPDFBitmap_GetStride(bitmap);
        var image = BitmapSource.Create(NativeMethods.FPDFBitmap_GetWidth(bitmap), height, 96, 96, pixels, null,
            NativeMethods.FPDFBitmap_GetBuffer(bitmap), checked(stride * height), stride);
        image.Freeze();
        return image;
    }

    // ---- 쓰기 ----

    /// <summary>화면용 문서의 주석을 요청한 상태로 맞춘다. 되돌릴 수 있도록 원래 주석은 지우지 않고 숨긴다. 잠금을 잡은 상태에서 부른다.</summary>
    private void ShowAnnotations(int index, IReadOnlyList<Annotation>? wanted)
    {
        if (ReferenceEquals(_shownAnnotations[index], wanted)) return;
        var facts = ReadFacts(index);
        nint page = LoadPage(index);
        try
        {
            if (_shownAnnotations[index] is not null)
            {
                for (int order = NativeMethods.FPDFPage_GetAnnotCount(page) - 1; order >= facts.Entries.Count; order--)
                {
                    NativeMethods.FPDFPage_RemoveAnnot(page, order);
                }
                foreach (int order in facts.Annotations.Select(annotation => annotation.Origin).OfType<int>())
                {
                    Update(page, order, facts.Entries[order].Rect, facts.Entries[order].Flags);
                }
            }
            _shownAnnotations[index] = null;
            if (wanted is null) return;
            // 쓰다가 실패해도 다음에 되돌릴 수 있도록 먼저 기록한다.
            _shownAnnotations[index] = wanted;
            WriteAnnotations(_handle.Document, page, facts, wanted, false);
        }
        finally
        {
            NativeMethods.FPDF_ClosePage(page);
        }
    }

    private static unsafe void Update(nint page, int order, PdfRect rect, int flags)
    {
        nint annotation = NativeMethods.FPDFPage_GetAnnot(page, order);
        if (annotation == 0) return;
        SetRect(annotation, rect);
        NativeMethods.FPDFAnnot_SetFlags(annotation, flags);
        NativeMethods.FPDFPage_CloseAnnot(annotation);
    }

    private static unsafe void SetRect(nint annotation, PdfRect rect)
    {
        var native = new NativeMethods.RectF { Left = (float)rect.Left, Bottom = (float)rect.Bottom, Right = (float)rect.Right, Top = (float)rect.Top };
        NativeMethods.FPDFAnnot_SetRect(annotation, &native);
    }

    /// <summary>저장할 문서의 페이지에 주석 편집을 쓴다. 지운 주석은 파일에서 완전히 없앤다.</summary>
    private static unsafe void WriteAnnotations(nint document, int index, PageContent content)
    {
        if (content.Annotations is not { } wanted) return;
        var facts = content.Source.ReadFacts(content.Index);
        nint page = NativeMethods.FPDF_LoadPage(document, index);
        if (page == 0) throw new InvalidDataException("주석을 저장할 페이지를 읽을 수 없습니다.");
        try
        {
            if (NativeMethods.FPDFPage_GetAnnotCount(page) != facts.Entries.Count) throw new InvalidDataException("페이지의 주석을 저장할 수 없습니다.");
            WriteAnnotations(document, page, facts, wanted, true);
            if (!wanted.OfType<MarkupAnnotation>().Any()) return;
            // 본문 표시는 PDFium이 처음 그릴 때 모양을 만든다. 저장 파일에 모양이 들어가도록 한 점만 그려 둔다.
            uint pixel;
            nint bitmap = NativeMethods.FPDFBitmap_CreateEx(1, 1, NativeMethods.BitmapBgrx, &pixel, 4);
            NativeMethods.FPDF_RenderPageBitmap(bitmap, page, 0, 0, 1, 1, 0, NativeMethods.RenderAnnotations);
            NativeMethods.FPDFBitmap_Destroy(bitmap);
        }
        finally
        {
            NativeMethods.FPDF_ClosePage(page);
        }
    }

    private static void WriteAnnotations(nint document, nint page, PageFacts facts, IReadOnlyList<Annotation> wanted, bool removes)
    {
        var kept = wanted.Where(annotation => annotation.Origin is not null).ToDictionary(annotation => annotation.Origin ?? 0);
        HashSet<int> gone = [];
        foreach (var original in facts.Annotations)
        {
            int order = original.Origin ?? 0;
            var entry = facts.Entries[order];
            if (kept.TryGetValue(order, out var current))
            {
                if (current == original) continue;
                if (current.IsMovedFrom(original))
                {
                    double x = current.Bounds.Left - original.Bounds.Left;
                    double y = current.Bounds.Bottom - original.Bounds.Bottom;
                    Update(page, order, new PdfRect(entry.Rect.Left + x, entry.Rect.Bottom + y, entry.Rect.Right + x, entry.Rect.Top + y), entry.Flags);
                    continue;
                }
            }
            gone.Add(order);
        }
        foreach (var annotation in wanted)
        {
            if (annotation.Origin is not { } order || gone.Contains(order)) Create(document, page, annotation);
        }
        if (!removes)
        {
            foreach (int order in gone) Update(page, order, facts.Entries[order].Rect, facts.Entries[order].Flags | NativeMethods.AnnotationHidden);
            return;
        }
        // 메모 창이 남으면 지운 주석을 계속 가리켜 내용이 파일에 남는다.
        foreach (int order in gone.Concat(gone.Select(order => facts.Entries[order].Popup)).Where(order => order >= 0).Distinct().OrderDescending())
        {
            NativeMethods.FPDFPage_RemoveAnnot(page, order);
        }
    }

    private static void Create(nint document, nint page, Annotation content)
    {
        nint annotation = NativeMethods.FPDFPage_CreateAnnot(page, content switch
        {
            TextAnnotation { LabelOpacity: not null } => NativeMethods.AnnotationStamp,
            TextAnnotation => NativeMethods.AnnotationFreeText,
            NoteAnnotation => NativeMethods.AnnotationText,
            InkAnnotation => NativeMethods.AnnotationInk,
            MarkupAnnotation markup => markup.Subtype,
            BoxAnnotation => NativeMethods.AnnotationStamp,
            _ => throw new InvalidDataException("이 주석은 다시 만들 수 없습니다."),
        });
        if (annotation == 0) throw new InvalidDataException("주석을 만들 수 없습니다.");
        try
        {
            SetRect(annotation, content.Bounds);
            NativeMethods.FPDFAnnot_SetFlags(annotation, NativeMethods.AnnotationPrint);
            if (content.Text.Length > 0) NativeMethods.FPDFAnnot_SetStringValue(annotation, "Contents", content.Text);
            // 색과 테두리를 바꾸면 PDFium이 모양을 지우므로 모양은 항상 마지막에 넣는다.
            switch (content)
            {
                case TextAnnotation { LabelOpacity: { } opacity } label:
                    // 맥용 앱과 같은 형식이라 어느 쪽에서 저장해도 다시 고칠 수 있다.
                    SetColor(annotation, label.Color, false);
                    WriteNumber(annotation, 0, KeyPrefix + "LabelSize", label.FontSize);
                    WriteNumber(annotation, 1, KeyPrefix + "LabelOpacity", opacity);
                    WriteNumber(annotation, 2, KeyPrefix + "LabelAngle", label.Turns * 90);
                    AppendArt(annotation, label.Art);
                    break;
                case TextAnnotation text:
                    WriteText(annotation, text);
                    break;
                case NoteAnnotation note:
                    SetColor(annotation, note.Color, false);
                    WriteValue(annotation, 0, "Name", "!Comment");
                    WriteNumber(annotation, 1, KeyPrefix + "TextTurns", note.Turns);
                    NativeMethods.FPDFAnnot_SetAP(annotation, 0, ToOperators(note.Art));
                    break;
                case InkAnnotation ink:
                    WriteInk(annotation, ink);
                    break;
                case MarkupAnnotation markup:
                    WriteQuads(annotation, markup);
                    break;
                case ShapeAnnotation shape:
                    WriteShape(annotation, shape);
                    break;
                case ImageAnnotation image:
                    WriteImage(document, annotation, image);
                    break;
            }
        }
        finally
        {
            NativeMethods.FPDFPage_CloseAnnot(annotation);
        }
    }

    private static void SetColor(nint annotation, Color color, bool isInterior) =>
        NativeMethods.FPDFAnnot_SetColor(annotation, isInterior ? 1 : 0, color.R, color.G, color.B, color.A);

    /// <summary>
    /// PDFium에는 숫자나 이름 값을 쓰는 함수가 없다. 값을 키 이름에 "키~값~덧붙임" 형태로 적어 두면
    /// <see cref="FixValues"/>가 저장한 데이터에서 "키 값 /덧붙임"으로 바꾼다. 키 이름은 암호화되지 않고 길이도 그대로라 안전하다.
    /// </summary>
    /// <param name="slot">한 주석 안에서 겹치지 않는 번호.</param>
    private static void WriteValue(nint annotation, int slot, string key, string value) =>
        NativeMethods.FPDFAnnot_SetStringValue(annotation, $"{key}~{value}~{KeyPrefix}Pad{slot}", "");

    private static void WriteNumber(nint annotation, int slot, string key, double value) =>
        WriteValue(annotation, slot, key, value.ToString("0.######", CultureInfo.InvariantCulture));

    private static void FixValues(Span<byte> data)
    {
        ReadOnlySpan<byte> marker = "~PDFEditorPad"u8;
        for (int position = 0; ;)
        {
            int found = data[position..].IndexOf(marker);
            if (found < 0) return;
            int end = position + found;
            position = end + marker.Length;
            int from = Math.Max(end - 64, 0);
            var before = data[from..end];
            int start = before.LastIndexOf((byte)'~');
            if (start < 0) continue;
            int slash = before[..start].LastIndexOf((byte)'/');
            if (slash < 0) continue;
            var key = before[(slash + 1)..start];
            // 문서 본문에 우연히 같은 글자가 있어도 건드리지 않는다.
            if (!key.StartsWith("PDFEditor"u8) && !key.SequenceEqual("Name"u8)) continue;
            before[start] = (byte)' ';
            if (before[start + 1] == '!') before[start + 1] = (byte)'/';
            data[end] = (byte)'/';
        }
    }

    private static string Number(double value) => value.ToString("0.###", CultureInfo.InvariantCulture);

    private static void WriteText(nint annotation, TextAnnotation text)
    {
        string color = $"{Number(text.Color.R / 255.0)} {Number(text.Color.G / 255.0)} {Number(text.Color.B / 255.0)} rg";
        NativeMethods.FPDFAnnot_SetStringValue(annotation, "DA", $"/Helv {Number(text.FontSize)} Tf {color}");
        NativeMethods.FPDFAnnot_SetBorder(annotation, 0, 0, 0);
        WriteNumber(annotation, 0, KeyPrefix + "FontSize", text.FontSize);
        if (text.Turns != 0) WriteNumber(annotation, 1, KeyPrefix + "TextTurns", text.Turns);
        // 글꼴을 파일에 넣지 않고 글자 모양을 경로로 그린다. 어느 PC에서나 똑같이 보인다.
        NativeMethods.FPDFAnnot_SetAP(annotation, 0, ToOperators(text.Art));
    }

    /// <summary>불투명한 경로들을 PDF 그리기 명령으로 바꾼다.</summary>
    private static string ToOperators(IReadOnlyList<ArtPath> art)
    {
        var text = new StringBuilder();
        void Add(Point point) => text.Append(Number(point.X)).Append(' ').Append(Number(point.Y)).Append(' ');
        void AddColor(Color color, string operation) =>
            text.Append(Number(color.R / 255.0)).Append(' ').Append(Number(color.G / 255.0)).Append(' ').Append(Number(color.B / 255.0)).Append(operation);
        foreach (var path in art)
        {
            text.Append("q\n");
            if (path.Fill is { } fill) AddColor(fill, " rg\n");
            if (path.Stroke is { } stroke)
            {
                AddColor(stroke, " RG\n");
                text.Append(Number(path.Width)).Append(path.IsRound ? " w 1 J 1 j\n" : " w\n");
            }
            foreach (var step in path.Steps)
            {
                switch (step.Kind)
                {
                    case 'M':
                        Add(step.A);
                        text.Append("m\n");
                        break;
                    case 'L':
                        Add(step.A);
                        text.Append("l\n");
                        break;
                    case 'C':
                        Add(step.A);
                        Add(step.B);
                        Add(step.C);
                        text.Append("c\n");
                        break;
                    default:
                        text.Append("h\n");
                        break;
                }
            }
            text.Append((path.Fill, path.Stroke) switch
            {
                ({ }, { }) => "B",
                ({ }, null) => "f",
                (null, { }) => "S",
                _ => "n",
            }).Append("\nQ\n");
        }
        return text.ToString();
    }

    private static void AppendArt(nint annotation, IReadOnlyList<ArtPath> art)
    {
        foreach (var path in art)
        {
            if (path.Steps.Count == 0) continue;
            nint item = NativeMethods.FPDFPageObj_CreateNewPath((float)path.Steps[0].A.X, (float)path.Steps[0].A.Y);
            foreach (var step in path.Steps.Skip(1))
            {
                switch (step.Kind)
                {
                    case 'M':
                        NativeMethods.FPDFPath_MoveTo(item, (float)step.A.X, (float)step.A.Y);
                        break;
                    case 'L':
                        NativeMethods.FPDFPath_LineTo(item, (float)step.A.X, (float)step.A.Y);
                        break;
                    case 'C':
                        NativeMethods.FPDFPath_BezierTo(item, (float)step.A.X, (float)step.A.Y, (float)step.B.X, (float)step.B.Y, (float)step.C.X, (float)step.C.Y);
                        break;
                    default:
                        NativeMethods.FPDFPath_Close(item);
                        break;
                }
            }
            if (path.Fill is { } fill) NativeMethods.FPDFPageObj_SetFillColor(item, fill.R, fill.G, fill.B, fill.A);
            if (path.Stroke is { } stroke)
            {
                NativeMethods.FPDFPageObj_SetStrokeColor(item, stroke.R, stroke.G, stroke.B, stroke.A);
                NativeMethods.FPDFPageObj_SetStrokeWidth(item, (float)path.Width);
                NativeMethods.FPDFPageObj_SetLineCap(item, path.IsRound ? 1 : 0);
                NativeMethods.FPDFPageObj_SetLineJoin(item, path.IsRound ? 1 : 0);
            }
            NativeMethods.FPDFPath_SetDrawMode(item, path.Fill is null ? 0 : 2, path.Stroke is null ? 0 : 1);
            Append(annotation, item);
        }
    }

    private static void Append(nint annotation, nint item)
    {
        if (NativeMethods.FPDFAnnot_AppendObject(annotation, item) != 0) return;
        NativeMethods.FPDFPageObj_Destroy(item);
        throw new InvalidDataException("주석의 모양을 만들 수 없습니다.");
    }

    private static unsafe void WriteInk(nint annotation, InkAnnotation ink)
    {
        foreach (var stroke in ink.Strokes)
        {
            var points = stroke.Select(point => new NativeMethods.PointF { X = (float)point.X, Y = (float)point.Y }).ToArray();
            fixed (NativeMethods.PointF* first = points) NativeMethods.FPDFAnnot_AddInkStroke(annotation, first, (nuint)points.Length);
        }
        if (ink.Role != InkRole.Pen)
        {
            NativeMethods.FPDFAnnot_SetStringValue(annotation, KeyPrefix + "StrokeRole", ink.Role == InkRole.Highlight ? "highlight" : "underline");
        }
        SetColor(annotation, ink.Color, false);
        NativeMethods.FPDFAnnot_SetBorder(annotation, 0, 0, (float)ink.Width);
        AppendArt(annotation, ink.Art);
    }

    private static unsafe void WriteQuads(nint annotation, MarkupAnnotation markup)
    {
        foreach (var points in markup.Quads)
        {
            var quad = new NativeMethods.QuadF
            {
                X1 = (float)points[0].X,
                Y1 = (float)points[0].Y,
                X2 = (float)points[1].X,
                Y2 = (float)points[1].Y,
                X3 = (float)points[2].X,
                Y3 = (float)points[2].Y,
                X4 = (float)points[3].X,
                Y4 = (float)points[3].Y,
            };
            NativeMethods.FPDFAnnot_AppendAttachmentPoints(annotation, &quad);
        }
        SetColor(annotation, markup.Color, false);
        // PDFium은 밑줄을 항상 페이지 좌표의 아래쪽에 긋는다. 돌아간 글에서도 글자 밑에 오도록 직접 그린다.
        if (markup.Subtype == NativeMethods.AnnotationUnderline && markup.Quads.Count > 0) NativeMethods.FPDFAnnot_SetAP(annotation, 0, ToOperators(markup.Art));
    }

    private static void WriteShape(nint annotation, ShapeAnnotation shape)
    {
        NativeMethods.FPDFAnnot_SetStringValue(annotation, KeyPrefix + "ShapeKind", ShapeNames[(int)shape.Shape]);
        (string Name, double Value)[] values =
        [
            ("Width", shape.Size.Width), ("Height", shape.Size.Height), ("Rotation", shape.Rotation),
            ("StartX", shape.Start.X), ("StartY", shape.Start.Y), ("EndX", shape.End.X), ("EndY", shape.End.Y), ("LineWidth", shape.Width),
        ];
        for (int slot = 0; slot < values.Length; slot++) WriteNumber(annotation, slot, $"{KeyPrefix}Shape{values[slot].Name}", values[slot].Value);
        SetColor(annotation, shape.Color, false);
        if (shape.Fill is { } fill) SetColor(annotation, fill, true);
        NativeMethods.FPDFAnnot_SetBorder(annotation, 0, 0, (float)shape.Width);
        AppendArt(annotation, shape.Art);
    }

    private static void WriteImage(nint document, nint annotation, ImageAnnotation image)
    {
        if (image.Picture is not { } picture) throw new InvalidDataException("이미지 주석을 다시 만들 수 없습니다.");
        nint item = NativeMethods.FPDFPageObj_NewImageObj(document);
        bool isLoaded = (picture.Jpeg is { } jpeg && LoadJpeg(item, jpeg)) || LoadPixels(item, picture.Image);
        if (!isLoaded)
        {
            NativeMethods.FPDFPageObj_Destroy(item);
            throw new InvalidDataException("이미지를 페이지에 넣지 못했습니다.");
        }
        var corners = image.Corners();
        var across = corners[1] - corners[0];
        var up = corners[3] - corners[0];
        NativeMethods.FPDFImageObj_SetMatrix(item, across.X, across.Y, up.X, up.Y, corners[0].X, corners[0].Y);
        Append(annotation, item);
    }
}
