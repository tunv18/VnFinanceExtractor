using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Storage;
using Xunit;

namespace VnFinanceExtractor.Tests;

public class DownloadVerificationTests
{
    [LiveSourceFact]
    public async Task Can_Find_And_Download_Real_Pdf_From_CafeF()
    {
        using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        http.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        var source = new PublicReportPdfSource(http);

        var periods = new[] { new ReportPeriod(2026, 1) };
        var reports = await source.FindAsync("FPT", periods, CancellationToken.None);

        Assert.NotEmpty(reports);
        var report = reports.First();
        Assert.Equal("FPT", report.Ticker);
        Assert.Equal(2026, report.Period.Year);
        Assert.Equal(1, report.Period.Quarter);

        var storage = StorageConfig.Default;
        string dir = storage.GetTickerDownloadsDirectory("FPT", quarterly: true);
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, $"FPT_BCTC_2026_Q1_HopNhat.pdf");

        await source.DownloadAsync(report, path, CancellationToken.None);

        Assert.True(File.Exists(path));
        Assert.True(new FileInfo(path).Length > 100_000); // PDF is ~2.7 MB
    }
}
