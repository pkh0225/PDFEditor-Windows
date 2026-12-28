using System.Collections.Concurrent;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace PDFEditor.Pdfium;

/// <summary>스캔한 페이지처럼 글자 정보가 없는 페이지를 Windows의 문자 인식(OCR)으로 읽는다. 모두 이 PC 안에서 처리한다.</summary>
public sealed partial class PdfDocument
{
    /// <summary>인식할 때 그리는 크기(긴 변, 픽셀). A4에서 200dpi쯤이다.</summary>
    private const int RecognitionSide = 2400;

    /// <summary>인식은 CPU를 많이 쓰므로 한 번에 한 페이지만 한다.</summary>
    private static readonly SemaphoreSlim RecognitionGate = new(1, 1);

    /// <summary>인식한 글자. 다시 읽는 데 오래 걸리므로 문서가 열려 있는 동안 남겨 둔다. 화면에서도 바로 찾아 쓴다.</summary>
    private readonly ConcurrentDictionary<(int Index, PageGeometry Geometry), PageText> _recognized = new();

    /// <summary>이미 인식한 글자. 아직이면 null.</summary>
    internal PageText? FindRecognized(int index, PageGeometry geometry) => _recognized.GetValueOrDefault((index, geometry));

    /// <summary>한국어 인식기가 Windows에 설치되어 있는가. 한국어 인식기는 영문과 숫자도 읽는다.</summary>
    internal static bool CanRecognize => OcrEngine.IsLanguageSupported(new Language("ko"));

    /// <summary>페이지 그림에서 글자를 읽는다. 편집하며 넣은 주석은 읽지 않는다.</summary>
    /// <exception cref="InvalidDataException">페이지를 읽을 수 없다.</exception>
    internal static async Task<PageText> RecognizeTextAsync(PageContent content, CancellationToken cancellationToken)
    {
        await RecognitionGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var known = content.Source._recognized;
            var key = (content.Index, content.Geometry);
            if (known.TryGetValue(key, out var text)) return text;
            text = await Task.Run(() => RecognizeAsync(content, cancellationToken), cancellationToken).ConfigureAwait(false);
            known[key] = text;
            return text;
        }
        finally
        {
            RecognitionGate.Release();
        }
    }

    private static async Task<PageText> RecognizeAsync(PageContent content, CancellationToken cancellationToken)
    {
        var engine = OcrEngine.TryCreateFromLanguage(new Language("ko")) ?? throw new InvalidDataException("한국어 문자 인식을 쓸 수 없습니다.");
        var boxes = (await content.Source.ReadFactsAsync(content.Index).ConfigureAwait(false)).Boxes;
        double scale = Math.Min(RecognitionSide, OcrEngine.MaxImageDimension) / Math.Max(content.Size.Width, content.Size.Height);
        int width = Math.Max((int)(content.Size.Width * scale), 1);
        int height = Math.Max((int)(content.Size.Height * scale), 1);
        var image = await content.Source.RenderAsync(content.Index, width, height, new Int32Rect(0, 0, width, height), cancellationToken, content.Geometry)
            .ConfigureAwait(false) ?? throw new InvalidDataException("페이지를 읽을 수 없습니다.");
        var pixels = new byte[width * height];
        new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0).CopyPixels(pixels, width, 0);
        using var bitmap = SoftwareBitmap.CreateCopyFromBuffer(pixels.AsBuffer(), BitmapPixelFormat.Gray8, width, height);
        OcrResult result;
        try
        {
            result = await engine.RecognizeAsync(bitmap).AsTask(cancellationToken).ConfigureAwait(false);
        }
        catch (COMException ex)
        {
            throw new InvalidDataException("페이지의 글자를 인식할 수 없습니다.", ex);
        }

        // 기울어진 글은 똑바로 세운 상태의 자리를 알려 주므로, 그림 가운데를 중심으로 다시 기울인다.
        var tilt = Matrix.Identity;
        tilt.RotateAt(result.TextAngle ?? 0, width / 2.0, height / 2.0);
        var text = new StringBuilder();
        List<PdfRect> places = [];
        foreach (var line in result.Lines)
        {
            foreach (var word in line.Words)
            {
                // 자리는 낱말마다 알려 주므로 글자 수로 나눈다.
                var whole = word.BoundingRect;
                double step = whole.Width / Math.Max(word.Text.Length, 1);
                for (int index = 0; index < word.Text.Length; index++)
                {
                    var center = tilt.Transform(new Point(whole.X + (index + 0.5) * step, whole.Y + whole.Height / 2));
                    places.Add(content.ToPageRect(boxes, new Rect(
                        (center.X - step / 2) / width, (center.Y - whole.Height / 2) / height, step / width, whole.Height / height)));
                }
                text.Append(word.Text).Append(' ');
                places.Add(default);
            }
            text.Append('\n');
            places.Add(default);
        }
        var turns = new byte[places.Count];
        Array.Fill(turns, (byte)content.TurnsFrom(boxes));
        return new PageText(text.ToString(), [.. places], turns) { IsRecognized = true };
    }
}
