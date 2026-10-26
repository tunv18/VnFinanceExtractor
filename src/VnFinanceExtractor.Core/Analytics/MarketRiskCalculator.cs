namespace VnFinanceExtractor.Core.Analytics;

public enum ReturnSampling { Daily, Weekly }
public enum PriceReturnBasis { SplitAndRightsAdjustedPrice, TotalReturn }
public sealed record PairedMarketPrice(DateOnly Date, decimal StockAdjustedClose, decimal BenchmarkAdjustedClose);
public sealed class MarketRiskHistory
{
    public string Ticker { get; set; } = "";
    public string Benchmark { get; set; } = "";
    public string Currency { get; set; } = "VND";
    public string Source { get; set; } = "";
    public string SourceSha256 { get; set; } = "";
    public bool AdjustmentConfirmed { get; set; }
    public PriceReturnBasis ReturnBasis { get; set; }
    public ReturnSampling Sampling { get; set; } = ReturnSampling.Weekly;
    public int MinimumObservations { get; set; } = 52;
    public List<PairedMarketPrice> Prices { get; set; } = [];
    public List<string> ImportWarnings { get; set; } = [];
}
public sealed record BetaEstimate(decimal? Beta, decimal? RSquared, decimal? StandardError, int Observations,
    DateOnly? Start, DateOnly? End, decimal? ZeroReturnFraction, string Method, string Status, IReadOnlyList<string> Warnings);

/// <summary>OLS beta on aligned simple returns. No fabricated beta=1, filling missing prices, winsorizing or annualizing beta.</summary>
public static class MarketRiskCalculator
{
    public static BetaEstimate Calculate(MarketRiskHistory? history, string ticker, DateOnly asOf)
    {
        var warnings = new List<string>();
        string method = history?.Sampling == ReturnSampling.Daily ? "OLS lợi suất đơn theo ngày" : "OLS lợi suất đơn theo tuần hoàn tất; cùng ngày cuối tuần nguồn";
        BetaEstimate Stop(string reason) => new(null, null, null, 0, null, null, null, method, reason, warnings);
        if (history == null) return Stop("Chưa có chuỗi giá điều chỉnh cổ phiếu và chỉ số");
        warnings.AddRange(history.ImportWarnings);
        if (!history.Ticker.Equals(ticker, StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(history.Benchmark)
            || history.Benchmark.Equals(ticker, StringComparison.OrdinalIgnoreCase)) return Stop("Mã CP/chỉ số tham chiếu chưa phù hợp");
        if (!history.AdjustmentConfirmed || history.Currency != "VND" || string.IsNullOrWhiteSpace(history.Source) || string.IsNullOrWhiteSpace(history.SourceSha256))
            return Stop("Cần xác nhận nguồn, giá cùng cơ sở điều chỉnh/lợi suất và đồng tiền VNĐ");
        if (!Enum.IsDefined(history.Sampling) || !Enum.IsDefined(history.ReturnBasis) || history.MinimumObservations < 30 || history.MinimumObservations > 5000)
            return Stop("Chọn tần suất/cơ sở hợp lệ, số quan sát tối thiểu từ 30–5000 (chính sách mẫu, không phải chuẩn pháp lý)");
        if (history.Prices.Count > 30000 || history.Prices.Count == 0 || history.Prices.Any(p => p.Date > asOf || p.StockAdjustedClose <= 0 || p.BenchmarkAdjustedClose <= 0)
            || history.Prices.Select(p => p.Date).Distinct().Count() != history.Prices.Count)
            return Stop("Chuỗi giá rỗng, quá lớn, trùng ngày, giá không dương hoặc chứa ngày sau ngày định giá");
        static DateOnly Week(DateOnly date) => date.AddDays(-(((int)date.DayOfWeek + 6) % 7));
        var prices = history.Prices.OrderBy(p => p.Date).ToArray();
        if (history.Sampling == ReturnSampling.Weekly)
            prices = prices.Where(p => Week(p.Date) < Week(asOf)).GroupBy(p => Week(p.Date)).Select(g => g.Last()).ToArray();
        if (prices.Length < 2) return Stop("Chưa đủ hai mốc giá cùng tần suất");
        if (asOf.DayNumber - prices[^1].Date.DayNumber > 31) return Stop("Giá cuối chuỗi cũ quá 31 ngày tại ngày định giá; cập nhật nguồn hoặc chọn ngày định giá lịch sử");
        var pairs = new List<(double Stock, double Market, DateOnly Start, DateOnly End)>(); int skipped = 0;
        try
        {
            for (int i = 1; i < prices.Length; i++)
            {
                int gap = prices[i].Date.DayNumber - prices[i - 1].Date.DayNumber;
                bool regular = history.Sampling == ReturnSampling.Weekly
                    ? Week(prices[i].Date).DayNumber - Week(prices[i - 1].Date).DayNumber == 7 : gap <= 7;
                if (!regular) { skipped++; continue; }
                pairs.Add(((double)(prices[i].StockAdjustedClose / prices[i - 1].StockAdjustedClose - 1),
                    (double)(prices[i].BenchmarkAdjustedClose / prices[i - 1].BenchmarkAdjustedClose - 1), prices[i - 1].Date, prices[i].Date));
            }
        }
        catch (OverflowException) { return Stop("Giá/đơn vị vượt phạm vi tính lợi suất"); }
        if (skipped > 0) warnings.Add($"Bỏ {skipped} khoảng bị thiếu tuần hoặc cách quá 7 ngày ở chế độ ngày; không nội suy giá.");
        if (pairs.Count < history.MinimumObservations) return Stop($"Có {pairs.Count}/{history.MinimumObservations} lợi suất ghép đủ điều kiện; chưa xuất beta");
        double meanX = 0, meanY = 0, xx = 0, xy = 0, yy = 0; int n = 0;
        foreach (var p in pairs)
        {
            n++; double dx = p.Market - meanX, dy = p.Stock - meanY;
            meanX += dx / n; meanY += dy / n;
            xx += dx * (p.Market - meanX); xy += dx * (p.Stock - meanY); yy += dy * (p.Stock - meanY);
        }
        if (yy <= 1e-20) return Stop("Lợi suất cổ phiếu không có biến động đủ; kiểm tra thanh khoản/giá trước khi dùng beta");
        if (xx <= 1e-20 || !double.IsFinite(xx) || !double.IsFinite(xy) || !double.IsFinite(yy)) return Stop("Chỉ số không có phương sai đủ để hồi quy");
        double beta = xy / xx, residual = Math.Max(0, yy - xy * xy / xx);
        if (!double.IsFinite(beta) || Math.Abs(beta) > (double)decimal.MaxValue) return Stop("Hồi quy vượt phạm vi số");
        double standardError = Math.Sqrt(residual / (n - 2) / xx);
        if (!double.IsFinite(standardError) || standardError > (double)decimal.MaxValue) return Stop("Sai số hồi quy vượt phạm vi số; xem chuỗi giá");
        decimal zero = (decimal)pairs.Count(p => p.Stock == 0) / pairs.Count;
        if (zero > 0) warnings.Add($"{zero:P1} lợi suất cổ phiếu bằng 0; xem thanh khoản/giao dịch ngắt quãng trước khi dùng beta.");
        warnings.Add("Beta lịch sử phụ thuộc chỉ số, kỳ mẫu, cơ sở giá và đòn bẩy; không thay cho đánh giá sức khỏe hay beta ngành. R²/SE là OLS thông thường, chưa điều chỉnh tự tương quan.");
        return new((decimal)beta, yy > 0 ? (decimal)Math.Clamp(xy * xy / (xx * yy), 0, 1) : null,
            (decimal)standardError, n, pairs[0].Start, pairs[^1].End, zero, method, "Đã tính từ giá nguồn đã xác nhận", warnings);
    }
}
