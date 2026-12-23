using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace PDFEditor.Pdfium;

/// <summary>페이지 그림에서 글줄의 기울기를 잰다.</summary>
internal static class PageSkew
{
    /// <summary>이보다 작은 기울기(도)는 이미 수평으로 본다.</summary>
    public const double Minimum = 0.15;
    /// <summary>바로잡는 최대 기울기(도). 그보다 크면 90° 회전이 필요한 경우다.</summary>
    public const double Maximum = 15;
    /// <summary>기울기를 잴 때 그리는 크기(긴 변, 픽셀).</summary>
    public const int ImageSide = 1200;

    private const int DarkThreshold = 40;

    /// <summary>배경보다 어두운 픽셀 하나. 좌표는 그림 가운데가 원점이다.</summary>
    private readonly record struct Dot(float X, float Y, int Weight);

    /// <summary>글자로 보이는 덩어리.</summary>
    private readonly record struct Blob(double X, double Y, double Width, double Height);

    /// <summary>글줄이 기운 각도. 양수면 오른쪽으로 갈수록 내려가므로 시계 반대 방향으로 돌려야 한다.</summary>
    /// <param name="hasText">글자 정보가 있는 페이지인가. 아니면 그림에서 글자를 찾는다.</param>
    /// <returns>글자가 없으면 null.</returns>
    public static double? Measure(BitmapSource image, bool hasText)
    {
        var gray = new FormatConvertedBitmap(image, PixelFormats.Gray8, null, 0);
        int width = gray.PixelWidth;
        int height = gray.PixelHeight;
        var pixels = new byte[width * height];
        gray.CopyPixels(pixels, width, 0);

        int paper = FindPaper(pixels);
        List<Dot> dots = [];
        for (int index = 0; index < pixels.Length; index++)
        {
            int dark = paper - pixels[index];
            if (dark > DarkThreshold) dots.Add(new Dot(index % width - width / 2f, index / width - height / 2f, dark));
        }
        if (dots.Count == 0) return null;

        double best = 0;
        double bestScore = -1;
        double total = 0;
        const int steps = (int)Maximum * 5;
        for (int step = -steps; step <= steps; step++) total += Try(step / 5.0);
        double coarse = best;
        for (int step = -6; step <= 6; step++) Try(coarse + step * 0.05);
        if (hasText) return best;

        // 사진이나 무늬는 어느 각도에서나 점수가 비슷하고, 글자처럼 줄지어 있지도 않다.
        bool isSharp = bestScore > total / (steps * 2 + 1) * 1.5;
        return isSharp && HasTextLines(FindBlobs(pixels, width, height, paper), best) ? best : null;

        double Try(double angle)
        {
            double score = Score(dots, width, height, angle);
            if (score > bestScore) (best, bestScore) = (angle, score);
            return score;
        }
    }

    /// <summary>종이의 밝기. 누렇거나 어둡게 스캔한 종이도 배경으로 볼 수 있게 가장 흔한 밝기를 찾는다.</summary>
    private static int FindPaper(byte[] pixels)
    {
        var counts = new int[256];
        foreach (byte pixel in pixels) counts[pixel]++;
        int best = 255;
        long most = -1;
        for (int level = 0; level < 256; level++)
        {
            long near = 0;
            for (int other = Math.Max(level - 4, 0); other <= Math.Min(level + 4, 255); other++) near += counts[other];
            if (near > most) (best, most) = (level, near);
        }
        return best;
    }

    /// <summary>
    /// 그림을 이 각도만큼 되돌렸을 때 가로줄마다 어두운 정도가 얼마나 또렷하게 갈리는가. 글줄과 표 선이 수평일수록 크다.
    /// </summary>
    private static double Score(List<Dot> dots, int width, int height, double degrees)
    {
        var (sine, cosine) = Math.SinCos(degrees * Math.PI / 180);
        int half = (int)(Math.Abs(width * sine) + Math.Abs(height * cosine)) / 2 + 2;
        var rows = new double[half * 2 + 1];
        foreach (var dot in dots)
        {
            // 줄 사이에 걸친 만큼 나눠 더해야 작은 각도 차이도 구별된다.
            double y = dot.Y * cosine - dot.X * sine + half;
            int row = (int)y;
            double part = y - row;
            rows[row] += dot.Weight * (1 - part);
            rows[row + 1] += dot.Weight * part;
        }
        double total = 0;
        for (int row = 1; row < rows.Length; row++)
        {
            double change = rows[row] - rows[row - 1];
            total += change * change;
        }
        return total;
    }

    /// <summary>이어진 어두운 픽셀을 묶어 글자 크기의 덩어리만 고른다.</summary>
    private static List<Blob> FindBlobs(byte[] pixels, int width, int height, int paper)
    {
        var seen = new bool[pixels.Length];
        var waiting = new Stack<int>();
        List<Blob> blobs = [];
        for (int start = 0; start < pixels.Length; start++)
        {
            if (seen[start] || paper - pixels[start] <= DarkThreshold) continue;
            int left = width, right = 0, top = height, bottom = 0;
            seen[start] = true;
            waiting.Push(start);
            while (waiting.TryPop(out int index))
            {
                int x = index % width;
                int y = index / width;
                (left, right, top, bottom) = (Math.Min(left, x), Math.Max(right, x), Math.Min(top, y), Math.Max(bottom, y));
                for (int ny = Math.Max(y - 1, 0); ny <= Math.Min(y + 1, height - 1); ny++)
                {
                    for (int nx = Math.Max(x - 1, 0); nx <= Math.Min(x + 1, width - 1); nx++)
                    {
                        int next = ny * width + nx;
                        if (seen[next] || paper - pixels[next] <= DarkThreshold) continue;
                        seen[next] = true;
                        waiting.Push(next);
                    }
                }
            }
            double blobWidth = right - left + 1;
            double blobHeight = bottom - top + 1;
            // 기울어진 단어는 글자끼리 붙어 옆으로 길어질 수 있다.
            if (blobHeight is < 5 or > 90 || blobWidth is < 2 or > 400 || blobWidth > blobHeight * 14 || blobHeight > blobWidth * 14) continue;
            blobs.Add(new Blob((left + right) / 2.0 - width / 2.0, (top + bottom) / 2.0 - height / 2.0, blobWidth, blobHeight));
        }
        return blobs;
    }

    /// <summary>비슷한 높이의 덩어리들이 한 줄로 나란히 이어지는가.</summary>
    private static bool HasTextLines(List<Blob> blobs, double degrees)
    {
        const int needed = 8;
        // 무늬가 많은 사진은 덩어리가 지나치게 많다. 모두 견주면 오래 걸리므로 일부만 본다.
        if (blobs.Count > 4000) blobs = [.. blobs.Where((_, index) => index % (blobs.Count / 4000 + 1) == 0)];
        if (blobs.Count < needed) return false;
        var (sine, cosine) = Math.SinCos(degrees * Math.PI / 180);
        Blob[] level = [.. blobs.Select(blob => blob with { X = blob.X * cosine + blob.Y * sine, Y = blob.Y * cosine - blob.X * sine }).OrderBy(blob => blob.X)];
        int lined = 0;
        for (int index = 0; index < level.Length; index++)
        {
            var blob = level[index];
            int neighbors = 0;
            double reach = blob.Height * 8 + blob.Width;
            for (int side = -1; side <= 1; side += 2)
            {
                for (int other = index + side; other >= 0 && other < level.Length && Math.Abs(level[other].X - blob.X) < reach; other += side)
                {
                    var next = level[other];
                    if (Math.Abs(next.Y - blob.Y) < Math.Max(next.Height, blob.Height) * 0.4
                        && next.Height < blob.Height * 2 && blob.Height < next.Height * 2) neighbors++;
                }
            }
            if (neighbors >= 2) lined++;
        }
        return lined >= needed && lined >= level.Length * 0.4;
    }
}
