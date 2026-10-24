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
    public AuditReport? AuditReport { get; set; }
    public List<string> ExtractionLogs { get; set; } = [];
}

/// <summary>
/// Trình bóc tách dữ liệu Báo cáo tài chính từ file PDF theo Chuẩn mực Kế toán VN (Thông tư 200/2014/TT-BTC)
/// Hỗ trợ cả văn bản tiếng Việt có dấu và không dấu (hoặc lỗi font/bảng mã TCVN3, VNI)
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

            if (textWordCount < 5 && result.TotalPages > 0)
            {
                result.IsScannedPdf = true;
                result.ExtractionLogs.Add("[CẢNH BÁO] PDF là dạng scan ảnh (không có text layer). Cần dùng OCR để nhận diện ký tự quang học.");
                return result;
            }

            DetectMetadata(allPageTexts, result);

            result.BalanceSheet = ExtractBalanceSheet(allPageTexts, result);
            result.IncomeStatement = ExtractIncomeStatement(allPageTexts, result);
            result.CashFlowStatement = ExtractCashFlowStatement(allPageTexts, result);

            result.AuditReport = AccountingValidator.Audit(result.BalanceSheet, result.IncomeStatement, result.CashFlowStatement);
            result.ExtractionLogs.Add($"[HOÀN TẤT] Bóc tách thành công {result.TotalPages} trang. Trạng thái: {result.AuditReport.Status}");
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

    private static void DetectMetadata(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, PdfExtractionResult result)
    {
        foreach (var (_, _, normText, _) in pages.Take(5))
        {
            var yearMatch = Regex.Match(normText, @"NAM\s+(\d{4})|KY\s+KE\s+TOAN\s+NAM\s+(\d{4})");
            if (yearMatch.Success)
            {
                string yr = !string.IsNullOrEmpty(yearMatch.Groups[1].Value) ? yearMatch.Groups[1].Value : yearMatch.Groups[2].Value;
                if (int.TryParse(yr, out int y)) result.DetectedYear = y;
            }

            var qMatch = Regex.Match(normText, @"QUY\s+([1-4])");
            if (qMatch.Success && int.TryParse(qMatch.Groups[1].Value, out int q))
            {
                result.DetectedQuarter = q;
            }

            var tickerMatch = Regex.Match(normText, @"MA\s+CHUNG\s+KHOAN[:\s]+([A-Z0-9]{3})\b");
            if (tickerMatch.Success)
            {
                result.DetectedTicker = tickerMatch.Groups[1].Value;
            }
        }

        if (result.DetectedYear == 0) result.DetectedYear = DateTime.Now.Year;
        if (string.IsNullOrEmpty(result.DetectedTicker)) result.DetectedTicker = Path.GetFileNameWithoutExtension(result.FilePath).ToUpperInvariant();
    }

    private static BalanceSheet? ExtractBalanceSheet(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, PdfExtractionResult result)
    {
        var bsPages = pages.Where(p =>
            p.NormalizedText.Contains("BANG CAN DOI KE TOAN") ||
            p.NormalizedText.Contains("BALANCE SHEET")).ToList();

        if (bsPages.Count == 0)
        {
            result.ExtractionLogs.Add("[INFO] Không tìm thấy tiêu đề Bảng Cân Đối Kế Toán trong tài liệu.");
            return null;
        }

        var bs = new BalanceSheet
        {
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

        return bs;
    }

    private static void ParseBalanceSheetLine(string line, BalanceSheet bs)
    {
        decimal? value = ExtractFirstMoney(line);
        if (!value.HasValue) return;

        string norm = RemoveDiacritics(line).ToUpperInvariant();

        if (norm.Contains(" 100 ") || (norm.Contains("TAI SAN NGAN HAN") && !norm.Contains("KHAC")))
        {
            if (bs.ShortTermAssets == 0) bs.ShortTermAssets = value.Value;
        }
        else if (norm.Contains(" 110 ") || norm.Contains("TIEN VA TUONG DUONG TIEN") || norm.Contains("TIEN VA CAC KHOAN TUONG DUONG TIEN"))
        {
            if (bs.CashAndEquivalents == 0) bs.CashAndEquivalents = value.Value;
        }
        else if (norm.Contains(" 120 ") || norm.Contains("DAU TU TAI CHINH NGAN HAN"))
        {
            if (bs.ShortTermInvestments == 0) bs.ShortTermInvestments = value.Value;
        }
        else if (norm.Contains(" 130 ") || norm.Contains("CAC KHOAN PHAI THU NGAN HAN"))
        {
            if (bs.ShortTermReceivables == 0) bs.ShortTermReceivables = value.Value;
        }
        else if (norm.Contains(" 140 ") || norm.Contains("HANG TON KHO"))
        {
            if (bs.Inventories == 0) bs.Inventories = value.Value;
        }
        else if (norm.Contains(" 200 ") || (norm.Contains("TAI SAN DAI HAN") && !norm.Contains("KHAC")))
        {
            if (bs.LongTermAssets == 0) bs.LongTermAssets = value.Value;
        }
        else if (norm.Contains(" 220 ") || norm.Contains("TAI SAN CO DINH"))
        {
            if (bs.FixedAssets == 0) bs.FixedAssets = value.Value;
        }
        else if (norm.Contains(" 270 ") || norm.Contains("TONG CONG TAI SAN"))
        {
            if (bs.TotalAssets == 0) bs.TotalAssets = value.Value;
        }
        else if (norm.Contains(" 300 ") || norm.Contains("NO PHAI TRA"))
        {
            if (bs.Liabilities == 0) bs.Liabilities = value.Value;
        }
        else if (norm.Contains(" 310 ") || norm.Contains("NO NGAN HAN"))
        {
            if (bs.ShortTermLiabilities == 0) bs.ShortTermLiabilities = value.Value;
        }
        else if (norm.Contains(" 320 ") || norm.Contains("VAY VA NO THUE TAI CHINH NGAN HAN"))
        {
            if (bs.ShortTermDebt == 0) bs.ShortTermDebt = value.Value;
        }
        else if (norm.Contains(" 330 ") || norm.Contains("NO DAI HAN"))
        {
            if (bs.LongTermLiabilities == 0) bs.LongTermLiabilities = value.Value;
        }
        else if (norm.Contains(" 400 ") || norm.Contains("VON CHU SO HUU"))
        {
            if (bs.Equity == 0) bs.Equity = value.Value;
        }
        else if (norm.Contains(" 411 ") || norm.Contains("VON GOP CUA CHU SO HUU"))
        {
            if (bs.ShareCapital == 0) bs.ShareCapital = value.Value;
        }
        else if (norm.Contains(" 440 ") || norm.Contains("TONG CONG NGUON VON"))
        {
            if (bs.TotalResources == 0) bs.TotalResources = value.Value;
        }
    }

    private static IncomeStatement? ExtractIncomeStatement(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, PdfExtractionResult result)
    {
        var isPages = pages.Where(p =>
            p.NormalizedText.Contains("KET QUA HOAT DONG KINH DOANH") ||
            p.NormalizedText.Contains("INCOME STATEMENT")).ToList();

        if (isPages.Count == 0) return null;

        var inc = new IncomeStatement
        {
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

                if (norm.Contains(" 10 ") || norm.Contains("DOANH THU THUAN"))
                    inc.NetRevenue = value.Value;
                else if (norm.Contains(" 11 ") || norm.Contains("GIA VON HANG BAN"))
                    inc.CostOfGoodsSold = value.Value;
                else if (norm.Contains(" 20 ") || norm.Contains("LOI NHUAN GOP"))
                    inc.GrossProfit = value.Value;
                else if (norm.Contains(" 21 ") || norm.Contains("DOANH THU HOAT DONG TAI CHINH"))
                    inc.FinancialIncome = value.Value;
                else if (norm.Contains(" 22 ") || norm.Contains("CHI PHI TAI CHINH"))
                    inc.FinancialExpenses = value.Value;
                else if (norm.Contains(" 23 ") || norm.Contains("CHI PHI LAI VAY"))
                    inc.InterestExpense = value.Value;
                else if (norm.Contains(" 25 ") || norm.Contains("CHI PHI BAN HANG"))
                    inc.SellingExpenses = value.Value;
                else if (norm.Contains(" 26 ") || norm.Contains("CHI PHI QUAN LY DOANH NGHIEP"))
                    inc.GeneralAdminExpenses = value.Value;
                else if (norm.Contains(" 30 ") || norm.Contains("LOI NHUAN THUAN TU HOAT DONG KINH DOANH"))
                    inc.OperatingProfit = value.Value;
                else if (norm.Contains(" 50 ") || norm.Contains("TONG LOI NHUAN KE TOAN TRUOC THUE"))
                    inc.ProfitBeforeTax = value.Value;
                else if (norm.Contains(" 60 ") || norm.Contains("LOI NHUAN SAU THUE"))
                    inc.ProfitAfterTax = value.Value;
            }
        }

        return inc;
    }

    private static CashFlowStatement? ExtractCashFlowStatement(List<(int PageNumber, string Text, string NormalizedText, List<string> Lines)> pages, PdfExtractionResult result)
    {
        var cfPages = pages.Where(p =>
            p.NormalizedText.Contains("LUU CHUYEN TIEN TE") ||
            p.NormalizedText.Contains("CASH FLOW")).ToList();

        if (cfPages.Count == 0) return null;

        var cf = new CashFlowStatement
        {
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
                    cf.OperatingCashFlow = value.Value;
                else if (norm.Contains(" 30 ") || norm.Contains("LUU CHUYEN TIEN THUAN TU HOAT DONG DAU TU"))
                    cf.InvestingCashFlow = value.Value;
                else if (norm.Contains(" 40 ") || norm.Contains("LUU CHUYEN TIEN THUAN TU HOAT DONG TAI CHINH"))
                    cf.FinancingCashFlow = value.Value;
                else if (norm.Contains(" 50 ") || norm.Contains("LUU CHUYEN TIEN THUAN TRONG KY"))
                    cf.NetCashFlow = value.Value;
                else if (norm.Contains(" 60 ") || norm.Contains("TIEN VA TUONG DUONG TIEN DAU KY"))
                    cf.BeginningCash = value.Value;
                else if (norm.Contains(" 70 ") || norm.Contains("TIEN VA TUONG DUONG TIEN CUOI KY"))
                    cf.EndingCash = value.Value;
            }
        }

        return cf;
    }

    private static decimal? ExtractFirstMoney(string line)
    {
        var matches = MoneyRegex.Matches(line);
        if (matches.Count == 0) return null;

        foreach (Match match in matches)
        {
            string raw = match.Value;
            bool isNegative = raw.StartsWith('(') && raw.EndsWith(')');
            string clean = raw.Replace("(", "").Replace(")", "").Replace(".", "").Trim();

            if (decimal.TryParse(clean, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal val))
            {
                if (val > 1000m || isNegative)
                {
                    return isNegative ? -val : val;
                }
            }
        }

        return null;
    }
}
