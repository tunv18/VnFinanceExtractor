using System.Text.Json;
using System.Data;
using System.IO.Compression;
using System.Xml.Linq;
using MiniExcelLibs;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Infrastructure.Exporters;

/// <summary>Typed, filterable master workbook. One latest row per ticker on each overview; history retains ticker/year/quarter.</summary>
internal static class MarketSummaryWorkbook
{
    private sealed record Column(string Header, string Group, string Kind, Func<MarketSummaryItem, object?>? Value = null, string? RatioKey = null);
    private static readonly (string Property, string Label, string Group)[] Fields =
    [
        ("ShortTermAssets", "Tài sản ngắn hạn", "CÂN ĐỐI KẾ TOÁN"), ("CashAndEquivalents", "Tiền và tương đương tiền", "CÂN ĐỐI KẾ TOÁN"),
        ("ShortTermInvestments", "Đầu tư tài chính ngắn hạn", "CÂN ĐỐI KẾ TOÁN"), ("ShortTermReceivables", "Phải thu ngắn hạn", "CÂN ĐỐI KẾ TOÁN"),
        ("Inventories", "Hàng tồn kho", "CÂN ĐỐI KẾ TOÁN"), ("OtherShortTermAssets", "TS ngắn hạn khác", "CÂN ĐỐI KẾ TOÁN"),
        ("LongTermAssets", "Tài sản dài hạn", "CÂN ĐỐI KẾ TOÁN"), ("LongTermReceivables", "Phải thu dài hạn", "CÂN ĐỐI KẾ TOÁN"),
        ("FixedAssets", "Tài sản cố định", "CÂN ĐỐI KẾ TOÁN"), ("InvestmentProperty", "Bất động sản đầu tư", "CÂN ĐỐI KẾ TOÁN"),
        ("LongTermInProgressAssets", "Tài sản dở dang dài hạn", "CÂN ĐỐI KẾ TOÁN"), ("LongTermInvestments", "Đầu tư tài chính dài hạn", "CÂN ĐỐI KẾ TOÁN"),
        ("OtherLongTermAssets", "TS dài hạn khác", "CÂN ĐỐI KẾ TOÁN"), ("TotalAssets", "TỔNG TÀI SẢN", "CÂN ĐỐI KẾ TOÁN"),
        ("ShortTermLiabilities", "Nợ phải trả ngắn hạn", "CÂN ĐỐI KẾ TOÁN"), ("ShortTermDebt", "Vay và nợ thuê TC ngắn hạn", "CÂN ĐỐI KẾ TOÁN"),
        ("LongTermLiabilities", "Nợ phải trả dài hạn", "CÂN ĐỐI KẾ TOÁN"), ("LongTermDebt", "Vay và nợ thuê TC dài hạn", "CÂN ĐỐI KẾ TOÁN"),
        ("Liabilities", "TỔNG NỢ PHẢI TRẢ", "CÂN ĐỐI KẾ TOÁN"), ("ShareCapital", "Vốn góp CSH", "CÂN ĐỐI KẾ TOÁN"),
        ("SharePremium", "Thặng dư vốn", "CÂN ĐỐI KẾ TOÁN"), ("UndistributedEarnings", "LNST chưa phân phối", "CÂN ĐỐI KẾ TOÁN"),
        ("Equity", "VỐN CHỦ SỞ HỮU", "CÂN ĐỐI KẾ TOÁN"), ("TotalResources", "TỔNG NGUỒN VỐN", "CÂN ĐỐI KẾ TOÁN"),
        ("GrossRevenue", "Doanh thu bán hàng", "KẾT QUẢ KINH DOANH"), ("RevenueDeductions", "Giảm trừ doanh thu", "KẾT QUẢ KINH DOANH"),
        ("NetRevenue", "DOANH THU THUẦN", "KẾT QUẢ KINH DOANH"), ("CostOfGoodsSold", "Giá vốn", "KẾT QUẢ KINH DOANH"),
        ("GrossProfit", "Lợi nhuận gộp", "KẾT QUẢ KINH DOANH"), ("FinancialIncome", "Doanh thu tài chính", "KẾT QUẢ KINH DOANH"),
        ("FinancialExpenses", "Chi phí tài chính", "KẾT QUẢ KINH DOANH"), ("InterestExpense", "Chi phí lãi vay", "KẾT QUẢ KINH DOANH"),
        ("SellingExpenses", "Chi phí bán hàng", "KẾT QUẢ KINH DOANH"), ("GeneralAdminExpenses", "Chi phí quản lý", "KẾT QUẢ KINH DOANH"),
        ("OperatingProfit", "LN thuần HĐKD", "KẾT QUẢ KINH DOANH"), ("OtherIncome", "Thu nhập khác", "KẾT QUẢ KINH DOANH"),
        ("OtherExpenses", "Chi phí khác", "KẾT QUẢ KINH DOANH"), ("OtherProfit", "Lợi nhuận khác", "KẾT QUẢ KINH DOANH"),
        ("ProfitBeforeTax", "LỢI NHUẬN TRƯỚC THUẾ", "KẾT QUẢ KINH DOANH"), ("CurrentTaxExpense", "Thuế TNDN hiện hành", "KẾT QUẢ KINH DOANH"),
        ("DeferredTaxExpense", "Thuế TNDN hoãn lại", "KẾT QUẢ KINH DOANH"), ("ProfitAfterTax", "LỢI NHUẬN SAU THUẾ", "KẾT QUẢ KINH DOANH"),
        ("BasicEarningsPerShare", "EPS đã xác nhận (VNĐ/CP)", "KẾT QUẢ KINH DOANH"),
        ("CapitalExpenditure", "Chi mua/xây dựng TSCĐ, TSDH (dấu theo PDF)", "LƯU CHUYỂN TIỀN TỆ"),
        ("OperatingCashFlow", "CFO - LCTT kinh doanh", "LƯU CHUYỂN TIỀN TỆ"), ("InvestingCashFlow", "CFI - LCTT đầu tư", "LƯU CHUYỂN TIỀN TỆ"),
        ("FinancingCashFlow", "CFF - LCTT tài chính", "LƯU CHUYỂN TIỀN TỆ"), ("NetCashFlow", "LCTT thuần trong kỳ", "LƯU CHUYỂN TIỀN TỆ"),
        ("BeginningCash", "Tiền đầu kỳ", "LƯU CHUYỂN TIỀN TỆ"), ("EndingCash", "Tiền cuối kỳ", "LƯU CHUYỂN TIỀN TỆ")
    ];

    private static Column[] Columns(Func<MarketSummaryItem, FinancialReview> review, Func<MarketSummaryItem, FinancialHealthAssessment> health, Func<MarketSummaryItem, EnterpriseValuationResult> valuation)
    {
        var columns = new List<Column>
        {
            new("STT", "ĐỊNH DANH", "integer"), new("Mã CP", "ĐỊNH DANH", "text", m => m.Ticker),
            new("Tên doanh nghiệp", "ĐỊNH DANH", "text", m => m.CompanyName), new("Sàn", "ĐỊNH DANH", "text", m => m.Exchange),
            new("Ngành", "ĐỊNH DANH", "text", m => m.Industry), new("Năm", "KỲ VÀ ĐƠN VỊ", "integer", m => m.Year),
            new("Quý (0 = năm)", "KỲ VÀ ĐƠN VỊ", "integer", m => m.Quarter), new("Kỳ báo cáo", "KỲ VÀ ĐƠN VỊ", "text", m => m.PeriodLabel),
            new("Phạm vi BCTC", "KỲ VÀ ĐƠN VỊ", "text", m => m.ReportScope),
            new("ĐVT CĐKT", "KỲ VÀ ĐƠN VỊ", "text", m => m.BalanceEvidence.Unit),
            new("ĐVT KQKD", "KỲ VÀ ĐƠN VỊ", "text", m => m.IncomeEvidence.Unit),
            new("ĐVT LCTT", "KỲ VÀ ĐƠN VỊ", "text", m => m.CashFlowEvidence.Unit),
            new("Cơ sở số liệu dòng tiền/lợi nhuận", "KỲ VÀ ĐƠN VỊ", "text", m => $"KQKD: {m.IncomeEvidence.PeriodBasis}; LCTT: {m.CashFlowEvidence.PeriodBasis}"),
            new("Mẫu CĐKT", "KỲ VÀ ĐƠN VỊ", "text", m => FinancialReportingClassifier.Label(m.BalanceEvidence.ReportingFamily)),
            new("Mẫu KQKD", "KỲ VÀ ĐƠN VỊ", "text", m => FinancialReportingClassifier.Label(m.IncomeEvidence.ReportingFamily)),
            new("Mẫu LCTT", "KỲ VÀ ĐƠN VỊ", "text", m => FinancialReportingClassifier.Label(m.CashFlowEvidence.ReportingFamily)),
            new("Phạm vi CĐKT", "KỲ VÀ ĐƠN VỊ", "text", m => m.BalanceEvidence.Scope),
            new("Phạm vi KQKD", "KỲ VÀ ĐƠN VỊ", "text", m => m.IncomeEvidence.Scope),
            new("Phạm vi LCTT", "KỲ VÀ ĐƠN VỊ", "text", m => m.CashFlowEvidence.Scope)
        };
        foreach (var field in Fields)
        {
            var property = typeof(MarketSummaryItem).GetProperty(field.Property)!;
            columns.Add(new(field.Label, field.Group, "number", m => property.GetValue(m)));
        }
        columns.AddRange(FinancialRatioCalculator.SummaryDefinitions.Select(d => new Column(d.Label + " (" + d.Unit + ")", "CHỈ SỐ TÀI CHÍNH", d.Unit == "%" ? "percent" : "number", RatioKey: d.Key)));
        columns.AddRange(new Column[]
        {
            new("Sức khỏe theo phần đã kiểm tra", "PHÂN TÍCH VÀ ĐỊNH GIÁ", "text", m => health(m).Status),
            new("Định giá ước tính (VNĐ/CP)", "PHÂN TÍCH VÀ ĐỊNH GIÁ", "number", m => valuation(m).PriceVnd),
            new("Beta lịch sử", "PHÂN TÍCH VÀ ĐỊNH GIÁ", "number", m => valuation(m).CapitalCost?.Beta.Beta),
            new("R² beta", "PHÂN TÍCH VÀ ĐỊNH GIÁ", "percent", m => valuation(m).CapitalCost?.Beta.RSquared),
            new("Số quan sát beta", "PHÂN TÍCH VÀ ĐỊNH GIÁ", "integer", m => valuation(m).CapitalCost?.Beta.Observations),
            new("Ke theo CAPM", "PHÂN TÍCH VÀ ĐỊNH GIÁ", "percent", m => valuation(m).CapitalCost?.Ke),
            new("Chiết khấu dùng định giá", "PHÂN TÍCH VÀ ĐỊNH GIÁ", "percent", m => valuation(m).EffectiveDiscountRate),
            new("FCFF chuẩn hóa (tỷ VNĐ)", "PHÂN TÍCH VÀ ĐỊNH GIÁ", "number", m => valuation(m).NormalizedFcffBillions),
            new("Phương pháp định giá", "PHÂN TÍCH VÀ ĐỊNH GIÁ", "text", m => valuation(m).Model),
            new("Cơ sở định giá / dữ liệu thiếu", "PHÂN TÍCH VÀ ĐỊNH GIÁ", "text", m => valuation(m).Status + "; " + string.Join("; ", valuation(m).Missing)),
            new("Kết quả đối chiếu tự động", "KIỂM ĐỊNH VÀ NGUỒN", "text", m => review(m).Summary),
            new("Điểm cần rà soát", "KIỂM ĐỊNH VÀ NGUỒN", "integer", m => review(m).Alerts),
            new("Ô chưa xác minh", "KIỂM ĐỊNH VÀ NGUỒN", "integer", m => m.BalanceEvidence.UnverifiedFields.Count + m.IncomeEvidence.UnverifiedFields.Count + m.CashFlowEvidence.UnverifiedFields.Count),
            new("Kiểm định cân đối", "KIỂM ĐỊNH VÀ NGUỒN", "text", m => m.BalanceStatus),
            new("Chênh lệch TS - nguồn vốn (ĐVT CĐKT)", "KIỂM ĐỊNH VÀ NGUỒN", "number", m => m.BalanceDiscrepancy),
            new("Công ty kiểm toán", "KIỂM ĐỊNH VÀ NGUỒN", "text", m => m.AuditFirm),
            new("Ý kiến kiểm toán", "KIỂM ĐỊNH VÀ NGUỒN", "text", m => m.AuditorOpinion),
            new("PDF nguồn CĐKT", "KIỂM ĐỊNH VÀ NGUỒN", "text", m => m.BalanceSheetSource),
            new("PDF nguồn KQKD", "KIỂM ĐỊNH VÀ NGUỒN", "text", m => m.IncomeStatementSource),
            new("PDF nguồn LCTT", "KIỂM ĐỊNH VÀ NGUỒN", "text", m => m.CashFlowSource),
            new("Cập nhật lúc (UTC)", "KIỂM ĐỊNH VÀ NGUỒN", "text", m => m.UpdatedAt),
            new("Nguồn từng ô bổ sung", "KIỂM ĐỊNH VÀ NGUỒN", "text", m => $"{m.BalanceEvidence.SupplementarySources.Count + m.IncomeEvidence.SupplementarySources.Count + m.CashFlowEvidence.SupplementarySources.Count} ô bổ sung; xem sheet Nguon tung o"),
            new("Ghi chú chất lượng dữ liệu", "KIỂM ĐỊNH VÀ NGUỒN", "text", m => m.DataNotes)
        });
        return columns.ToArray();
    }

    public static async Task WriteAsync(IEnumerable<MarketSummaryItem> source, string path, IEnumerable<MarketSummaryItem>? comparisonContext = null)
    {
        var items = source.Select(VerifiedFinancialData.Snapshot).OrderBy(m => m.Ticker, StringComparer.OrdinalIgnoreCase).ThenBy(m => new ReportPeriod(m.Year, m.Quarter).SortKey).ToList();
        if (items.GroupBy(m => (m.Ticker.ToUpperInvariant(), m.Year, m.Quarter)).Any(g => g.Count() > 1))
            throw new InvalidDataException("Trùng mã/năm/quý trong dữ liệu tổng hợp; cần đối chiếu nguồn trước khi xuất.");
        var lookup = items.Concat(comparisonContext ?? []).GroupBy(m => (m.Ticker.ToUpperInvariant(), m.Year, m.Quarter)).ToDictionary(g => g.Key, g => g.First());
        (string, int, int) Key(MarketSummaryItem item) => (item.Ticker.ToUpperInvariant(), item.Year, item.Quarter);
        var reviews = items.ToDictionary(Key, item =>
        {
            lookup.TryGetValue((item.Ticker.ToUpperInvariant(), item.Year - 1, item.Quarter), out var prior);
            return FinancialAnomalyAnalyzer.Analyze(item, prior);
        });
        var health = items.ToDictionary(Key, item =>
        {
            lookup.TryGetValue((item.Ticker.ToUpperInvariant(), item.Year - 1, item.Quarter), out var prior);
            return FinancialHealthAnalyzer.Assess(item, prior, lookup.Values);
        });
        var assumptions = new Dictionary<string, ValuationAssumptions?>(StringComparer.OrdinalIgnoreCase);
        foreach (string ticker in items.Select(i => i.Ticker).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string assumptionPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!, "valuation", Path.GetFileName(ticker) + ".json");
            try { assumptions[ticker] = File.Exists(assumptionPath) ? JsonSerializer.Deserialize<ValuationAssumptions>(await File.ReadAllTextAsync(assumptionPath)) : null; }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { assumptions[ticker] = null; }
        }
        var valuations = items.ToDictionary(Key, item => EnterpriseValuation.Calculate(item, assumptions.GetValueOrDefault(item.Ticker)));
        var definitions = Columns(item => reviews[Key(item)], item => health[Key(item)], item => valuations[Key(item)]);
        DataTable Table(IEnumerable<MarketSummaryItem> rows)
        {
            var table = new DataTable();
            foreach (var column in definitions) table.Columns.Add(column.Header, column.Kind == "text" ? typeof(string) : typeof(decimal));
            int index = 0;
            foreach (var item in rows)
            {
                lookup.TryGetValue((item.Ticker.ToUpperInvariant(), item.Year - 1, item.Quarter), out var prior);
                var ratios = FinancialRatioCalculator.ComputeSummary(item, prior);
                table.Rows.Add(definitions.Select(c => c.Header == "STT" ? (object)++index
                    : (c.RatioKey != null ? ratios[c.RatioKey] : c.Value!(item)) ?? DBNull.Value).ToArray());
            }
            return table;
        }
        var sheets = new Dictionary<string, object>
        {
            ["Tong hop Quy"] = Table(items.Where(m => m.Quarter > 0).GroupBy(m => m.Ticker, StringComparer.OrdinalIgnoreCase).Select(g => g.Last())),
            ["Tong hop Nam"] = Table(items.Where(m => m.Quarter == 0).GroupBy(m => m.Ticker, StringComparer.OrdinalIgnoreCase).Select(g => g.Last())),
            ["Lich su BCTC"] = Table(items)
        };
        var guide = new DataTable();
        guide.Columns.Add("STT", typeof(int)); guide.Columns.Add("Chỉ số / Quy tắc"); guide.Columns.Add("Đơn vị"); guide.Columns.Add("Công thức / Diễn giải");
        int guideIndex = 0;
        guide.Rows.Add(++guideIndex, "Độ chính xác Excel", "", "Số dài trên 15 chữ số được giữ dạng văn bản để Excel không làm tròn; bản JSON lưu decimal chính xác.");
        foreach (var d in FinancialRatioCalculator.SummaryDefinitions) guide.Rows.Add(++guideIndex, d.Label, d.Unit, d.Formula);
        foreach (var note in new[]
        {
            "Số tiền giữ đơn vị gốc từng BCTC, xem các cột ĐVT; không gán tất cả là VNĐ khi chưa xác minh.",
            "Định giá là ước tính theo giả định đã xác nhận, khóa theo kỳ/phạm vi và dấu vân tay số liệu. Không thay giá thị trường. BCTC đổi phải xác nhận lại; thiếu đầu vào để trống.",
            "Sức khỏe chỉ mô tả phần đã kiểm tra, không tạo điểm/ngưỡng chung cho ngân hàng, chứng khoán, bảo hiểm và doanh nghiệp phi tài chính.",
            "Ô trống = thiếu đầu vào hoặc không áp dụng. Không thay dữ liệu thiếu bằng 0. Không tạo dữ liệu mẫu.",
            "Bảng Quý/Năm lấy kỳ mới nhất có dữ liệu riêng từng mã; không có nghĩa mọi mã đã công bố cùng kỳ.",
            "Lịch sử giữ riêng từng mã/năm/quý. Không cộng quý với cả năm, không nhân một quý thành cả năm.",
            "ROA/ROE cuối kỳ khác ROA/ROE trên số dư bình quân. DuPont năm dùng bình quân và giá trị chưa làm tròn.",
            "Số liệu khác PDF hoặc chưa rõ hợp nhất/riêng lẻ không được ghép để tính chỉ số cần so sánh.",
            "Ngân hàng, chứng khoán, bảo hiểm cần mẫu biểu chuyên ngành; các tỷ số phi tài chính không tự động áp dụng.",
            "Dữ liệu cũ chưa lưu bằng chứng từng trường sẽ để trống và cần số hóa lại từ PDF thật.",
            "Sheet Phan tich chuyen nganh: Giá trị có ĐVT % được lưu theo điểm phần trăm (20 nghĩa là 20%). Các cột tỷ số % ở bảng tổng hợp dùng định dạng phần trăm Excel.",
            "Cảnh báo tự động là tín hiệu cần đối chiếu, không phải kết luận gian lận hay ý kiến kiểm toán. Không có cảnh báo không đồng nghĩa đã kiểm tra đủ.",
            "Biên làm tròn của phép cộng/trừ là tổng nửa đơn vị nhỏ nhất được lưu của các số tham gia, không dùng ngưỡng tăng trưởng tùy ý.",
            "EPS, P/E, P/B, FCF thiếu dữ liệu chuyên biệt sẽ không được suy ra từ số liệu khác."
        }) guide.Rows.Add(++guideIndex, "Quy tắc dữ liệu", "", note);
        sheets["Cong thuc va huong dan"] = guide;
        var sources = new DataTable();
        sources.Columns.Add("STT", typeof(int)); sources.Columns.Add("Mã"); sources.Columns.Add("Năm", typeof(int));
        sources.Columns.Add("Quý", typeof(int)); sources.Columns.Add("Bảng"); sources.Columns.Add("Chỉ tiêu"); sources.Columns.Add("Nguồn / thời gian / cơ sở số liệu");
        int sourceIndex = 0;
        foreach (var item in items)
            foreach (var group in new[] { (Name: "BS", Proof: item.BalanceEvidence), (Name: "IS", Proof: item.IncomeEvidence), (Name: "CF", Proof: item.CashFlowEvidence) })
                foreach (var reference in group.Proof.SupplementarySources)
                    sources.Rows.Add(++sourceIndex, item.Ticker, item.Year, item.Quarter, group.Name, reference.Key, reference.Value);
        sheets["Nguon tung o"] = sources;
        var findings = new DataTable();
        foreach (string name in new[] { "STT", "Mã", "Kỳ", "Mẫu BCTC", "Mã phép kiểm tra", "Nhóm", "Trạng thái", "Nhận xét", "Chỉ tiêu", "Thực tế", "Đối chiếu", "Chênh lệch", "Nguồn" })
            findings.Columns.Add(name, name == "STT" ? typeof(int) : typeof(string));
        int findingIndex = 0;
        foreach (var item in items)
        {
            var review = reviews[Key(item)];
            findings.Rows.Add(++findingIndex, item.Ticker, item.PeriodLabel, FinancialReportingClassifier.Label(item.BalanceEvidence.ReportingFamily),
                "COVERAGE", "Phạm vi kiểm tra", "Thông tin", review.Summary, "", "", "", "", "");
            foreach (var finding in review.Findings)
                findings.Rows.Add(++findingIndex, item.Ticker, item.PeriodLabel, FinancialReportingClassifier.Label(item.BalanceEvidence.ReportingFamily),
                    finding.Code, finding.Group, finding.Severity, finding.Message, finding.Fields, finding.Observed, finding.Expected, finding.Difference, finding.Sources);
        }
        sheets["Doi chieu bat thuong"] = findings;
        var sectors = new DataTable();
        foreach (string name in new[] { "STT", "Mã", "Kỳ", "Loại hình", "Nhóm đánh giá", "Chỉ tiêu", "ĐVT", "Giá trị", "Trạng thái", "Đầu vào thiếu", "Công thức", "Cơ sở đánh giá", "Nguồn CĐKT", "Nguồn KQKD", "Nguồn LCTT" })
            sectors.Columns.Add(name, name == "STT" ? typeof(int) : name == "Giá trị" ? typeof(decimal) : typeof(string));
        int sectorIndex = 0;
        foreach (var item in items)
        {
            lookup.TryGetValue((item.Ticker.ToUpperInvariant(), item.Year - 1, item.Quarter), out var prior);
            foreach (var metric in SectorFinancialAnalyzer.Evaluate(item, prior, lookup.Values))
                sectors.Rows.Add(++sectorIndex, item.Ticker, item.PeriodLabel, SectorFinancialAnalyzer.ProfileLabel(item),
                    metric.Group, metric.Label, metric.Unit, (object?)(metric.Unit == "%" ? metric.Value * 100m : metric.Value) ?? DBNull.Value,
                    metric.Status, metric.Missing, metric.Formula, metric.RuleBasis, item.BalanceSheetSource, item.IncomeStatementSource, item.CashFlowSource);
        }
        sheets["Phan tich chuyen nganh"] = sectors;
        var link = VnStockWorkbookLink.Build(items);
        sheets[VnStockWorkbookLink.SheetName] = link;
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp.xlsx";
        try
        {
            await MiniExcel.SaveAsAsync(temp, sheets, overwriteFile: true);
            Style(temp, [definitions, definitions, definitions,
                [new("STT", "CÔNG THỨC VÀ HƯỚNG DẪN", "integer"), new("Chỉ số / Quy tắc", "CÔNG THỨC VÀ HƯỚNG DẪN", "text"), new("Đơn vị", "CÔNG THỨC VÀ HƯỚNG DẪN", "text"), new("Công thức / Diễn giải", "CÔNG THỨC VÀ HƯỚNG DẪN", "text")],
                [new("STT", "NGUỒN TỪNG Ô BỔ SUNG", "integer"), new("Mã", "NGUỒN TỪNG Ô BỔ SUNG", "text"), new("Năm", "NGUỒN TỪNG Ô BỔ SUNG", "integer"), new("Quý", "NGUỒN TỪNG Ô BỔ SUNG", "integer"), new("Bảng", "NGUỒN TỪNG Ô BỔ SUNG", "text"), new("Chỉ tiêu", "NGUỒN TỪNG Ô BỔ SUNG", "text"), new("Nguồn / thời gian / cơ sở số liệu", "NGUỒN TỪNG Ô BỔ SUNG", "text")],
                findings.Columns.Cast<DataColumn>().Select(c => new Column(c.ColumnName, "ĐỐI CHIẾU VÀ DỮ LIỆU CÒN THIẾU", c.ColumnName == "STT" ? "integer" : "text")).ToArray(),
                sectors.Columns.Cast<DataColumn>().Select(c => new Column(c.ColumnName, "ĐÁNH GIÁ THEO LOẠI HÌNH", c.ColumnName == "STT" ? "integer" : c.ColumnName == "Giá trị" ? "number" : "text")).ToArray(),
                link.Columns.Cast<DataColumn>().Select(c => new Column(c.ColumnName, "VN STOCK · DỮ LIỆU LIÊN KẾT V1", c.ColumnName is "Year" or "Quarter" ? "integer" : "text")).ToArray()]);
            DataExporter.PreserveExcelPrecision(temp);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    private static string Letter(int number)
    {
        string result = "";
        while (number > 0) { number--; result = (char)('A' + number % 26) + result; number /= 26; }
        return result;
    }

    private static void Style(string path, Column[][] columns)
    {
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        using var zip = ZipFile.Open(path, ZipArchiveMode.Update);
        XDocument Read(string name) { using var stream = zip.GetEntry(name)!.Open(); return XDocument.Load(stream); }
        void Write(string name, XDocument document)
        {
            zip.GetEntry(name)?.Delete();
            using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open(); document.Save(stream);
        }
        // All styles are defined here and every cell receives one of these explicit styles.
        var styles = XDocument.Parse("""
            <styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
            <numFmts count="3"><numFmt numFmtId="164" formatCode="#,##0.########;[Red](#,##0.########);0"/><numFmt numFmtId="165" formatCode="0.00%;[Red](0.00%);0.00%"/><numFmt numFmtId="166" formatCode="0"/></numFmts>
            <fonts count="2"><font><sz val="11"/><name val="Calibri"/><color rgb="FF1F2937"/></font><font><b/><sz val="11"/><name val="Calibri"/><color rgb="FFFFFFFF"/></font></fonts>
            <fills count="5"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF123047"/><bgColor indexed="64"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FF147D92"/><bgColor indexed="64"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFF0F5FA"/><bgColor indexed="64"/></patternFill></fill></fills>
            <borders count="1"><border><left/><right/><top/><bottom style="hair"><color rgb="FFD8E2EC"/></bottom><diagonal/></border></borders>
            <cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
            <cellXfs count="0"/><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
            </styleSheet>
            """);
        var xfs = styles.Root!.Element(ns + "cellXfs")!;
        void AddStyle(int font, int fill, int format, string align)
            => xfs.Add(new XElement(ns + "xf", new XAttribute("fontId", font), new XAttribute("fillId", fill), new XAttribute("borderId", 0), new XAttribute("numFmtId", format), new XAttribute("xfId", 0), new XAttribute("applyAlignment", 1), new XAttribute("applyNumberFormat", 1),
                new XElement(ns + "alignment", new XAttribute("horizontal", align), new XAttribute("vertical", "center"), new XAttribute("wrapText", 1))));
        AddStyle(0, 0, 0, "left"); AddStyle(1, 2, 0, "center"); AddStyle(1, 3, 0, "left");
        foreach (int format in new[] { 0, 164, 165, 166 })
        { AddStyle(0, 0, format, format == 0 ? "left" : "right"); AddStyle(0, 4, format, format == 0 ? "left" : "right"); }
        xfs.SetAttributeValue("count", xfs.Elements().Count()); Write("xl/styles.xml", styles);
        for (int index = 0; index < columns.Length; index++)
        {
            string file = $"xl/worksheets/sheet{index + 1}.xml";
            var document = Read(file); var root = document.Root!; var data = root.Element(ns + "sheetData")!;
            var defs = columns[index];
            foreach (var row in data.Elements(ns + "row"))
            {
                int number = int.Parse(row.Attribute("r")!.Value) + 1;
                row.SetAttributeValue("r", number); row.SetAttributeValue("ht", number == 2 ? 60 : index >= 5 ? 72 : 32); row.SetAttributeValue("customHeight", 1);
                foreach (var cell in row.Elements(ns + "c"))
                {
                    string address = cell.Attribute("r")!.Value;
                    string col = new string(address.TakeWhile(char.IsLetter).ToArray());
                    cell.SetAttributeValue("r", col + number);
                    int position = col.Aggregate(0, (n, ch) => n * 26 + ch - 'A' + 1) - 1;
                    int type = defs[position].Kind switch { "number" => 5, "percent" => 7, "integer" => 9, _ => 3 };
                    cell.SetAttributeValue("s", number == 2 ? 1 : type + (number % 2));
                }
            }
            var groupRow = new XElement(ns + "row", new XAttribute("r", 1), new XAttribute("ht", 28), new XAttribute("customHeight", 1));
            var merges = new XElement(ns + "mergeCells");
            int start = 0;
            while (start < defs.Length)
            {
                int end = start; while (end + 1 < defs.Length && defs[end + 1].Group == defs[start].Group) end++;
                groupRow.Add(new XElement(ns + "c", new XAttribute("r", Letter(start + 1) + "1"), new XAttribute("s", 2), new XAttribute("t", "inlineStr"), new XElement(ns + "is", new XElement(ns + "t", defs[start].Group))));
                if (end > start) merges.Add(new XElement(ns + "mergeCell", new XAttribute("ref", Letter(start + 1) + "1:" + Letter(end + 1) + "1")));
                start = end + 1;
            }
            data.AddFirst(groupRow);
            int lastRow = data.Elements(ns + "row").Select(r => (int)r.Attribute("r")!).DefaultIfEmpty(2).Max();
            string range = "A2:" + Letter(defs.Length) + Math.Max(2, lastRow);
            root.Element(ns + "dimension")?.SetAttributeValue("ref", "A1:" + Letter(defs.Length) + lastRow);
            root.Element(ns + "sheetViews")?.Remove();
            int frozen = index < 3 ? 5 : 1;
            var views = new XElement(ns + "sheetViews", new XElement(ns + "sheetView", new XAttribute("workbookViewId", 0), new XAttribute("zoomScale", 85),
                new XElement(ns + "pane", new XAttribute("xSplit", frozen), new XAttribute("ySplit", 2), new XAttribute("topLeftCell", Letter(frozen + 1) + "3"), new XAttribute("activePane", "bottomRight"), new XAttribute("state", "frozen"))));
            var dimension = root.Element(ns + "dimension"); if (dimension != null) dimension.AddAfterSelf(views); else root.AddFirst(views);
            root.Element(ns + "cols")?.Remove();
            data.AddBeforeSelf(new XElement(ns + "cols", defs.Select((d, i) => new XElement(ns + "col", new XAttribute("min", i + 1), new XAttribute("max", i + 1), new XAttribute("customWidth", 1), new XAttribute("width", d.Header == "STT" ? 7 : d.Header == "Mã CP" ? 12 : (index == 3 && i == 3 || index == 5 && i == 7) ? 100 : index == 5 && i == 12 ? 70 : d.Kind == "text" ? 28 : 20)))));
            root.Element(ns + "autoFilter")?.Remove(); root.Element(ns + "mergeCells")?.Remove();
            var filter = new XElement(ns + "autoFilter", new XAttribute("ref", range)); data.AddAfterSelf(filter);
            if (merges.HasElements) { merges.SetAttributeValue("count", merges.Elements().Count()); filter.AddAfterSelf(merges); }
            root.Element(ns + "pageMargins")?.Remove(); root.Element(ns + "pageSetup")?.Remove();
            root.Add(new XElement(ns + "pageMargins", new XAttribute("left", .25), new XAttribute("right", .25), new XAttribute("top", .5), new XAttribute("bottom", .5), new XAttribute("header", .2), new XAttribute("footer", .2)));
            root.Add(new XElement(ns + "pageSetup", new XAttribute("orientation", "landscape"), new XAttribute("paperSize", 8), new XAttribute("fitToWidth", 1), new XAttribute("fitToHeight", 0)));
            Write(file, document);
        }
    }
}
