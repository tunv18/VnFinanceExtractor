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
    private static readonly Regex MoneyRegex = new(@"\(?(\d{1,3}(?:\.\d{3})+|\d+)\)?", RegexOptions.Compiled);

    public PdfExtractionResult Parse(string pdfPath)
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

            for (int i = 1; i <= document.NumberOfPages; i++)
            {
                var page = document.GetPage(i);
                var words = page.GetWords().ToList();
                textWordCount += words.Count;

                var lines = GroupWordsIntoLines(words);
                string pageText = string.Join("\n", lines);
                string normalizedText = RemoveDiacritics(pageText).ToUpperInvariant();
                allPageTexts.Add((i, pageText, normalizedText, lines));
            }

            DetectMetadataFromFileName(pdfPath, result);

            if (textWordCount < 5 && result.TotalPages > 0)
            {
                result.IsScannedPdf = true;
                int sampleImages = 0;
                for (int i = 1; i <= Math.Min(document.NumberOfPages, 5); i++)
                {
                    sampleImages += document.GetPage(i).GetImages().Count();
                }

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
        catch (Exception ex)
        {
            result.ExtractionLogs.Add($"[EXCEPTION] Lỗi xử lý PDF: {ex.Message}");
        }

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

        return stringBuilder.ToString().Normalize(NormalizationForm.FormC);
    }

    private static List<string> GroupWordsIntoLines(IEnumerable<Word> words)
    {
        return words
            .GroupBy(w => Math.Round(w.BoundingBox.Bottom / 4.0) * 4.0)
            .OrderByDescending(g => g.Key)
            .Select(g => string.Join(" ", g.OrderBy(w => w.BoundingBox.Left).Select(w => w.Text)))
            .ToList();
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
            if (qMatch.Success && fileQuarter == 0 && int.TryParse(qMatch.Groups[1].Value, out int q))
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
        var bsPages = pages.Where(p =>
            p.NormalizedText.Contains("BANG CAN DOI KE TOAN") ||
            p.NormalizedText.Contains("TINH HINH TAI CHINH") ||
            p.NormalizedText.Contains("BALANCE SHEET") ||
            p.NormalizedText.Contains("STATEMENT OF FINANCIAL POSITION")).ToList();

        if (bsPages.Count == 0)
        {
            result.ExtractionLogs.Add("[INFO] Không tìm thấy tiêu đề Bảng Cân Đối Kế Toán / Báo Cáo Tình Hình Tài Chính trong tài liệu.");
            return null;
        }

        var bs = new BalanceSheet
        {
            Evidence = ReadEvidence(bsPages),
            Ticker = result.DetectedTicker,
            Year = result.DetectedYear,
            Quarter = result.DetectedQuarter
        };

        foreach (var page in bsPages)
        {
            foreach (var line in page.Lines)
            {
                ParseBalanceSheetLine(line, bs);
            }
        }

        // Tự động đối soát và điền tổng cộng nếu dòng tiêu đề bị mờ hoặc bị lỗi ngắt dòng
        if (bs.TotalAssets == 0 && (bs.ShortTermAssets > 0 || bs.LongTermAssets > 0))
        {
            bs.TotalAssets = bs.ShortTermAssets + bs.LongTermAssets;
            bs.Evidence.Fields.Add(nameof(BalanceSheet.TotalAssets));
        }

        if (bs.Liabilities == 0 && (bs.ShortTermLiabilities > 0 || bs.LongTermLiabilities > 0))
        {
            bs.Liabilities = bs.ShortTermLiabilities + bs.LongTermLiabilities;
            bs.Evidence.Fields.Add(nameof(BalanceSheet.Liabilities));
        }

        if (bs.TotalResources == 0 && (bs.Liabilities > 0 || bs.Equity > 0))
        {
            bs.TotalResources = bs.Liabilities + bs.Equity;
            bs.Evidence.Fields.Add(nameof(BalanceSheet.TotalResources));
        }

        return bs;
    }

    private static void ParseBalanceSheetLine(string line, BalanceSheet bs)
    {
        decimal? value = ExtractFirstMoney(line);
        if (!value.HasValue) return;

        string norm = RemoveDiacritics(line).ToUpperInvariant();

        if (norm.Contains(" 100 ") || (norm.Contains("TAI SAN NGAN HAN") && !norm.Contains("KHAC")))
        {
            if (bs.ShortTermAssets == 0) { bs.ShortTermAssets = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.ShortTermAssets)); }
        }
        else if (norm.Contains(" 110 ") || norm.Contains("TIEN VA TUONG DUONG TIEN") || norm.Contains("TIEN VA CAC KHOAN TUONG DUONG TIEN"))
        {
            if (bs.CashAndEquivalents == 0) { bs.CashAndEquivalents = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.CashAndEquivalents)); }
        }
        else if (norm.Contains(" 120 ") || norm.Contains("DAU TU TAI CHINH NGAN HAN"))
        {
            if (bs.ShortTermInvestments == 0) { bs.ShortTermInvestments = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.ShortTermInvestments)); }
        }
        else if (norm.Contains(" 130 ") || norm.Contains("CAC KHOAN PHAI THU NGAN HAN"))
        {
            if (bs.ShortTermReceivables == 0) { bs.ShortTermReceivables = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.ShortTermReceivables)); }
        }
        else if (norm.Contains(" 140 ") || norm.Contains("HANG TON KHO"))
        {
            if (bs.Inventories == 0) { bs.Inventories = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.Inventories)); }
        }
        else if (norm.Contains(" 150 ") || norm.Contains(" 160 ") || norm.Contains("TAI SAN NGAN HAN KHAC") || norm.Contains("TAI SAN SINH HOC NGAN HAN"))
        {
            if (bs.OtherShortTermAssets == 0) { bs.OtherShortTermAssets = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.OtherShortTermAssets)); }
        }
        else if (norm.Contains(" 200 ") || (norm.Contains("TAI SAN DAI HAN") && !norm.Contains("KHAC")))
        {
            if (bs.LongTermAssets == 0) { bs.LongTermAssets = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.LongTermAssets)); }
        }
        else if (norm.Contains(" 210 ") || norm.Contains("PHAI THU DAI HAN"))
        {
            if (bs.LongTermReceivables == 0) { bs.LongTermReceivables = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.LongTermReceivables)); }
        }
        else if (norm.Contains(" 220 ") || norm.Contains("TAI SAN CO DINH"))
        {
            if (bs.FixedAssets == 0) { bs.FixedAssets = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.FixedAssets)); }
        }
        else if (norm.Contains(" 240 ") || norm.Contains("CHI PHI XAY DUNG CO BAN DO DANG") || norm.Contains("TAI SAN DO DANG DAI HAN"))
        {
            if (bs.LongTermInProgressAssets == 0) { bs.LongTermInProgressAssets = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.LongTermInProgressAssets)); }
        }
        else if (norm.Contains(" 250 ") || norm.Contains("DAU TU TAI CHINH DAI HAN"))
        {
            if (bs.LongTermInvestments == 0) { bs.LongTermInvestments = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.LongTermInvestments)); }
        }
        else if (norm.Contains(" 260 ") || norm.Contains(" 270 ") && norm.Contains("TAI SAN DAI HAN KHAC"))
        {
            if (bs.OtherLongTermAssets == 0) { bs.OtherLongTermAssets = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.OtherLongTermAssets)); }
        }
        else if (norm.Contains(" 280 ") || norm.Contains(" 270 ") || norm.Contains("TONG CONG TAI SAN"))
        {
            if (bs.TotalAssets == 0) { bs.TotalAssets = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.TotalAssets)); }
        }
        else if (norm.Contains(" 300 ") || norm.Contains("NO PHAI TRA"))
        {
            if (bs.Liabilities == 0) { bs.Liabilities = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.Liabilities)); }
        }
        else if (norm.Contains(" 310 ") || norm.Contains("NO NGAN HAN"))
        {
            if (bs.ShortTermLiabilities == 0) { bs.ShortTermLiabilities = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.ShortTermLiabilities)); }
        }
        else if (norm.Contains(" 320 ") || norm.Contains(" 321 ") || norm.Contains("VAY VA NO THUE TAI CHINH NGAN HAN"))
        {
            if (bs.ShortTermDebt == 0) { bs.ShortTermDebt = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.ShortTermDebt)); }
        }
        else if (norm.Contains(" 330 ") || norm.Contains("NO DAI HAN"))
        {
            if (bs.LongTermLiabilities == 0) { bs.LongTermLiabilities = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.LongTermLiabilities)); }
        }
        else if (norm.Contains(" 338 ") || norm.Contains(" 339 ") || norm.Contains("VAY VA NO THUE TAI CHINH DAI HAN"))
        {
            if (bs.LongTermDebt == 0) { bs.LongTermDebt = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.LongTermDebt)); }
        }
        else if (norm.Contains(" 400 ") || norm.Contains("VON CHU SO HUU"))
        {
            if (bs.Equity == 0) { bs.Equity = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.Equity)); }
        }
        else if (norm.Contains(" 411 ") || norm.Contains("VON GOP CUA CHU SO HUU"))
        {
            if (bs.ShareCapital == 0) { bs.ShareCapital = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.ShareCapital)); }
        }
        else if (norm.Contains(" 412 ") || norm.Contains("THANG DU VON CO PHAN") || norm.Contains("THANG DU VON"))
        {
            if (bs.SharePremium == 0) { bs.SharePremium = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.SharePremium)); }
        }
        else if (norm.Contains(" 420 ") || norm.Contains(" 421 ") || norm.Contains("LOI NHUAN SAU THUE CHUA PHAN PHOI") || norm.Contains("LNST CHUA PHAN PHOI"))
        {
            if (bs.UndistributedEarnings == 0) { bs.UndistributedEarnings = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.UndistributedEarnings)); }
        }
        else if (norm.Contains(" 440 ") || norm.Contains("TONG CONG NGUON VON"))
        {
            if (bs.TotalResources == 0) { bs.TotalResources = value.Value; bs.Evidence.Fields.Add(nameof(BalanceSheet.TotalResources)); }
        }
    }

    private static IncomeStatement? ExtractIncomeStatement(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, PdfExtractionResult result)
    {
        var isPages = pages.Where(p =>
            p.NormalizedText.Contains("KET QUA HOAT DONG KINH DOANH") ||
            p.NormalizedText.Contains("INCOME STATEMENT") ||
            p.NormalizedText.Contains("COMPREHENSIVE INCOME")).ToList();

        if (isPages.Count == 0) return null;

        var inc = new IncomeStatement
        {
            Evidence = ReadEvidence(isPages),
            Ticker = result.DetectedTicker,
            Year = result.DetectedYear,
            Quarter = result.DetectedQuarter
        };

        foreach (var page in isPages)
        {
            foreach (var line in page.Lines)
            {
                decimal? value = ExtractFirstMoney(line);
                if (!value.HasValue) continue;

                string norm = RemoveDiacritics(line).ToUpperInvariant();

                if (norm.Contains(" 01 ") || norm.Contains("DOANH THU BAN HANG VA CUNG CAP DICH VU") || norm.Contains("DOANH THU BAN HANG"))
                    { inc.GrossRevenue = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.GrossRevenue)); }
                else if (norm.Contains(" 02 ") || norm.Contains("CAC KHOAN GIAM TRU DOANH THU") || norm.Contains("GIAM TRU DOANH THU"))
                    { inc.RevenueDeductions = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.RevenueDeductions)); }
                else if (norm.Contains(" 10 ") || norm.Contains("DOANH THU THUAN"))
                    { inc.NetRevenue = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.NetRevenue)); }
                else if (norm.Contains(" 11 ") || norm.Contains("GIA VON HANG BAN"))
                    { inc.CostOfGoodsSold = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.CostOfGoodsSold)); }
                else if (norm.Contains(" 20 ") || norm.Contains("LOI NHUAN GOP"))
                    { inc.GrossProfit = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.GrossProfit)); }
                else if (norm.Contains(" 22 ") && norm.Contains("DOANH THU") || norm.Contains(" 21 ") || norm.Contains("DOANH THU HOAT DONG TAI CHINH"))
                    { inc.FinancialIncome = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.FinancialIncome)); }
                else if (norm.Contains(" 23 ") && norm.Contains("CHI PHI TAI CHINH") || (norm.Contains(" 22 ") && norm.Contains("CHI PHI TAI CHINH")) || (norm.Contains("CHI PHI TAI CHINH") && !norm.Contains("DOANH THU")))
                    { inc.FinancialExpenses = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.FinancialExpenses)); }
                else if (norm.Contains(" 24 ") || (norm.Contains(" 23 ") && (norm.Contains("LAI VAY") || norm.Contains("DI VAY"))) || norm.Contains("CHI PHI LAI VAY") || norm.Contains("CHI PHI DI VAY"))
                    { inc.InterestExpense = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.InterestExpense)); }
                else if (norm.Contains(" 25 ") || norm.Contains("CHI PHI BAN HANG"))
                    { inc.SellingExpenses = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.SellingExpenses)); }
                else if (norm.Contains(" 26 ") || norm.Contains("CHI PHI QUAN LY DOANH NGHIEP"))
                    { inc.GeneralAdminExpenses = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.GeneralAdminExpenses)); }
                else if (norm.Contains(" 30 ") || norm.Contains("LOI NHUAN THUAN TU HOAT DONG KINH DOANH"))
                    { inc.OperatingProfit = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.OperatingProfit)); }
                else if (norm.Contains(" 31 ") || norm.Contains("THU NHAP KHAC"))
                    { inc.OtherIncome = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.OtherIncome)); }
                else if (norm.Contains(" 32 ") || norm.Contains("CHI PHI KHAC"))
                    { inc.OtherExpenses = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.OtherExpenses)); }
                else if (norm.Contains(" 40 ") || norm.Contains("LOI NHUAN KHAC"))
                    { inc.OtherProfit = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.OtherProfit)); }
                else if (norm.Contains(" 50 ") || norm.Contains("TONG LOI NHUAN KE TOAN TRUOC THUE"))
                    { inc.ProfitBeforeTax = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.ProfitBeforeTax)); }
                else if (norm.Contains(" 51 ") || norm.Contains("CHI PHI THUE TNDN HIEN HANH") || norm.Contains("THUE TNDN HIEN HANH"))
                    { inc.CurrentTaxExpense = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.CurrentTaxExpense)); }
                else if (norm.Contains(" 52 ") || norm.Contains("CHI PHI THUE TNDN HOAN LAI") || norm.Contains("THUE TNDN HOAN LAI"))
                    { inc.DeferredTaxExpense = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.DeferredTaxExpense)); }
                else if (norm.Contains(" 60 ") || norm.Contains("LOI NHUAN SAU THUE"))
                    { inc.ProfitAfterTax = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.ProfitAfterTax)); }
                else if (norm.Contains(" 70 ") || norm.Contains("LAI CO BAN TREN CO PHIEU") || norm.Contains("EPS"))
                    { inc.BasicEarningsPerShare = value.Value; inc.Evidence.Fields.Add(nameof(IncomeStatement.BasicEarningsPerShare)); }
            }
        }

        // Tự động đối soát kết quả kinh doanh nếu dòng tổng bị thiếu
        if (inc.NetRevenue == 0 && inc.GrossRevenue > 0)
        {
            inc.NetRevenue = inc.GrossRevenue - inc.RevenueDeductions;
            inc.Evidence.Fields.Add(nameof(IncomeStatement.NetRevenue));
        }

        if (inc.GrossProfit == 0 && inc.NetRevenue > 0 && inc.CostOfGoodsSold > 0)
        {
            inc.GrossProfit = inc.NetRevenue - inc.CostOfGoodsSold;
            inc.Evidence.Fields.Add(nameof(IncomeStatement.GrossProfit));
        }

        if (inc.ProfitBeforeTax == 0 && inc.ProfitAfterTax > 0 && inc.CurrentTaxExpense > 0)
        {
            inc.ProfitBeforeTax = inc.ProfitAfterTax + inc.CurrentTaxExpense + inc.DeferredTaxExpense;
            inc.Evidence.Fields.Add(nameof(IncomeStatement.ProfitBeforeTax));
        }

        return inc;
    }

    private static CashFlowStatement? ExtractCashFlowStatement(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, PdfExtractionResult result)
    {
        var cfPages = pages.Where(p =>
            p.NormalizedText.Contains("LUU CHUYEN TIEN TE") ||
            p.NormalizedText.Contains("CASH FLOW") ||
            p.NormalizedText.Contains("STATEMENT OF CASH FLOWS")).ToList();

        if (cfPages.Count == 0) return null;

        var cf = new CashFlowStatement
        {
            Evidence = ReadEvidence(cfPages),
            Ticker = result.DetectedTicker,
            Year = result.DetectedYear,
            Quarter = result.DetectedQuarter
        };

        foreach (var page in cfPages)
        {
            foreach (var line in page.Lines)
            {
                decimal? value = ExtractFirstMoney(line);
                if (!value.HasValue) continue;

                string norm = RemoveDiacritics(line).ToUpperInvariant();

                if (norm.Contains(" 20 ") || norm.Contains("LUU CHUYEN TIEN THUAN TU HOAT DONG KINH DOANH"))
                    { cf.OperatingCashFlow = value.Value; cf.Evidence.Fields.Add(nameof(CashFlowStatement.OperatingCashFlow)); }
                else if (norm.Contains(" 30 ") || norm.Contains("LUU CHUYEN TIEN THUAN TU HOAT DONG DAU TU"))
                    { cf.InvestingCashFlow = value.Value; cf.Evidence.Fields.Add(nameof(CashFlowStatement.InvestingCashFlow)); }
                else if (norm.Contains(" 40 ") || norm.Contains("LUU CHUYEN TIEN THUAN TU HOAT DONG TAI CHINH"))
                    { cf.FinancingCashFlow = value.Value; cf.Evidence.Fields.Add(nameof(CashFlowStatement.FinancingCashFlow)); }
                else if (norm.Contains(" 50 ") || norm.Contains("LUU CHUYEN TIEN THUAN TRONG KY"))
                    { cf.NetCashFlow = value.Value; cf.Evidence.Fields.Add(nameof(CashFlowStatement.NetCashFlow)); }
                else if (norm.Contains(" 60 ") || norm.Contains("TIEN VA TUONG DUONG TIEN DAU KY"))
                    { cf.BeginningCash = value.Value; cf.Evidence.Fields.Add(nameof(CashFlowStatement.BeginningCash)); }
                else if (norm.Contains(" 70 ") || norm.Contains("TIEN VA TUONG DUONG TIEN CUOI KY"))
                    { cf.EndingCash = value.Value; cf.Evidence.Fields.Add(nameof(CashFlowStatement.EndingCash)); }
            }
        }

        return cf;
    }

    private static StatementEvidence ReadEvidence(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages)
    {
        string header = string.Join("\n", pages.Select(p => p.NormalizedText));
        var evidence = new StatementEvidence();
        var units = Regex.Matches(header, @"DON VI(?: TINH)?\s*[:：]?\s*(NGHIN DONG|NGAN DONG|TRIEU DONG|TY DONG|DONG|VND|VNĐ)")
            .Select(m => m.Groups[1].Value).Distinct().ToArray();
        if (units.Length == 1)
        {
            evidence.Unit = units[0];
            evidence.UnitMultiplier = units[0] switch { "NGHIN DONG" or "NGAN DONG" => 1000m, "TRIEU DONG" => 1000000m, "TY DONG" => 1000000000m, _ => 1m };
        }
        bool consolidated = Regex.IsMatch(header, @"(?:BAO CAO TAI CHINH|BANG CAN DOI KE TOAN|KET QUA HOAT DONG KINH DOANH|LUU CHUYEN TIEN TE)\s+HOP NHAT");
        bool separate = Regex.IsMatch(header, @"(?:BAO CAO TAI CHINH|BANG CAN DOI KE TOAN|KET QUA HOAT DONG KINH DOANH|LUU CHUYEN TIEN TE)\s+RIENG(?: LE)?");
        if (consolidated != separate) evidence.Scope = consolidated ? "Hợp nhất" : "Riêng lẻ";
        return evidence;
    }

    private static string NormalizeNumbersInLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line)) return line;
        // 1. Hàn gắn khoảng trắng giữa các chữ số và dấu chấm/phẩy (VD: "2.467 .338" -> "2.467.338")
        line = Regex.Replace(line, @"(?<=\d)\s*[.]\s*(?=\d)", ".");
        line = Regex.Replace(line, @"(?<=\d)\s*[,]\s*(?=\d)", ",");
        // 2. Hàn gắn các cụm 3 số cách nhau bởi khoảng trắng (VD: "2 467 338" -> "2.467.338")
        line = Regex.Replace(line, @"(?<=\d{1,3})\s+(?=\d{3}\b)", ".");
        return line;
    }

    private static decimal? ExtractFirstMoney(string line)
    {
        string normLine = NormalizeNumbersInLine(line);
        var matches = MoneyRegex.Matches(normLine);
        if (matches.Count == 0) return null;

        var candidates = new List<decimal>();
        foreach (Match match in matches)
        {
            string raw = match.Value;
            bool isNegative = raw.StartsWith('(') && raw.EndsWith(')');
            string clean = raw.Replace("(", "").Replace(")", "").Replace(".", "").Replace(",", "").Trim();

            if (decimal.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal val))
            {
                decimal signedVal = isNegative ? -val : val;
                candidates.Add(signedVal);
            }
        }

        if (candidates.Count == 0) return null;

        // Ưu tiên số tiền thực tế (> 999 hoặc số âm) để bỏ qua các mã chỉ tiêu 100, 110, thuyết minh 5...
        var moneyCandidates = candidates.Where(c => Math.Abs(c) > 999m || c < 0).ToList();
        if (moneyCandidates.Count > 0)
        {
            return moneyCandidates[0];
        }

        if (candidates.Any(c => c == 0m)) return 0m;
        return candidates[0];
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

