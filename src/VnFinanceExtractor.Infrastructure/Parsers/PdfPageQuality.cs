using System.Text.RegularExpressions;

namespace VnFinanceExtractor.Infrastructure.Parsers;

public sealed record PdfPageIssue(int Page, string Reason);
public static class PdfPageQuality
{
    public static IReadOnlyList<PdfPageIssue> Inspect(IReadOnlyList<OcrPdfPage> pages, IReadOnlySet<int>? imageOnlyPages = null)
    {
        var result = new List<PdfPageIssue>();
        var primary = PdfFinancialParser.PrimaryTablePages(pages).Select(p => p.PageNumber).ToHashSet();
        foreach (var page in pages)
        {
            string text = string.Join("\n", page.Lines);
            if (text.Count(char.IsLetterOrDigit) < 5 && imageOnlyPages?.Contains(page.PageNumber) == true)
            { result.Add(new(page.PageNumber, "Trang ảnh không có lớp chữ đọc được")); continue; }
            int invalid = text.Count(c => c == '\uFFFD' || c is >= '\uE000' and <= '\uF8FF' || char.IsControl(c) && c is not ('\r' or '\n' or '\t'));
            bool legacy = Regex.IsMatch(text, @"TAØI|SAÛN|BAÙO|CAÙO|DÖ|NÔÏ|ÑOÀNG|THUYEÁT|[¸µ¶·¹®]{3}", RegexOptions.IgnoreCase);
            if (invalid > 2 || legacy) { result.Add(new(page.PageNumber, "Dấu hiệu lỗi mã font/Unicode hoặc font TCVN3/VNI")); continue; }
            if (primary.Contains(page.PageNumber))
            {
                int numericLines = page.Lines.Count(l => l.Count(char.IsLetter) >= 3 && Regex.Matches(l, @"\d[\d.,]{2,}").Count >= 2);
                int parsed = page.Lines.Count(l => PdfFinancialParser.IsNumericTableLine(l));
                if (numericLines >= 8 && parsed * 5 < numericLines * 4)
                    result.Add(new(page.PageNumber, "Nhiều dòng số không tách được thành bảng; cần đọc lại bố cục trang"));
            }
        }
        return result;
    }
}
