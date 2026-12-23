using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using PDFEditor.Pdfium;

namespace PDFEditor.Services;

/// <summary>마지막으로 만든 서명. 현재 Windows 사용자만 풀 수 있게 DPAPI로 암호화해 저장한다.</summary>
public sealed class SignatureStore(string path)
{
    /// <summary>사진으로 만든 서명이 지나치게 커지지 않게 하는 긴 변의 한계.</summary>
    private const double MaximumSide = 1200;

    private AnnotationPicture? _current;

    /// <summary>저장된 서명. 없거나 읽을 수 없으면 null이다.</summary>
    public AnnotationPicture? Load()
    {
        if (_current is not null) return _current;
        try
        {
            if (!File.Exists(path)) return null;
            byte[] image = ProtectedData.Unprotect(File.ReadAllBytes(path), null, DataProtectionScope.CurrentUser);
            return _current = AnnotationFactory.ReadPicture(image);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            // 다른 PC나 계정에서 복사해 온 파일은 풀 수 없다. 새로 만들게 한다.
            Trace.TraceWarning($"서명을 읽지 못했습니다: {ex.Message}");
            return null;
        }
    }

    /// <summary>서명을 저장한다. 저장하지 못해도 이번 실행 동안은 쓸 수 있다.</summary>
    public AnnotationPicture Save(AnnotationPicture picture)
    {
        ArgumentNullException.ThrowIfNull(picture);
        BitmapSource image = picture.Image;
        double scale = MaximumSide / Math.Max(image.PixelWidth, image.PixelHeight);
        if (scale < 1) image = new TransformedBitmap(image, new ScaleTransform(scale, scale));
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        byte[] data = stream.ToArray();
        _current = AnnotationFactory.ReadPicture(data);
        try
        {
            if (Path.GetDirectoryName(path) is { Length: > 0 } folder) Directory.CreateDirectory(folder);
            File.WriteAllBytes(path, ProtectedData.Protect(data, null, DataProtectionScope.CurrentUser));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException)
        {
            Trace.TraceWarning($"서명을 저장하지 못했습니다: {ex.Message}");
        }
        return _current;
    }
}
