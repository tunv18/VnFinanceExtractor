namespace VnFinanceExtractor.Infrastructure.Parsers;

public sealed record OcrPdfPage(int PageNumber, IReadOnlyList<string> Lines);

public interface IPdfOcrEngine
{
    Task<IReadOnlyList<OcrPdfPage>> ReadAsync(string pdfPath, IProgress<string>? progress, CancellationToken ct);
}
