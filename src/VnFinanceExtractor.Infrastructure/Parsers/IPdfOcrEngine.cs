namespace VnFinanceExtractor.Infrastructure.Parsers;

public sealed record OcrPdfPage(int PageNumber, IReadOnlyList<string> Lines)
{
    // Retain geometry for re-mapping without recognizing the same page again.
    public IReadOnlyList<TableWord> Words { get; init; } = [];
}

public interface IPdfOcrEngine
{
    Task<IReadOnlyList<OcrPdfPage>> ReadAsync(string pdfPath, IProgress<string>? progress, CancellationToken ct);
    Task<IReadOnlyList<OcrPdfPage>> ReadAsync(string pdfPath, IProgress<string>? progress, CancellationToken ct, IReadOnlySet<int> retryPages)
        => ReadAsync(pdfPath, progress, ct);
}
