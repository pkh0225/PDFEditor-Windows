using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PDFEditor.Pdfium;

/// <summary>용량을 줄이는 강도. 강할수록 파일은 작아지고 사진과 스캔은 흐려진다.</summary>
public enum CompressionStrength
{
    Low,
    Medium,
    High,
}

/// <summary>PDF 안의 이미지 개체만 JPEG으로 다시 압축한다. 글자, 주석, 양식은 건드리지 않는다.</summary>
internal static class PdfImages
{
    /// <summary>이보다 작은 이미지는 줄여도 이득이 없다.</summary>
    private const int MinimumLength = 4096;
    /// <summary>압축을 풀었을 때 이보다 큰 이미지는 메모리를 지나치게 쓰므로 그대로 둔다.</summary>
    private const long MaximumPixelBytes = 600_000_000;

    private sealed record Job(int Number, PdfStream Stream, int Components);

    private static (int Quality, int Resolution, int MaximumSide) SettingsOf(CompressionStrength strength) => strength switch
    {
        CompressionStrength.Low => (85, 200, 3500),
        CompressionStrength.Medium => (70, 144, 2400),
        _ => (45, 96, 1600),
    };

    /// <summary>줄일 수 있는 이미지를 바꾼다.</summary>
    /// <param name="longestSide">가장 큰 페이지의 긴 변(pt). 이미지가 이 길이를 채운다고 보고 필요한 해상도만 남긴다.</param>
    /// <returns>바꾼 이미지가 있으면 true.</returns>
    public static bool Shrink(PdfFile file, CompressionStrength strength, double longestSide, IProgress<double>? progress, CancellationToken cancellationToken)
    {
        var (quality, resolution, maximumSide) = SettingsOf(strength);
        int side = Math.Clamp((int)(longestSide / 72 * resolution), 1, maximumSide);
        var jobs = FindJobs(file);
        // 이미지마다 걸리는 시간이 크게 다르므로 개수가 아니라 데이터 크기로 진행률을 잰다.
        double total = jobs.Sum(job => (double)job.Stream.Data.Length);
        double done = 0;
        var results = new PdfStream?[jobs.Count];
        var gate = new Lock();
        // 큰 이미지를 한꺼번에 풀면 메모리가 부족할 수 있어 동시에 네 장까지만 처리한다.
        var options = new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 4) };
        // PdfFile은 여러 스레드에서 쓸 수 없으므로 압축을 풀 때 필요한 값은 미리 읽어 둔다.
        var sources = jobs.Select(job => Source.Read(file, job.Stream.Map)).ToArray();
        Parallel.For(0, jobs.Count, options, index =>
        {
            results[index] = sources[index] is { } source ? Recompress(jobs[index], source, quality, side) : null;
            lock (gate)
            {
                done += jobs[index].Stream.Data.Length;
                progress?.Report(done / total);
            }
        });
        bool isChanged = false;
        for (int index = 0; index < jobs.Count; index++)
        {
            if (results[index] is not { } reduced) continue;
            file.Set(jobs[index].Number, reduced);
            isChanged = true;
        }
        return isChanged;
    }

    /// <summary>회색과 RGB 8비트 이미지만 고른다. 색인 색, CMYK, 흑백 1비트, 투명도로 쓰는 이미지는 그대로 둔다.</summary>
    private static List<Job> FindJobs(PdfFile file)
    {
        List<Job> jobs = [];
        HashSet<int> masks = [];
        foreach (int number in file.Numbers)
        {
            if (file.Get(number) is not PdfStream stream || !stream.Map.Is("/Subtype", "/Image")) continue;
            var map = stream.Map;
            foreach (string key in new[] { "/SMask", "/Mask" })
            {
                if (map[key] is ObjectReference mask) masks.Add(mask.Number);
            }
            if (map["/ImageMask"] is not null || map["/Decode"] is not null || stream.Data.Length <= MinimumLength) continue;
            // 특정 색을 투명하게 보이는 이미지는 압축으로 색이 바뀌면 안 된다.
            if (file.Resolve(map["/Mask"]) is List<object>) continue;
            // 미리 곱한 투명도는 이미지와 크기가 같아야 한다.
            if (file.Resolve(map["/SMask"]) is PdfStream soft && soft.Map["/Matte"] is not null) continue;
            if (file.Resolve(map["/BitsPerComponent"]) is not PdfToken { Integer: 8 }) continue;
            if (ComponentsOf(file, map["/ColorSpace"]) is { } components) jobs.Add(new Job(number, stream, components));
        }
        jobs.RemoveAll(job => masks.Contains(job.Number));
        return jobs;
    }

    private static int? ComponentsOf(PdfFile file, object? space)
    {
        switch (file.Resolve(space))
        {
            case PdfToken { Text: "/DeviceRGB" }:
                return 3;
            case PdfToken { Text: "/DeviceGray" }:
                return 1;
            case List<object> { Count: > 1 } list when file.Resolve(list[0]) is PdfToken kind:
                if (kind.Text == "/CalRGB") return 3;
                if (kind.Text == "/CalGray") return 1;
                if (kind.Text != "/ICCBased" || file.Resolve(list[1]) is not PdfStream profile) return null;
                return file.Resolve(profile.Map["/N"]) is PdfToken { Integer: (1 or 3) and var count } ? count : null;
            default:
                return null;
        }
    }

    /// <summary>이미지 데이터가 저장된 방식.</summary>
    private sealed record Source(bool IsJpeg, int Width, int Height, int Predictor, int Columns, int Colors, int Bits)
    {
        public static Source? Read(PdfFile file, PdfMap map)
        {
            object? filter = file.Resolve(map["/Filter"]);
            object? settings = file.Resolve(map["/DecodeParms"]);
            if (filter is List<object> filters)
            {
                if (filters.Count != 1) return null;
                filter = file.Resolve(filters[0]);
            }
            if (settings is List<object> list) settings = list.Count > 0 ? file.Resolve(list[0]) : null;
            if (settings is PdfToken { Text: "null" }) settings = null;
            int Number(PdfMap from, string key, int missing) => file.Resolve(from[key]) is PdfToken { Integer: { } value } ? value : missing;
            int width = Number(map, "/Width", 0);
            int height = Number(map, "/Height", 0);
            if (width is < 1 or > 100_000 || height is < 1 or > 100_000) return null;
            if (filter is PdfToken { Text: "/DCTDecode" }) return settings is null ? new Source(true, width, height, 1, 1, 1, 8) : null;
            if (filter is not PdfToken { Text: "/FlateDecode" }) return null;
            if (settings is not PdfMap options) return new Source(false, width, height, 1, 1, 1, 8);
            return new Source(false, width, height, Number(options, "/Predictor", 1), Number(options, "/Columns", 1),
                Number(options, "/Colors", 1), Number(options, "/BitsPerComponent", 8));
        }
    }

    private static PdfStream? Recompress(Job job, Source source, int quality, int maximumSide)
    {
        BitmapSource? image;
        try
        {
            image = source.IsJpeg ? DecodeJpeg(job) : DecodePixels(job, source);
        }
        catch (Exception ex) when (ex is NotSupportedException or IOException or InvalidDataException or ArgumentException or OverflowException or COMException)
        {
            // 손상됐거나 해석할 수 없는 이미지는 원래대로 둔다.
            return null;
        }
        if (image is null) return null;
        double scale = Math.Min(1, (double)maximumSide / Math.Max(image.PixelWidth, image.PixelHeight));
        if (scale < 1)
        {
            image = new TransformedBitmap(image, new ScaleTransform(
                Math.Max(Math.Round(image.PixelWidth * scale), 1) / image.PixelWidth, Math.Max(Math.Round(image.PixelHeight * scale), 1) / image.PixelHeight));
        }
        byte[] encoded = EncodeJpeg(image, quality);
        // 거의 줄지 않는데 화질만 떨어지는 경우는 원래 이미지를 쓴다.
        if (encoded.Length >= job.Stream.Data.Length * 0.95) return null;
        var map = new PdfMap(job.Stream.Map)
        {
            ["/Width"] = PdfToken.Of(image.PixelWidth),
            ["/Height"] = PdfToken.Of(image.PixelHeight),
            ["/Filter"] = new PdfToken("/DCTDecode"),
            ["/DecodeParms"] = null,
        };
        return new PdfStream(map, encoded);
    }

    public static byte[] EncodeJpeg(BitmapSource image, int quality)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = quality };
        encoder.Frames.Add(BitmapFrame.Create(image));
        using var output = new MemoryStream();
        encoder.Save(output);
        return output.ToArray();
    }

    /// <summary>색 공간 정의는 원래 것을 그대로 쓰므로 픽셀 값을 변환하지 않고 읽는다.</summary>
    private static BitmapSource? DecodeJpeg(Job job)
    {
        byte[] data = job.Stream.Data.ToArray();
        if (IsStoredAsRgb(data)) return null;
        var (_, image) = PdfDocument.Decode(data);
        if ((long)image.PixelWidth * image.PixelHeight * job.Components > MaximumPixelBytes) return null;
        return image.Format == (job.Components == 3 ? PixelFormats.Bgr24 : PixelFormats.Gray8) ? image : null;
    }

    /// <summary>YCbCr로 바꾸지 않고 저장한 JPEG인가. 앱마다 색을 다르게 읽을 수 있어 건드리지 않는다.</summary>
    private static bool IsStoredAsRgb(byte[] data)
    {
        for (int position = 2; position + 4 <= data.Length && data[position] == 0xFF;)
        {
            byte marker = data[position + 1];
            if (marker == 0xDA) return false;
            int length = data[position + 2] << 8 | data[position + 3];
            // Adobe 표시(APP14)의 마지막 바이트가 0이면 색을 변환하지 않았다는 뜻이다.
            if (marker == 0xEE && length >= 14 && position + 16 <= data.Length && data.AsSpan(position + 4).StartsWith("Adobe"u8)) return data[position + 15] == 0;
            position += 2 + length;
        }
        return false;
    }

    private static BitmapSource? DecodePixels(Job job, Source source)
    {
        int stride = checked(source.Width * job.Components);
        long needed = (long)stride * source.Height;
        if (needed > MaximumPixelBytes) return null;
        var pixels = new byte[needed];
        using var input = new ZLibStream(new MemoryStream(job.Stream.Data.ToArray()), CompressionMode.Decompress);
        if (source.Predictor == 1)
        {
            input.ReadExactly(pixels);
        }
        else
        {
            // PNG 방식의 예측만 다룬다.
            if (source.Predictor < 10 || source.Bits != 8 || source.Colors != job.Components || source.Columns != source.Width) return null;
            if (!ReadPredicted(input, pixels, stride, job.Components)) return null;
        }
        if (job.Components == 3)
        {
            for (int index = 0; index < pixels.Length; index += 3) (pixels[index], pixels[index + 2]) = (pixels[index + 2], pixels[index]);
        }
        return BitmapSource.Create(source.Width, source.Height, 96, 96, job.Components == 3 ? PixelFormats.Bgr24 : PixelFormats.Gray8, null, pixels, stride);
    }

    private static bool ReadPredicted(Stream input, byte[] pixels, int stride, int unit)
    {
        for (int start = 0; start < pixels.Length; start += stride)
        {
            int kind = input.ReadByte();
            if (kind is < 0 or > 4) return false;
            input.ReadExactly(pixels, start, stride);
            for (int x = 0; x < stride; x++)
            {
                int left = x >= unit ? pixels[start + x - unit] : 0;
                int up = start > 0 ? pixels[start + x - stride] : 0;
                int corner = x >= unit && start > 0 ? pixels[start + x - stride - unit] : 0;
                pixels[start + x] += (byte)(kind switch
                {
                    0 => 0,
                    1 => left,
                    2 => up,
                    3 => (left + up) / 2,
                    _ => Paeth(left, up, corner),
                });
            }
        }
        return true;
    }

    private static int Paeth(int left, int up, int corner)
    {
        int estimate = left + up - corner;
        int toLeft = Math.Abs(estimate - left);
        int toUp = Math.Abs(estimate - up);
        int toCorner = Math.Abs(estimate - corner);
        if (toLeft <= toUp && toLeft <= toCorner) return left;
        return toUp <= toCorner ? up : corner;
    }
}
