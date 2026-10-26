using System.Net;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Tests;

public class AutomaticReportTests
{
    [Theory]
    [InlineData(2026, 1, 10, true)]
    [InlineData(2026, 3, 10, true)]
    [InlineData(2026, 4, 12, true)]
    [InlineData(2026, 6, 1, false)]
    [InlineData(2026, 7, 15, true)]
    [InlineData(2026, 9, 15, false)]
    [InlineData(2026, 10, 15, true)]
    [InlineData(2026, 12, 1, false)]
    public void Calendar_Should_Find_Season_Before_Deadline_And_Keep_Offseason_Targets_Overdue(int y, int m, int d, bool active)
    {
        var date = new DateTime(y, m, d);
        Assert.Equal(active, FilingCalendar.IsInSeason(date));
        Assert.Equal(active ? 6 : 24, FilingCalendar.AutoScanInterval(date).TotalHours);
        if (!active) Assert.All(FilingCalendar.AutomaticPeriods(date), p => Assert.True(FilingCalendar.GetWindow(p).Due < date));
        Assert.True(FilingCalendar.NextAutoCheck(date) > date);
    }

    [Fact]
    public void Annual_And_First_Quarter_Windows_Should_Overlap()
    {
        var periods = FilingCalendar.ActivePeriods(new DateTime(2026, 4, 12));
        Assert.Contains(new ReportPeriod(2025, 0), periods);
        Assert.Contains(new ReportPeriod(2026, 1), periods);
    }

    [Theory]
    [InlineData("FPT: Báo cáo tài chính hợp nhất quý III năm 2025", 2025, 3)]
    [InlineData("FPT BCTC bán niên 2025", 2025, 2)]
    [InlineData("FPT BCTC năm 2024 đã kiểm toán", 2024, 0)]
    public void Disclosure_Parser_Should_Read_Explicit_Report_Period(string title, int year, int quarter)
    {
        Assert.True(PublicReportPdfSource.TryReadPeriod(title, out var period));
        Assert.Equal(new ReportPeriod(year, quarter), period);
    }

    [Theory]
    [InlineData("FPT: Ký hợp đồng kiểm toán BCTC năm 2026")]
    [InlineData("FPT: Kết quả kinh doanh 9 tháng năm 2026")]
    [InlineData("FPT: Báo cáo tài chính năm 2024 và 2025")]
    public void Disclosure_Parser_Should_Not_Infer_A_Report_From_A_Contract_Or_Ambiguous_Period(string title)
        => Assert.False(PublicReportPdfSource.TryReadPeriod(title, out _));

    [Fact]
    public void Automatic_Scope_Should_Be_Bounded_And_Full_Should_Require_Explicit_Preset()
    {
        var asOf = new DateTime(2026, 10, 24);
        Assert.True(FilingCalendar.AutomaticPeriods(asOf).Count <= 13);
        Assert.Equal(8, ReportBatchDownloader.BuildPlan(DownloadPreset.Latest8Quarters, asOf).Periods.Count);
        Assert.Equal(5, ReportBatchDownloader.BuildPlan(DownloadPreset.Latest5Years, asOf).Periods.Count);
        var full = ReportBatchDownloader.BuildPlan(DownloadPreset.FullHistory, asOf);
        Assert.Equal(2009, full.Periods[0].Year);
        Assert.True(full.Periods.Count > 13);
    }

    [Fact]
    public void Files_Should_Be_Grouped_By_Ticker_Without_Moving_Legacy_Data()
    {
        var config = new StorageConfig(Path.Combine(Path.GetTempPath(), "layout"));
        Assert.EndsWith(Path.Combine("download", "bctc_quy", "FPT"), config.GetTickerDownloadsDirectory("fpt", true));
        Assert.EndsWith(Path.Combine("download", "bctc_nam", "VNM"), config.GetTickerDownloadsDirectory("VNM", false));
        Assert.EndsWith(Path.Combine("extracted", "BCTC_Theo_Quy", "FPT"), config.GetTickerExportsDirectory("FPT", true));
        Assert.Throws<ArgumentException>(() => config.GetTickerDownloadsDirectory("../FPT", true));
    }

    [LiveSourceFact]
    public async Task FindAsync_MultiPage_Should_Include_2021_Annual()
    {
        using var http = new HttpClient();
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64)");
        var source = new PublicReportPdfSource(http);
        var plan = ReportBatchDownloader.BuildPlan(DownloadPreset.Latest5Years, new DateTime(2026, 10, 24));
        Assert.Equal(2021, plan.Periods[0].Year);
        var found = await source.FindAsync("FPT", plan.Periods, CancellationToken.None);
        Assert.Contains(2021, found.Select(f => f.Period.Year));
    }
}
