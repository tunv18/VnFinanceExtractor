namespace VnFinanceExtractor.Core.Analytics;

public enum DiscountRateMethod { Manual, Capm }
public enum FcffInputMethod { DirectNormalized, OperatingBridge }
public enum FinancialValuationMethod { StableJustifiedPb, ResidualIncome }
public sealed record CostOfCapitalResult(decimal? Ke, decimal? Wacc, BetaEstimate Beta, IReadOnlyList<string> Missing);

public static class CostOfCapital
{
    public static CostOfCapitalResult Calculate(ValuationAssumptions a, bool financial)
    {
        var missing = new List<string>();
        var beta = MarketRiskCalculator.Calculate(a.PriceHistory, a.Ticker, a.ValuationDate);
        CostOfCapitalResult Stop() => new(null, null, beta, missing);
        if (a.RiskFreeRate is null or < 0 || a.EquityRiskPremium is null or <= 0) missing.Add("Rf >= 0 và phần bù rủi ro cổ phiếu > 0, cùng VNĐ và cơ sở năm");
        if (!beta.Beta.HasValue) missing.Add("Beta: " + beta.Status);
        if (missing.Count > 0) return Stop();
        try
        {
            decimal ke = a.RiskFreeRate!.Value + beta.Beta!.Value * a.EquityRiskPremium!.Value;
            if (ke <= 0) { missing.Add("Ke theo CAPM không dương; xem beta/chỉ số/giả định, không tự thay beta=1"); return Stop(); }
            if (financial) return new(ke, null, beta, []);
            if (a.SpotPriceVnd is not > 0 || a.CommonSharesMillions is not > 0 || a.DebtMarketValueBillions is null or < 0)
            { missing.Add("WACC cần thị giá > 0, CP thường > 0 và giá trị thị trường nợ vay >= 0 tại ngày định giá"); return new(ke, null, beta, missing); }
            decimal equityMarket = a.SpotPriceVnd.Value * a.CommonSharesMillions.Value / 1000;
            decimal debtMarket = a.DebtMarketValueBillions.Value;
            if (a.MinorityInterestsBillions is null or < 0 || a.PreferredEquityBillions is null or < 0)
            { missing.Add("WACC hợp nhất cần giá trị NCI/vốn ưu đãi; nhập 0 khi đã đối chiếu không có, không tự bỏ qua các lớp vốn"); return new(ke, null, beta, missing); }
            decimal minority = a.MinorityInterestsBillions.Value, preferred = a.PreferredEquityBillions.Value;
            if (minority > 0 && a.MinorityEquityCost is not > 0 || preferred > 0 && a.PreferredEquityCost is not > 0)
            { missing.Add("Có NCI/vốn ưu đãi: cần chi phí vốn riêng phù hợp; không tự áp beta/Ke cổ đông mẹ cho mọi lớp vốn"); return new(ke, null, beta, missing); }
            if (debtMarket > 0 && (a.PreTaxDebtCost is null or < 0 || a.MarginalTaxRate is null or < 0 or > 1))
            { missing.Add("WACC có nợ cần Kd trước thuế >= 0 và thuế suất biên 0–100%, xét khả năng sử dụng lá chắn thuế"); return new(ke, null, beta, missing); }
            decimal debtCost = debtMarket == 0 ? 0 : debtMarket * a.PreTaxDebtCost!.Value * (1 - a.MarginalTaxRate!.Value);
            decimal wacc = (equityMarket * ke + debtCost + minority * (a.MinorityEquityCost ?? 0) + preferred * (a.PreferredEquityCost ?? 0))
                / (equityMarket + debtMarket + minority + preferred);
            if (wacc <= 0) { missing.Add("WACC không dương; xem cơ cấu vốn/thuế suất"); return new(ke, null, beta, missing); }
            return new(ke, wacc, beta, []);
        }
        catch (OverflowException) { missing.Add("Đầu vào chi phí vốn vượt phạm vi tính"); return Stop(); }
    }
}
