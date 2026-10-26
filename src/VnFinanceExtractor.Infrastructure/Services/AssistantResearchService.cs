using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Services;

public sealed record AssistantTool(string Name, string Description, object Parameters,
    Func<JsonElement, CancellationToken, Task<string>> Execute);

/// <summary>Institutional-grade read-only research & financial analysis tools inspired by Anthropic Financial Services.</summary>
public sealed class AssistantResearchService(SqliteDatabase db, IStructuredStatementSource tables, HttpClient web)
{
    public IReadOnlyList<AssistantTool> Tools =>
    [
        new("lookup_financial_data", "Đọc BCTC/chỉ số của bất kỳ mã Việt Nam được hỏi, không phụ thuộc mã đang mở. Đọc dữ liệu đã lưu trước; có thể lấy bảng CafeF/VNDIRECT khi thiếu. Không ghi đè dữ liệu ứng dụng.",
            new { type = "object", properties = new { ticker = new { type = "string", description = "Mã CK, ví dụ VIC" }, year = new { type = "integer", description = "Năm; bỏ trống để lấy kỳ mới nhất đã lưu" }, quarter = new { type = "integer", description = "0=năm, 1..4=quý; bỏ trống để lấy kỳ mới nhất" }, refresh_online = new { type = "boolean", description = "true khi người dùng hỏi dữ liệu mới nhất hoặc yêu cầu kiểm tra nguồn trực tuyến" } }, required = new[] { "ticker" }, additionalProperties = false }, LookupAsync),
        
        new("run_comparable_analysis", "So sánh chỉ số tài chính, quy mô, định giá P/E, P/B của mã cổ phiếu với các doanh nghiệp cùng ngành trong hệ thống. Trả về bảng phân vị (P25, Trung vị, Mean, P75) và giá mục tiêu ngụ ý.",
            new { type = "object", properties = new { ticker = new { type = "string", description = "Mã CK cần so sánh, ví dụ HPG, VHM, VCB" } }, required = new[] { "ticker" }, additionalProperties = false }, CompsAsync),

        new("run_dupont_analysis", "Bóc tách cấu trúc ROE theo mô hình DuPont 3 nhân tố (Biên lợi nhuận ròng x Vòng quay tài sản x Đòn bẩy tài chính), 5 nhân tố mở rộng và kiểm định chất lượng dòng tiền hoạt động CFO/LNST.",
            new { type = "object", properties = new { ticker = new { type = "string", description = "Mã CK, ví dụ VNM" } }, required = new[] { "ticker" }, additionalProperties = false }, DuPontAsync),

        new("run_dcf_valuation", "Định giá giá trị nội tại cổ phiếu theo mô hình DCF FCFF (doanh nghiệp sản xuất/thương mại) hoặc Justified P/B (tổ chức tín dụng/ngân hàng/chứng khoán), kèm ma trận độ nhạy WACC và tăng trưởng.",
            new { type = "object", properties = new { ticker = new { type = "string", description = "Mã CK cần định giá, ví dụ FPT" } }, required = new[] { "ticker" }, additionalProperties = false }, ValuationAsync),

        new("generate_executive_tearsheet", "Tạo báo cáo tổng hợp 1 trang (Executive Tearsheet) chuẩn tổ chức đầu tư: Sức khỏe phá sản Altman Z-Score, DuPont & chất lượng dòng tiền, ma trận định giá DCF/Comps và diễn biến tài chính các kỳ.",
            new { type = "object", properties = new { ticker = new { type = "string", description = "Mã CK, ví dụ HPG" } }, required = new[] { "ticker" }, additionalProperties = false }, TearsheetAsync),

        new("search_web", "Tìm thông tin công khai trên web. Kết quả là tiêu đề, URL và đoạn trích, có thời điểm truy vấn; chưa phải toàn văn hay số BCTC đã xác minh. Dùng để tìm nguồn khi dữ liệu ứng dụng chưa đủ hoặc người dùng hỏi tin mới.",
            new { type = "object", properties = new { query = new { type = "string" } }, required = new[] { "query" }, additionalProperties = false }, SearchAsync)
    ];

    private static string Text(JsonElement args, string key) => args.TryGetProperty(key, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";
    private static int? Number(JsonElement args, string key) => args.TryGetProperty(key, out var value) && value.TryGetInt32(out int result) ? result : null;

    private async Task<string> CompsAsync(JsonElement args, CancellationToken ct)
    {
        string ticker = Text(args, "ticker").Trim().ToUpperInvariant();
        if (!Regex.IsMatch(ticker, "^[A-Z0-9]{2,10}$")) throw new ArgumentException("Mã cổ phiếu không hợp lệ.");
        var all = await db.GetMarketSummaryItemsAsync(pdfOnly: false);
        var result = ComparableCompanyAnalyzer.Analyze(ticker, all);
        return result.MarkdownReport;
    }

    private async Task<string> DuPontAsync(JsonElement args, CancellationToken ct)
    {
        string ticker = Text(args, "ticker").Trim().ToUpperInvariant();
        if (!Regex.IsMatch(ticker, "^[A-Z0-9]{2,10}$")) throw new ArgumentException("Mã cổ phiếu không hợp lệ.");
        var rows = await db.GetMarketSummaryItemsAsync(ticker: ticker, pdfOnly: false);
        var latest = rows.OrderByDescending(r => new ReportPeriod(r.Year, r.Quarter).SortKey).FirstOrDefault()
            ?? throw new ArgumentException($"Không tìm thấy dữ liệu cho mã {ticker}");
        var prior = rows.OrderByDescending(r => new ReportPeriod(r.Year, r.Quarter).SortKey).Skip(1).FirstOrDefault();
        var result = DuPontAnalyzer.Analyze(latest, prior, rows);
        return result.MarkdownReport;
    }

    private async Task<string> ValuationAsync(JsonElement args, CancellationToken ct)
    {
        string ticker = Text(args, "ticker").Trim().ToUpperInvariant();
        if (!Regex.IsMatch(ticker, "^[A-Z0-9]{2,10}$")) throw new ArgumentException("Mã cổ phiếu không hợp lệ.");
        var rows = await db.GetMarketSummaryItemsAsync(ticker: ticker, pdfOnly: false);
        var latest = rows.OrderByDescending(r => new ReportPeriod(r.Year, r.Quarter).SortKey).FirstOrDefault()
            ?? throw new ArgumentException($"Không tìm thấy dữ liệu cho mã {ticker}");
        var assumptions = EnterpriseValuation.CreateDefaultAssumptions(latest);
        var val = EnterpriseValuation.Calculate(latest, assumptions);
        var sb = new StringBuilder();
        sb.AppendLine($"# ĐỊNH GIÁ GIÁ TRỊ NỘI TẠI CỔ PHIẾU ({ticker}) (/dcf)");
        sb.AppendLine($"**Mô hình áp dụng:** `{val.Model}` | **Kỳ BCTC:** {latest.PeriodLabel}");
        sb.AppendLine($"**Giá trị nội tại:** **`{(val.PriceVnd.HasValue ? val.PriceVnd.Value.ToString("N0") + " VNĐ/CP" : "Chưa đủ dữ liệu")}`**");
        sb.AppendLine($"**Trạng thái:** {val.Status}");
        sb.AppendLine($"**Công thức:** {val.Formula}");
        if (val.EffectiveDiscountRate.HasValue) sb.AppendLine($"- Chi phí chiết khấu WACC / Ke: {val.EffectiveDiscountRate.Value * 100:N2}%");
        if (val.NormalizedFcffBillions.HasValue) sb.AppendLine($"- Dòng tiền FCFF cơ sở: {val.NormalizedFcffBillions.Value:N2} Tỷ đồng");
        if (val.Sensitivity.Count > 0)
        {
            sb.AppendLine("\n### Ma trận độ nhạy định giá theo Chi phí vốn & Tăng trưởng dài hạn (g)");
            sb.AppendLine("| Chi phí vốn (%) | Tăng trưởng dài hạn (%) | Giá mục tiêu (VNĐ/CP) |");
            sb.AppendLine("|---:|---:|---:|");
            foreach (var s in val.Sensitivity)
                sb.AppendLine($"| {s.DiscountRate * 100:N2}% | {s.TerminalGrowth * 100:N2}% | {(s.PriceVnd.HasValue ? s.PriceVnd.Value.ToString("N0") : "-")} |");
        }
        return sb.ToString();
    }

    private async Task<string> TearsheetAsync(JsonElement args, CancellationToken ct)
    {
        string ticker = Text(args, "ticker").Trim().ToUpperInvariant();
        if (!Regex.IsMatch(ticker, "^[A-Z0-9]{2,10}$")) throw new ArgumentException("Mã cổ phiếu không hợp lệ.");
        var all = await db.GetMarketSummaryItemsAsync(pdfOnly: false);
        var result = ExecutiveTearsheetGenerator.Generate(ticker, all);
        return result.MarkdownTearsheet;
    }

    private async Task<string> LookupAsync(JsonElement args, CancellationToken ct)
    {
        string ticker = Text(args, "ticker").Trim().ToUpperInvariant();
        if (!Regex.IsMatch(ticker, "^[A-Z0-9]{2,10}$")) throw new ArgumentException("Mã cổ phiếu không hợp lệ.");
        int? year = Number(args, "year"), quarter = Number(args, "quarter");
        if (year is < 1990 or > 2100 || quarter is < 0 or > 4) throw new ArgumentException("Năm/quý không hợp lệ.");
        var rows = await db.GetMarketSummaryItemsAsync(year: year, ticker: ticker, pdfOnly: false);
        var selected = rows.Where(r => !quarter.HasValue || r.Quarter == quarter).OrderByDescending(r => new ReportPeriod(r.Year, r.Quarter).SortKey).FirstOrDefault();
        var output = new StringBuilder($"[LOOKUP:{ticker}] Truy vấn UTC: {DateTimeOffset.UtcNow:O}. Chỉ dùng dữ liệu của mã {ticker} cho câu hỏi về mã này.\n");
        if (selected != null)
        {
            output.AppendLine($"Dữ liệu trong máy: {ticker} {selected.PeriodLabel}; không khẳng định đây là kỳ mới nhất đã công bố trên thị trường.");
            output.AppendLine(new FinancialChatContext(selected, null, rows).Build("Phân tích báo cáo tài chính"));
            AppendRaw(output, selected.BalanceEvidence, "BS"); AppendRaw(output, selected.IncomeEvidence, "IS"); AppendRaw(output, selected.CashFlowEvidence, "CF");
        }
        // A requested period absent from storage is researched as tables, never as documents.
        if (selected == null || !AdaptiveReportPlanner.HasSourceData(selected) || args.TryGetProperty("refresh_online", out var refresh) && refresh.ValueKind == JsonValueKind.True)
        {
            var periods = year.HasValue ? (quarter.HasValue ? new[] { new ReportPeriod(year.Value, quarter.Value) }
                : Enumerable.Range(0, 5).Select(q => new ReportPeriod(year.Value, q)).ToArray())
                : ReportBatchDownloader.BuildPlan(DownloadPreset.Recent8QAnd5Y, FilingCalendar.VietnamNow).Periods.ToArray();
            var result = await tables.ReadAsync(ticker, periods, ct);
            output.AppendLine("Nguồn bảng trực tuyến, chưa nhập vào dữ liệu chính; đơn vị/phạm vi/cơ sở kỳ phải theo metadata. Không tự tính chỉ số từ các số chưa xác minh.");
            foreach (var report in result.Reports.OrderByDescending(r => r.Period.SortKey).Take(3))
            {
                output.AppendLine($"Mã={ticker}; kỳ={report.Period.Label}; nguồn={report.SourceFile}");
                AppendRaw(output, report.Data.BalanceSheet?.Evidence, "BS"); AppendRaw(output, report.Data.IncomeStatement?.Evidence, "IS"); AppendRaw(output, report.Data.CashFlowStatement?.Evidence, "CF");
            }
            foreach (string message in result.Messages.Take(3)) output.AppendLine(message);
            if (result.Reports.Count == 0) output.AppendLine("Không nhận được bảng. Có thể dùng search_web để tìm nguồn công bố; không suy số liệu từ kiến thức nhớ của model.");
        }
        string body = output.ToString(); return body.Length > 24000 ? body[..24000] + "\n[Đã giới hạn nội dung tra cứu]" : body;
    }
    private static void AppendRaw(StringBuilder output, StatementEvidence? proof, string kind)
    {
        if (proof == null) return;
        output.AppendLine($"[{kind}] Nguồn={proof.SourcePath}; đơn vị={proof.Unit}; hệ số={proof.UnitMultiplier}; phạm vi={proof.Scope}; cơ sở={proof.PeriodBasis}. Các dòng nguồn dưới đây cần đối chiếu, không mặc định đã xác minh.");
        foreach (var fact in proof.Values.Take(30))
            output.AppendLine($"[SOURCE:{kind}:{fact.Key}] {fact.Value.ToString(CultureInfo.InvariantCulture)} {proof.Unit}; {(proof.UnverifiedFields.Contains(fact.Key) ? "chờ xác minh" : "có bằng chứng trường")}");
        foreach (var row in proof.Rows.Where(r => r.CurrentPeriod.HasValue).Take(40))
            output.AppendLine($"{row.ItemCode} | {row.ItemName} | {row.CurrentPeriod?.ToString(CultureInfo.InvariantCulture)}");
    }
    private async Task<string> SearchAsync(JsonElement args, CancellationToken ct)
    {
        string query = Text(args, "query").Trim();
        if (query.Length is < 2 or > 500) throw new ArgumentException("Truy vấn web cần 2–500 ký tự.");
        // Only a fixed public search endpoint is fetched. The model cannot choose internal hosts or send API credentials to results.
        using var request = new HttpRequestMessage(HttpMethod.Get, "https://www.bing.com/search?format=rss&q=" + Uri.EscapeDataString(query));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct); timeout.CancelAfter(TimeSpan.FromSeconds(20));
        using var response = await web.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token); response.EnsureSuccessStatusCode();
        using var stream = await response.Content.ReadAsStreamAsync(timeout.Token);
        using var reader = XmlReader.Create(stream, new XmlReaderSettings { Async = true, DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 1_000_000 });
        var xml = await XDocument.LoadAsync(reader, LoadOptions.None, timeout.Token);
        var results = xml.Descendants("item").Take(5).Select(item => new { title = (string?)item.Element("title"), url = (string?)item.Element("link"), snippet = WebUtility.HtmlDecode((string?)item.Element("description") ?? ""), published = (string?)item.Element("pubDate") }).ToArray();
        return JsonSerializer.Serialize(new { source = "Bing RSS public search", retrievedAtUtc = DateTimeOffset.UtcNow, query, results,
            limitation = "Đoạn trích tìm kiếm, chưa đọc toàn văn. Dẫn URL; không dùng đoạn trích làm số liệu BCTC đã xác minh. Có thể thiếu hoặc không có kết quả." });
    }
}
