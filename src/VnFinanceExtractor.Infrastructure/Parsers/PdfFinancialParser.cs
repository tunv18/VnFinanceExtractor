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
    public string FilePath { get; set; } = string.Empty;
    public string DetectedTicker { get; set; } = string.Empty;
    public int DetectedYear { get; set; }
    public int DetectedQuarter { get; set; }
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
/// Trình bóc tách dữ liệu Báo cáo tài chính từ file PDF theo Chuẩn mực Kế toán VN (Thông tư 200/2014/TT-BTC)
/// Hỗ trợ cả văn bản tiếng Việt có dấu và không dấu (hoặc lỗi font/bảng mã TCVN3, VNI)
/// Bóc tách đầy đủ cả Ý kiến của kiểm toán viên độc lập (VSA 700 / 705)
/// </summary>
public class PdfFinancialParser
{
    private static readonly Regex RowCode = new(@"(?<![\d.])(?<code>\d{2,3}(?:\.\d+)?)(?![\d.])", RegexOptions.Compiled);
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

            for (int i = 1; i <= document.NumberOfPages; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var page = document.GetPage(i);
                var words = page.GetWords().ToList();
                textWordCount += words.Count;
                if (words.Count >= 40) meaningfulTextPages++;
                if (i <= 5 && words.Count < 40) sampleImages += page.GetImages().Count();

                var lines = GroupWordsIntoLines(words);
                string pageText = string.Join("\n", lines);
                string normalizedText = RemoveDiacritics(pageText).ToUpperInvariant();
                allPageTexts.Add((i, pageText, normalizedText, lines));
            }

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

            result.AuditorOpinion = ExtractAuditorOpinion(allPageTexts, result);
            result.BalanceSheet = ExtractBalanceSheet(allPageTexts, result);
            result.IncomeStatement = ExtractIncomeStatement(allPageTexts, result);
            result.CashFlowStatement = ExtractCashFlowStatement(allPageTexts, result);

            result.AuditReport = AccountingValidator.Audit(result.BalanceSheet, result.IncomeStatement, result.CashFlowStatement);
            if (result.AuditReport != null)
            {
                result.AuditReport.AuditorOpinion = result.AuditorOpinion;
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
        var result = new PdfExtractionResult { FilePath = pdfPath, TotalPages = pages.Count, IsOcrDerived = true };
        DetectMetadataFromFileName(pdfPath, result);
        var text = pages.Select(p => (p.PageNumber, Text: string.Join("\n", p.Lines),
            NormalizedText: RemoveDiacritics(string.Join("\n", p.Lines)).ToUpperInvariant(), Lines: p.Lines.ToList())).ToList();
        DetectMetadata(text, result);
        result.BalanceSheet = ExtractBalanceSheet(text, result);
        result.IncomeStatement = ExtractIncomeStatement(text, result);
        result.CashFlowStatement = ExtractCashFlowStatement(text, result);
        void Pending(StatementEvidence? evidence, List<BctcStandardRow>? rows)
        {
            if (evidence == null || rows == null) return;
            evidence.UnverifiedFields.UnionWith(evidence.Fields);
            foreach (var row in rows) { row.HasOcrSource = true; row.RequiresReview = true; row.SourceText = "OCR chưa xác minh: " + row.SourceText; }
        }
        Pending(result.BalanceSheet?.Evidence, result.BalanceSheet?.StandardRows);
        Pending(result.IncomeStatement?.Evidence, result.IncomeStatement?.StandardRows);
        Pending(result.CashFlowStatement?.Evidence, result.CashFlowStatement?.StandardRows);
        result.AuditReport = AccountingValidator.Audit(result.BalanceSheet, result.IncomeStatement, result.CashFlowStatement);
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
        // Preserve wide horizontal gaps so row codes, notes and monetary columns remain separable.
        return words.GroupBy(w => Math.Round(w.BoundingBox.Bottom / 4.0) * 4.0).OrderByDescending(g => g.Key)
            .Select(group =>
            {
                var ordered = group.OrderBy(w => w.BoundingBox.Left).ToArray();
                var text = new StringBuilder();
                for (int i = 0; i < ordered.Length; i++)
                {
                    if (i > 0) text.Append(ordered[i].BoundingBox.Left - ordered[i - 1].BoundingBox.Right > 14 ? "  " : " ");
                    text.Append(ordered[i].Text);
                }
                return text.ToString();
            }).ToList();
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
        bool specialized = selected.Any(p => Regex.IsMatch(RemoveDiacritics(string.Join(" ", p.Lines.Take(3))).ToUpperInvariant(), @"NGAN HANG|CHUNG KHOAN|BAO HIEM"));
        if (specialized) result.ExtractionLogs.Add("Mẫu chuyên ngành: giữ nguyên dòng nguồn, chưa gán mã theo mẫu doanh nghiệp phi tài chính.");
        var fields = new Dictionary<string, string>
        {
            ["100"] = nameof(BalanceSheet.ShortTermAssets),
            ["110"] = nameof(BalanceSheet.CashAndEquivalents),
            ["120"] = nameof(BalanceSheet.ShortTermInvestments),
            ["130"] = nameof(BalanceSheet.ShortTermReceivables),
            ["140"] = nameof(BalanceSheet.Inventories),
            ["150"] = nameof(BalanceSheet.OtherShortTermAssets),
            ["200"] = nameof(BalanceSheet.LongTermAssets),
            ["210"] = nameof(BalanceSheet.LongTermReceivables),
            ["220"] = nameof(BalanceSheet.FixedAssets),
            ["230"] = nameof(BalanceSheet.InvestmentProperty),
            ["240"] = nameof(BalanceSheet.LongTermInProgressAssets),
            ["250"] = nameof(BalanceSheet.LongTermInvestments),
            ["260"] = nameof(BalanceSheet.OtherLongTermAssets),
            ["270"] = nameof(BalanceSheet.TotalAssets),
            ["300"] = nameof(BalanceSheet.Liabilities),
            ["310"] = nameof(BalanceSheet.ShortTermLiabilities),
            ["319"] = nameof(BalanceSheet.ShortTermDebt),
            ["330"] = nameof(BalanceSheet.LongTermLiabilities),
            ["338"] = nameof(BalanceSheet.LongTermDebt),
            ["400"] = nameof(BalanceSheet.Equity),
            ["411"] = nameof(BalanceSheet.ShareCapital),
            ["412"] = nameof(BalanceSheet.SharePremium),
            ["421"] = nameof(BalanceSheet.UndistributedEarnings),
            ["440"] = nameof(BalanceSheet.TotalResources)
        };
        foreach (var page in selected)
            foreach (string line in page.Lines)
            {
                var row = ReadTableRow(line, page.PageNumber, "BS");
                if (row == null) continue;
                row.RowIndex = model.StandardRows.Count + 1;
                model.StandardRows.Add(row);
                if (specialized || !row.CurrentPeriod.HasValue || !fields.TryGetValue(row.ItemCode, out string? field) || model.Evidence.Fields.Contains(field)) continue;
                typeof(BalanceSheet).GetProperty(field)!.SetValue(model, row.CurrentPeriod.Value);
                model.Evidence.Fields.Add(field);
            }
        result.ExtractionLogs.Add($"[BS] {model.StandardRows.Count} dòng từ PDF, {model.Evidence.Fields.Count} trường đã ánh xạ; không ước lượng phần thiếu.");
        return model;
    }

    private static IncomeStatement? ExtractIncomeStatement(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, PdfExtractionResult result)
    {
        var selected = SelectStatementPages(pages, ["KET QUA HOAT DONG KINH DOANH", "INCOME STATEMENT", "COMPREHENSIVE INCOME"]);
        if (selected.Count == 0) return null;
        var model = new IncomeStatement { Ticker = result.DetectedTicker, Year = result.DetectedYear, Quarter = result.DetectedQuarter,
            Evidence = ReadEvidence(selected) };
        model.Evidence.PeriodBasis = result.DetectedQuarter == 0 ? "Năm" : "Chưa xác minh";
        bool specialized = selected.Any(p => Regex.IsMatch(RemoveDiacritics(string.Join(" ", p.Lines.Take(3))).ToUpperInvariant(), @"NGAN HANG|CHUNG KHOAN|BAO HIEM"));
        if (specialized) result.ExtractionLogs.Add("Mẫu chuyên ngành: giữ nguyên dòng nguồn, chưa gán mã theo mẫu doanh nghiệp phi tài chính.");
        var fields = new Dictionary<string, string>
        {
            ["01"] = nameof(IncomeStatement.GrossRevenue),
            ["02"] = nameof(IncomeStatement.RevenueDeductions),
            ["10"] = nameof(IncomeStatement.NetRevenue),
            ["11"] = nameof(IncomeStatement.CostOfGoodsSold),
            ["20"] = nameof(IncomeStatement.GrossProfit),
            ["21"] = nameof(IncomeStatement.FinancialIncome),
            ["22"] = nameof(IncomeStatement.FinancialExpenses),
            ["23"] = nameof(IncomeStatement.InterestExpense),
            ["25"] = nameof(IncomeStatement.SellingExpenses),
            ["26"] = nameof(IncomeStatement.GeneralAdminExpenses),
            ["30"] = nameof(IncomeStatement.OperatingProfit),
            ["31"] = nameof(IncomeStatement.OtherIncome),
            ["32"] = nameof(IncomeStatement.OtherExpenses),
            ["40"] = nameof(IncomeStatement.OtherProfit),
            ["50"] = nameof(IncomeStatement.ProfitBeforeTax),
            ["51"] = nameof(IncomeStatement.CurrentTaxExpense),
            ["52"] = nameof(IncomeStatement.DeferredTaxExpense),
            ["60"] = nameof(IncomeStatement.ProfitAfterTax),
            ["70"] = nameof(IncomeStatement.BasicEarningsPerShare)
        };
        foreach (var page in selected)
            foreach (string line in page.Lines)
            {
                var row = ReadTableRow(line, page.PageNumber, "IS");
                if (row == null) continue;
                row.RowIndex = model.StandardRows.Count + 1;
                model.StandardRows.Add(row);
                if (specialized || !row.CurrentPeriod.HasValue || !fields.TryGetValue(row.ItemCode, out string? field) || model.Evidence.Fields.Contains(field)) continue;
                typeof(IncomeStatement).GetProperty(field)!.SetValue(model, row.CurrentPeriod.Value);
                model.Evidence.Fields.Add(field);
            }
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
        bool specialized = selected.Any(p => Regex.IsMatch(RemoveDiacritics(string.Join(" ", p.Lines.Take(3))).ToUpperInvariant(), @"NGAN HANG|CHUNG KHOAN|BAO HIEM"));
        if (specialized) result.ExtractionLogs.Add("Mẫu chuyên ngành: giữ nguyên dòng nguồn, chưa gán mã theo mẫu doanh nghiệp phi tài chính.");
        var fields = new Dictionary<string, string>
        {
            ["21"] = nameof(CashFlowStatement.CapitalExpenditure),
            ["20"] = nameof(CashFlowStatement.OperatingCashFlow),
            ["30"] = nameof(CashFlowStatement.InvestingCashFlow),
            ["40"] = nameof(CashFlowStatement.FinancingCashFlow),
            ["50"] = nameof(CashFlowStatement.NetCashFlow),
            ["60"] = nameof(CashFlowStatement.BeginningCash),
            ["70"] = nameof(CashFlowStatement.EndingCash)
        };
        foreach (var page in selected)
            foreach (string line in page.Lines)
            {
                var row = ReadTableRow(line, page.PageNumber, "CF");
                if (row == null) continue;
                row.RowIndex = model.StandardRows.Count + 1;
                model.StandardRows.Add(row);
                if (specialized || !row.CurrentPeriod.HasValue || !fields.TryGetValue(row.ItemCode, out string? field) || model.Evidence.Fields.Contains(field)) continue;
                if (field == nameof(CashFlowStatement.CapitalExpenditure))
                {
                    string label = RemoveDiacritics(row.ItemName).ToUpperInvariant();
                    if (!label.Contains("CHI") || !label.Contains("MUA") && !label.Contains("XAY DUNG")) continue;
                }
                typeof(CashFlowStatement).GetProperty(field)!.SetValue(model, row.CurrentPeriod.Value);
                model.Evidence.Fields.Add(field);
            }
        result.ExtractionLogs.Add($"[CF] {model.StandardRows.Count} dòng từ PDF, {model.Evidence.Fields.Count} trường đã ánh xạ; không ước lượng phần thiếu.");
        return model;
    }

    private static List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> SelectStatementPages(
        List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, string[] titles)
    {
        var selected = new List<(int, string, string, List<string>)>();
        bool continuing = false;
        foreach (var page in pages)
        {
            string header = RemoveDiacritics(string.Join(" ", page.Lines.Take(12))).ToUpperInvariant();
            bool ownTitle = titles.Any(header.Contains);
            bool notes = header.Contains("THUYET MINH BAO CAO") || header.Contains("NOTES TO THE FINANCIAL");
            bool otherTitle = new[] { "BANG CAN DOI KE TOAN", "KET QUA HOAT DONG KINH DOANH", "LUU CHUYEN TIEN TE",
                "STATEMENT OF FINANCIAL POSITION", "INCOME STATEMENT", "CASH FLOW" }.Any(header.Contains) && !ownTitle;
            if (notes || otherTitle) continuing = false;
            if (!notes && ownTitle && !header.Contains("MUC LUC") && !header.Contains("TABLE OF CONTENTS")) continuing = true;
            if (continuing && page.Lines.Any(l => ReadTableRow(l, page.PageNumber, "") != null)) selected.Add(page);
            else if (!ownTitle) continuing = false;
        }
        return selected;
    }

    private static BctcStandardRow? ReadTableRow(string line, int page, string report)
    {
        string cleaned = line.Trim().Trim('|', ':', '!', '\'', '“', '”').Trim();
        const string number = @"(?:\(?[−-]?\d+(?:[.,]\d+)*\)?|[-–—])";
        foreach (Match code in RowCode.Matches(cleaned))
        {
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
                if (middle.Length > 0 && !Regex.IsMatch(middle, @"^(?:[IVX]+[.\dA-Za-z()]*|\d{1,2}[a-z]?(?:\([a-z]\))?)$", RegexOptions.IgnoreCase)) continue;
                note = middle;
            }
            else
            {
                label = middle;
                var reference = Regex.Match(label, @"\s+(?<note>\d{1,2}[a-z]?(?:\([a-z]\))?|[IVX]+[.\dA-Za-z()]*)$", RegexOptions.IgnoreCase);
                if (reference.Success) { note = reference.Groups["note"].Value; label = label[..reference.Index].Trim(); }
            }
            if (label.Length < 3 || !label.Any(char.IsLetter)) continue;
            string[] cells = Regex.Split(data.Groups["cells"].Value, @"\s+");
            if (cells.Length is 3 or 5 && Regex.IsMatch(cells[0], @"^\d{1,2}$"))
            { note = cells[0]; cells = cells.Skip(1).ToArray(); }
            if (cells.Length is not (2 or 4) || cells.Any(c => !NumericCell.IsMatch(c))) continue;
            var values = cells.Select(ParseAmount).ToList();
            return new BctcStandardRow { ItemCode = code.Groups["code"].Value, ItemName = label, Note = note,
                CurrentPeriod = values[0], PreviousPeriod = values[1], SourceColumns = values,
                SourcePage = page, SourceText = line, ReportType = report };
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
        string header = string.Join("\n", pages.Select(p => p.NormalizedText));
        var evidence = new StatementEvidence { ExtractionVersion = "pdf-v5" };
        string unitHeader = string.Join("\n", pages.SelectMany(p => p.Lines.Take(12))).ToUpperInvariant();
        unitHeader = RemoveDiacritics(unitHeader);
        var units = Regex.Matches(unitHeader, @"(?:(?:NGHIN|NGAN|TRIEU|TY)\s*(?:DONG|VND)|\b(?:DONG|VND)\b)")
            .Select(m => m.Value.Trim()).Distinct().ToArray();
        if (units.Length > 0)
        {
            decimal Factor(string unit) => unit.StartsWith("NGHIN") || unit.StartsWith("NGAN") ? 1000m : unit.StartsWith("TRIEU") ? 1000000m : unit.StartsWith("TY") ? 1000000000m : 1m;
            var factors = units.Select(Factor).Distinct().ToArray();
            if (factors.Length == 1) { evidence.Unit = units[0]; evidence.UnitMultiplier = factors[0]; }
        }
        bool consolidated = Regex.IsMatch(header, @"(?:BAO CAO TAI CHINH|BANG CAN DOI KE TOAN|KET QUA HOAT DONG KINH DOANH|LUU CHUYEN TIEN TE)\s+HOP NHAT");
        bool separate = Regex.IsMatch(header, @"(?:BAO CAO TAI CHINH|BANG CAN DOI KE TOAN|KET QUA HOAT DONG KINH DOANH|LUU CHUYEN TIEN TE)\s+RIENG(?: LE)?");
        if (consolidated != separate) evidence.Scope = consolidated ? "Hợp nhất" : "Riêng lẻ";
        return evidence;
    }

    private static AuditorOpinion? ExtractAuditorOpinion(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, PdfExtractionResult result)
    {
        var auditPages = pages.Where(p =>
            p.NormalizedText.Contains("BAO CAO KIEM TOAN") ||
            p.NormalizedText.Contains("KIEM TOAN VIEN") ||
            p.NormalizedText.Contains("AUDITOR") ||
            p.NormalizedText.Contains("Y KIEN CUA KIEM TOAN")).ToList();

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

        foreach (var page in auditPages)
        {
            for (int i = 0; i < page.Lines.Count; i++)
            {
                string line = page.Lines[i];
                string norm = RemoveDiacritics(line).ToUpperInvariant();

                if (norm.Contains("Y KIEN CUA KIEM TOAN VIEN") || norm.Contains("Y KIEN KIEM TOAN") || norm.Contains("AUDITOR'S OPINION") || norm.Contains("OPINION"))
                {
                    foundOpinionSection = true;
                    for (int j = i + 1; j < Math.Min(page.Lines.Count, i + 8); j++)
                    {
                        string nextNorm = RemoveDiacritics(page.Lines[j]).ToUpperInvariant();
                        if (nextNorm.Contains("CO SO CUA Y KIEN") || nextNorm.Contains("VAN DE CAN NHAN MANH") || 
                            nextNorm.Contains("TRACH NHIEM") || nextNorm.Contains("BAO CAO VE") || nextNorm.Contains("VAN DE KHAC"))
                        {
                            break;
                        }
                        opinionLines.Add(page.Lines[j].Trim());
                    }
                    break;
                }
            }
            if (foundOpinionSection) break;
        }

        string opinionFullText = opinionLines.Count > 0 ? string.Join(" ", opinionLines) : string.Empty;
        string normOpinion = RemoveDiacritics(opinionFullText).ToUpperInvariant();

        // 3. Phân loại loại ý kiến (VSA 700 / 705)
        if (normOpinion.Contains("NGOAI TRU") || normOpinion.Contains("QUALIFIED") || normOpinion.Contains("EXCEPT FOR") || normCombined.Contains("Y KIEN NGOAI TRU"))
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

        opinion.OpinionExcerpt = opinionFullText;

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
                        var empLines = page.Lines.Skip(i + 1).Take(4).Select(l => l.Trim());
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

