using System.IO;
using VnFinanceExtractor.Core.Runtime;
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
public sealed class WindowsPdfOcrEngine(string? cacheDirectory = null) : IPdfOcrEngine
{
    private sealed record OcrCheckpoint(string Identity, bool Complete, List<OcrPdfPage> Pages);
    private static readonly SemaphoreSlim Workers = new(ProcessingParallelism.Current.OcrWorkers, ProcessingParallelism.Current.OcrWorkers);

    public Task<IReadOnlyList<OcrPdfPage>> ReadAsync(string pdfPath, IProgress<string>? progress, CancellationToken ct)
        => ReadCoreAsync(pdfPath, progress, ct, null);
    public Task<IReadOnlyList<OcrPdfPage>> ReadAsync(string pdfPath, IProgress<string>? progress, CancellationToken ct, IReadOnlySet<int> retryPages)
        => ReadCoreAsync(pdfPath, progress, ct, retryPages);
    private async Task<IReadOnlyList<OcrPdfPage>> ReadCoreAsync(string pdfPath, IProgress<string>? progress, CancellationToken ct, IReadOnlySet<int>? retryPages)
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
            if (retryPages?.Any(p => p > document.PageCount) == true) throw new ArgumentException($"PDF chỉ có {document.PageCount} trang.");
            var info = new FileInfo(pdfPath);
            string identity = $"ocr-capture-v2:{info.FullName}:{info.Length}:{info.LastWriteTimeUtc.Ticks}:{engine.RecognizerLanguage.LanguageTag}";
            string? cacheFile = cacheDirectory == null ? null : System.IO.Path.Combine(cacheDirectory,
                Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(identity))) + ".json");
            var pages = new List<OcrPdfPage>();
            bool cacheComplete = false;
            if (cacheFile != null && File.Exists(cacheFile))
                try
                {
                    var saved = System.Text.Json.JsonSerializer.Deserialize<OcrCheckpoint>(await File.ReadAllTextAsync(cacheFile, ct));
                    if (saved?.Identity == identity)
                    {
                        pages = saved.Pages.Select(p => p.Words.Count > 0
                            ? p with { Lines = TableLineLayout.Read(p.Words) } : p).ToList();
                        cacheComplete = saved.Complete;
                        if (saved.Complete && retryPages == null) return pages;
                    }
                }
                catch (Exception ex) when (ex is IOException or System.Text.Json.JsonException) { /* Re-read damaged cache. */ }
            async Task Checkpoint(bool complete)
            {
                if (cacheFile == null) return;
                Directory.CreateDirectory(cacheDirectory!);
                string temporary = cacheFile + ".tmp";
                await File.WriteAllTextAsync(temporary, System.Text.Json.JsonSerializer.Serialize(new OcrCheckpoint(identity, complete, pages)), ct);
                File.Move(temporary, cacheFile, true);
            }
            var parser = new PdfFinancialParser();
            bool tablesComplete = parser.HasPrimaryStatements(pdfPath, pages);
            uint limit = cacheComplete ? (uint)Math.Max(pages.Select(p => p.PageNumber).DefaultIfEmpty(0).Max(), retryPages?.DefaultIfEmpty(0).Max() ?? 0) : document.PageCount;
            for (uint i = 0; i < Math.Min(limit, document.PageCount); i++)
            {
                ct.ThrowIfCancellationRequested();
                if (pages.Any(p => p.PageNumber == i + 1) && retryPages?.Contains((int)i + 1) != true) continue;
                progress?.Report($"OCR {System.IO.Path.GetFileName(pdfPath)}: trang {i + 1}/{document.PageCount}; số đọc được cần đối chiếu.");
                using var page = document.GetPage(i);
                double scale = Math.Min(3, (double)OcrEngine.MaxImageDimension / Math.Max(page.Size.Width, page.Size.Height));
                using var stream = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(stream, new PdfPageRenderOptions
                { DestinationWidth = (uint)Math.Max(1, page.Size.Width * scale), DestinationHeight = (uint)Math.Max(1, page.Size.Height * scale) }).AsTask(ct);
                stream.Seek(0);
                var decoder = await BitmapDecoder.CreateAsync(stream).AsTask(ct);
                async Task<TableWord[]> Recognize(BitmapRotation rotation)
                {
                    using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied,
                        new BitmapTransform { Rotation = rotation }, ExifOrientationMode.IgnoreExifOrientation,
                        ColorManagementMode.DoNotColorManage).AsTask(ct);
                    var recognition = await engine.RecognizeAsync(bitmap).AsTask(ct);
                    return recognition.Lines.SelectMany(x => x.Words).Select(w => new TableWord(w.Text,
                        w.BoundingRect.X, w.BoundingRect.Y, w.BoundingRect.Width, w.BoundingRect.Height)).ToArray();
                }
                var words = await Recognize(BitmapRotation.None);
                var lines = TableLineLayout.Read(words);
                int score = PdfFinancialParser.OrientationScore(lines);
                if (score < 20)
                    foreach (var rotation in new[] { BitmapRotation.Clockwise90Degrees, BitmapRotation.Clockwise270Degrees, BitmapRotation.Clockwise180Degrees })
                    {
                        var candidate = await Recognize(rotation);
                        var candidateLines = TableLineLayout.Read(candidate);
                        int candidateScore = PdfFinancialParser.OrientationScore(candidateLines);
                        if (candidateScore > score) { words = candidate; lines = candidateLines; score = candidateScore; }
                        if (score >= 30) break;
                    }
                pages.RemoveAll(p => p.PageNumber == i + 1);
                pages.Add(new((int)i + 1, lines) { Words = words });
                pages.Sort((a, b) => a.PageNumber.CompareTo(b.PageNumber));
                string header = PdfFinancialParser.NormalizeHeader(string.Join(" ", lines.Take(25)));
                // Only stop at the notes boundary, never at an arbitrary page limit or first balance sheet.
                if (tablesComplete && (header.Contains("THUYET MINH BAO CAO") || header.Contains("NOTES TO THE FINANCIAL")
                    || System.Text.RegularExpressions.Regex.IsMatch(header, @"\bB[.\s]*09[A-Z]?\s*[-–_]\s*DN")))
                {
                    progress?.Report($"OCR {System.IO.Path.GetFileName(pdfPath)}: đã đọc đủ ba bảng chính; bỏ qua phần thuyết minh.");
                    await Checkpoint(true);
                    break;
                }
                if (!tablesComplete && (header.Contains("CUOI KY") || header.Contains("CASH")
                    || header.Contains("LUU CHUYEN") || header.Contains("THUYET MINH BAO CAO")))
                    tablesComplete = parser.HasPrimaryStatements(pdfPath, pages);
                await Checkpoint(cacheComplete || i + 1 == document.PageCount);
            }
            return pages;
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or TypeLoadException or DllNotFoundException or NotSupportedException)
        { throw new InvalidOperationException("OCR tích hợp Windows chưa khả dụng hoặc không đọc được trang PDF: " + ex.Message, ex); }
        finally { Workers.Release(); }
    }
}
