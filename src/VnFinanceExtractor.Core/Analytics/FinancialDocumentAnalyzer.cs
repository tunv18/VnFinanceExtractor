using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

/// <summary>Disclosure topics for review, not a fraud verdict. Original page/line context is retained.</summary>
public static class FinancialDocumentAnalyzer
{
    private static readonly (string Code, string Topic, string[] Phrases)[] Topics =
    [
        ("RELATED_PARTIES", "Giao dịch/số dư bên liên quan", ["BEN LIEN QUAN", "CAC BEN CO LIEN QUAN"]),
        ("REVENUE_POLICY", "Chính sách ghi nhận doanh thu", ["GHI NHAN DOANH THU", "DOANH THU CHUA THUC HIEN"]),
        ("OVERDUE_RECEIVABLES", "Công nợ quá hạn/khó đòi", ["NO QUA HAN", "PHAI THU KHO DOI", "MAT KHA NANG THU HOI"]),
        ("RESTATEMENT", "Điều chỉnh hồi tố/trình bày lại", ["DIEU CHINH HOI TO", "TRINH BAY LAI", "SAI SOT TRONG YEU"]),
        ("GOING_CONCERN", "Cơ sở hoạt động liên tục", ["HOAT DONG LIEN TUC", "KHONG CHAC CHAN TRONG YEU"]),
        ("CONTINGENCIES", "Cam kết, bảo lãnh và nợ tiềm tàng", ["NO TIEM TANG", "BAO LANH", "CAM KET TIN DUNG"]),
        ("RESTRICTED_CASH", "Tiền/tài sản hạn chế sử dụng", ["HAN CHE SU DUNG", "TAI SAN DAM BAO", "CAM CO THE CHAP"]),
        ("IMPAIRMENT", "Dự phòng và suy giảm tài sản", ["SUY GIAM GIA TRI", "DU PHONG GIAM GIA", "DU PHONG RUI RO"])
    ];
    public static IReadOnlyList<FinancialDocumentSignal> Analyze(IEnumerable<FinancialDocumentPage> pages)
    {
        var output = new List<FinancialDocumentSignal>();
        foreach (var page in pages)
            for (int i = 0; i < page.Lines.Count; i++)
            {
                string excerpt = string.Join(" ", page.Lines.Skip(Math.Max(0, i - 1)).Take(3));
                string normalized = SectorFinancialCatalog.NormalizeLabel(excerpt);
                foreach (var topic in Topics.Where(t => t.Phrases.Any(normalized.Contains)))
                {
                    if (output.Any(f => f.Code == topic.Code && f.Page == page.PageNumber && Math.Abs(f.Line - i - 1) < 4)) continue;
                    output.Add(new(topic.Code, topic.Topic,
                        "Nội dung công bố cần đọc và đối chiếu; sự xuất hiện của nội dung này không chứng minh sai phạm/gian lận.", page.PageNumber, i + 1, excerpt));
                }
            }
        return output;
    }
}
