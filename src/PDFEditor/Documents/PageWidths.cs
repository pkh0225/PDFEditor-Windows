namespace PDFEditor.Documents;

/// <summary>이미지로 새 페이지를 만들 때 쓸 너비를 고른다.</summary>
internal static class PageWidths
{
    private const double A4Width = 595;
    /// <summary>이보다 넓은 페이지는 픽셀을 pt로 저장한 스캔으로 보고 제외한다.</summary>
    private const double MaximumPaperWidth = 1300;

    /// <summary>가장 많은 페이지가 쓰는 너비. 같은 수면 넓은 쪽이다.</summary>
    public static double Common(IEnumerable<double> widths)
    {
        double[] all = [.. widths.Where(width => width > 1)];
        if (all.Length == 0) return A4Width;
        double[] paper = [.. all.Where(width => width <= MaximumPaperWidth)];
        // 1pt 안팎의 차이는 같은 용지로 본다.
        return (paper.Length > 0 ? paper : all)
            .GroupBy(width => Math.Round(width / 2))
            .OrderByDescending(group => group.Count()).ThenByDescending(group => group.Max())
            .First().Max();
    }
}
