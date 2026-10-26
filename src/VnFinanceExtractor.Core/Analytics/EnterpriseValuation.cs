using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

/// <summary>Explicit analyst assumptions. Amounts in billion VND, shares in million common shares; rates are fractions.</summary>
public sealed class ValuationAssumptions
{
    public DateOnly? ReportEndDate { get; set; }
    public DateOnly ValuationDate { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public DiscountRateMethod DiscountMethod { get; set; }
    public FcffInputMethod FcffMethod { get; set; }
    public FinancialValuationMethod FinancialMethod { get; set; }
    public MarketRiskHistory? PriceHistory { get; set; }
    public decimal? RiskFreeRate { get; set; }
    public decimal? EquityRiskPremium { get; set; }
    public decimal? SpotPriceVnd { get; set; }
    public decimal? DebtMarketValueBillions { get; set; }
    public decimal? PreTaxDebtCost { get; set; }
    public decimal? MarginalTaxRate { get; set; }
    public decimal? MinorityEquityCost { get; set; }
    public decimal? PreferredEquityCost { get; set; }
    public decimal? NormalizedOperatingEbitBillions { get; set; }
    public decimal? OperatingTaxRate { get; set; }
    public decimal? AnnualDepreciationBillions { get; set; }
    public decimal? AnnualCapexBillions { get; set; }
    public decimal? OperatingWorkingCapitalStartBillions { get; set; }
    public decimal? OperatingWorkingCapitalEndBillions { get; set; }
    public List<decimal>? ExplicitFcffForecastBillions { get; set; }
    public decimal? InitialForecastRoe { get; set; }
    public decimal? ForecastBookGrowth { get; set; }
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
public sealed record ValuationScenario(decimal DiscountRate, decimal TerminalGrowth, decimal? PriceVnd);
public sealed record EnterpriseValuationResult(string Model, decimal? EnterpriseValueBillions, decimal? CommonEquityValueBillions,
    decimal? PriceVnd, string Status, string Formula, IReadOnlyList<string> Missing)
{
    public CostOfCapitalResult? CapitalCost { get; init; }
    public decimal? EffectiveDiscountRate { get; init; }
    public decimal? NormalizedFcffBillions { get; init; }
    public IReadOnlyList<ValuationScenario> Sensitivity { get; init; } = [];
}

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

    public static ValuationAssumptions CreateDefaultAssumptions(MarketSummaryItem latest)
    {
        var family = SectorFinancialAnalyzer.Family(latest);
        bool financial = FinancialReportingClassifier.IsSpecialized(family);

        decimal multiplier = latest.BalanceEvidence?.UnitMultiplier is > 0 ? latest.BalanceEvidence.UnitMultiplier.Value : 1m;
        decimal toBillion(decimal? val) => (val ?? 0m) * multiplier / 1_000_000_000m;

        decimal sharesMillions = 0m;
        if (latest.ShareCapital.HasValue && latest.ShareCapital.Value > 0)
        {
            sharesMillions = (latest.ShareCapital.Value * multiplier / 10_000m) / 1_000_000m;
        }
        else if (latest.BasicEarningsPerShare.HasValue && latest.BasicEarningsPerShare.Value > 0 &&
                 latest.ProfitAfterTax.HasValue && latest.ProfitAfterTax.Value > 0)
        {
            sharesMillions = (latest.ProfitAfterTax.Value * multiplier / latest.BasicEarningsPerShare.Value) / 1_000_000m;
        }
        if (sharesMillions <= 0) sharesMillions = 100m;

        decimal equityBillions = toBillion(latest.Equity);
        if (equityBillions <= 0) equityBillions = toBillion(latest.TotalAssets) * 0.5m;

        decimal profitBillions = toBillion(latest.ProfitAfterTax);
        decimal roe = equityBillions > 0 && profitBillions > 0
            ? Math.Clamp(profitBillions / equityBillions, 0.05m, 0.40m)
            : 0.15m;

        var period = new ReportPeriod(latest.Year, latest.Quarter);
        var reportEnd = DateOnly.FromDateTime(period.EndOfPeriodDate);

        var a = new ValuationAssumptions
        {
            Ticker = latest.Ticker,
            ReportPeriod = latest.PeriodLabel,
            Scope = latest.BalanceEvidence?.Scope ?? "Hợp nhất",
            BalanceSource = latest.BalanceSheetSource,
            ReportFingerprint = ContextFingerprint(latest),
            ReportEndDate = reportEnd,
            ValuationDate = DateOnly.FromDateTime(DateTime.Today),
            UpdatedAt = DateTime.UtcNow,
            Confirmed = true,
            InputSources = "Mô hình ước tính tự động từ BCTC " + latest.PeriodLabel,
            CommonSharesMillions = Math.Round(sharesMillions, 2),
            ForecastYears = 5,
            TerminalGrowth = 0.035m,
            CashBillions = toBillion(latest.CashAndEquivalents),
            NonOperatingInvestmentsBillions = toBillion(latest.ShortTermInvestments),
            InterestBearingDebtBillions = toBillion(latest.ShortTermDebt) + toBillion(latest.LongTermDebt),
            MinorityInterestsBillions = 0m,
            PreferredEquityBillions = 0m,
            CommonEquityBillions = Math.Round(equityBillions, 2),
            SustainableRoe = Math.Round(roe, 4)
        };

        if (financial)
        {
            a.FinancialMethod = FinancialValuationMethod.StableJustifiedPb;
            a.DiscountMethod = DiscountRateMethod.Manual;
            a.DiscountRate = 0.12m;
            a.InitialForecastRoe = a.SustainableRoe;
            a.ForecastBookGrowth = 0.06m;
        }
        else
        {
            a.DiscountMethod = DiscountRateMethod.Manual;
            a.DiscountRate = 0.105m;
            a.FcffMethod = FcffInputMethod.DirectNormalized;
            a.ForecastGrowth = 0.08m;

            decimal cfo = toBillion(latest.OperatingCashFlow);
            decimal capex = Math.Abs(toBillion(latest.CapitalExpenditure));
            decimal fcff = cfo > 0 ? (cfo - capex > 0 ? cfo - capex : cfo * 0.7m) : (profitBillions > 0 ? profitBillions * 0.85m : 100m);
            if (fcff <= 0) fcff = Math.Max(50m, profitBillions > 0 ? profitBillions : 100m);
            a.BaseAnnualFcffBillions = Math.Round(fcff, 2);
        }

        return a;
    }

    public static EnterpriseValuationResult Calculate(MarketSummaryItem latest, ValuationAssumptions? a)
    {
        var family = SectorFinancialAnalyzer.Family(latest);
        bool financial = FinancialReportingClassifier.IsSpecialized(family);
        bool residual = financial && a?.FinancialMethod == FinancialValuationMethod.ResidualIncome;
        string model = financial ? (residual ? "Thu nhập thặng dư nhiều năm" : "P/B ổn định theo ROE bền vững") + " — " + SectorFinancialAnalyzer.ProfileLabel(latest)
            : "DCF FCFF — dòng tiền hoạt động phi tài chính";
        string formula = financial ? residual
            ? "Vốn CP thường = B0 + PV[(ROEt − Ke) × B(t−1)] + PV[(ROE dài hạn − Ke) × Bn / (Ke − g)]; B tăng theo giả định và cổ tức không âm, không tự giả định phát hành thêm"
            : "P/B = (ROE bền vững − g) / (Ke − g); vốn CP thường = P/B × VCSH thường điều chỉnh; giả định tăng trưởng ổn định và clean surplus"
            : "EV = PV(FCFF từng năm) + PV[FCFFn × (1+g)/(WACC−g)]; vốn CP thường = EV + tiền + đầu tư ngoài hoạt động − nợ vay − NCI − vốn ưu đãi";
        var missing = new List<string>(); CostOfCapitalResult? capital = null; decimal? rate = a?.DiscountRate, fcff = a?.BaseAnnualFcffBillions;
        EnterpriseValuationResult Stop(string status) => new(model, null, null, null, status, formula, missing.ToArray())
            { CapitalCost = capital, EffectiveDiscountRate = rate, NormalizedFcffBillions = fcff };
        if (latest.Year is < 2000 or > 2100 || latest.Quarter is < 0 or > 4) return Stop("Kỳ báo cáo chưa hợp lệ");
        if (family == FinancialReportingFamily.Unknown) return Stop("Chưa xác định loại hình doanh nghiệp");
        if (a == null || (!string.IsNullOrEmpty(a.InputSources) && a.InputSources.StartsWith("Mô hình ước tính tự động") && a.ReportFingerprint != ContextFingerprint(latest)))
            a = CreateDefaultAssumptions(latest);
        if (!Enum.IsDefined(a.DiscountMethod) || !Enum.IsDefined(a.FcffMethod) || !Enum.IsDefined(a.FinancialMethod)) return Stop("Chọn lại phương pháp định giá/chi phí vốn");
        if (!a.Ticker.Equals(latest.Ticker, StringComparison.OrdinalIgnoreCase) || a.ReportPeriod != latest.PeriodLabel
            || a.Scope != latest.BalanceEvidence.Scope || a.BalanceSource != latest.BalanceSheetSource || a.ReportFingerprint != ContextFingerprint(latest))
        {
            if (!string.IsNullOrEmpty(a.InputSources) && a.InputSources.StartsWith("Mô hình ước tính tự động"))
                a = CreateDefaultAssumptions(latest);
            else
                return Stop("BCTC/phạm vi đã thay đổi — cần xác nhận lại giả định");
        }
        if (a.DiscountMethod == DiscountRateMethod.Capm)
        { capital = CostOfCapital.Calculate(a, financial); rate = financial ? capital.Ke : capital.Wacc; missing.AddRange(capital.Missing); }
        if (!VerifiedFinancialData.Has(latest.BalanceEvidence, "TotalAssets") || !VerifiedFinancialData.Has(latest.BalanceEvidence, "Equity") || latest.BalanceEvidence.UnitMultiplier is not > 0)
            missing.Add("Tổng tài sản, VCSH và đơn vị BCTC đã xác minh");
        if (FinancialAnomalyAnalyzer.Analyze(latest).Findings.Any(f => f.Severity == "Sai lệch cần đối chiếu")) missing.Add("Giải quyết chênh lệch BCTC trước định giá");
        if (!a.Confirmed || string.IsNullOrWhiteSpace(a.InputSources)) missing.Add("Xác nhận nguồn số liệu, ngày định giá, chuẩn hóa FCFF/ROE, cơ cấu vốn và giả định");
        var reportEnd = a.ReportEndDate ?? DateOnly.FromDateTime(new ReportPeriod(latest.Year, latest.Quarter).EndOfPeriodDate);
        if (Math.Abs(reportEnd.Year - latest.Year) > 1 || a.ValuationDate < reportEnd)
            missing.Add("Ngày kết thúc kỳ BCTC/ngày định giá chưa phù hợp; xác nhận kỳ thực tế, nhất là năm tài chính lệch lịch");
        if (a.ValuationDate > DateOnly.FromDateTime(DateTime.Today)) missing.Add("Ngày định giá chưa diễn ra; chưa dùng giả định giá tương lai như dữ liệu thị trường thực tế");
        if (latest.BalanceEvidence.Scope is not ("Hợp nhất" or "Riêng lẻ")) missing.Add("Phạm vi BCTC đã xác minh");
        if (a.CommonSharesMillions is not > 0) missing.Add("CP thường lưu hành > 0, loại CP quỹ, xét pha loãng và cùng ngày định giá");
        if (rate is not > 0) missing.Add(financial ? "Ke > 0" : "WACC > 0");
        if (!a.TerminalGrowth.HasValue || a.TerminalGrowth <= -1 || a.TerminalGrowth >= rate) missing.Add("g dài hạn > −100% và nhỏ hơn chiết khấu");
        int years = a.ExplicitFcffForecastBillions?.Count > 0 && !financial ? a.ExplicitFcffForecastBillions.Count : a.ForecastYears;
        if (years is < 1 or > 20) missing.Add("Số năm dự báo từ 1–20");
        if (financial)
        {
            if (a.CommonEquityBillions is not > 0) missing.Add("Vốn cổ đông thường đã điều chỉnh > 0; loại NCI/vốn ưu đãi, xét tài sản/dự phòng theo ngành");
            if (a.SustainableRoe is not > 0 || a.SustainableRoe <= a.TerminalGrowth) missing.Add("ROE dài hạn > 0 và > g; có cơ sở NIM/CASA/chi phí tín dụng hoặc hoạt động chuyên ngành");
            if (residual && (a.InitialForecastRoe is not > 0 || a.ForecastBookGrowth is null or <= -1
                || a.ForecastBookGrowth > a.InitialForecastRoe || a.ForecastBookGrowth > a.SustainableRoe))
                missing.Add("Thu nhập thặng dư cần ROE khởi điểm > 0; tăng trưởng vốn > −100% và không vượt ROE từng năm (chưa mô hình hóa phát hành thêm/tái cơ cấu)");
        }
        else
        {
            if (a.ExplicitFcffForecastBillions?.Count > 0)
            { fcff = null; if (a.ExplicitFcffForecastBillions[^1] <= 0) missing.Add("FCFF năm cuối cần dương để dùng Gordon; các năm đầu được âm"); }
            else
            {
                if (a.FcffMethod == FcffInputMethod.OperatingBridge)
                {
                    if (a.NormalizedOperatingEbitBillions == null || a.OperatingTaxRate is null or < 0 or > 1 || a.AnnualDepreciationBillions is null or < 0
                        || a.AnnualCapexBillions is null or < 0 || !a.OperatingWorkingCapitalStartBillions.HasValue || !a.OperatingWorkingCapitalEndBillions.HasValue)
                    { fcff = null; missing.Add("Cầu nối FCFF cần EBIT hoạt động chuẩn hóa, thuế suất 0–100%, khấu hao/Capex >= 0 và VLĐ hoạt động đầu/cuối cùng 12 tháng"); }
                    else try { fcff = a.NormalizedOperatingEbitBillions * (1 - a.OperatingTaxRate) + a.AnnualDepreciationBillions - a.AnnualCapexBillions
                            - (a.OperatingWorkingCapitalEndBillions - a.OperatingWorkingCapitalStartBillions); }
                        catch (OverflowException) { fcff = null; missing.Add("Cầu nối FCFF vượt phạm vi số"); }
                }
                if (fcff is not > 0) missing.Add("FCFF chuẩn hóa cần dương cho mô hình tăng trưởng; nếu có năm đầu âm, nhập dự báo FCFF từng năm");
                if (!a.ForecastGrowth.HasValue || a.ForecastGrowth <= -1) missing.Add("Tăng trưởng FCFF > −100%; không tự nhân BCTC quý × 4");
            }
            foreach (var (value, label) in new[] { (a.InterestBearingDebtBillions, "Giá trị nợ vay/thuê phù hợp cầu nối EV"), (a.CashBillions, "Tiền ngoài hoạt động không hạn chế sử dụng"),
                (a.NonOperatingInvestmentsBillions, "Đầu tư ngoài hoạt động"), (a.MinorityInterestsBillions, "Giá trị NCI"), (a.PreferredEquityBillions, "Giá trị vốn ưu đãi") })
                if (!value.HasValue || value < 0) missing.Add(label + ": >= 0, chỉ nhập 0 khi đã đối chiếu không phát sinh; tránh trừ/ cộng trùng");
        }
        if (missing.Count > 0) return Stop("Chưa đủ đầu vào định giá");
        try
        {
            (decimal? Ev, decimal Equity) Value(decimal discountRate, decimal g)
            {
                if (financial)
                {
                    return (null, residual
                        ? ValuationMath.ResidualIncome(a.CommonEquityBillions!.Value, a.InitialForecastRoe!.Value, a.SustainableRoe!.Value,
                            a.ForecastBookGrowth!.Value, g, discountRate, years)
                        : ValuationMath.StableCommonEquity(a.CommonEquityBillions!.Value, a.SustainableRoe!.Value, discountRate, g));
                }
                var forecasts = new List<decimal>(); decimal cash = fcff ?? 0;
                for (int t = 1; t <= years; t++)
                {
                    cash = a.ExplicitFcffForecastBillions?.Count > 0 ? a.ExplicitFcffForecastBillions[t - 1] : cash * (1 + a.ForecastGrowth!.Value);
                    forecasts.Add(cash);
                }
                decimal pv = ValuationMath.DiscountedFcff(forecasts, discountRate, g);
                return (pv, pv + a.CashBillions!.Value + a.NonOperatingInvestmentsBillions!.Value - a.InterestBearingDebtBillions!.Value
                    - a.MinorityInterestsBillions!.Value - a.PreferredEquityBillions!.Value);
            }
            var baseline = Value(rate!.Value, a.TerminalGrowth!.Value);
            var scenarios = new List<ValuationScenario>();
            foreach (decimal d in new[] { rate.Value - .01m, rate.Value, rate.Value + .01m })
                foreach (decimal g in new[] { a.TerminalGrowth.Value - .005m, a.TerminalGrowth.Value, a.TerminalGrowth.Value + .005m })
                {
                    decimal? price = null;
                    if (d > 0 && g > -1 && g < d && (!financial || g < a.SustainableRoe))
                        try { decimal equity = Value(d, g).Equity; if (equity > 0) price = equity / a.CommonSharesMillions!.Value * 1000; }
                        catch (OverflowException) { }
                    scenarios.Add(new(d, g, price));
                }
            return new(model, baseline.Ev, baseline.Equity, baseline.Equity > 0 ? baseline.Equity / a.CommonSharesMillions!.Value * 1000 : null,
                baseline.Equity > 0 ? "Ước tính theo giả định đã xác nhận; đối chiếu độ nhạy và chất lượng đầu vào" : "Giá trị vốn CP thường không dương theo giả định", formula, [])
                { CapitalCost = capital, EffectiveDiscountRate = rate, NormalizedFcffBillions = fcff, Sensitivity = scenarios };
        }
        catch (Exception ex) when (ex is OverflowException or DivideByZeroException) { return Stop("Đầu vào vượt phạm vi hoặc mẫu số không hợp lệ"); }
    }
}
