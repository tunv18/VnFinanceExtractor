using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

/// <summary>
/// Máy tính các chỉ số tài chính chuẩn mực quốc tế & mô hình định lượng (DuPont, Altman Z-Score)
/// </summary>
public static class FinancialRatioCalculator
{
    public static FinancialRatios Compute(BalanceSheet bs, IncomeStatement inc)
    {
        var ratios = new FinancialRatios
        {
            Ticker = bs.Ticker,
            Year = bs.Year,
            Quarter = bs.Quarter
        };

        // 1. Chỉ số sinh lời (Profitability)
        if (inc.NetRevenue > 0)
        {
            ratios.GrossMargin = Math.Round((inc.GrossProfit / inc.NetRevenue) * 100m, 2);
            ratios.NetMargin = Math.Round((inc.ProfitAfterTax / inc.NetRevenue) * 100m, 2);
            ratios.OperatingMargin = Math.Round((inc.OperatingProfit / inc.NetRevenue) * 100m, 2);
        }

        if (bs.Equity > 0)
        {
            ratios.ROE = Math.Round((inc.ProfitAfterTax / bs.Equity) * 100m, 2);
        }

        if (bs.TotalAssets > 0)
        {
            ratios.ROA = Math.Round((inc.ProfitAfterTax / bs.TotalAssets) * 100m, 2);
            ratios.AssetTurnover = Math.Round(inc.NetRevenue / bs.TotalAssets, 2);
        }

        // 2. Chỉ số thanh khoản (Liquidity)
        if (bs.ShortTermLiabilities > 0)
        {
            ratios.CurrentRatio = Math.Round(bs.ShortTermAssets / bs.ShortTermLiabilities, 2);

            decimal quickAssets = bs.CashAndEquivalents + bs.ShortTermInvestments + bs.ShortTermReceivables;
            ratios.QuickRatio = Math.Round(quickAssets / bs.ShortTermLiabilities, 2);

            ratios.CashRatio = Math.Round(bs.CashAndEquivalents / bs.ShortTermLiabilities, 2);
        }

        // 3. Chỉ số đòn bẩy tài chính (Leverage)
        decimal totalDebt = bs.ShortTermDebt + bs.LongTermDebt;
        if (bs.Equity > 0)
        {
            ratios.DebtToEquity = Math.Round(totalDebt / bs.Equity, 2);
            ratios.FinancialLeverage = Math.Round(bs.TotalAssets / bs.Equity, 2);
        }

        if (bs.TotalAssets > 0)
        {
            ratios.DebtToAssets = Math.Round(totalDebt / bs.TotalAssets, 2);
        }

        // 4. Mô hình dự báo phá sản Altman Z-Score (Dành cho công ty sản xuất & phi tài chính)
        if (bs.TotalAssets > 0 && bs.Liabilities > 0)
        {
            decimal workingCapital = bs.ShortTermAssets - bs.ShortTermLiabilities;
            decimal x1 = workingCapital / bs.TotalAssets;
            decimal x2 = bs.UndistributedEarnings / bs.TotalAssets;
            decimal ebit = inc.ProfitBeforeTax + inc.InterestExpense;
            decimal x3 = ebit / bs.TotalAssets;
            decimal x4 = bs.Equity / bs.Liabilities;
            decimal x5 = inc.NetRevenue / bs.TotalAssets;

            decimal z = (1.2m * x1) + (1.4m * x2) + (3.3m * x3) + (0.6m * x4) + (0.999m * x5);
            ratios.AltmanZScore = Math.Round(z, 2);

            if (z >= 2.99m)
                ratios.FinancialHealthRating = "Rất An Toàn (Vùng Xanh)";
            else if (z >= 1.81m)
                ratios.FinancialHealthRating = "Cảnh Báo / Vùng Xám";
            else
                ratios.FinancialHealthRating = "Rủi Ro Cao (Vùng Đỏ)";
        }

        return ratios;
    }
}
