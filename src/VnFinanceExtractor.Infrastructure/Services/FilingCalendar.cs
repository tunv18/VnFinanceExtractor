using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Infrastructure.Services;

/// <summary>
/// Lịch mùa công bố Báo cáo tài chính (theo quy định hiện hành + thói quen công bố của doanh nghiệp niêm yết):
/// - BCTC Quý 1: hạn 20/04, công bố thực tế tập trung 15/04 - 12/05
/// - BCTC Quý 2 (bán niên): hạn 30/07, công bố tập trung 15/07 - 20/08
/// - BCTC Quý 3: hạn 20/10, công bố tập trung 15/10 - 12/11
/// - BCTC Quý 4 + BCTC Năm (đã kiểm toán): hạn 30/tối đa 90 ngày, công bố tập trung 15/01 - 30/03
///
/// Ngoài các khoảng mùa, doanh nghiệp hầu như không công bố báo cáo mới, nên bộ tự động
/// sẽ KHÔNG gọi tải dữ liệu hàng loạt để tránh lãng phí thời gian và tài nguyên.
/// </summary>
public static class FilingCalendar
{
    public enum ReportingSeason
    {
        OffSeason = 0,          // Ngoài mùa: tự động bỏ qua
        SeasonCollecting = 1,   // Đang trong mùa và chưa qua hạn: tự động tải
        SeasonOverdue = 2       // Đã qua hạn nhưng còn trong cửa sổ nộp chậm: vẫn tải để bắt kịp
    }

    public sealed record FilingWindow(int Year, int Quarter, DateTime Opens, DateTime Due, DateTime Closes)
    {
        public string Code => $"{Year}-Q{Quarter}";

        public string Label => $"Quý {Quarter}/{Year}";

        public string Kind => Quarter == 0 ? "Năm" : "Quý";

        /// <summary>Hạn công bố chính thức (ghi trong tập tin nhật ký).</summary>
        public DateTime Deadline => Due;
    }

    private const int GraceDaysAfterDue = 30;

    /// <summary>Xác định cửa sổ công bố đang áp dụng cho một kỳ quý/năm đã có.</summary>
    public static FilingWindow GetWindow(ReportPeriod period)
    {
        int year = period.Year;
        return period.Quarter switch
        {
            1 => new FilingWindow(year, 1, new DateTime(year, 4, 10), new DateTime(year, 4, 20), new DateTime(year, 5, 20)),
            2 => new FilingWindow(year, 2, new DateTime(year, 7, 10), new DateTime(year, 7, 30), new DateTime(year, 8, 29)),
            3 => new FilingWindow(year, 3, new DateTime(year, 10, 10), new DateTime(year, 10, 20), new DateTime(year, 11, 19)),
            4 => new FilingWindow(year, 4, new DateTime(year + 1, 1, 5), new DateTime(year + 1, 1, 30), new DateTime(year + 1, 3, 1)),
            _ => new FilingWindow(year, 0, new DateTime(year + 1, 1, 5), new DateTime(year + 1, 3, 30), new DateTime(year + 1, 4, 29))
        };
    }

    /// <summary>
    /// Danh sách các kỳ đã tới hạn công bố, xếp theo thứ tự thời gian (cũ -> mới).
    /// </summary>
    public static List<ReportPeriod> PublishedPeriods(DateTime asOf, int lookbackDays = 400)
    {
        int startYear = asOf.AddDays(-lookbackDays).Year - 1;
        var periods = new List<ReportPeriod>();
        for (int y = startYear; y <= asOf.Year; y++)
        {
            for (int q = 1; q <= 4; q++)
            {
                var period = new ReportPeriod(y, q);
                if (GetWindow(period).Due <= asOf.Date) periods.Add(period);
            }
            if (GetWindow(new ReportPeriod(y, 0)).Due <= asOf.Date) periods.Add(new ReportPeriod(y, 0));
        }

        return periods.OrderBy(p => p.SortKey).ToList();
    }

    /// <summary>Kỳ công bố gần nhất đã tới hạn tại thời điểm <paramref name="asOf"/>.</summary>
    public static ReportPeriod LatestPublished(DateTime asOf)
    {
        var periods = PublishedPeriods(asOf);
        return periods.Count > 0 ? periods[^1] : new ReportPeriod(asOf.Year - 1, 0);
    }

    /// <summary>All publication windows currently open, including overlapping annual/Q1 windows.</summary>
    public static List<ReportPeriod> ActivePeriods(DateTime asOf)
    {
        var periods = new List<ReportPeriod>();
        for (int year = asOf.Year - 1; year <= asOf.Year; year++)
        {
            for (int quarter = 0; quarter <= 4; quarter++)
            {
                var period = new ReportPeriod(year, quarter);
                var window = GetWindow(period);
                if (period.EndOfPeriodDate < asOf.Date && window.Opens <= asOf.Date && asOf.Date <= window.Closes)
                    periods.Add(period);
            }
        }
        return periods.OrderBy(p => p.SortKey).ToList();
    }

    public static ReportPeriod CurrentPeriod(DateTime asOf)
        => ActivePeriods(asOf).LastOrDefault(LatestPublished(asOf));

    public static ReportingSeason GetSeason(DateTime asOf)
    {
        var active = ActivePeriods(asOf);
        if (active.Count == 0) return ReportingSeason.OffSeason;
        return active.Any(p => asOf.Date <= GetWindow(p).Due)
            ? ReportingSeason.SeasonCollecting : ReportingSeason.SeasonOverdue;
    }

    /// <summary>Open windows plus overdue reports within the default 8 quarters / 5 years; never full history.</summary>
    public static List<ReportPeriod> AutomaticPeriods(DateTime asOf)
        => ActivePeriods(asOf).Concat(
            ReportBatchDownloader.BuildPlan(DownloadPreset.Latest8Quarters, asOf).Periods
            .Concat(ReportBatchDownloader.BuildPlan(DownloadPreset.Latest5Years, asOf).Periods)
            .Where(p => GetWindow(p).Due < asOf.Date))
            .Distinct().OrderBy(p => p.SortKey).ToList();

    public static TimeSpan AutoScanInterval(DateTime asOf)
        => TimeSpan.FromHours(IsInSeason(asOf) ? 6 : 24);

    public static DateTime VietnamNow => DateTime.UtcNow.AddHours(7);

    public static bool IsInSeason(DateTime asOf) => GetSeason(asOf) != ReportingSeason.OffSeason;

    public static string GetSeasonLabel(DateTime asOf)
    {
        var period = CurrentPeriod(asOf);
        var window = GetWindow(period);
        return GetSeason(asOf) switch
        {
            ReportingSeason.SeasonCollecting => $"Đang trong mùa công bố BCTC {window.Label} (hạn {window.Due:dd/MM/yyyy})",
            ReportingSeason.SeasonOverdue => $"Đã qua hạn công bố BCTC {window.Label} (hạn {window.Due:dd/MM/yyyy}) - đang chờ nộp chậm/nộp bù",
            _ => $"Ngoài mùa công bố BCTC (kỳ gần nhất: {window.Label}, hạn {window.Due:dd/MM/yyyy})"
        };
    }

    /// <summary>
    /// Thời điểm lần tự động tải kế tiếp. Ngoài mùa, phần mềm ngủ tới đúng ngày mở cửa sổ
    /// của kỳ kế tiếp; trong mùa thì quay lại kiểm tra theo số giờ cấu hình.
    /// </summary>
    public static DateTime NextAutoCheck(DateTime asOf, int inSeasonIntervalHours = 6)
    {
        var season = GetSeason(asOf);
        if (season != ReportingSeason.OffSeason)
        {
            return asOf.AddHours(Math.Clamp(inSeasonIntervalHours, 1, 72));
        }

        var nextOpen = Enumerable.Range(asOf.Year - 1, 3)
            .SelectMany(year => Enumerable.Range(0, 5).Select(q => GetWindow(new ReportPeriod(year, q)).Opens.Date.AddHours(8)))
            .Where(open => open > asOf).Min();
        // A daily check still allows late filings to be found outside the main season.
        return new[] { nextOpen, asOf.Add(AutoScanInterval(asOf)) }.Min();
    }

    /// <summary>
    /// Mã được xem là THIẾU BÁO CÁO khi kỳ đã tới hạn mà chưa có số liệu.
    /// Phân biệt 3 tình huống để người dùng biết cần chờ hay cần soát lại:
    /// - Trong mùa, chưa tới hạn: đang chờ công bố (bình thường)
    /// - Đã qua hạn 1..30 ngày: NỘP CHẬM — hệ thống tự quét lại mỗi 6 giờ
    /// - Đã qua hạn &gt; 30 ngày: còn thiếu hẳn báo cáo hoặc nhầm kỳ — cần kiểm tra
    /// </summary>
    public static ReportLag? EvaluateLag(string ticker, HashSet<ReportPeriod> storedPeriods, DateTime asOf)
    {
        var latest = LatestPublished(asOf);
        if (storedPeriods.Contains(latest)) return null;

        var window = GetWindow(latest);
        int daysLate = (asOf.Date - window.Due).Days;
        bool afterDeadline = daysLate > 0;
        bool graceExpired = daysLate > GraceDaysAfterDue;

        string detail = graceExpired
            ? $"Thiếu BCTC {latest.Label} dù đã qua hạn {daysLate} ngày (hạn {window.Due:dd/MM/yyyy}). Kiểm tra lại mã còn niêm yết/có nộp báo cáo đúng kỳ không."
            : afterDeadline
                ? $"Nộp chậm BCTC {latest.Label}: trễ {daysLate} ngày so với hạn {window.Due:dd/MM/yyyy}, hệ thống sẽ tự quét lại khi báo cáo được công bố."
                : $"Chưa có BCTC {latest.Label} trong mùa công bố (hạn {window.Due:dd/MM/yyyy}).";

        return new ReportLag
        {
            Ticker = ticker,
            ExpectedPeriod = latest,
            Deadline = window.Due,
            DaysLate = Math.Max(0, daysLate),
            IsLate = afterDeadline,
            IsMissing = graceExpired,
            Detail = detail
        };
    }
}

/// <summary>Một mã đang thiếu / nộp chậm / nộp bù báo cáo so với lịch công bố.</summary>
public class ReportLag
{
    public string Ticker { get; set; } = string.Empty;
    public ReportPeriod ExpectedPeriod { get; set; }
    public DateTime Deadline { get; set; }
    public int DaysLate { get; set; }
    public bool IsLate { get; set; }

    /// <summary>Quá hạn quá cửa sổ chờ nộp bù: báo cáo bị thiếu hẳn hoặc không đúng kỳ.</summary>
    public bool IsMissing { get; set; }

    public string Detail { get; set; } = string.Empty;

    public string Status => IsMissing ? "THIẾU BCTC" : IsLate ? "NỘP CHẬM" : "ĐANG CHỜ";
}
