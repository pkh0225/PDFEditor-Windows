using System.Windows.Media.Imaging;
using PDFEditor.Pdfium;

namespace PDFEditor.Documents;

/// <summary>최근에 본 썸네일을 정해진 메모리만큼만 보관한다. 넘치면 오래된 것부터 버리고 필요할 때 다시 그린다.</summary>
public sealed class ThumbnailCache(long capacity = 64 * 1024 * 1024)
{
    private readonly LinkedList<(PageContent Page, BitmapSource Image)> _recent = new();
    private readonly Dictionary<PageContent, LinkedListNode<(PageContent Page, BitmapSource Image)>> _nodes = [];
    private long _bytes;

    public BitmapSource? Find(PageContent page)
    {
        if (!_nodes.TryGetValue(page, out var node)) return null;
        _recent.Remove(node);
        _recent.AddFirst(node);
        return node.Value.Image;
    }

    public void Add(PageContent page, BitmapSource image)
    {
        if (_nodes.TryGetValue(page, out var existing)) Remove(existing);
        _nodes[page] = _recent.AddFirst((page, image));
        _bytes += SizeOf(image);
        while (_bytes > capacity && _recent.Count > 1 && _recent.Last is { } oldest) Remove(oldest);
    }

    public void Clear()
    {
        _recent.Clear();
        _nodes.Clear();
        _bytes = 0;
    }

    private void Remove(LinkedListNode<(PageContent Page, BitmapSource Image)> node)
    {
        _recent.Remove(node);
        _nodes.Remove(node.Value.Page);
        _bytes -= SizeOf(node.Value.Image);
    }

    private static long SizeOf(BitmapSource image) => 4L * image.PixelWidth * image.PixelHeight;
}
