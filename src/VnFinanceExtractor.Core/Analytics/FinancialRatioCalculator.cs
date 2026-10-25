using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

/// <summary>
/// Máy tính các chỉ số tài chính chuẩn mực quốc tế & mô hình định lượng (DuPont, Altman Z-Score)
/// </summary>
public static class FinancialRatioCalculator
{
    public sealed record SummaryRatioDefinition(string Key, string Label, string Unit, string Formula);

    public static IReadOnlyList<SummaryRatioDefinition> SummaryDefinitions { get; } = new SummaryRatioDefinition[]
    {
        new("CurrentRatio", "Thanh toán hiện hành", "lần", "Tài sản ngắn hạn / Nợ ngắn hạn"),
        new("QuickRatio", "Thanh toán nhanh", "lần", "(Tiền + Đầu tư ngắn hạn + Phải thu ngắn hạn) / Nợ ngắn hạn"),
        new("CashRatio", "Thanh toán tiền mặt", "lần", "Tiền và tương đương tiền / Nợ ngắn hạn"),
        new("LiabilitiesToAssets", "Nợ phải trả / Tổng tài sản", "%", "Nợ phải trả / Tổng tài sản; khác tỷ lệ nợ vay"),
        new("LiabilitiesToEquity", "Nợ phải trả / VCSH", "lần", "Nợ phải trả / Vốn chủ sở hữu"),
        new("BorrowingsToAssets", "Nợ vay / Tổng tài sản", "%", "(Vay ngắn hạn + Vay dài hạn) / Tổng tài sản"),
        new("BorrowingsToEquity", "Nợ vay / VCSH", "lần", "(Vay ngắn hạn + Vay dài hạn) / Vốn chủ sở hữu"),
        new("EquityToAssets", "VCSH / Tổng tài sản", "%", "Vốn chủ sở hữu / Tổng tài sản"),
        new("FinancialLeverage", "Đòn bẩy cuối kỳ", "lần", "Tổng tài sản cuối kỳ / VCSH cuối kỳ"),
        new("GrossMargin", "Biên lợi nhuận gộp", "%", "Lợi nhuận gộp / Doanh thu thuần cùng cột BCTC"),
        new("OperatingMargin", "Biên lợi nhuận HĐKD", "%", "Lợi nhuận thuần HĐKD / Doanh thu thuần cùng cột BCTC"),
        new("PreTaxMargin", "Biên lợi nhuận trước thuế", "%", "Lợi nhuận trước thuế / Doanh thu thuần cùng cột BCTC"),
        new("NetMargin", "Biên lợi nhuận sau thuế", "%", "LNST / Doanh thu thuần cùng cột BCTC"),
        new("ROAEnd", "LNST / TS cuối kỳ", "%", "LNST theo BCTC / Tổng tài sản cuối kỳ; không thường niên hóa quý"),
        new("ROEEnd", "LNST / VCSH cuối kỳ", "%", "LNST theo BCTC / VCSH cuối kỳ; không thường niên hóa quý"),
        new("AssetTurnoverEnd", "Vòng quay TS cuối kỳ", "lần", "Doanh thu theo BCTC / Tổng tài sản cuối kỳ"),
        new("ROAAverage", "ROA năm trên TS bình quân", "%", "LNST năm / [(TS đầu năm + TS cuối năm) / 2]; cần năm trước cùng phạm vi"),
        new("ROEAverage", "ROE năm trên VCSH bình quân", "%", "LNST năm / [(VCSH đầu năm + VCSH cuối năm) / 2]; cần năm trước cùng phạm vi"),
        new("AssetTurnoverAverage", "Vòng quay TS bình quân năm", "lần", "Doanh thu năm / Tổng tài sản bình quân đầu/cuối năm"),
        new("LeverageAverage", "Đòn bẩy bình quân năm", "lần", "Tổng tài sản bình quân / VCSH bình quân"),
        new("DuPontROE", "ROE DuPont năm", "%", "Biên LN ròng × Vòng quay TS bình quân × Đòn bẩy bình quân; tính trước làm tròn"),
        new("InterestCoverage", "Khả năng trả lãi vay", "lần", "(LNTT + Chi phí lãi vay) / Chi phí lãi vay; không coi LN HĐKD là EBIT"),
        new("CfoToRevenue", "CFO / Doanh thu thuần năm", "%", "CFO năm / Doanh thu năm; cùng PDF, phạm vi và đơn vị đã xác minh"),
        new("CfoToProfit", "CFO / LNST năm", "lần", "CFO năm / LNST năm dương; không ghép CFO lũy kế với LNST quý"),
        new("CfoToLiabilities", "CFO / Nợ phải trả năm", "%", "CFO năm / Nợ phải trả cuối năm"),
        new("RevenueYoY", "Tăng trưởng doanh thu năm", "%", "Doanh thu năm / Doanh thu năm trước - 1; mẫu so sánh dương, cùng phạm vi"),
        new("ProfitYoY", "Tăng trưởng LNST năm", "%", "LNST năm / LNST năm trước - 1; mẫu so sánh dương, cùng phạm vi"),
        new("PE", "P/E", "lần", "Chưa tính: cần giá và EPS phù hợp kỳ/TTM đã xác minh"),
        new("PB", "P/B", "lần", "Chưa tính: cần giá và số cổ phiếu lưu hành đã xác minh"),
        new("FCF", "Dòng tiền tự do FCF", "VNĐ", "CFO năm - trị tuyệt đối chi mua/xây dựng TSCĐ, TSDH (mã 21) đã xác minh; không thay bằng toàn bộ CFI")
    };

    public static bool UsesSpecialFinancialStatements(MarketSummaryItem item)
    {
        if (new[] { item.BalanceEvidence.ReportingFamily, item.IncomeEvidence.ReportingFamily, item.CashFlowEvidence.ReportingFamily }
            .Any(FinancialReportingClassifier.IsSpecialized)) return true;
        if (FinancialReportingClassifier.IsSpecialized(FinancialReportingClassifier.Detect(item.CompanyName + "\n" + item.Industry))) return true;
        string name = new string((item.CompanyName + " " + item.Industry).Normalize(System.Text.NormalizationForm.FormD)
            .Where(c => System.Globalization.CharUnicodeInfo.GetUnicodeCategory(c) != System.Globalization.UnicodeCategory.NonSpacingMark).ToArray()).ToUpperInvariant();
        return name.Contains("NGAN HANG") || name.Contains("CHUNG KHOAN") || name.Contains("BAO HIEM");
    }

    /// <summary>Nullable ratios for the master workbook. Percentage values are fractions for native Excel percentage formatting.</summary>
    public static IReadOnlyDictionary<string, decimal?> ComputeSummary(MarketSummaryItem m, MarketSummaryItem? prior = null)
    {
        try { return ComputeSummaryCore(m, prior); }
        catch (OverflowException) { return SummaryDefinitions.ToDictionary(d => d.Key, _ => (decimal?)null); }
    }

    private static IReadOnlyDictionary<string, decimal?> ComputeSummaryCore(MarketSummaryItem m, MarketSummaryItem? prior)
    {
        m = VerifiedFinancialData.Snapshot(m);
        if (prior != null) prior = VerifiedFinancialData.Snapshot(prior);
        static decimal? Divide(decimal? numerator, decimal? denominator)
            => numerator.HasValue && denominator > 0 ? numerator / denominator : null;
        static bool Compatible(StatementEvidence a, StatementEvidence b)
            => a.UnitMultiplier > 0 && b.UnitMultiplier > 0 && !string.IsNullOrWhiteSpace(a.Scope) && a.Scope != "Chưa xác minh" && a.Scope == b.Scope
                && (a.ReportingFamily == FinancialReportingFamily.Unknown || b.ReportingFamily == FinancialReportingFamily.Unknown || a.ReportingFamily == b.ReportingFamily);
        decimal? bs(decimal? value) => value * m.BalanceEvidence.UnitMultiplier;
        decimal? income(decimal? value) => value * m.IncomeEvidence.UnitMultiplier;
        decimal? cash(decimal? value) => value * m.CashFlowEvidence.UnitMultiplier;
        var r = SummaryDefinitions.ToDictionary(d => d.Key, _ => (decimal?)null);
        r["CurrentRatio"] = Divide(m.ShortTermAssets, m.ShortTermLiabilities);
        r["QuickRatio"] = Divide(m.CashAndEquivalents + m.ShortTermInvestments + m.ShortTermReceivables, m.ShortTermLiabilities);
        r["CashRatio"] = Divide(m.CashAndEquivalents, m.ShortTermLiabilities);
        r["LiabilitiesToAssets"] = Divide(m.Liabilities, m.TotalAssets);
        r["LiabilitiesToEquity"] = Divide(m.Liabilities, m.Equity);
        r["BorrowingsToAssets"] = Divide(m.ShortTermDebt + m.LongTermDebt, m.TotalAssets);
        r["BorrowingsToEquity"] = Divide(m.ShortTermDebt + m.LongTermDebt, m.Equity);
        r["EquityToAssets"] = Divide(m.Equity, m.TotalAssets);
        r["FinancialLeverage"] = Divide(m.TotalAssets, m.Equity);
        r["GrossMargin"] = Divide(m.GrossProfit, m.NetRevenue);
        r["OperatingMargin"] = Divide(m.OperatingProfit, m.NetRevenue);
        r["PreTaxMargin"] = Divide(m.ProfitBeforeTax, m.NetRevenue);
        r["NetMargin"] = Divide(m.ProfitAfterTax, m.NetRevenue);
        r["InterestCoverage"] = Divide(m.ProfitBeforeTax + m.InterestExpense, m.InterestExpense);
        if (Compatible(m.BalanceEvidence, m.IncomeEvidence))
        {
            r["ROAEnd"] = Divide(income(m.ProfitAfterTax), bs(m.TotalAssets));
            r["ROEEnd"] = Divide(income(m.ProfitAfterTax), bs(m.Equity));
            r["AssetTurnoverEnd"] = Divide(income(m.NetRevenue), bs(m.TotalAssets));
        }
        if (m.Quarter == 0 && m.CashFlowEvidence.UnitMultiplier is > 0
            && m.CashFlowEvidence.Scope is "Hợp nhất" or "Riêng lẻ" && m.OperatingCashFlow.HasValue && m.CapitalExpenditure.HasValue)
            r["FCF"] = cash(m.OperatingCashFlow - Math.Abs(m.CapitalExpenditure.Value));
        if (m.Quarter == 0 && Compatible(m.CashFlowEvidence, m.IncomeEvidence))
        {
            r["CfoToRevenue"] = Divide(cash(m.OperatingCashFlow), income(m.NetRevenue));
            r["CfoToProfit"] = Divide(cash(m.OperatingCashFlow), income(m.ProfitAfterTax));
        }
        if (m.Quarter == 0 && Compatible(m.CashFlowEvidence, m.BalanceEvidence))
            r["CfoToLiabilities"] = Divide(cash(m.OperatingCashFlow), bs(m.Liabilities));
        if (m.Quarter == 0 && prior?.Quarter == 0 && prior.Year == m.Year - 1 && prior.Ticker.Equals(m.Ticker, StringComparison.OrdinalIgnoreCase))
        {
            if (Compatible(m.IncomeEvidence, prior.IncomeEvidence))
            {
                r["RevenueYoY"] = Divide(income(m.NetRevenue), prior.NetRevenue * prior.IncomeEvidence.UnitMultiplier) - 1;
                r["ProfitYoY"] = Divide(income(m.ProfitAfterTax), prior.ProfitAfterTax * prior.IncomeEvidence.UnitMultiplier) - 1;
            }
            if (Compatible(m.BalanceEvidence, prior.BalanceEvidence) && Compatible(m.BalanceEvidence, m.IncomeEvidence))
            {
                decimal? assets = (bs(m.TotalAssets) + prior.TotalAssets * prior.BalanceEvidence.UnitMultiplier) / 2;
                decimal? equity = (bs(m.Equity) + prior.Equity * prior.BalanceEvidence.UnitMultiplier) / 2;
                r["ROAAverage"] = Divide(income(m.ProfitAfterTax), assets);
                r["ROEAverage"] = Divide(income(m.ProfitAfterTax), equity);
                r["AssetTurnoverAverage"] = Divide(income(m.NetRevenue), assets);
                r["LeverageAverage"] = Divide(assets, equity);
                r["DuPontROE"] = r["NetMargin"] * r["AssetTurnoverAverage"] * r["LeverageAverage"];
            }
        }
        if (UsesSpecialFinancialStatements(m))
        {
            foreach (string key in new[] { "CurrentRatio", "QuickRatio", "CashRatio", "GrossMargin", "OperatingMargin", "PreTaxMargin", "NetMargin", "AssetTurnoverEnd", "AssetTurnoverAverage", "DuPontROE", "InterestCoverage", "CfoToRevenue", "FCF" })
                r[key] = null;
        }
        return r;
    }

    public static FinancialRatios Compute(BalanceSheet bs, IncomeStatement inc, BalanceSheet? priorBs = null)
    {
        var ratios = new FinancialRatios
        {
            Ticker = bs.Ticker,
            Year = bs.Year,
            Quarter = bs.Quarter
        };

        // Tính các số dư bình quân nếu có kỳ trước cùng phạm vi
        decimal avgInventory = priorBs != null && priorBs.Inventories > 0
            ? (bs.Inventories + priorBs.Inventories) / 2m
            : bs.Inventories;

        decimal currentReceivables = bs.ShortTermReceivables + bs.LongTermReceivables;
        decimal priorReceivables = priorBs != null ? (priorBs.ShortTermReceivables + priorBs.LongTermReceivables) : 0m;
        decimal avgReceivables = priorBs != null && priorReceivables > 0
            ? (currentReceivables + priorReceivables) / 2m
            : currentReceivables;

        decimal avgAssets = priorBs != null && priorBs.TotalAssets > 0
            ? (bs.TotalAssets + priorBs.TotalAssets) / 2m
            : bs.TotalAssets;

        decimal avgEquity = priorBs != null && priorBs.Equity > 0
            ? (bs.Equity + priorBs.Equity) / 2m
            : bs.Equity;

        // 1. Nhóm chỉ số khả năng thanh toán (Liquidity Ratios)
        if (bs.ShortTermLiabilities > 0)
        {
            ratios.CurrentRatio = Math.Round(bs.ShortTermAssets / bs.ShortTermLiabilities, 2);

            decimal quickAssets = bs.ShortTermAssets - bs.Inventories;
            if (quickAssets < 0) quickAssets = bs.CashAndEquivalents + bs.ShortTermInvestments + bs.ShortTermReceivables;
            ratios.QuickRatio = Math.Round(quickAssets / bs.ShortTermLiabilities, 2);

            ratios.CashRatio = Math.Round(bs.CashAndEquivalents / bs.ShortTermLiabilities, 2);
        }

        // 2. Nhóm chỉ số đòn bẩy tài chính / Cơ cấu nợ (Leverage / Solvency Ratios)
        if (bs.TotalAssets > 0)
        {
            ratios.DebtToAssets = Math.Round((bs.Liabilities / bs.TotalAssets) * 100m, 2);
        }

        if (bs.Equity > 0)
        {
            ratios.DebtToEquity = Math.Round(bs.Liabilities / bs.Equity, 2);

            decimal totalBorrowings = bs.ShortTermDebt + bs.LongTermDebt;
            ratios.BorrowingsToEquity = Math.Round(totalBorrowings / bs.Equity, 2);

            ratios.FinancialLeverage = Math.Round(bs.TotalAssets / bs.Equity, 2);
        }

        decimal ebit = inc.ProfitBeforeTax + inc.InterestExpense;
        if (inc.InterestExpense > 0)
        {
            ratios.InterestCoverage = Math.Round(ebit / inc.InterestExpense, 2);
        }

        // 3. Nhóm chỉ số hiệu suất / Hiệu quả hoạt động (Activity / Efficiency Ratios)
        if (avgInventory > 0 && inc.CostOfGoodsSold > 0)
        {
            ratios.InventoryTurnover = Math.Round(inc.CostOfGoodsSold / avgInventory, 2);
        }

        if (avgReceivables > 0 && inc.NetRevenue > 0)
        {
            ratios.ReceivablesTurnover = Math.Round(inc.NetRevenue / avgReceivables, 2);
        }

        if (avgAssets > 0 && inc.NetRevenue > 0)
        {
            ratios.AssetTurnover = Math.Round(inc.NetRevenue / avgAssets, 2);
        }

        // 4. Nhóm chỉ số khả năng sinh lời (Profitability Ratios)
        if (inc.NetRevenue > 0)
        {
            ratios.GrossMargin = Math.Round((inc.GrossProfit / inc.NetRevenue) * 100m, 2);
            ratios.NetMargin = Math.Round((inc.ProfitAfterTax / inc.NetRevenue) * 100m, 2);
            ratios.OperatingMargin = Math.Round((inc.OperatingProfit / inc.NetRevenue) * 100m, 2);
        }

        if (avgEquity > 0)
        {
            ratios.ROE = Math.Round((inc.ProfitAfterTax / avgEquity) * 100m, 2);
        }

        if (avgAssets > 0)
        {
            ratios.ROA = Math.Round((inc.ProfitAfterTax / avgAssets) * 100m, 2);
        }

        // 5. Nhóm chỉ số giá thị trường & Định giá (Market Value Ratios)
        ratios.EPS = inc.BasicEarningsPerShare;

        // Mô hình dự báo phá sản Altman Z-Score
        if (bs.TotalAssets > 0 && bs.Liabilities > 0)
        {
            decimal workingCapital = bs.ShortTermAssets - bs.ShortTermLiabilities;
            decimal x1 = workingCapital / bs.TotalAssets;
            decimal x2 = bs.UndistributedEarnings / bs.TotalAssets;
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

    /// <summary>
    /// Tính toán bảng phân tích tài chính chuyên sâu đa chiều theo chuẩn Khóa học Phân tích BCTC (VIC Model):
    /// Bao gồm 7 khối chỉ số: Khả năng thanh toán, Biên lợi nhuận, Khả năng sinh lợi, Tỷ lệ nợ & Cấu trúc vốn,
    /// Hiệu suất hoạt động, Chỉ báo dòng tiền, Chỉ số định giá, Phân tích cơ cấu chi phí và Mô hình DuPont.
    /// </summary>
    public static ComprehensiveFinancialAnalysis ComputeComprehensive(
        BalanceSheet bs,
        IncomeStatement inc,
        CashFlowStatement? cf = null,
        decimal marketPrice = 0,
        decimal sharesOutstanding = 0,
        decimal dividendPerShare = 0,
        decimal cashDividends = 0,
        int employees = 0,
        decimal capex = 0,
        decimal epsGrowth = 0)
    {
        var a = new ComprehensiveFinancialAnalysis
        {
            Ticker = bs.Ticker,
            CompanyName = $"Công ty Cổ phần {bs.Ticker}",
            Year = bs.Year,
            Quarter = bs.Quarter,
            MarketPrice = marketPrice,
            SharesOutstanding = sharesOutstanding
        };

        decimal ebit = inc.OperatingProfit != 0 ? inc.OperatingProfit : (inc.ProfitBeforeTax + inc.InterestExpense);
        decimal totalDebt = bs.ShortTermDebt + bs.LongTermDebt;
        decimal cfo = cf?.OperatingCashFlow ?? 0m;
        decimal capitalEmployed = bs.Equity + bs.LongTermLiabilities;

        // 1. Khả năng thanh toán (Liquidity)
        if (bs.ShortTermLiabilities > 0)
        {
            a.CurrentRatio = Math.Round(bs.ShortTermAssets / bs.ShortTermLiabilities, 2);
            decimal quickAssets = bs.CashAndEquivalents + bs.ShortTermInvestments + bs.ShortTermReceivables;
            a.QuickRatio = Math.Round(quickAssets / bs.ShortTermLiabilities, 2);
            a.CashRatio = Math.Round(bs.CashAndEquivalents / bs.ShortTermLiabilities, 2);
        }
        if (inc.InterestExpense > 0)
        {
            a.InterestCoverageRatio = Math.Round(ebit / inc.InterestExpense, 2);
        }

        // 2. Biên lợi nhuận (Margins)
        if (inc.NetRevenue > 0)
        {
            a.GrossMargin = Math.Round((inc.GrossProfit / inc.NetRevenue) * 100m, 2);
            a.OperatingMargin = Math.Round((inc.OperatingProfit / inc.NetRevenue) * 100m, 2);
            a.PreTaxMargin = Math.Round((inc.ProfitBeforeTax / inc.NetRevenue) * 100m, 2);
            a.NetMargin = Math.Round((inc.ProfitAfterTax / inc.NetRevenue) * 100m, 2);

            // 8. Phân tích cơ cấu chi phí (% trên Doanh thu thuần)
            a.CogsRatio = Math.Round((inc.CostOfGoodsSold / inc.NetRevenue) * 100m, 2);
            a.SellingExpenseRatio = Math.Round((inc.SellingExpenses / inc.NetRevenue) * 100m, 2);
            a.AdminExpenseRatio = Math.Round((inc.GeneralAdminExpenses / inc.NetRevenue) * 100m, 2);
            a.ProfitRatio = Math.Round((inc.ProfitAfterTax / inc.NetRevenue) * 100m, 2);
        }

        // 3. Khả năng sinh lợi (Returns)
        if (bs.TotalAssets > 0)
        {
            a.ROA = Math.Round((inc.ProfitAfterTax / bs.TotalAssets) * 100m, 2);
            a.AssetTurnover = Math.Round(inc.NetRevenue / bs.TotalAssets, 2);
        }
        if (bs.Equity > 0)
        {
            a.ROE = Math.Round((inc.ProfitAfterTax / bs.Equity) * 100m, 2);
        }
        if (capitalEmployed > 0)
        {
            a.ROCE = Math.Round((ebit / capitalEmployed) * 100m, 2);
        }

        // 4. Tỷ lệ nợ & Cấu trúc vốn (Leverage)
        if (bs.TotalAssets > 0)
        {
            a.DebtToAssets = Math.Round((bs.Liabilities / bs.TotalAssets) * 100m, 2);
            a.EquityToAssets = Math.Round((bs.Equity / bs.TotalAssets) * 100m, 2);
        }
        if (bs.Equity > 0)
        {
            a.DebtToEquity = Math.Round(bs.Liabilities / bs.Equity, 2);
        }
        if (capitalEmployed > 0)
        {
            a.CapitalizationRatio = Math.Round((bs.LongTermLiabilities / capitalEmployed) * 100m, 2);
        }
        if (bs.Liabilities > 0 && cfo != 0)
        {
            a.CashFlowToDebt = Math.Round(cfo / bs.Liabilities, 2);
        }

        // 5. Hiệu suất hoạt động (Efficiency)
        if (bs.FixedAssets > 0)
        {
            a.FixedAssetTurnover = Math.Round(inc.NetRevenue / bs.FixedAssets, 2);
        }
        if (employees > 0)
        {
            a.RevenuePerEmployee = Math.Round(inc.NetRevenue / employees, 0);
        }

        // 6. Chỉ báo dòng tiền (Cash Flow Health)
        if (inc.NetRevenue > 0)
        {
            a.CfoToRevenue = Math.Round(cfo / inc.NetRevenue, 2);
        }
        decimal effectiveCapex = capex != 0 ? capex : (cf != null ? Math.Abs(cf.InvestingCashFlow) : 0m);
        decimal fcf = cfo - effectiveCapex;
        if (cfo != 0)
        {
            a.FcfToCfo = Math.Round(fcf / cfo, 2);
        }
        if (bs.ShortTermLiabilities > 0)
        {
            a.CfoToCurrentLiabilities = Math.Round(cfo / bs.ShortTermLiabilities, 2);
        }
        if (effectiveCapex > 0)
        {
            a.CapExCoverage = Math.Round(cfo / effectiveCapex, 2);
        }
        if (cashDividends > 0)
        {
            a.DividendCoverage = Math.Round(cfo / cashDividends, 2);
            if (inc.ProfitAfterTax > 0)
            {
                a.DividendPayoutRatio = Math.Round((cashDividends / inc.ProfitAfterTax) * 100m, 2);
            }
        }
        else if (dividendPerShare > 0 && inc.BasicEarningsPerShare > 0)
        {
            a.DividendPayoutRatio = Math.Round((dividendPerShare / inc.BasicEarningsPerShare) * 100m, 2);
        }

        // 7. Định giá (Valuation Multiples)
        decimal marketCap = marketPrice > 0 && sharesOutstanding > 0 ? marketPrice * sharesOutstanding : 0m;
        a.MarketCap = marketCap;
        if (bs.Equity > 0 && marketCap > 0)
        {
            a.PB = Math.Round(marketCap / bs.Equity, 2);
        }
        else if (bs.Equity > 0 && sharesOutstanding > 0 && marketPrice > 0)
        {
            decimal bvps = bs.Equity / sharesOutstanding;
            a.PB = bvps > 0 ? Math.Round(marketPrice / bvps, 2) : 0m;
        }

        if (cfo > 0 && marketCap > 0)
        {
            a.PCF = Math.Round(marketCap / cfo, 2);
        }
        if (inc.BasicEarningsPerShare > 0 && marketPrice > 0)
        {
            a.PE = Math.Round(marketPrice / inc.BasicEarningsPerShare, 2);
        }
        else if (inc.ProfitAfterTax > 0 && marketCap > 0)
        {
            a.PE = Math.Round(marketCap / inc.ProfitAfterTax, 2);
        }

        if (a.PE > 0 && epsGrowth > 0)
        {
            a.PEG = Math.Round(a.PE / (epsGrowth * 100m), 2);
        }
        if (inc.NetRevenue > 0 && marketCap > 0)
        {
            a.PS = Math.Round(marketCap / inc.NetRevenue, 2);
        }
        if (marketPrice > 0 && dividendPerShare > 0)
        {
            a.DividendYield = Math.Round((dividendPerShare / marketPrice) * 100m, 2);
        }

        // 9. Mô hình DuPont 3 nhân tố
        if (inc.NetRevenue > 0 && bs.TotalAssets > 0 && bs.Equity > 0)
        {
            a.DuPontNetMargin = Math.Round((inc.ProfitAfterTax / inc.NetRevenue) * 100m, 2);
            a.DuPontAssetTurnover = Math.Round(inc.NetRevenue / bs.TotalAssets, 2);
            a.DuPontFinancialLeverage = Math.Round(bs.TotalAssets / bs.Equity, 2);
            a.DuPontROE = Math.Round((a.DuPontNetMargin / 100m) * a.DuPontAssetTurnover * a.DuPontFinancialLeverage * 100m, 2);
        }

        return a;
    }
}
