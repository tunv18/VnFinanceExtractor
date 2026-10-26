namespace VnFinanceExtractor.Core.Analytics;

/// <summary>Model equations, independent of source-data verification and UI. Rates are annual fractions.</summary>
public static class ValuationMath
{
    private static void Rate(decimal rate, decimal g)
    {
        if (rate <= 0 || g <= -1 || g >= rate) throw new ArgumentOutOfRangeException(nameof(rate), "Cần chiết khấu > 0, g > −1 và g < chiết khấu.");
    }
    public static decimal StableCommonEquity(decimal book, decimal roe, decimal ke, decimal g)
    {
        Rate(ke, g);
        if (book <= 0 || roe <= 0 || roe <= g) throw new ArgumentOutOfRangeException(nameof(book));
        return book * (roe - g) / (ke - g);
    }
    public static decimal ResidualIncome(decimal book, decimal initialRoe, decimal terminalRoe, decimal bookGrowth, decimal terminalGrowth, decimal ke, int years)
    {
        Rate(ke, terminalGrowth);
        if (book <= 0 || years is < 1 or > 20 || initialRoe <= 0 || terminalRoe <= 0 || terminalRoe <= terminalGrowth
            || bookGrowth <= -1 || bookGrowth > initialRoe || bookGrowth > terminalRoe) throw new ArgumentOutOfRangeException(nameof(bookGrowth));
        decimal equity = book, discount = 1;
        for (int t = 1; t <= years; t++)
        {
            decimal roe = years == 1 ? initialRoe : initialRoe + (terminalRoe - initialRoe) * (t - 1) / (years - 1);
            discount *= 1 + ke; equity += (roe - ke) * book / discount;
            book *= 1 + bookGrowth;
        }
        return equity + (terminalRoe - ke) * book / (ke - terminalGrowth) / discount;
    }
    public static decimal DiscountedFcff(IReadOnlyList<decimal> cashFlows, decimal wacc, decimal g)
    {
        Rate(wacc, g);
        if (cashFlows.Count is < 1 or > 20 || cashFlows[^1] <= 0) throw new ArgumentException("Cần 1–20 năm dự báo, FCFF năm cuối dương.");
        decimal ev = 0, discount = 1;
        foreach (decimal flow in cashFlows) { discount *= 1 + wacc; ev += flow / discount; }
        return ev + cashFlows[^1] * (1 + g) / (wacc - g) / discount;
    }
}
