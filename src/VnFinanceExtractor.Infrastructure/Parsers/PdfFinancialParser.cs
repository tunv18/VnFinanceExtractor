using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using UglyToad.PdfPig;
using UglyToad.PdfPig.Content;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;

namespace VnFinanceExtractor.Infrastructure.Parsers;

public class PdfExtractionResult
{
    public FinancialReportingFamily ReportingFamily { get; set; } = FinancialReportingFamily.Unknown;
    public string FilePath { get; set; } = string.Empty;
    public string DetectedTicker { get; set; } = string.Empty;
    public int DetectedYear { get; set; }
    public int DetectedQuarter { get; set; }
    public List<OcrPdfPage> SourcePages { get; set; } = [];
    public FinancialDocument? Document { get; set; }
    public List<int> OcrPageNumbers { get; set; } = [];
    public List<PdfPageIssue> PageIssues { get; set; } = [];
    public List<OcrPdfPage> OriginalTextLayerPages { get; set; } = [];
    public int TotalPages { get; set; }
    public bool IsOcrDerived { get; set; }
    public bool IsScannedPdf { get; set; }
    public BalanceSheet? BalanceSheet { get; set; }
    public IncomeStatement? IncomeStatement { get; set; }
    public CashFlowStatement? CashFlowStatement { get; set; }
    public AuditorOpinion? AuditorOpinion { get; set; }
    public AuditReport? AuditReport { get; set; }
    public List<string> ExtractionLogs { get; set; } = [];
}

/// <summary>
/// Bóc tách bảng nguồn PDF; ánh xạ ý nghĩa chỉ tiêu theo loại hình, giữ mã gốc và các dòng chưa ánh xạ.
/// Hỗ trợ cả văn bản tiếng Việt có dấu và không dấu (hoặc lỗi font/bảng mã TCVN3, VNI)
/// Bóc tách đầy đủ cả Ý kiến của kiểm toán viên độc lập (VSA 700 / 705)
/// </summary>
public class PdfFinancialParser
{
    private static readonly Regex RowCode = new(@"(?<![\d.])(?<code>\d{1,3}(?:\.\d+)?)(?![\d.])", RegexOptions.Compiled);
    private static readonly Regex NumericCell = new(@"^(?:\(?[−-]?\d+(?:[.,]\d+)*\)?|[-–—])$", RegexOptions.Compiled);

    public PdfExtractionResult Parse(string pdfPath, CancellationToken cancellationToken = default)
    {
        var result = new PdfExtractionResult
        {
            FilePath = pdfPath
        };

        if (!File.Exists(pdfPath))
        {
            result.ExtractionLogs.Add($"[LỖI] Không tìm thấy file: {pdfPath}");
            return result;
        }

        try
        {
            using var document = PdfDocument.Open(pdfPath);
            result.TotalPages = document.NumberOfPages;

            var allPageTexts = new List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)>();
            int textWordCount = 0;
            int meaningfulTextPages = 0, sampleImages = 0;
            var imageOnlyPages = new HashSet<int>();

            for (int i = 1; i <= document.NumberOfPages; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = document.GetPage(i);
                var words = page.GetWords().ToList();
                textWordCount += words.Count;
                if (words.Count >= 40) meaningfulTextPages++;
                int imageCount = words.Count < 40 ? page.GetImages().Count() : 0;
                if (i <= 5) sampleImages += imageCount;
                if (words.Count < 5 && imageCount > 0) imageOnlyPages.Add(i);

                var lines = GroupWordsIntoLines(words);
                string pageText = string.Join("\n", lines);
                string normalizedText = RemoveDiacritics(pageText).ToUpperInvariant();
                allPageTexts.Add((i, pageText, normalizedText, lines));
                result.SourcePages.Add(new(i, lines));
            }

            result.PageIssues = PdfPageQuality.Inspect(result.SourcePages, imageOnlyPages).ToList();
            DetectMetadataFromFileName(pdfPath, result);

            if (result.TotalPages > 0 && (textWordCount < 5 || meaningfulTextPages == 0 && sampleImages > 0))
            {
                result.IsScannedPdf = true;
                result.ExtractionLogs.Add($"[PHÁT HIỆN] Tệp PDF '{Path.GetFileName(pdfPath)}' gồm {result.TotalPages} trang, dạng scan hình ảnh (Scanned Bitmap Image, {sampleImages} ảnh mẫu).");
                result.ExtractionLogs.Add($"[THÔNG TIN TỆP] Mã cổ phiếu: {result.DetectedTicker} | Quý: {result.DetectedQuarter} | Năm: {result.DetectedYear}");
                result.ExtractionLogs.Add("[KHÔNG SỐ HÓA] Tệp không có lớp văn bản điện tử (text layer) nên không thể đọc số liệu chính xác. Cần OCR để số hóa bản scan. Hệ thống KHÔNG tạo số liệu thay thế.");
                return result;
            }

            DetectMetadata(allPageTexts, result);
            result.ReportingFamily = FinancialReportingClassifier.Detect(string.Join("\n", allPageTexts.Take(6).SelectMany(p => p.Lines.Take(8))));

            result.AuditorOpinion = ExtractAuditorOpinion(allPageTexts, result);
            result.BalanceSheet = ExtractBalanceSheet(allPageTexts, result);
            result.IncomeStatement = ExtractIncomeStatement(allPageTexts, result);
            result.CashFlowStatement = ExtractCashFlowStatement(allPageTexts, result);
            InheritDocumentEvidence(result, allPageTexts);
            // Keep the entire report, including notes; statement parsing still stops at note boundaries.

            result.AuditReport = AccountingValidator.Audit(result.BalanceSheet, result.IncomeStatement, result.CashFlowStatement);
            if (result.AuditReport != null)
            {
                if (result.AuditReport != null) result.AuditReport.AuditorOpinion = result.AuditorOpinion;
            }
            result.ExtractionLogs.Add($"[HOÀN TẤT] Bóc tách thành công {result.TotalPages} trang. Trạng thái: {result.AuditReport?.Status}");
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            result.ExtractionLogs.Add($"[EXCEPTION] Lỗi xử lý PDF: {ex.Message}");
        }

        return result;
    }

    public PdfExtractionResult ParseOcrPages(string pdfPath, IReadOnlyList<OcrPdfPage> pages)
    {
        var result = new PdfExtractionResult { FilePath = pdfPath, TotalPages = pages.Select(p => p.PageNumber).DefaultIfEmpty(0).Max(), SourcePages = pages.ToList(), OcrPageNumbers = pages.Select(p => p.PageNumber).ToList(), IsOcrDerived = true };
        DetectMetadataFromFileName(pdfPath, result);
        var text = pages.Select(p => (p.PageNumber, Text: string.Join("\n", p.Lines),
            NormalizedText: RemoveDiacritics(string.Join("\n", p.Lines)).ToUpperInvariant(), Lines: p.Lines.ToList())).ToList();
        DetectMetadata(text, result);
        result.ReportingFamily = FinancialReportingClassifier.Detect(string.Join("\n", text.Take(6).SelectMany(p => p.Lines.Take(8))));
        result.AuditorOpinion = ExtractAuditorOpinion(text, result);
        if (result.AuditorOpinion != null) result.AuditorOpinion.OpinionTitle += " — OCR cần đối chiếu";
        result.BalanceSheet = ExtractBalanceSheet(text, result);
        result.IncomeStatement = ExtractIncomeStatement(text, result);
        result.CashFlowStatement = ExtractCashFlowStatement(text, result);
        InheritDocumentEvidence(result, text);
        result.PageIssues = PdfPageQuality.Inspect(result.SourcePages).ToList();
        void Pending(StatementEvidence? evidence, List<BctcStandardRow>? rows)
        {
            if (evidence == null || rows == null) return;
            evidence.UnverifiedFields.UnionWith(evidence.Fields);
            foreach (var row in rows) { row.HasOcrSource = true; row.RequiresReview = true; }
        }
        Pending(result.BalanceSheet?.Evidence, result.BalanceSheet?.StandardRows);
        Pending(result.IncomeStatement?.Evidence, result.IncomeStatement?.StandardRows);
        Pending(result.CashFlowStatement?.Evidence, result.CashFlowStatement?.StandardRows);
        result.AuditReport = AccountingValidator.Audit(result.BalanceSheet, result.IncomeStatement, result.CashFlowStatement);
        if (result.AuditReport != null) result.AuditReport.AuditorOpinion = result.AuditorOpinion;
        result.ExtractionLogs.Add("OCR: đã lưu số nhận dạng để đối chiếu; chưa dùng số OCR chưa xác minh để tính chỉ số hoặc xác nhận xóa PDF.");
        return result;
    }

    public static string RemoveDiacritics(string text)
    {
        var normalizedString = text.Normalize(NormalizationForm.FormD);
        var stringBuilder = new StringBuilder();

        foreach (var c in normalizedString)
        {
            var unicodeCategory = CharUnicodeInfo.GetUnicodeCategory(c);
            if (unicodeCategory != UnicodeCategory.NonSpacingMark)
            {
                stringBuilder.Append(c);
            }
        }

        return stringBuilder.ToString().Normalize(NormalizationForm.FormC).Replace('đ', 'd').Replace('Đ', 'D');
    }

    private static List<string> GroupWordsIntoLines(IEnumerable<Word> words)
    {
        return TableLineLayout.Read(words.Select(w => new TableWord(w.Text, w.BoundingBox.Left,
            -w.BoundingBox.Top, w.BoundingBox.Width, w.BoundingBox.Height)));
    }

    public static void DetectMetadataFromFileName(string filePath, PdfExtractionResult result)
    {
        string fileName = Path.GetFileNameWithoutExtension(filePath).ToUpperInvariant().Replace('_', ' ');

        // 1. Nhận diện Quý (vd: Q3, QUY 3, Q.3, Q3.2026)
        var qMatch = Regex.Match(fileName, @"Q(?:UY)?[\s._-]*([1-4])");
        if (qMatch.Success && int.TryParse(qMatch.Groups[1].Value, out int q))
        {
            result.DetectedQuarter = q;
        }

        // 2. Nhận diện Năm (vd: 2026, 2023, 2024...)
        var yrMatch = Regex.Match(fileName, @"\b(20[1-3][0-9])\b");
        if (yrMatch.Success && int.TryParse(yrMatch.Groups[1].Value, out int yr))
        {
            result.DetectedYear = yr;
        }

        // 3. Nhận diện Mã cổ phiếu (vd: VCI, FPT, VNM, HPG...)
        // Bỏ qua các từ khóa phổ biến: BCTC, CBTT, PDF, FULL, FINAL
        var tokens = Regex.Matches(fileName, @"\b[A-Z0-9]{3}\b")
            .Cast<Match>()
            .Select(m => m.Value)
            .Where(t => t != "PDF" && t != "BCT" && t != "CBT" && t != "BCR" && t != "NAM" && t != "QUY" && !char.IsDigit(t[0]))
            .ToList();

        if (tokens.Count > 0)
        {
            result.DetectedTicker = tokens[0];
        }
    }

    private static void DetectMetadata(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, PdfExtractionResult result)
    {
        // Metadata nhận diện từ tên file (MÃ_Qn_YYYY.pdf) là chính xác nhất nên luôn được ưu tiên.
        int fileQuarter = result.DetectedQuarter;
        int fileYear = result.DetectedYear;
        string fileTicker = result.DetectedTicker;

        foreach (var (_, _, normText, _) in pages.Take(5))
        {
            var yearMatch = Regex.Match(normText, @"NAM\s+(\d{4})|KY\s+KE\s+TOAN\s+NAM\s+(\d{4})");
            if (yearMatch.Success && fileYear == 0)
            {
                string yr = !string.IsNullOrEmpty(yearMatch.Groups[1].Value) ? yearMatch.Groups[1].Value : yearMatch.Groups[2].Value;
                if (int.TryParse(yr, out int y)) result.DetectedYear = y;
            }

            var qMatch = Regex.Match(normText, @"QUY\s+([1-4])");
            if (qMatch.Success && fileQuarter == 0 && fileYear == 0 && int.TryParse(qMatch.Groups[1].Value, out int q))
            {
                result.DetectedQuarter = q;
            }

            var tickerMatch = Regex.Match(normText, @"MA\s+CHUNG\s+KHOAN[:\s]+([A-Z0-9]{3})\b");
            if (tickerMatch.Success && string.IsNullOrEmpty(fileTicker))
            {
                result.DetectedTicker = tickerMatch.Groups[1].Value;
            }
        }

        if (string.IsNullOrEmpty(result.DetectedTicker)) result.DetectedTicker = Path.GetFileNameWithoutExtension(result.FilePath).ToUpperInvariant();
    }

    private static BalanceSheet? ExtractBalanceSheet(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, PdfExtractionResult result)
    {
        var selected = SelectStatementPages(pages, ["BANG CAN DOI KE TOAN", "TINH HINH TAI CHINH", "BALANCE SHEET", "STATEMENT OF FINANCIAL POSITION"]);
        if (selected.Count == 0) return null;
        var model = new BalanceSheet { Ticker = result.DetectedTicker, Year = result.DetectedYear, Quarter = result.DetectedQuarter,
            Evidence = ReadEvidence(selected) };
        model.Evidence.PeriodBasis = "Cuối kỳ";
        model.Evidence.ReportingFamily = result.ReportingFamily;
        bool specialized = FinancialReportingClassifier.IsSpecialized(result.ReportingFamily);
        if (specialized) result.ExtractionLogs.Add("Mẫu chuyên ngành: giữ nguyên dòng nguồn, chưa gán mã theo mẫu doanh nghiệp phi tài chính.");
        model.StandardRows = PreserveStatementLines(selected, "BS");
        ReadColumnLayout(model.Evidence, selected, model.StandardRows, "BS", result.DetectedYear, result.DetectedQuarter);
        foreach (var row in model.StandardRows)
            {
                string? field = FinancialStatementMapping.Find("BS", row.ItemName, result.ReportingFamily)?.Field;
                if (!row.CurrentPeriod.HasValue || field == null || typeof(BalanceSheet).GetProperty(field) == null || model.Evidence.Fields.Contains(field)) continue;
                decimal? value = model.Evidence.CanonicalColumnIndex is int index && row.SourceColumns.Count > index ? row.SourceColumns[index] : row.CurrentPeriod;
                if (!value.HasValue) continue;
                typeof(BalanceSheet).GetProperty(field)!.SetValue(model, value.Value);
                model.Evidence.Fields.Add(field);
                if (model.Evidence.CanonicalColumnIndex == null || field == "BasicEarningsPerShare") { model.Evidence.UnverifiedFields.Add(field); row.RequiresReview = true; }
                model.Evidence.FieldCodes[field] = row.ItemCode;
            }
        CaptureSectorFields(model, model.Evidence, model.StandardRows, "BS");
        result.ExtractionLogs.Add($"[BS] {model.StandardRows.Count} dòng từ PDF, {model.Evidence.Fields.Count} trường đã ánh xạ; không ước lượng phần thiếu.");
        return model;
    }

    private static IncomeStatement? ExtractIncomeStatement(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, PdfExtractionResult result)
    {
        var selected = SelectStatementPages(pages, ["KET QUA HOAT DONG KINH DOANH", "KET QUA KINH DOANH", "KET QUA HOAT DONG", "INCOME STATEMENT", "COMPREHENSIVE INCOME", "STATEMENT OF PROFIT"]);
        if (selected.Count == 0) return null;
        var model = new IncomeStatement { Ticker = result.DetectedTicker, Year = result.DetectedYear, Quarter = result.DetectedQuarter,
            Evidence = ReadEvidence(selected) };
        model.Evidence.PeriodBasis = result.DetectedQuarter == 0 ? "Năm" : "Chưa xác minh";
        model.Evidence.ReportingFamily = result.ReportingFamily;
        bool specialized = FinancialReportingClassifier.IsSpecialized(result.ReportingFamily);
        if (specialized) result.ExtractionLogs.Add("Mẫu chuyên ngành: giữ nguyên dòng nguồn, chưa gán mã theo mẫu doanh nghiệp phi tài chính.");
        model.StandardRows = PreserveStatementLines(selected, "IS");
        ReadColumnLayout(model.Evidence, selected, model.StandardRows, "IS", result.DetectedYear, result.DetectedQuarter);
        foreach (var row in model.StandardRows)
            {
                string? field = FinancialStatementMapping.Find("IS", row.ItemName, result.ReportingFamily)?.Field;
                if (!row.CurrentPeriod.HasValue || field == null || typeof(IncomeStatement).GetProperty(field) == null || model.Evidence.Fields.Contains(field)) continue;
                decimal? value = model.Evidence.CanonicalColumnIndex is int index && row.SourceColumns.Count > index ? row.SourceColumns[index] : row.CurrentPeriod;
                if (!value.HasValue) continue;
                typeof(IncomeStatement).GetProperty(field)!.SetValue(model, value.Value);
                model.Evidence.Fields.Add(field);
                if (model.Evidence.CanonicalColumnIndex == null || field == "BasicEarningsPerShare") { model.Evidence.UnverifiedFields.Add(field); row.RequiresReview = true; }
                model.Evidence.FieldCodes[field] = row.ItemCode;
            }
        CaptureSectorFields(model, model.Evidence, model.StandardRows, "IS");
        result.ExtractionLogs.Add($"[IS] {model.StandardRows.Count} dòng từ PDF, {model.Evidence.Fields.Count} trường đã ánh xạ; không ước lượng phần thiếu.");
        return model;
    }

    private static CashFlowStatement? ExtractCashFlowStatement(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, PdfExtractionResult result)
    {
        var selected = SelectStatementPages(pages, ["LUU CHUYEN TIEN TE", "CASH FLOW", "STATEMENT OF CASH FLOWS"]);
        if (selected.Count == 0) return null;
        var model = new CashFlowStatement { Ticker = result.DetectedTicker, Year = result.DetectedYear, Quarter = result.DetectedQuarter,
            Evidence = ReadEvidence(selected) };
        model.Evidence.PeriodBasis = result.DetectedQuarter == 0 ? "Năm" : "Chưa xác minh";
        model.Evidence.ReportingFamily = result.ReportingFamily;
        bool specialized = FinancialReportingClassifier.IsSpecialized(result.ReportingFamily);
        if (specialized) result.ExtractionLogs.Add("Mẫu chuyên ngành: giữ nguyên dòng nguồn, chưa gán mã theo mẫu doanh nghiệp phi tài chính.");
        model.StandardRows = PreserveStatementLines(selected, "CF");
        ReadColumnLayout(model.Evidence, selected, model.StandardRows, "CF", result.DetectedYear, result.DetectedQuarter);
        foreach (var row in model.StandardRows)
            {
                string? field = FinancialStatementMapping.Find("CF", row.ItemName, result.ReportingFamily)?.Field;
                if (!row.CurrentPeriod.HasValue || field == null || typeof(CashFlowStatement).GetProperty(field) == null || model.Evidence.Fields.Contains(field)) continue;
                if (field == nameof(CashFlowStatement.CapitalExpenditure))
                {
                    string label = RemoveDiacritics(row.ItemName).ToUpperInvariant();
                    if (!label.Contains("CHI") || !label.Contains("MUA") && !label.Contains("XAY DUNG")) continue;
                }
                decimal? value = model.Evidence.CanonicalColumnIndex is int index && row.SourceColumns.Count > index ? row.SourceColumns[index] : row.CurrentPeriod;
                if (!value.HasValue) continue;
                typeof(CashFlowStatement).GetProperty(field)!.SetValue(model, value.Value);
                model.Evidence.Fields.Add(field);
                if (model.Evidence.CanonicalColumnIndex == null || field == "BasicEarningsPerShare") { model.Evidence.UnverifiedFields.Add(field); row.RequiresReview = true; }
                model.Evidence.FieldCodes[field] = row.ItemCode;
            }
        CaptureSectorFields(model, model.Evidence, model.StandardRows, "CF");
        result.ExtractionLogs.Add($"[CF] {model.StandardRows.Count} dòng từ PDF, {model.Evidence.Fields.Count} trường đã ánh xạ; không ước lượng phần thiếu.");
        return model;
    }

    private static void CaptureSectorFields<T>(T model, StatementEvidence evidence, List<BctcStandardRow> rows, string statement)
    {
        if (!FinancialReportingClassifier.IsSpecialized(evidence.ReportingFamily)) return;
        foreach (var field in SectorFinancialCatalog.Fields.Where(f => f.Family == evidence.ReportingFamily && f.Statement == statement))
        {
            var row = rows.FirstOrDefault(r => r.CurrentPeriod.HasValue && field.SourceLabels.Any(a => SectorFinancialCatalog.NormalizeLabel(a) == SectorFinancialCatalog.NormalizeLabel(r.ItemName)));
            if (row == null) continue;
            decimal? value = evidence.CanonicalColumnIndex is int index && row.SourceColumns.Count > index ? row.SourceColumns[index] : row.CurrentPeriod;
            if (!value.HasValue) continue;
            evidence.Fields.Add(field.Key); evidence.Values[field.Key] = value.Value; evidence.FieldCodes[field.Key] = row.ItemCode;
            if (evidence.CanonicalColumnIndex == null) { evidence.UnverifiedFields.Add(field.Key); row.RequiresReview = true; }
        }
    }

    public static string NormalizeHeader(string text)
        => Regex.Replace(RemoveDiacritics(text).ToUpperInvariant(), @"\s+", " ").Trim();

    private static void InheritDocumentEvidence(PdfExtractionResult result,
        List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages)
    {
        // Cover metadata may supply scope, but currency must come from a statement header.
        string cover = NormalizeHeader(string.Join(" ", pages.Take(4).SelectMany(p => p.Lines)));
        string filename = NormalizeHeader(Path.GetFileNameWithoutExtension(result.FilePath).Replace('_', ' '));
        bool consolidated = cover.Contains("TAI CHINH HOP NHAT") || filename.Contains("HOPNHAT") || filename.Contains("HOP NHAT");
        bool separate = cover.Contains("TAI CHINH RIENG") || filename.Contains("RIENGLE") || filename.Contains("RIENG LE") || filename.Contains("CONGTYME") || filename.Contains("CONG TY ME");
        foreach (var evidence in new[] { result.BalanceSheet?.Evidence, result.IncomeStatement?.Evidence, result.CashFlowStatement?.Evidence })
            if (evidence != null && evidence.Scope == "Chưa xác minh" && consolidated != separate)
                evidence.Scope = consolidated ? "Hợp nhất" : "Riêng lẻ";
    }

    public static IReadOnlyList<OcrPdfPage> PrimaryTablePages(IReadOnlyList<OcrPdfPage> source)
    {
        var pages = source.Select(p => (p.PageNumber, Text: string.Join("\n", p.Lines),
            NormalizedText: NormalizeHeader(string.Join(" ", p.Lines)), Lines: p.Lines.ToList())).ToList();
        var keep = SelectStatementPages(pages, ["BANG CAN DOI KE TOAN", "TINH HINH TAI CHINH", "BALANCE SHEET", "STATEMENT OF FINANCIAL POSITION"])
            .Concat(SelectStatementPages(pages, ["KET QUA HOAT DONG KINH DOANH", "KET QUA KINH DOANH", "KET QUA HOAT DONG", "INCOME STATEMENT", "COMPREHENSIVE INCOME", "STATEMENT OF PROFIT"]))
            .Concat(SelectStatementPages(pages, ["LUU CHUYEN TIEN TE", "CASH FLOW", "STATEMENT OF CASH FLOWS"]))
            .Select(p => p.PageNumber).ToHashSet();
        return source.Where(p => keep.Contains(p.PageNumber)).ToArray();
    }

    public static IReadOnlyList<OcrPdfPage> ExtractionSourcePages(IReadOnlyList<OcrPdfPage> source)
    {
        var keep = PrimaryTablePages(source).Select(p => p.PageNumber).ToHashSet();
        bool audit = false;
        foreach (var page in source)
        {
            string header = NormalizeHeader(string.Join(" ", page.Lines.Take(25)));
            if (keep.Contains(page.PageNumber) || header.Contains("THUYET MINH BAO CAO") || header.Contains("NOTES TO THE FINANCIAL")) audit = false;
            else if (!header.Contains("MUC LUC") && !header.Contains("TABLE OF CONTENTS") &&
                (header.Contains("BAO CAO KIEM TOAN") || header.Contains("BAO CAO SOAT XET") || header.Contains("INDEPENDENT AUDITOR") || header.Contains("INDEPENDENT REVIEW"))) audit = true;
            if (audit) keep.Add(page.PageNumber);
        }
        return source.Where(p => keep.Contains(p.PageNumber)).ToArray();
    }

    public static int OrientationScore(IReadOnlyList<string> lines)
    {
        string text = NormalizeHeader(string.Join(" ", lines));
        int score = new[] { "TAI SAN", "NGUON VON", "KET QUA", "LUU CHUYEN", "DOANH THU", "LOI NHUAN", "THUYET MINH", "BAO CAO" }
            .Count(text.Contains) * 5;
        score += lines.Count(l => ReadTableRow(l, 1, "IS") != null) * 3;
        return score;
    }

    /// <summary>Detect all primary tables; the OCR engine then stops at the subsequent notes boundary.</summary>
    public bool HasPrimaryStatements(string path, IReadOnlyList<OcrPdfPage> pages)
    {
        var result = ParseOcrPages(path, pages);
        // Stop only at the subsequent notes boundary in the OCR engine. Semantic mapping is not a prerequisite
        // for preserving a table (new forms/OCR labels can be unmapped while all original cells are present).
        return result.BalanceSheet?.StandardRows.Any(r => !r.IsSourceOnly) == true
            && result.IncomeStatement?.StandardRows.Any(r => !r.IsSourceOnly) == true
            && result.CashFlowStatement?.StandardRows.Any(r => !r.IsSourceOnly) == true;
    }

    private static List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> SelectStatementPages(
        List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, string[] titles)
    {
        var selected = new List<(int, string, string, List<string>)>();
        bool continuing = false;
        foreach (var page in pages)
        {
            string header = NormalizeHeader(string.Join(" ", page.Lines.Take(25)));
            string form = titles[0].Contains("CAN DOI") ? "01" : titles[0].Contains("KET QUA") ? "02" : "03";
            bool ownTitle = titles.Any(header.Contains) || Regex.IsMatch(header, @"\bB[.\s]*" + form + @"[A-Z]?\s*[-–_]\s*DN(?:\b|/|A)");
            bool notes = header.Contains("THUYET MINH BAO CAO") || header.Contains("NOTES TO THE FINANCIAL")
                || Regex.IsMatch(header, @"\bB[.\s]*09[A-Z]?\s*[-–_]\s*DN");
            var otherForm = Regex.Match(header, @"\bB[.\s]*(0[123])[A-Z]?\s*[-–_]\s*DN");
            bool otherTitle = otherForm.Success && otherForm.Groups[1].Value != form || new[] { "BANG CAN DOI KE TOAN", "KET QUA HOAT DONG KINH DOANH", "LUU CHUYEN TIEN TE",
                "TINH HINH TAI CHINH", "KET QUA KINH DOANH", "STATEMENT OF FINANCIAL POSITION", "INCOME STATEMENT", "COMPREHENSIVE INCOME", "STATEMENT OF PROFIT", "CASH FLOW" }.Any(header.Contains) && !ownTitle;
            if (notes || otherTitle) continuing = false;
            if (!notes && ownTitle && !header.Contains("MUC LUC") && !header.Contains("TABLE OF CONTENTS")) continuing = true;
            if (continuing && (ownTitle || page.Lines.Any(l => ReadTableRow(l, page.PageNumber, "") != null))) selected.Add(page);
            else if (!ownTitle) continuing = false;
        }
        return selected;
    }

    private static void ReadColumnLayout(StatementEvidence proof,
        List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, List<BctcStandardRow> rows,
        string report, int year, int quarter)
    {
        proof.Rows = rows;
        int width = rows.Where(r => !r.IsSourceOnly).GroupBy(r => r.SourceColumns.Count).OrderByDescending(g => g.Count()).FirstOrDefault()?.Key ?? 0;
        foreach (var row in rows) row.RequiresReview = true;
        proof.SourceColumnHeaders = Enumerable.Range(1, width).Select(i => $"Cột {i} theo nguồn — chưa xác minh tiêu đề").ToList();
        if (width is not (2 or 4)) return;
        foreach (var page in pages)
        {
            int firstData = rows.Where(r => r.SourcePage == page.PageNumber && !r.IsSourceOnly).Select(r => r.SourceLineNumber).DefaultIfEmpty(31).Min();
            foreach (string line in page.Lines.Take(Math.Min(30, Math.Max(0, firstData - 1))))
            {
                var cells = Regex.Split(line.Trim(), @"\s{2,}|\t|\|").Select(c => c.Trim()).Where(c => c.Length > 0).ToArray();
                bool Header(string cell) => Regex.IsMatch(NormalizeHeader(cell), @"\b(?:20\d{2}|SO CUOI KY|SO DAU NAM|SO CUOI NAM|NAM NAY|NAM TRUOC|LUY KE|QUY\s+(?:[1-4]|I{1,3}|IV))\b");
                var headers = cells.Where(Header).ToArray();
                if (headers.Length != width) continue;
                var current = headers.Select((text, index) => (text, index)).Where(h =>
                {
                    string htext = NormalizeHeader(h.text);
                    return report == "BS" ? ((htext.Contains("CUOI KY") || quarter == 0 && htext.Contains("CUOI NAM")) && (!Regex.IsMatch(htext, @"20\d{2}") || htext.Contains(year.ToString()))) ||
                        Regex.IsMatch(htext, (quarter == 0 ? "31[/.]12[/.]" : $"{new ReportPeriod(year, quarter).EndOfPeriodDate.Day:00}[/.]{quarter * 3:00}[/.]") + year + @"\b")
                        : htext.Contains("NAM NAY") && (!Regex.IsMatch(htext, @"20\d{2}") || htext.Contains(year.ToString())) || htext.Contains(year.ToString()) && (quarter == 0 || Regex.IsMatch(htext, @"\bQUY\s*(?:" + quarter + "|" + (quarter == 1 ? "I" : quarter == 2 ? "II" : quarter == 3 ? "III" : "IV") + @")\b") || htext.Contains("LUY KE"));
                }).ToArray();
                if (current.Length != 1) continue;
                foreach (var row in rows) row.RequiresReview = false;
                proof.SourceColumnHeaders = headers.ToList(); proof.CanonicalColumnIndex = current[0].index;
                proof.ColumnMappingStatus = $"Chỉ tiêu chuẩn lấy cột {current[0].index + 1}: {current[0].text}; đã đối chiếu tiêu đề với kỳ {year}/Q{quarter}";
                string basisText = NormalizeHeader(current[0].text);
                proof.PeriodBasis = report == "BS" ? "Cuối kỳ" : quarter == 0 ? "Năm" : basisText.Contains("LUY KE") ? "Lũy kế"
                    : Regex.IsMatch(basisText, @"\bQUY\b") ? "Quý đơn lẻ" : "Chưa xác minh";
                return;
            }
        }
    }

    private static List<BctcStandardRow> PreserveStatementLines(
        List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, string report)
    {
        var rows = new List<BctcStandardRow>();
        foreach (var page in pages)
            for (int lineIndex = 0; lineIndex < page.Lines.Count; lineIndex++)
            {
                string line = page.Lines[lineIndex];
                if (string.IsNullOrWhiteSpace(line)) continue;
                // Numeric interpretation is optional. Preserve headings, wrapped labels, blanks/dashes,
                // unusual column counts, and unrecognized codes without inventing numeric values.
                var row = ReadTableRow(line, page.PageNumber, report) ?? new BctcStandardRow
                {
                    ItemName = line.Trim(), SourceText = line, SourcePage = page.PageNumber,
                    ReportType = report, IsSourceOnly = true
                };
                row.RowIndex = rows.Count + 1;
                row.SourceLineNumber = lineIndex + 1;
                row.SourceCells = Regex.Split(line.Trim(), @"\t|\s{2,}").ToList();
                rows.Add(row);
            }
        return rows;
    }

    public static bool IsNumericTableLine(string line) => ReadTableRow(line, 1, "") != null;

    private static BctcStandardRow? ReadTableRow(string line, int page, string report)
    {
        string cleaned = line.Replace('|', ' ').Trim().Trim('|', ':', '!', '\'', '“', '”').Trim();
        cleaned = Regex.Replace(cleaned, @"^\d\s+(?=\d{2,3}\s)", "");
        const string number = @"(?:\(?[−-]?\d+(?:[.,]\d+)*\)?|[-–—])";
        foreach (Match code in RowCode.Matches(cleaned))
        {
            if (code.Index > 0 && "=+-(/".Contains(cleaned[code.Index - 1])) continue;
            string before = cleaned[..code.Index].Trim();
            string tail = cleaned[(code.Index + code.Length)..].Trim();
            var data = Regex.Match(tail, @"(?<cells>" + number + @"(?:\s+" + number + @"){1,4})\s*$");
            if (!data.Success) continue;
            string middle = tail[..data.Index].Trim();
            string note = "";
            string label;
            if (before.Count(char.IsLetter) >= 3)
            {
                label = before;
                if (middle.Length > 0 && !Regex.IsMatch(middle, @"^(?:[IVX]+[.\dA-Za-z()]*|\d{1,2}(?:\.\d+)*[a-z]?(?:\([a-z]\))?)$", RegexOptions.IgnoreCase)) continue;
                note = middle;
            }
            else
            {
                label = middle;
                var reference = Regex.Match(label, @"\s+(?<note>\d{1,2}(?:\.\d+)*[a-z]?(?:\([a-z]\))?|[IVX]+[.\dA-Za-z()]*)$", RegexOptions.IgnoreCase);
                if (reference.Success) { note = reference.Groups["note"].Value; label = label[..reference.Index].Trim(); }
            }
            if (label.Length < 3 || !label.Any(char.IsLetter)) continue;
            string normalizedLabel = NormalizeHeader(label);
            if (Regex.IsMatch(normalizedLabel, @"^(?:MA SO|THUYET MINH|NAM NAY|NAM TRUOC|QUY NAY|QUY TRUOC|CHI TIEU|DON VI)\b")) continue;
            string[] cells = Regex.Split(data.Groups["cells"].Value, @"\s+");
            if (cells.Length is 3 or 5 && Regex.IsMatch(cells[0], @"^\d{1,2}(?:\.\d+)*$"))
            { note = cells[0]; cells = cells.Skip(1).ToArray(); }
            if (cells.Length is not (2 or 4) || cells.Any(c => !NumericCell.IsMatch(c))) continue;
            var values = cells.Select(ParseAmount).ToList();
            return new BctcStandardRow { ItemCode = report is "IS" or "CF" ? code.Groups["code"].Value.PadLeft(2, '0') : code.Groups["code"].Value, ItemName = label, Note = note,
                CurrentPeriod = values[0], PreviousPeriod = values[1], SourceColumns = values,
                SourcePage = page, SourceText = line, ReportType = report };
        }
        // Several banking/insurance forms have Roman/blank row codes. Preserve their labeled numeric rows
        // rather than forcing a corporate Arabic code. Sector mapping below uses exact labels and evidence.
        var trailing = Regex.Match(cleaned, @"(?<cells>" + number + @"(?:\s+" + number + @"){1,4})\s*$");
        if (trailing.Success)
        {
            string label = cleaned[..trailing.Index].Trim();
            var cells = Regex.Split(trailing.Groups["cells"].Value, @"\s+");
            string note = "";
            if (cells.Length is 3 or 5 && Regex.IsMatch(cells[0], @"^\d{1,2}(?:\.\d+)*$")) { note = cells[0]; cells = cells.Skip(1).ToArray(); }
            if (label.Count(char.IsLetter) >= 3 && cells.Length is 2 or 4 && cells.All(c => NumericCell.IsMatch(c)))
            {
                var values = cells.Select(ParseAmount).ToList();
                return new() { ItemName = label, ReportType = report, Note = note, CurrentPeriod = values[0], PreviousPeriod = values[1],
                    SourceColumns = values, SourcePage = page, SourceText = line };
            }
        }
        return null;
    }

    private static decimal? ParseAmount(string token)
    {
        if (token is "-" or "–" or "—") return null; // A dash is preserved as an unverified value, never made into a financial zero.
        bool negative = token.StartsWith('(') || token.StartsWith('-') || token.StartsWith('−');
        token = token.Trim('(', ')', '-', '−');
        // A single decimal separator with a non-three-digit fraction is a decimal; grouped separators are thousands.
        int dot = token.LastIndexOf('.'), comma = token.LastIndexOf(',');
        int last = Math.Max(dot, comma);
        if (last >= 0 && token.Length - last - 1 != 3)
        {
            string whole = token[..last].Replace(".", "").Replace(",", "");
            token = whole + "." + token[(last + 1)..];
        }
        else token = token.Replace(".", "").Replace(",", "");
        return decimal.TryParse(token, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal value)
            ? negative ? -value : value : null;
    }

    private static StatementEvidence ReadEvidence(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages)
    {
        string header = NormalizeHeader(string.Join(" ", pages.SelectMany(p => p.Lines)));
        var evidence = new StatementEvidence { ExtractionVersion = "pdf-v9" };
        string unitHeader = string.Join("\n", pages.SelectMany(p => p.Lines.Take(30))).ToUpperInvariant();
        unitHeader = NormalizeHeader(unitHeader);
        // "hoạt động" is not a declaration of the currency đồng.
        unitHeader = unitHeader.Replace("HOAT DONG", "HOATDONG");
        var units = Regex.Matches(unitHeader, @"(?:(?:NGHIN|NGAN|TRIEU|TY)\s*(?:DONG|VND)|\b(?:DONG|VND)\b)")
            .Select(m => m.Value.Trim()).Distinct().ToArray();
        if (units.Length > 0)
        {
            decimal Factor(string unit) => unit.StartsWith("NGHIN") || unit.StartsWith("NGAN") ? 1000m : unit.StartsWith("TRIEU") ? 1000000m : unit.StartsWith("TY") ? 1000000000m : 1m;
            var factors = units.Select(Factor).Distinct().ToArray();
            if (factors.Length == 1) { evidence.Unit = units[0]; evidence.UnitMultiplier = factors[0]; }
        }
        bool consolidated = Regex.IsMatch(header, @"(?:BAO CAO TAI CHINH|BANG CAN DOI KE TOAN|(?:BAO CAO )?TINH HINH TAI CHINH|KET QUA HOAT DONG KINH DOANH|LUU CHUYEN TIEN TE)\s+HOP NHAT");
        bool separate = Regex.IsMatch(header, @"(?:BAO CAO TAI CHINH|BANG CAN DOI KE TOAN|(?:BAO CAO )?TINH HINH TAI CHINH|KET QUA HOAT DONG KINH DOANH|LUU CHUYEN TIEN TE)\s+RIENG(?: LE)?");
        if (consolidated != separate) evidence.Scope = consolidated ? "Hợp nhất" : "Riêng lẻ";
        return evidence;
    }

    private static AuditorOpinion? ExtractAuditorOpinion(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, PdfExtractionResult result)
    {
        var raw = pages.Select(p => new OcrPdfPage(p.PageNumber, p.Lines)).ToArray();
        var tableNumbers = PrimaryTablePages(raw).Select(p => p.PageNumber).ToHashSet();
        var auditNumbers = ExtractionSourcePages(raw).Where(p => !tableNumbers.Contains(p.PageNumber)).Select(p => p.PageNumber).ToHashSet();
        var auditPages = pages.Where(p => auditNumbers.Contains(p.PageNumber)).ToList();

        if (auditPages.Count == 0) return null;

        var opinion = new AuditorOpinion
        {
            Ticker = result.DetectedTicker,
            Year = result.DetectedYear,
            Quarter = result.DetectedQuarter
        };

        // 1. Nhận diện Công ty kiểm toán (Audit Firm)
        string normCombined = string.Join("\n", auditPages.Select(p => p.NormalizedText));

        if (normCombined.Contains("PRICEWATERHOUSECOOPERS") || normCombined.Contains("PWC"))
            opinion.AuditFirm = "PwC (PricewaterhouseCoopers)";
        else if (normCombined.Contains("KPMG"))
            opinion.AuditFirm = "KPMG Việt Nam";
        else if (normCombined.Contains("ERNST & YOUNG") || normCombined.Contains("ERNST AND YOUNG") || normCombined.Contains("EY"))
            opinion.AuditFirm = "Ernst & Young (EY)";
        else if (normCombined.Contains("DELOITTE"))
            opinion.AuditFirm = "Deloitte Việt Nam";
        else if (normCombined.Contains("A&C") || normCombined.Contains("BAKER TILLY A&C"))
            opinion.AuditFirm = "Công ty TNHH Kiểm toán và Tư vấn A&C";
        else if (normCombined.Contains("VACO"))
            opinion.AuditFirm = "Công ty TNHH Kiểm toán VACO";
        else if (normCombined.Contains("UHY"))
            opinion.AuditFirm = "Công ty TNHH Kiểm toán & Tư vấn UHY";
        else if (normCombined.Contains("AASC"))
            opinion.AuditFirm = "Hãng Kiểm toán AASC";
        else
            opinion.AuditFirm = "Chưa xác định";

        // 2. Tìm đoạn "Ý KIẾN CỦA KIỂM TOÁN VIÊN" (Auditor's Opinion)
        bool foundOpinionSection = false;
        var opinionLines = new List<string>();
        foreach (string line in auditPages.SelectMany(p => p.Lines))
        {
            string norm = NormalizeHeader(line);
            bool heading = Regex.IsMatch(norm, @"^(?:Y KIEN(?: CUA)?|AUDITOR.?S OPINION|OPINION|KET LUAN|CONCLUSION)\b");
            if (!foundOpinionSection && heading) { foundOpinionSection = true; continue; }
            if (!foundOpinionSection) continue;
            if (Regex.IsMatch(norm, @"^(?:CO SO CUA|BASIS FOR|VAN DE CAN NHAN MANH|EMPHASIS OF MATTER|TRACH NHIEM|RESPONSIBILITIES|BAO CAO VE|VAN DE KHAC|OTHER MATTER)\b")) break;
            opinionLines.Add(line.Trim());
        }

        string opinionFullText = opinionLines.Count > 0 ? string.Join(" ", opinionLines) : string.Empty;
        string normOpinion = RemoveDiacritics(opinionFullText).ToUpperInvariant();

        // 3. Phân loại loại ý kiến (VSA 700 / 705)
        if (normOpinion.Contains("NGOAI TRU") || Regex.IsMatch(normOpinion, @"\bQUALIFIED\b") || normOpinion.Contains("EXCEPT FOR") || normCombined.Contains("Y KIEN NGOAI TRU"))
        {
            opinion.OpinionType = AuditorOpinionType.Qualified;
            opinion.OpinionTitle = "Ý kiến ngoại trừ (Qualified Opinion)";
        }
        else if (normOpinion.Contains("TRAI NGUOC") || normOpinion.Contains("ADVERSE") || normOpinion.Contains("KHONG PHAN ANH TRUNG THUC") || normCombined.Contains("Y KIEN TRAI NGUOC"))
        {
            opinion.OpinionType = AuditorOpinionType.Adverse;
            opinion.OpinionTitle = "Ý kiến trái ngược (Adverse Opinion)";
        }
        else if (normOpinion.Contains("TU CHOI") || normOpinion.Contains("DISCLAIMER") || normOpinion.Contains("KHONG DUA RA Y KIEN") || normOpinion.Contains("KHONG THE DUA RA"))
        {
            opinion.OpinionType = AuditorOpinionType.Disclaimer;
            opinion.OpinionTitle = "Từ chối đưa ra ý kiến (Disclaimer)";
        }
        else if (foundOpinionSection && (normOpinion.Contains("TRUNG THUC VA HOP LY") || normOpinion.Contains("PRESENT FAIRLY")))
        {
            opinion.OpinionType = AuditorOpinionType.Unmodified;
            opinion.OpinionTitle = "Chấp nhận toàn phần (Clean Opinion)";
        }

        bool review = normCombined.Contains("BAO CAO SOAT XET") || normCombined.Contains("INDEPENDENT REVIEW");
        if (review)
        {
            opinion.OpinionType = AuditorOpinionType.Unknown;
            opinion.OpinionTitle = "Kết luận soát xét — xem nguyên văn; không phân loại thành ý kiến kiểm toán";
        }
        opinion.OpinionExcerpt = opinionFullText.Length > 0 ? opinionFullText : string.Join("\n", auditPages.Select(p => p.Text));

        // 4. Kiểm tra Vấn đề cần nhấn mạnh (Emphasis of Matter)
        if (normCombined.Contains("VAN DE CAN NHAN MANH") || normCombined.Contains("EMPHASIS OF MATTER"))
        {
            opinion.HasEmphasisOfMatter = true;
            foreach (var page in auditPages)
            {
                for (int i = 0; i < page.Lines.Count; i++)
                {
                    string norm = RemoveDiacritics(page.Lines[i]).ToUpperInvariant();
                    if (norm.Contains("VAN DE CAN NHAN MANH") || norm.Contains("EMPHASIS OF MATTER"))
                    {
                        var empLines = auditPages.Where(p => p.PageNumber >= page.PageNumber)
                            .SelectMany(p => p.PageNumber == page.PageNumber ? p.Lines.Skip(i + 1) : p.Lines)
                            .TakeWhile(l => !Regex.IsMatch(NormalizeHeader(l), @"^(?:TRACH NHIEM|RESPONSIBILITIES|VAN DE KHAC|OTHER MATTER|CO SO CUA)\b"))
                            .Select(l => l.Trim());
                        opinion.EmphasisOfMatterText = string.Join(" ", empLines);
                        break;
                    }
                }
                if (!string.IsNullOrEmpty(opinion.EmphasisOfMatterText)) break;
            }
        }

        return opinion;
    }
}

