using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

/// <summary>Explicit analyst assumptions. Amounts in billion VND, shares in million common shares; rates are fractions.</summary>
public sealed class ValuationAssumptions
{
    public string Ticker { get; set; } = "";
    public string ReportPeriod { get; set; } = "";
    public string Scope { get; set; } = "";
    public string BalanceSource { get; set; } = "";
    public string ReportFingerprint { get; set; } = "";
    public DateTime UpdatedAt { get; set; }
    public bool Confirmed { get; set; }
    public string InputSources { get; set; } = "";
    public decimal? CommonSharesMillions { get; set; }
    public decimal? BaseAnnualFcffBillions { get; set; }
    public decimal? ForecastGrowth { get; set; }
    public int ForecastYears { get; set; } = 5;
    public decimal? DiscountRate { get; set; }
    public decimal? TerminalGrowth { get; set; }
    public decimal? InterestBearingDebtBillions { get; set; }
    public decimal? CashBillions { get; set; }
    public decimal? NonOperatingInvestmentsBillions { get; set; }
    public decimal? MinorityInterestsBillions { get; set; }
    public decimal? PreferredEquityBillions { get; set; }
    public decimal? CommonEquityBillions { get; set; }
    public decimal? SustainableRoe { get; set; }
}
public sealed record EnterpriseValuationResult(string Model, decimal? EnterpriseValueBillions, decimal? CommonEquityValueBillions,
    decimal? PriceVnd, string Status, string Formula, IReadOnlyList<string> Missing);

public static class EnterpriseValuation
{
    public static string ContextFingerprint(MarketSummaryItem item)
    {
        var m = VerifiedFinancialData.Snapshot(item);
        string text = m.Ticker + "|" + m.PeriodLabel + "|" + m.BalanceSheetSource + "|" + m.IncomeStatementSource + "|" + m.CashFlowSource;
        foreach (string statement in new[] { "BS", "IS", "CF" })
        {
            var evidence = VerifiedFinancialData.Evidence(m, statement);
            text += "|" + evidence.Scope + "|" + evidence.UnitMultiplier?.ToString(System.Globalization.CultureInfo.InvariantCulture) + "|" + evidence.PeriodBasis + "|" + evidence.ReportingFamily;
            foreach (var field in FinancialFieldCatalog.Fields.Where(f => f.Statement == statement).OrderBy(f => f.Field))
                text += "|" + field.Field + "=" + Convert.ToString(typeof(MarketSummaryItem).GetProperty(field.Field)?.GetValue(m), System.Globalization.CultureInfo.InvariantCulture);
            foreach (var value in evidence.Values.OrderBy(x => x.Key)) text += "|" + value.Key + "=" + value.Value.ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));
    }

    public static EnterpriseValuationResult Calculate(MarketSummaryItem latest, ValuationAssumptions? a)
    {
        var family = SectorFinancialAnalyzer.Family(latest);
        bool financial = FinancialReportingClassifier.IsSpecialized(family);
        string model = family switch
        {
            FinancialReportingFamily.CreditInstitution => "P/B hợp lý — vốn/ROE tổ chức tín dụng",
            FinancialReportingFamily.Securities => "P/B hợp lý — NAV điều chỉnh và ROE chứng khoán",
            FinancialReportingFamily.Insurance => "P/B hợp lý — vốn điều chỉnh dự phòng bảo hiểm",
            _ => "DCF FCFF — dòng tiền hoạt động phi tài chính"
        };
        string formula = financial ? "P/B = (ROE bền vững − g) / (Ke − g); giá = P/B × VCSH cổ đông thường / CP lưu hành"
            : "EV = Σ FCFFt/(1+WACC)^t + FCFFn×(1+g)/(WACC−g)/(1+WACC)^n; vốn CP thường = EV + tiền + đầu tư ngoài hoạt động − nợ vay − NCI − vốn ưu đãi";
        var missing = new List<string>();
        EnterpriseValuationResult Stop(string status) => new(model, null, null, null, status, formula, missing.ToArray());
        if (family == FinancialReportingFamily.Unknown) return Stop("Chưa xác định được loại hình doanh nghiệp");
        if (a == null) return Stop("Chưa có giả định định giá — bấm để thiết lập");
        if (!a.Ticker.Equals(latest.Ticker, StringComparison.OrdinalIgnoreCase) || a.ReportPeriod != latest.PeriodLabel
            || a.Scope != latest.BalanceEvidence.Scope || a.BalanceSource != latest.BalanceSheetSource || a.ReportFingerprint != ContextFingerprint(latest))
            return Stop("BCTC/phạm vi đã thay đổi — cần cập nhật và xác nhận giả định");
        if (!VerifiedFinancialData.Has(latest.BalanceEvidence, "TotalAssets") || !VerifiedFinancialData.Has(latest.BalanceEvidence, "Equity")
            || latest.BalanceEvidence.UnitMultiplier is not > 0) missing.Add("Tổng tài sản, VCSH và đơn vị BCTC đã xác minh");
        if (FinancialAnomalyAnalyzer.Analyze(latest).Findings.Any(f => f.Severity == "Sai lệch cần đối chiếu")) missing.Add("Giải quyết chênh lệch số liệu BCTC trước khi định giá");
        if (!a.Confirmed || string.IsNullOrWhiteSpace(a.InputSources)) missing.Add("Xác nhận đầu vào và ghi nguồn/giải thích giả định");
        if (latest.BalanceEvidence.Scope is not ("Hợp nhất" or "Riêng lẻ")) missing.Add("Phạm vi BCTC đã xác minh");
        if (a.CommonSharesMillions is not > 0) missing.Add("Số cổ phiếu thường lưu hành > 0 (loại cổ phiếu quỹ, cùng ngày định giá)");
        if (a.DiscountRate is not > 0) missing.Add(financial ? "Chi phí vốn chủ Ke > 0" : "WACC > 0");
        if (!a.TerminalGrowth.HasValue || a.TerminalGrowth <= -1 || a.TerminalGrowth >= a.DiscountRate) missing.Add("g dài hạn > −100% và nhỏ hơn tỷ suất chiết khấu");
        if (financial)
        {
            if (a.CommonEquityBillions is not > 0) missing.Add("Vốn thuộc cổ đông thường đã điều chỉnh > 0; loại NCI/vốn ưu đãi");
            if (a.SustainableRoe is not > 0 || a.SustainableRoe <= a.TerminalGrowth )
                missing.Add("ROE bền vững > 0 và > g; không dùng ROE của một quý thay ROE năm");
        }
        else
        {
            if (a.BaseAnnualFcffBillions is not > 0) missing.Add("FCFF cả năm chuẩn hóa > 0 (không tự thay bằng CFO − Capex hoặc nhân quý × 4)");
            if (!a.ForecastGrowth.HasValue || a.ForecastGrowth <= -1) missing.Add("Tăng trưởng FCFF dự báo > −100%");
            if (a.ForecastYears is < 1 or > 20) missing.Add("Số năm dự báo từ 1–20 (giới hạn mô hình tính)");
            foreach (var (value, label) in new[] { (a.InterestBearingDebtBillions, "Nợ vay"), (a.CashBillions, "Tiền không hạn chế sử dụng"),
                (a.NonOperatingInvestmentsBillions, "Đầu tư ngoài hoạt động"), (a.MinorityInterestsBillions, "Giá trị lợi ích không kiểm soát"),
                (a.PreferredEquityBillions, "Giá trị quyền lợi vốn ưu đãi") })
                if (!value.HasValue || value < 0) missing.Add(label + ": nhập số >= 0; nhập 0 khi đã xác minh không phát sinh");
        }
        if (missing.Count > 0) return Stop("Chưa đủ đầu vào định giá");
        try
        {
            decimal equity, enterprise = 0;
            if (financial)
                equity = a.CommonEquityBillions!.Value * (a.SustainableRoe!.Value - a.TerminalGrowth!.Value) / (a.DiscountRate!.Value - a.TerminalGrowth.Value);
            else
            {
                decimal cashFlow = a.BaseAnnualFcffBillions!.Value, discount = 1;
                for (int t = 1; t <= a.ForecastYears; t++)
                {
                    cashFlow *= 1 + a.ForecastGrowth!.Value;
                    discount *= 1 + a.DiscountRate!.Value;
                    enterprise += cashFlow / discount;
                }
                enterprise += cashFlow * (1 + a.TerminalGrowth!.Value) / (a.DiscountRate!.Value - a.TerminalGrowth.Value) / discount;
                equity = enterprise + a.CashBillions!.Value + a.NonOperatingInvestmentsBillions!.Value - a.InterestBearingDebtBillions!.Value
                    - a.MinorityInterestsBillions!.Value - a.PreferredEquityBillions!.Value;
            }
            if (equity <= 0) return new(model, financial ? null : enterprise, equity, null,
                "Giá trị vốn cổ đông thường không dương theo giả định; xem nợ và quyền lợi ưu tiên", formula, []);
            return new(model, financial ? null : enterprise, equity, equity / a.CommonSharesMillions!.Value * 1000,
                "Ước tính theo giả định đã xác nhận; không phải giá thị trường", formula, []);
        }
        catch (Exception ex) when (ex is OverflowException or DivideByZeroException)
        { return Stop("Đầu vào vượt phạm vi tính hoặc mẫu số không hợp lệ; kiểm tra đơn vị và giả định"); }
    }
}
