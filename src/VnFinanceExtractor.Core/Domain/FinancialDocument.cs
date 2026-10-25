namespace VnFinanceExtractor.Core.Domain;

public sealed record FinancialDocumentPage(int PageNumber, IReadOnlyList<string> Lines, string CaptureKind);
public sealed record FinancialDocumentSignal(string Code, string Topic, string Assessment, int Page, int Line, string Excerpt);
public sealed record FinancialDocument(string Ticker, int Year, int Quarter, string Scope, string SourceFile, string SourceSha256,
    int TotalPages, bool CaptureComplete, IReadOnlyList<FinancialDocumentPage> Pages, IReadOnlyList<FinancialDocumentSignal> Signals,
    IReadOnlyList<string> QualityWarnings);
