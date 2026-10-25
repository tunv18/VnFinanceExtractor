using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

public sealed record SectorMetric(string Key, string Label, string Group, string Formula, string Unit,
    decimal? Value, string Status, string Missing, string RuleBasis);

/// <summary>Sector-specific assessment without invented universal cutoffs or substitute denominators.</summary>
public static class SectorFinancialAnalyzer
{
    public static FinancialReportingFamily Family(MarketSummaryItem item)
    {
        var known = new[] { item.BalanceEvidence.ReportingFamily, item.IncomeEvidence.ReportingFamily, item.CashFlowEvidence.ReportingFamily }
            .Where(x => x != FinancialReportingFamily.Unknown).Distinct().ToArray();
        return known.Length == 1 ? known[0] : known.Length > 1 ? FinancialReportingFamily.Unknown
            : FinancialReportingClassifier.Detect(item.CompanyName + "\n" + item.Industry);
    }

    private static bool IsNonBankCreditCompany(MarketSummaryItem item)
    {
        string name = SectorFinancialCatalog.NormalizeLabel(item.CompanyName);
        return System.Text.RegularExpressions.Regex.IsMatch(name, @"\bCONG TY (?:CO PHAN |CP |TNHH |TRACH NHIEM HUU HAN )?TAI CHINH\b");
    }
    public static string ProfileLabel(MarketSummaryItem item) => Family(item) == FinancialReportingFamily.CreditInstitution && IsNonBankCreditCompany(item)
        ? "Công ty tài chính / tổ chức tín dụng phi ngân hàng" : FinancialReportingClassifier.Label(Family(item));

    public static IReadOnlyList<SectorMetric> Evaluate(MarketSummaryItem input, MarketSummaryItem? previous = null)
    {
        var item = VerifiedFinancialData.Snapshot(input);
        var prior = previous == null ? null : VerifiedFinancialData.Snapshot(previous);
        var family = Family(item); var metrics = new List<SectorMetric>();
        var missing = new HashSet<string>();
        decimal? Fact(MarketSummaryItem report, string key, bool annual = false)
        {
            var definition = SectorFinancialCatalog.Fields.FirstOrDefault(x => x.Key == key);
            string statement = definition?.Statement ?? (key == "ProfitAfterTax" ? "IS" : "BS");
            var evidence = VerifiedFinancialData.Evidence(report, statement);
            if (evidence.ReportingFamily != family || evidence.Scope is not ("Hợp nhất" or "Riêng lẻ") || evidence.UnitMultiplier is not > 0
                || !VerifiedFinancialData.Has(evidence, key) || annual && (report.Quarter != 0 || evidence.PeriodBasis != "Năm"))
            { missing.Add(definition?.Label ?? key); return null; }
            decimal? amount = evidence.Values.TryGetValue(key, out decimal exact) ? exact
                : (decimal?)typeof(MarketSummaryItem).GetProperty(key)?.GetValue(report);
            if (!amount.HasValue) { missing.Add(definition?.Label ?? key); return null; }
            return amount * evidence.UnitMultiplier;
        }
        void Metric(string key, string label, string group, string formula, Func<decimal?> calculate, string basis, string unit = "%", Func<decimal, string>? interpretation = null)
        {
            missing.Clear(); decimal? value;
            try { value = calculate(); }
            catch (OverflowException) { value = null; missing.Add("Số/đơn vị vượt phạm vi tính; kiểm tra nguồn"); }
            metrics.Add(new(key, label, group, formula, unit, value, value.HasValue
                ? interpretation?.Invoke(value.Value) ?? "Đã tính; cần so sánh lịch sử và nhóm đồng ngành, chưa gán đạt/không đạt"
                : "Chưa đủ cơ sở tính", value.HasValue ? "" : string.Join("; ", missing.DefaultIfEmpty("Mẫu số không dương hoặc cơ sở/phạm vi không tương thích")), basis));
        }
        decimal? Divide(decimal? numerator, decimal? denominator) => numerator.HasValue && denominator > 0 ? numerator / denominator : null;
        bool SameScope(MarketSummaryItem report) => report.BalanceEvidence.Scope is "Hợp nhất" or "Riêng lẻ"
            && report.BalanceEvidence.Scope == report.IncomeEvidence.Scope;
        decimal? Average(string key)
        {
            if (prior == null || prior.Year != item.Year - 1 || prior.Quarter != 0 || item.Quarter != 0
                || !prior.Ticker.Equals(item.Ticker, StringComparison.OrdinalIgnoreCase) || Family(prior) != family
                || prior.BalanceEvidence.Scope != item.BalanceEvidence.Scope)
            { missing.Add("Số đầu/cuối năm liền kề cùng mã, phạm vi và biểu mẫu"); return null; }
            return (Fact(item, key) + Fact(prior, key)) / 2;
        }
        const string peer = "Chỉ tiêu phân tích theo hoạt động; không phải ngưỡng pháp lý/điểm xếp hạng chung.";
        const string regulatory = "Công thức tham chiếu từ đầu vào chuyên biệt. Đánh giá tuân thủ cần văn bản, đối tượng và kỳ áp dụng đã xác minh; chưa tự gán đạt.";
        if (family == FinancialReportingFamily.CreditInstitution)
        {
            Metric("BANK_NPL", "Tỷ lệ nợ xấu", "Chất lượng tín dụng", "Nợ nhóm 3–5 / dư nợ cho vay trước dự phòng", () => Divide(Fact(item, "Bank.NonPerformingLoans"), Fact(item, "Bank.LoansGross")), peer);
            Metric("BANK_COVERAGE", "Bao phủ nợ xấu", "Dự phòng", "Trị tuyệt đối dự phòng cho vay / nợ nhóm 3–5", () => Divide(Abs(Fact(item, "Bank.LoanLossReserves")), Fact(item, "Bank.NonPerformingLoans")), peer);
            Metric("BANK_NIM", "NIM năm — bình quân đầu/cuối", "Hiệu quả sinh lãi", "Thu nhập lãi thuần năm / tài sản sinh lãi bình quân đầu-cuối năm", () => SameScope(item) ? Divide(Fact(item, "Bank.NetInterestIncome", true), Average("Bank.EarningAssets")) : null, peer + " Dùng bình quân đầu/cuối năm; có thể khác NIM công bố dùng bình quân ngày/tháng, không thay thế số nguồn.");
            if (IsNonBankCreditCompany(item))
                metrics.Add(new("BANK_LDR", "Cho vay / tiền gửi khách hàng", "Cơ cấu nguồn vốn", "Không tự áp chỉ tiêu LDR ngân hàng cho công ty tài chính", "%", null,
                    "Không áp dụng tự động", "", "Cần xác minh phạm vi nghiệp vụ và quy định riêng cho tổ chức tín dụng phi ngân hàng."));
            else Metric("BANK_LDR", "Cho vay / tiền gửi khách hàng", "Cơ cấu nguồn vốn", "Dư nợ cho vay trước dự phòng / tiền gửi khách hàng; chưa đồng nhất với LDR pháp lý", () => Divide(Fact(item, "Bank.LoansGross"), Fact(item, "Bank.CustomerDeposits")), peer);
            Metric("BANK_CIR", "Chi phí / thu nhập hoạt động năm", "Hiệu quả hoạt động", "Trị tuyệt đối chi phí hoạt động / tổng thu nhập hoạt động cùng năm", () => Divide(Abs(Fact(item, "Bank.OperatingExpenses", true)), Fact(item, "Bank.OperatingIncome", true)), peer);
            Metric("BANK_CAR", "CAR tham chiếu", "An toàn vốn", "Vốn tự có đủ điều kiện / tổng tài sản có rủi ro; không thay bằng VCSH/tổng tài sản", () => Divide(Fact(item, "Bank.EligibleCapital"), Fact(item, "Bank.RiskWeightedAssets")), regulatory);
        }
        else if (family == FinancialReportingFamily.Securities)
        {
            Metric("SEC_MARGIN", "Dư nợ ký quỹ / VCSH", "Rủi ro cho vay ký quỹ", "Dư nợ ký quỹ / VCSH; không thay bằng toàn bộ khoản cho vay", () => Divide(Fact(item, "Securities.MarginLoans"), Fact(item, "Equity")), peer);
            Metric("SEC_FVTPL", "Tài sản FVTPL / tổng tài sản", "Rủi ro tự doanh", "Tài sản FVTPL / tổng tài sản", () => Divide(Fact(item, "Securities.FvtplAssets"), Fact(item, "TotalAssets")), peer);
            Metric("SEC_BROKERAGE", "Tỷ trọng doanh thu môi giới năm", "Cơ cấu thu nhập", "Doanh thu môi giới / tổng doanh thu hoạt động cùng năm", () => Divide(Fact(item, "Securities.BrokerageRevenue", true), Fact(item, "Securities.OperatingRevenue", true)), peer);
            Metric("SEC_MARGIN_INCOME", "Tỷ trọng thu nhập ký quỹ năm", "Cơ cấu thu nhập", "Thu nhập ký quỹ / tổng doanh thu hoạt động cùng năm", () => Divide(Fact(item, "Securities.MarginIncome", true), Fact(item, "Securities.OperatingRevenue", true)), peer);
            Metric("SEC_CAPITAL", "Tỷ lệ vốn khả dụng tham chiếu", "An toàn tài chính", "Vốn khả dụng / tổng giá trị rủi ro; không thay bằng VCSH/nợ", () => Divide(Fact(item, "Securities.AvailableCapital"), Fact(item, "Securities.TotalRisk")), regulatory);
        }
        else if (family == FinancialReportingFamily.Insurance)
        {
            Metric("INS_LOSS", "Tỷ lệ bồi thường phát sinh thuần năm", "Chất lượng khai thác", "Trị tuyệt đối bồi thường phát sinh thuần / phí thuần được hưởng; không dùng phí gốc thay thế", () => Divide(Abs(Fact(item, "Insurance.NetIncurredClaims", true)), Fact(item, "Insurance.NetEarnedPremiums", true)), peer);
            Metric("INS_EXPENSE", "Tỷ lệ chi phí khai thác/quản lý năm", "Hiệu quả khai thác", "Chi phí khai thác/quản lý / phí thuần được hưởng", () => Divide(Abs(Fact(item, "Insurance.UnderwritingExpenses", true)), Fact(item, "Insurance.NetEarnedPremiums", true)), peer);
            Metric("INS_COMBINED", "Tỷ lệ kết hợp năm", "Hiệu quả khai thác", "(Bồi thường phát sinh thuần + chi phí khai thác/quản lý) / phí thuần được hưởng", () => Divide(Abs(Fact(item, "Insurance.NetIncurredClaims", true)) + Abs(Fact(item, "Insurance.UnderwritingExpenses", true)), Fact(item, "Insurance.NetEarnedPremiums", true)), peer,
                interpretation: value => value > 1 ? "Chi phí bồi thường/khai thác vượt phí được hưởng theo đầu vào; chưa bao gồm kết quả đầu tư, chưa kết luận toàn doanh nghiệp lỗ" : "Chi phí theo đầu vào không vượt phí được hưởng; chưa kết luận chất lượng dự phòng");
            Metric("INS_SOLVENCY", "Biên thanh toán / mức tối thiểu nguồn công bố", "Khả năng thanh toán", "Biên thực có / biên tối thiểu cùng báo cáo, phạm vi và cơ sở quy định", () => Divide(Fact(item, "Insurance.AvailableMargin"), Fact(item, "Insurance.RequiredMargin")), regulatory, "lần");
        }
        else if (family == FinancialReportingFamily.Corporate)
        {
            var ratios = FinancialRatioCalculator.ComputeSummary(item, prior);
            foreach (var (key, group) in new[] { ("GrossMargin", "Biên lợi nhuận"), ("OperatingMargin", "Biên lợi nhuận"), ("NetMargin", "Biên lợi nhuận"),
                ("CurrentRatio", "Thanh khoản"), ("QuickRatio", "Thanh khoản"), ("BorrowingsToEquity", "Nợ vay"), ("InterestCoverage", "Khả năng trả lãi"),
                ("CfoToProfit", "Lợi nhuận và tiền"), ("FCF", "Đầu tư và dòng tiền"), ("RevenueYoY", "Tăng trưởng"), ("ProfitYoY", "Tăng trưởng") })
            {
                var definition = FinancialRatioCalculator.SummaryDefinitions.Single(d => d.Key == key);
                metrics.Add(new(key, definition.Label, group, definition.Formula, definition.Unit, ratios[key], ratios[key].HasValue ? "Đã tính; đối chiếu lịch sử/đồng ngành, không gán ngưỡng chung" : "Chưa đủ cơ sở tính", ratios[key].HasValue ? "" : "Cần đầu vào xác minh cùng kỳ, phạm vi, đơn vị và mẫu số phù hợp; xem công thức", peer));
            }
        }
        else metrics.Add(new("MODEL_REQUIRED", "Xác định loại hình", "Biểu mẫu", "Chọn biểu mẫu theo pháp nhân và báo cáo nguồn", "", null,
            "Chưa xác định hoặc các bảng khác loại hình", "Cần nguồn xác minh loại hình trước khi áp bộ đánh giá", peer));
        return metrics;
    }

    private static decimal? Abs(decimal? value) => value.HasValue ? Math.Abs(value.Value) : null;
}
