using System.IO;
using System.Text;
using System.Windows;

namespace PDFEditor.Pdfium;

/// <summary>파일에 있는 목차 한 항목. 문서 순서로 늘어놓고 단계는 깊이로 나타낸다.</summary>
/// <param name="Page">가리키는 페이지의 순서. 없으면 null이다.</param>
/// <param name="Position">페이지 안의 위치. 정하지 않은 값은 NaN이다.</param>
/// <param name="HasAction">페이지로 가는 대신 웹 주소를 여는 것 같은 동작을 하는가.</param>
/// <param name="Uri">열 웹 주소. 없으면 빈 문자열이다.</param>
/// <param name="IsOpen">하위 항목이 펼쳐져 있는가.</param>
public sealed record OutlineEntry(int Depth, string Title, int? Page, Point Position, bool HasAction, string Uri, bool IsOpen);

/// <summary>저장할 목차 한 항목.</summary>
/// <param name="Origin">파일에 있던 항목이면 그 순서. 새로 만들었으면 null이다.</param>
/// <param name="ChangesTarget">가리키는 페이지를 새로 쓴다. 아니면 파일에 적힌 대상을 그대로 둔다.</param>
/// <param name="Page">저장할 문서에서의 페이지 순서. null이면 대상이 없다.</param>
public sealed record OutlineTarget(int Depth, string Title, int? Origin, bool ChangesTarget, int? Page, bool IsOpen);

/// <summary>목차 읽기와 쓰기.</summary>
public sealed partial class PdfDocument
{
    /// <summary>손상된 파일이 끝없이 이어지지 않게 막는 한도.</summary>
    private const int MaximumOutlineDepth = 64;
    private const int MaximumOutlineCount = 100_000;

    /// <summary>파일에 있는 목차.</summary>
    public IReadOnlyList<OutlineEntry> Outline { get; }

    private static OutlineEntry[] ReadOutline(nint document)
    {
        List<OutlineEntry> entries = [];
        HashSet<nint> visited = [];
        Read(0, 0);
        return [.. entries];

        void Read(nint parent, int depth)
        {
            for (nint item = NativeMethods.FPDFBookmark_GetFirstChild(document, parent);
                item != 0 && entries.Count < MaximumOutlineCount && visited.Add(item);
                item = NativeMethods.FPDFBookmark_GetNextSibling(document, item))
            {
                entries.Add(ReadOutlineEntry(document, item, depth));
                if (depth < MaximumOutlineDepth) Read(item, depth + 1);
            }
        }
    }

    private static unsafe OutlineEntry ReadOutlineEntry(nint document, nint item, int depth)
    {
        string title = ReadWide((buffer, bytes) => NativeMethods.FPDFBookmark_GetTitle(item, buffer, bytes));
        nint action = NativeMethods.FPDFBookmark_GetAction(item);
        nint destination = NativeMethods.FPDFBookmark_GetDest(document, item);
        if (destination == 0 && action != 0) destination = NativeMethods.FPDFAction_GetDest(document, action);
        int page = destination == 0 ? -1 : NativeMethods.FPDFDest_GetDestPageIndex(document, destination);
        var position = new Point(double.NaN, double.NaN);
        int hasX = 0, hasY = 0, hasZoom = 0;
        float x = 0, y = 0, zoom = 0;
        if (page >= 0 && NativeMethods.FPDFDest_GetLocationInPage(destination, &hasX, &hasY, &hasZoom, &x, &y, &zoom) != 0)
        {
            position = new Point(hasX != 0 ? x : double.NaN, hasY != 0 ? y : double.NaN);
        }
        string uri = "";
        if (destination == 0 && action != 0)
        {
            uint length = NativeMethods.FPDFAction_GetURIPath(document, action, null, 0);
            if (length is > 1 and < 4096)
            {
                var bytes = new byte[length];
                fixed (byte* first = bytes) NativeMethods.FPDFAction_GetURIPath(document, action, first, length);
                uri = Encoding.UTF8.GetString(bytes, 0, bytes.Length - 1);
            }
        }
        return new OutlineEntry(depth, title, page < 0 ? null : page, position, destination == 0 && action != 0, uri, NativeMethods.FPDFBookmark_GetCount(item) > 0);
    }

    private unsafe delegate uint WideReader(char* buffer, uint bytes);

    /// <summary>길이를 먼저 묻고 채우는 PDFium 함수에서 글자를 읽는다. 길이는 끝의 0까지 센 바이트 수다.</summary>
    private static unsafe string ReadWide(WideReader read)
    {
        uint bytes = read(null, 0);
        if (bytes <= 2) return "";
        var buffer = new char[bytes / 2];
        fixed (char* first = buffer) read(first, bytes);
        return new string(buffer, 0, buffer.Length - 1);
    }

    // ---- 쓰기 ----

    /// <summary>
    /// 저장한 데이터의 목차를 <paramref name="outline"/>으로 바꾼다. 원래 있던 항목은 색이나 웹 주소가 남도록 고쳐 쓴다.
    /// </summary>
    /// <param name="security">데이터가 암호화되어 있으면 새 제목을 암호화할 키. 아니면 null이다.</param>
    private static void WriteOutline(PdfFile file, IReadOnlyList<OutlineTarget> outline, PdfSecurity? security)
    {
        var catalog = new PdfMap(file.Catalog);
        if (file.Trailer["/Root"] is not ObjectReference catalogReference) throw new InvalidDataException("문서 목록이 없어 목차를 저장할 수 없습니다.");
        var old = catalog["/Outlines"];
        var originals = FindOutline(file, old);
        if (outline.Count == 0)
        {
            catalog["/Outlines"] = null;
            if (catalog.Is("/PageMode", "/UseOutlines")) catalog["/PageMode"] = null;
            file.Set(catalogReference.Number, catalog);
            return;
        }

        var pages = FindPages(file);
        var root = old as ObjectReference? ?? file.Add(new PdfMap());
        var references = new ObjectReference[outline.Count];
        var maps = new PdfMap[outline.Count];
        for (int index = 0; index < outline.Count; index++)
        {
            var item = outline[index];
            if (item.Origin is { } origin)
            {
                if (origin >= originals.Count) throw new InvalidDataException("원본의 목차를 읽을 수 없어 저장하지 못했습니다.");
                references[index] = originals[origin];
                maps[index] = new PdfMap((PdfMap)(file.Resolve(originals[origin]) ?? new PdfMap()));
            }
            else
            {
                maps[index] = new PdfMap();
                references[index] = file.Add(maps[index]);
            }
            foreach (string key in new[] { "/Prev", "/Next", "/First", "/Last", "/Count" }) maps[index][key] = null;
            byte[] title = PdfFile.Encode(item.Title);
            maps[index]["/Title"] = security?.Encrypt(title, references[index].Number, references[index].Generation) ?? title;
            if (!item.ChangesTarget) continue;
            maps[index]["/A"] = null;
            maps[index]["/SE"] = null;
            var blank = new PdfToken("null");
            maps[index]["/Dest"] = item.Page is { } page && page < pages.Count
                ? new List<object> { pages[page], new PdfToken("/XYZ"), blank, blank, blank } : null;
        }

        var rootMap = new PdfMap { ["/Type"] = new PdfToken("/Outlines") };
        int total = Link(0, outline.Count, root, rootMap);
        if (total > 0) rootMap["/Count"] = PdfToken.Of(total);
        file.Set(root.Number, rootMap);
        for (int index = 0; index < outline.Count; index++) file.Set(references[index].Number, maps[index]);
        catalog["/Outlines"] = root;
        file.Set(catalogReference.Number, catalog);

        // [start, end)의 항목을 parent 아래에 잇고, 펼쳤을 때 보이는 항목 수를 돌려준다.
        int Link(int start, int end, ObjectReference parent, PdfMap parentMap)
        {
            int visible = 0;
            int previous = -1;
            for (int index = start; index < end;)
            {
                int next = index + 1;
                while (next < end && outline[next].Depth > outline[index].Depth) next++;
                maps[index]["/Parent"] = parent;
                if (previous < 0)
                {
                    parentMap["/First"] = references[index];
                }
                else
                {
                    maps[index]["/Prev"] = references[previous];
                    maps[previous]["/Next"] = references[index];
                }
                parentMap["/Last"] = references[index];
                visible++;
                if (next > index + 1)
                {
                    int inside = Link(index + 1, next, references[index], maps[index]);
                    maps[index]["/Count"] = PdfToken.Of(outline[index].IsOpen ? inside : -inside);
                    if (outline[index].IsOpen) visible += inside;
                }
                previous = index;
                index = next;
            }
            return visible;
        }
    }

    /// <summary>파일의 목차 항목들. <see cref="ReadOutline"/>과 같은 순서다.</summary>
    private static List<ObjectReference> FindOutline(PdfFile file, object? root)
    {
        List<ObjectReference> found = [];
        HashSet<int> visited = [];
        Find(root, 0);
        return found;

        void Find(object? parent, int depth)
        {
            object? next = (file.Resolve(parent) as PdfMap)?["/First"];
            while (next is ObjectReference reference && found.Count < MaximumOutlineCount && file.Resolve(reference) is PdfMap map && visited.Add(reference.Number))
            {
                found.Add(reference);
                if (depth < MaximumOutlineDepth) Find(reference, depth + 1);
                next = map["/Next"];
            }
        }
    }

    /// <summary>모든 페이지를 순서대로 찾는다.</summary>
    private static List<ObjectReference> FindPages(PdfFile file)
    {
        List<ObjectReference> pages = [];
        HashSet<int> visited = [];
        var waiting = new Stack<object>();
        if (file.Catalog["/Pages"] is { } root) waiting.Push(root);
        while (waiting.TryPop(out object? value))
        {
            if (value is not ObjectReference reference || !visited.Add(reference.Number) || file.Resolve(reference) is not PdfMap map) continue;
            if (file.Resolve(map["/Kids"]) is List<object> kids)
            {
                for (int index = kids.Count - 1; index >= 0; index--) waiting.Push(kids[index]);
            }
            else
            {
                pages.Add(reference);
            }
        }
        return pages;
    }
}
