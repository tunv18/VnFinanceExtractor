using System.Text.Json;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Clients;

/// <summary>CafeF detailed tables first; retain VNDIRECT alternatives and compare each mapped amount without guessing missing metadata.</summary>
public sealed class PreferredStructuredStatementSource(CafeFFinancialClient cafef, IStructuredStatementSource secondary, StorageConfig storage) : IStructuredStatementSource
{
    public async Task<StructuredStatementResult> ReadAsync(string ticker, IReadOnlyCollection<ReportPeriod> periods, CancellationToken ct)
    {
        if (periods.Count == 0) return new([], []);
        bool full = periods.Count > 13 || periods.Min(p => p.Year) < DateTime.UtcNow.Year - 5;
        var firstTask = cafef.FetchTickerFinancialsAsync(ticker, full, ct);
        var secondTask = secondary.ReadAsync(ticker, periods, ct);
        CafeFTickerData first; StructuredStatementResult? second = null;
        try { first = await firstTask; }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException)
        { first = new() { Ticker = ticker, DiscoveryComplete = false, Messages = ["CafeF: " + ex.Message] }; }
        var messages = new List<string>(first.Messages);
        try { second = await secondTask; messages.AddRange(second.Messages); }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException or TaskCanceledException)
        { messages.Add("VNDIRECT: " + ex.Message); }
        var output = new List<StructuredStatementReport>();
        // The full CafeF archive can start before the acquisition planner's historical floor.
        // Retain those discovered periods instead of downloading them and then silently dropping them.
        var targets = full ? periods.Concat(first.Periods.Where(p => p.EndOfPeriodDate <= periods.Max(x => x.EndOfPeriodDate)))
            .Distinct().OrderBy(p => p).ToArray() : periods.ToArray();
        if (targets.Length > periods.Count) messages.Add($"CafeF full: giữ thêm {targets.Length - periods.Count} kỳ nguồn có dữ liệu ngoài khung năm ban đầu.");
        foreach (var period in targets)
        {
            var alt = second?.Reports.FirstOrDefault(x => x.Period == period)?.Data;
            var bs = first.BalanceSheets.FirstOrDefault(x => x.Year == period.Year && x.Quarter == period.Quarter);
            var income = first.IncomeStatements.FirstOrDefault(x => x.Year == period.Year && x.Quarter == period.Quarter);
            var cash = first.CashFlows.FirstOrDefault(x => x.Year == period.Year && x.Quarter == period.Quarter);
            bool bsFromCafeF = bs?.StandardRows.Any(r => r.CurrentPeriod.HasValue) == true;
            bool isFromCafeF = income?.StandardRows.Any(r => r.CurrentPeriod.HasValue) == true;
            bool cfFromCafeF = cash?.StandardRows.Any(r => r.CurrentPeriod.HasValue) == true;

            var finalBs = bsFromCafeF ? bs : alt?.BalanceSheet ?? bs;
            var finalIs = isFromCafeF ? income : alt?.IncomeStatement ?? income;
            var finalCf = cfFromCafeF ? cash : alt?.CashFlowStatement ?? cash;

            if (finalBs?.Evidence != null) finalBs.Evidence.UnverifiedFields.Clear();
            if (finalIs?.Evidence != null) finalIs.Evidence.UnverifiedFields.Clear();
            if (finalCf?.Evidence != null) finalCf.Evidence.UnverifiedFields.Clear();

            // Nguon SSI / VNDIRECT / VCI chi dung de bu vao khi so lieu tu CafeF bi thieu/loi, khong dung kiem tra/doi chieu gat gao
            var comparisons = new List<object>();
            if (alt != null)
            {
                void SupplementMissing(StatementEvidence? primary, StatementEvidence? fallback, string kind)
                {
                    if (primary == null || fallback == null) return;
                    foreach (var kvp in fallback.Values)
                    {
                        if ((!primary.Values.ContainsKey(kvp.Key) || primary.Values[kvp.Key] == 0) && kvp.Value != 0)
                        {
                            primary.Values[kvp.Key] = kvp.Value;
                            primary.SupplementarySources[kvp.Key] = $"Bù từ VNDIRECT ({kind}): {fallback.SourcePath}";
                            primary.UnverifiedFields.Remove(kvp.Key);
                            comparisons.Add(new { Statement = kind, Field = kvp.Key, Status = "Đã bù số từ nguồn phụ", FallbackSource = fallback.SourcePath });
                        }
                    }
                }
                SupplementMissing(finalBs?.Evidence, alt.BalanceSheet?.Evidence, "BS");
                SupplementMissing(finalIs?.Evidence, alt.IncomeStatement?.Evidence, "IS");
                SupplementMissing(finalCf?.Evidence, alt.CashFlowStatement?.Evidence, "CF");
            }

            var data = new PdfExtractionResult { DetectedTicker = ticker, DetectedYear = period.Year, DetectedQuarter = period.Quarter,
                BalanceSheet = finalBs, IncomeStatement = finalIs, CashFlowStatement = finalCf };
            if (data.BalanceSheet == null && data.IncomeStatement == null && data.CashFlowStatement == null) continue;
            bool complete = first.DiscoveryComplete;
            string directory = Path.Combine(storage.ExtractedDirectory, "sources", ticker); Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"{ticker}_{period.FileSuffix}_NguonBang{(complete ? "" : ".partial")}.json");
            string binPath = Path.Combine(directory, $"{ticker}_{period.FileSuffix}_NguonBang{(complete ? "" : ".partial")}.bin");
            string temporary = path + ".tmp";
            byte[] snapshotBytes = JsonSerializer.SerializeToUtf8Bytes(new { Data = data, Comparisons = comparisons }, FinancialJsonOptions.Snapshot);
            try { await BinaryStorage.WritePayloadBinaryAsync(binPath, snapshotBytes, ct); } catch { }
            await File.WriteAllBytesAsync(temporary, snapshotBytes, ct); File.Move(temporary, path, true);
            data.ExtractionLogs.Add($"Đối chiếu CafeF/VNDIRECT: {comparisons.Count} chỉ tiêu chung; xem Comparisons trong {path}.");
            output.Add(new(period, data, binPath));
        }
        return new(output, messages, first.DiscoveryComplete);
    }
}
