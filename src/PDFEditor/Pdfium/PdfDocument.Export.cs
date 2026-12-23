using System.Diagnostics;
using System.IO;
using System.Windows.Media.Imaging;

namespace PDFEditor.Pdfium;

/// <summary>고른 페이지만 담은 PDF, 용량을 줄인 PDF, 이미지를 만드는 기능.</summary>
public sealed partial class PdfDocument
{
    /// <summary>
    /// 고른 페이지만 담은 PDF들을 차례로 만든다. 나머지 페이지의 내용은 남기지 않는다.
    /// 암호와 제한은 <paramref name="basis"/>와 같게 하고, <paramref name="password"/>가 있으면 그것을 따른다.
    /// </summary>
    public static IEnumerable<byte[]> Extract(PdfDocument basis, IEnumerable<IReadOnlyList<PageContent>> groups, PasswordChange? password)
    {
        ArgumentNullException.ThrowIfNull(basis);
        ArgumentNullException.ThrowIfNull(groups);
        return ExtractEach();

        IEnumerable<byte[]> ExtractEach()
        {
            var security = SecurityFor(basis, password);
            string? opening = password is null ? basis._password : password.New;
            foreach (var pages in groups)
            {
                byte[] data;
                using (var copy = Copy(pages)) data = copy.ToBytes();
                if (security is not null) data = new PdfFile(data).Write(security);
                CheckExtract(data, pages.Count, opening, security is not null);
                yield return data;
            }
        }
    }

    private static void CheckExtract(byte[] data, int pageCount, string? password, bool isEncrypted)
    {
        try
        {
            using var saved = Open(data, password);
            if (saved.PageCount != pageCount || saved.IsEncrypted != isEncrypted) throw new InvalidDataException("저장할 내용을 확인하지 못해 저장하지 않았습니다.");
        }
        catch (PdfPasswordException ex)
        {
            throw new InvalidDataException("암호가 올바르게 걸리지 않아 저장하지 않았습니다.", ex);
        }
    }

    /// <summary>새로 만드는 파일에 걸 암호. 바꾸지 않았으면 원본의 암호와 제한을 그대로 쓴다.</summary>
    private static PdfSecurity? SecurityFor(PdfDocument basis, PasswordChange? password)
    {
        if (password is not null) return password.New is { } secret ? PdfSecurity.Create(secret) : null;
        return basis.IsEncrypted ? PdfSecurity.Reuse(new PdfFile(basis.ToBytes()), basis._password) : null;
    }

    /// <summary>
    /// <see cref="Assemble"/>과 같은 PDF를 만들되 사진과 스캔 이미지를 다시 압축한다.
    /// 줄어들지 않거나 안전하게 바꿀 수 없으면 줄이지 않은 데이터를 돌려준다.
    /// </summary>
    /// <returns>저장할 데이터와, 줄이지 않았을 때의 크기.</returns>
    public static (byte[] Data, int OriginalSize) Compress(
        PdfDocument basis, IReadOnlyList<PageContent> pages, IReadOnlyList<OutlineTarget>? outline, PasswordChange? password,
        CompressionStrength strength, IProgress<double>? progress = null, CancellationToken cancellationToken = default)
    {
        byte[] original = Assemble(basis, pages, outline, password);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            // 암호화된 이미지는 줄일 수 없으므로 암호를 푼 상태에서 줄이고 다시 건다.
            var file = new PdfFile(Arrange(basis, pages, true));
            if (outline is not null) WriteOutline(file, outline, null);
            double longest = pages.Max(page =>
            {
                var paper = page.Geometry.Media ?? page.Source.ReadBoxes(page.Index).Media;
                return Math.Max(paper.Width, paper.Height);
            });
            if (!PdfImages.Shrink(file, strength, longest, progress, cancellationToken)) return (original, original.Length);
            byte[] reduced = file.Write(SecurityFor(basis, password));
            if (reduced.Length >= original.Length) return (original, original.Length);
            Check(reduced, basis, pages.Count, outline, password);
            return (reduced, original.Length);
        }
        catch (InvalidDataException ex)
        {
            // 구조를 해석할 수 없는 문서는 줄이지 않고 그대로 저장한다.
            Trace.TraceWarning($"용량을 줄이지 못했습니다: {ex.Message}");
            return (original, original.Length);
        }
    }

    /// <summary>페이지를 보이는 그대로 2배 해상도 JPG로 만든다. 읽을 수 없는 페이지면 null.</summary>
    public static byte[]? ToJpeg(PageContent content)
    {
        ArgumentNullException.ThrowIfNull(content);
        const int scale = 2;
        int width = Math.Max((int)Math.Round(content.Size.Width * scale), 1);
        int height = Math.Max((int)Math.Round(content.Size.Height * scale), 1);
        if (content.Render(width, height) is not { } image) return null;
        return PdfImages.EncodeJpeg(image, 90);
    }
}
