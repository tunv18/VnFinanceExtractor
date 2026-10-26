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
            var data = new PdfExtractionResult { DetectedTicker = ticker, DetectedYear = period.Year, DetectedQuarter = period.Quarter,
                // A missing semantic field must not discard the rest of a detailed CafeF table.
                BalanceSheet = bs?.StandardRows.Any(r => r.CurrentPeriod.HasValue) == true ? bs : alt?.BalanceSheet ?? bs,
                IncomeStatement = income?.StandardRows.Any(r => r.CurrentPeriod.HasValue) == true ? income : alt?.IncomeStatement ?? income,
                CashFlowStatement = cash?.StandardRows.Any(r => r.CurrentPeriod.HasValue) == true ? cash : alt?.CashFlowStatement ?? cash };
            if (data.BalanceSheet == null && data.IncomeStatement == null && data.CashFlowStatement == null) continue;
            var comparisons = new List<object>();
            foreach (var (left, right, kind) in new[] { (bs?.Evidence, alt?.BalanceSheet?.Evidence, "BS"), (income?.Evidence, alt?.IncomeStatement?.Evidence, "IS"), (cash?.Evidence, alt?.CashFlowStatement?.Evidence, "CF") })
            {
                if (left == null || right == null) continue;
                foreach (string field in left.Values.Keys.Intersect(right.Values.Keys))
                {
                    bool metadata = left.UnitMultiplier > 0 && right.UnitMultiplier > 0 && left.Scope is "Hợp nhất" or "Riêng lẻ"
                        && left.Scope == right.Scope && left.PeriodBasis != "Chưa xác minh" && left.PeriodBasis == right.PeriodBasis && left.ReportingFamily == right.ReportingFamily;
                    bool same = metadata ? left.Values[field] * left.UnitMultiplier == right.Values[field] * right.UnitMultiplier : left.Values[field] == right.Values[field];
                    string status = same ? metadata ? "Khớp số và metadata nguồn" : "Khớp số nguyên văn; còn thiếu metadata để xác minh" : "Khác số/cơ sở kỳ; không tự ghi đè";
                    comparisons.Add(new { Statement = kind, Field = field, CafeF = left.Values[field], Vndirect = right.Values[field], Status = status,
                        CafeFSource = left.SourcePath, VndirectSource = right.SourcePath });
                    // Independent matching facts can be accepted only when scope, unit, basis and form are explicit on both sources.
                    if (same && metadata)
                    {
                        var chosen = kind == "BS" ? data.BalanceSheet?.Evidence : kind == "IS" ? data.IncomeStatement?.Evidence : data.CashFlowStatement?.Evidence;
                        chosen?.UnverifiedFields.Remove(field);
                        if (chosen != null) chosen.SupplementarySources[field] = "CafeF + VNDIRECT: " + left.SourcePath + " | " + right.SourcePath;
                    }
                }
            }
            bool complete = first.DiscoveryComplete || second?.CompleteDiscovery == true;
            string directory = Path.Combine(storage.ExtractedDirectory, "sources", ticker); Directory.CreateDirectory(directory);
            string path = Path.Combine(directory, $"{ticker}_{period.FileSuffix}_NguonBang{(complete ? "" : ".partial")}.json");
            string temporary = path + ".tmp";
            await File.WriteAllTextAsync(temporary, JsonSerializer.Serialize(new { Data = data, Comparisons = comparisons }, FinancialJsonOptions.Snapshot), ct); File.Move(temporary, path, true);
            data.ExtractionLogs.Add($"Đối chiếu CafeF/VNDIRECT: {comparisons.Count} chỉ tiêu chung; xem Comparisons trong {path}.");
            output.Add(new(period, data, path));
        }
        return new(output, messages, first.DiscoveryComplete || second?.CompleteDiscovery == true);
    }
}
