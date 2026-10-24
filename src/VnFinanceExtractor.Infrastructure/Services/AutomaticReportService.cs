using System.Text.Json;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Services;

public sealed class AutomaticReportResult
{
    public int CheckedTickers { get; set; }
    public int DownloadedFiles { get; set; }
    public int ConvertedFiles { get; set; }
    public int FailedTickers { get; set; }
    public PdfDigitalizeResult LocalFiles { get; set; } = new();
    public List<string> Messages { get; } = [];
}

/// <summary>One shared PDF pipeline for manual updates and seasonal/late filing checks. Never uses sample API data.</summary>
public sealed class AutomaticReportService
{
    private readonly StorageConfig _storage;
    private readonly SqliteDatabase _db;
    private readonly PdfDigitalizer _digitalizer;
    private readonly IReportPdfSource _source;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string StampPath => Path.Combine(_storage.BaseDirectory, "pdf_scan_state.json");

    public AutomaticReportService(StorageConfig storage, SqliteDatabase db, PdfDigitalizer digitalizer, IReportPdfSource source)
        => (_storage, _db, _digitalizer, _source) = (storage, db, digitalizer, source);

    public async Task<AutomaticReportResult> RunAsync(DateTime asOf, DownloadPreset? manualPreset = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var result = new AutomaticReportResult { LocalFiles = await _digitalizer.ProcessAllDownloadsAsync(ct) };
            var expected = manualPreset.HasValue
                ? ReportBatchDownloader.BuildPlan(manualPreset.Value, asOf).Periods
                : FilingCalendar.AutomaticPeriods(asOf);
            var stamps = ReadStamps();
            foreach (string ticker in SymbolUniverse.Load(_storage).Tickers)
            {
                ct.ThrowIfCancellationRequested();
                var stored = await _db.GetStoredPeriodsAsync(ticker, pdfOnly: true);
                var missing = expected.Where(p => !stored.Contains(p)).ToArray();
                if (missing.Length == 0) continue;
                string key = ticker + ":" + string.Join(',', missing.Select(p => p.Code));
                if (!manualPreset.HasValue && stamps.TryGetValue(key, out var next) && next > asOf) continue;
                result.CheckedTickers++;
                try
                {
                    var reports = await _source.FindAsync(ticker, missing, ct);
                    foreach (var report in reports.Where(r => r.Ticker.Equals(ticker, StringComparison.OrdinalIgnoreCase) && missing.Contains(r.Period)))
                    {
                        string dir = _storage.GetTickerDownloadsDirectory(ticker, !report.Period.IsAnnual);
                        // Stable URL hash keeps separate/consolidated and amended attachments distinct.
                        string hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(report.Url.AbsoluteUri)))[..12];
                        string path = Path.Combine(dir, $"{ticker}_BCTC_{report.Period.FileSuffix}_{hash}.pdf");
                        if (!File.Exists(path))
                        {
                            await _source.DownloadAsync(report, path, ct);
                            result.DownloadedFiles++;
                        }
                        var converted = await _digitalizer.DigitalizeFileAsync(path, ct);
                        if (converted.IsDigitalized) result.ConvertedFiles++;
                        result.Messages.Add(converted.Message);
                    }
                    stamps[key] = asOf.Add(FilingCalendar.AutoScanInterval(asOf));
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is HttpRequestException or IOException or InvalidOperationException or TaskCanceledException)
                {
                    result.FailedTickers++;
                    result.Messages.Add($"[{ticker}] {ex.Message}");
                    // An unavailable provider is not evidence that a report does not exist.
                    stamps[key] = asOf.AddHours(1);
                }
                SaveStamps(stamps);
            }
            if (result.ConvertedFiles > 0 && !await _digitalizer.RefreshMasterWorkbookAsync(ct))
                result.Messages.Add("File tổng hợp chưa ghi được (có thể đang mở trong Excel); sẽ thử lại ở lượt quét sau.");
            return result;
        }
        finally { _gate.Release(); }
    }

    private Dictionary<string, DateTime> ReadStamps()
    {
        try { return File.Exists(StampPath) ? JsonSerializer.Deserialize<Dictionary<string, DateTime>>(File.ReadAllText(StampPath)) ?? [] : []; }
        catch (JsonException) { return []; }
    }

    private void SaveStamps(Dictionary<string, DateTime> stamps)
    {
        Directory.CreateDirectory(_storage.BaseDirectory);
        string temp = StampPath + ".tmp";
        File.WriteAllText(temp, JsonSerializer.Serialize(stamps));
        File.Move(temp, StampPath, true);
    }
}
