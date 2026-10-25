using System.Text;
using Windows.Data.Pdf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;
using VnFinanceExtractor.Infrastructure.Parsers;

namespace VnFinanceExtractor.Desktop;

/// <summary>Windows 10/11 native PDF renderer and OCR; no external executables or generated financial values.</summary>
public sealed class WindowsPdfOcrEngine : IPdfOcrEngine
{
    private static readonly SemaphoreSlim Workers = new(Math.Max(2, Environment.ProcessorCount / 2), Math.Max(2, Environment.ProcessorCount / 2));

    public async Task<IReadOnlyList<OcrPdfPage>> ReadAsync(string pdfPath, IProgress<string>? progress, CancellationToken ct)
    {
        await Workers.WaitAsync(ct);
        try
        {
            var language = OcrEngine.AvailableRecognizerLanguages.FirstOrDefault(x => x.LanguageTag.StartsWith("vi", StringComparison.OrdinalIgnoreCase));
            var engine = language == null ? OcrEngine.TryCreateFromUserProfileLanguages() : OcrEngine.TryCreateFromLanguage(language);
            engine ??= OcrEngine.IsLanguageSupported(new Language("en-US")) ? OcrEngine.TryCreateFromLanguage(new Language("en-US")) : null;
            if (engine == null) throw new InvalidOperationException("Windows chưa có ngôn ngữ OCR hỗ trợ. Cài gói OCR/ngôn ngữ Windows rồi số hóa lại; không tạo số liệu thay thế.");
            var file = await StorageFile.GetFileFromPathAsync(System.IO.Path.GetFullPath(pdfPath)).AsTask(ct);
            var document = await PdfDocument.LoadFromFileAsync(file).AsTask(ct);
            var pages = new List<OcrPdfPage>();
            for (uint i = 0; i < document.PageCount; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress?.Report($"OCR {System.IO.Path.GetFileName(pdfPath)}: trang {i + 1}/{document.PageCount}; số đọc được cần đối chiếu.");
                using var page = document.GetPage(i);
                double scale = Math.Min(3, (double)OcrEngine.MaxImageDimension / Math.Max(page.Size.Width, page.Size.Height));
                using var stream = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(stream, new PdfPageRenderOptions
                { DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale), DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale) }).AsTask(ct);
                stream.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct);
                using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied).AsTask(ct);
                var result = await engine.RecognizeAsync(bitmap).AsTask(ct);
                // OCR may return the label and numeric columns as separate lines. Rejoin by page coordinates.
                var words = result.Lines.SelectMany(x => x.Words).ToArray();
                var lines = words.GroupBy(w => Math.Round((w.BoundingRect.Y + w.BoundingRect.Height / 2) / 12) * 12)
                    .OrderBy(g => g.Key).Select(g =>
                    {
                        var ordered = g.OrderBy(w => w.BoundingRect.X).ToArray();
                        var text = new StringBuilder();
                        for (int n = 0; n < ordered.Length; n++)
                        {
                            if (n > 0) text.Append(ordered[n].BoundingRect.X - ordered[n - 1].BoundingRect.Right > 25 ? "  " : " ");
                            text.Append(ordered[n].Text);
                        }
                        return text.ToString();
                    }).ToArray();
                pages.Add(new((int)i + 1, lines));
            }
            return pages;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or TypeLoadException or DllNotFoundException or NotSupportedException)
        { throw new InvalidOperationException("OCR tích hợp Windows chưa khả dụng hoặc không đọc được trang PDF: " + ex.Message, ex); }
        finally { Workers.Release(); }
    }
}
