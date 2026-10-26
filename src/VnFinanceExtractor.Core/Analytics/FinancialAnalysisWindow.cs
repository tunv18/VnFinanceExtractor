using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

/// <summary>Verified money in VND. TTM uses four discrete quarters OR annual + matching YTD difference; never quarter × 4.</summary>
public sealed class FinancialAnalysisWindow
{
    private readonly MarketSummaryItem _latest;
    private readonly Dictionary<(int, int), MarketSummaryItem> _history;
    private readonly FinancialReportingFamily _family;
    public HashSet<string> Missing { get; } = [];
    public string FlowLabel => _latest.Quarter == 0 ? "Năm" : "TTM";
    public FinancialAnalysisWindow(MarketSummaryItem latest, MarketSummaryItem? previous = null, IEnumerable<MarketSummaryItem>? history = null)
    {
        _latest = latest; _family = SectorFinancialAnalyzer.Family(latest);
        _history = (history ?? []).Concat(previous == null ? [] : [previous]).Append(latest)
            .Where(r => r.Ticker.Equals(latest.Ticker, StringComparison.OrdinalIgnoreCase))
            .GroupBy(r => (r.Year, r.Quarter)).ToDictionary(g => g.Key, g => g.Last());
    }
    public decimal? Money(MarketSummaryItem? row, string key)
    {
        var definition = FinancialFieldCatalog.Find(key);
        if (row == null || definition == null) { Missing.Add("Thiếu kỳ/chỉ tiêu " + key); return null; }
        var proof = VerifiedFinancialData.Evidence(row, definition.Statement);
        string scope = _latest.BalanceEvidence.Scope;
        if (scope is not ("Hợp nhất" or "Riêng lẻ") || proof.Scope != scope || proof.ReportingFamily != _family
            || proof.UnitMultiplier is not > 0 || !VerifiedFinancialData.Has(proof, key)
            || definition.Statement == "BS" && proof.PeriodBasis != "Cuối kỳ")
        { Missing.Add(definition.Label + ": cần số xác minh, đúng đơn vị/phạm vi/loại hình/cơ sở kỳ"); return null; }
        decimal? value = proof.Values.TryGetValue(key, out decimal amount) ? amount : (decimal?)typeof(MarketSummaryItem).GetProperty(key)?.GetValue(row);
        if (!value.HasValue) Missing.Add(definition.Label + ": chưa có số nguồn");
        return value * proof.UnitMultiplier;
    }
    public decimal? End(string key) => Money(_latest, key);
    public decimal? Begin(string key)
    {
        _history.TryGetValue((_latest.Year - 1, _latest.Quarter), out var prior);
        return Money(prior, key);
    }
    public decimal? Average(string key) => (Begin(key) + End(key)) / 2;
    public decimal? NonnegativeAverage(string key)
    {
        var begin = Begin(key); var end = End(key);
        if (begin < 0 || end < 0) { Missing.Add(key + ": số dư đầu/cuối âm, cần đối chiếu trước khi tính chu kỳ"); return null; }
        return (begin + end) / 2;
    }
    private decimal? Alternative(Func<decimal?> primary, Func<decimal?> alternative)
    {
        var before = Missing.ToHashSet(); var value = primary();
        if (value.HasValue) return value;
        var primaryMissing = Missing.Except(before).ToArray();
        value = alternative();
        if (value.HasValue) foreach (string issue in primaryMissing) Missing.Remove(issue);
        return value;
    }
    public decimal? Nopat() => Alternative(() => Flow("Corporate.Nopat"), () => Flow("Corporate.OperatingEbit") - Flow("Corporate.OperatingTax"));
    private decimal? InvestedCapital(bool beginning)
    {
        decimal? Read(string key) => beginning ? Begin(key) : End(key);
        return Alternative(() => Read("Corporate.InvestedCapital"), () => Read("Equity") + Read("ShortTermDebt") + Read("LongTermDebt")
            - Read("Corporate.NonOperatingCash") - Read("Corporate.NonOperatingAssets"));
    }
    public decimal? AverageInvestedCapital() => (InvestedCapital(true) + InvestedCapital(false)) / 2;
    public decimal? Flow(string key)
    {
        var definition = FinancialFieldCatalog.Find(key);
        if (definition == null || definition.Statement == "BS") { Missing.Add("Cần chỉ tiêu dòng đúng kỳ: " + key); return null; }
        StatementEvidence Proof(MarketSummaryItem r) => VerifiedFinancialData.Evidence(r, definition.Statement);
        decimal? Read(MarketSummaryItem? r, string basis)
        {
            if (r == null || Proof(r).PeriodBasis != basis) { Missing.Add(definition.Label + ": thiếu cơ sở " + basis + " của kỳ so sánh"); return null; }
            return Money(r, key);
        }
        if (_latest.Quarter == 0) return Read(_latest, "Năm");
        if (Proof(_latest).PeriodBasis == "Lũy kế")
        {
            _history.TryGetValue((_latest.Year - 1, 0), out var year);
            _history.TryGetValue((_latest.Year - 1, _latest.Quarter), out var ytd);
            return Read(year, "Năm") + Read(_latest, "Lũy kế") - Read(ytd, "Lũy kế");
        }
        decimal? total = 0; int y = _latest.Year, q = _latest.Quarter;
        for (int n = 0; n < 4; n++)
        {
            _history.TryGetValue((y, q), out var row); total += Read(row, "Quý đơn lẻ");
            if (--q == 0) { q = 4; y--; }
        }
        return total;
    }
}
