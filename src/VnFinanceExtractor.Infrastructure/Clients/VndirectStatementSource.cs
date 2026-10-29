using System.Globalization;
using System.Text;
using System.Text.Json;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Clients;

public sealed record StructuredStatementReport(ReportPeriod Period, PdfExtractionResult Data, string SourceFile);
public sealed record StructuredStatementResult(IReadOnlyList<StructuredStatementReport> Reports, IReadOnlyList<string> Messages, bool CompleteDiscovery = true);
public interface IStructuredStatementSource
{
    Task<StructuredStatementResult> ReadAsync(string ticker, IReadOnlyCollection<ReportPeriod> periods, CancellationToken ct);
}

/// <summary>Downloads the provider's primary financial tables, including unmapped rows. Ambiguous scope/basis stays pending.</summary>
public sealed class VndirectStatementSource(HttpClient http, StorageConfig storage) : IStructuredStatementSource
{
    private const string Endpoint = "https://api-finfo.vndirect.com.vn/v4/";
    private static readonly SemaphoreSlim CatalogGate = new(1, 1);
    private static readonly Dictionary<string, (DateTime Stamp, List<JsonElement> Rows)> CatalogCache = new();
    public async Task<StructuredStatementResult> ReadAsync(string ticker, IReadOnlyCollection<ReportPeriod> periods, CancellationToken ct)
    {
        if (periods.Count == 0) return new([], []);
        if (!System.Text.RegularExpressions.Regex.IsMatch(ticker, "^[A-Z0-9]{2,10}$")) throw new ArgumentException("Mã không hợp lệ.");
        string directory = Path.Combine(storage.ExtractedDirectory, "sources", ticker); Directory.CreateDirectory(directory);
        var messages = new List<string>();
        string catalogPath = Path.Combine(storage.ExtractedDirectory, "sources", "vndirect_financial_models.json");
        string catalogBinPath = Path.Combine(storage.ExtractedDirectory, "sources", "vndirect_financial_models.bin");
        List<JsonElement> catalog;
        await CatalogGate.WaitAsync(ct);
        try
        {
            if (File.Exists(catalogBinPath) && File.GetLastWriteTimeUtc(catalogBinPath) > DateTime.UtcNow.AddDays(-7))
            {
                byte[]? binBytes = await BinaryStorage.ReadPayloadBinaryAsync(catalogBinPath, ct);
                if (binBytes != null && binBytes.Length > 0) catalog = JsonSerializer.Deserialize<List<JsonElement>>(binBytes) ?? [];
                else catalog = [];
            }
            else if (File.Exists(catalogPath) && File.GetLastWriteTimeUtc(catalogPath) > DateTime.UtcNow.AddDays(-7))
            {
                if (CatalogCache.TryGetValue(catalogPath, out var cache) && cache.Stamp == File.GetLastWriteTimeUtc(catalogPath)) catalog = cache.Rows;
                else catalog = JsonSerializer.Deserialize<List<JsonElement>>(await File.ReadAllTextAsync(catalogPath, ct)) ?? [];
                try { await BinaryStorage.WritePayloadBinaryAsync(catalogBinPath, JsonSerializer.SerializeToUtf8Bytes(catalog), ct); } catch { }
            }
            else
            {
                catalog = await ReadPagesAsync(Endpoint + "financial_models?sort=modelType:asc,itemCode:asc&size=1000", ct);
                byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(catalog);
                try { await BinaryStorage.WritePayloadBinaryAsync(catalogBinPath, bytes, ct); } catch { }
                await WriteAtomicAsync(catalogPath, Encoding.UTF8.GetString(bytes), ct);
            }
            CatalogCache[catalogPath] = (File.GetLastWriteTimeUtc(catalogPath), catalog);
        }
        finally { CatalogGate.Release(); }
        if (catalog.Count == 0) throw new InvalidDataException("Danh mục biểu mẫu nguồn trống; không suy thành 0 báo cáo.");
        string from = $"{periods.Min(p => p.Year):0000}-01-01", to = periods.Max(p => p.EndOfPeriodDate).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        string query = $"code:{ticker}~reportType:QUARTER,ANNUAL~fiscalDate:gte:{from}~fiscalDate:lte:{to}";
        string url = Endpoint + "financial_statements?sort=fiscalDate:desc,reportType:asc,modelType:asc,itemCode:asc&size=1000&q=" + Uri.EscapeDataString(query);
        string statePath = Path.Combine(directory, $"vndirect_{from}_{to}_state.json");
        DateTime sessionStart = DateTime.UtcNow;
        bool resume = false;
        try
        {
            if (File.Exists(statePath))
            {
                using var state = JsonDocument.Parse(await File.ReadAllTextAsync(statePath, ct));
                DateTime priorStart = state.RootElement.GetProperty("StartedAtUtc").GetDateTime();
                resume = !state.RootElement.GetProperty("Completed").GetBoolean() && priorStart > DateTime.UtcNow.AddHours(-6);
                if (resume) sessionStart = priorStart;
            }
        }
        catch (Exception ex) when (ex is IOException or JsonException or KeyNotFoundException) { resume = false; }
        await WriteAtomicAsync(statePath, JsonSerializer.Serialize(new { StartedAtUtc = sessionStart, Completed = false }), ct);
        string PagePath(int page) => Path.Combine(directory, $"vndirect_{from}_{to}_page{page:000}.json");
        string? CachedPage(int page)
        {
            if (!resume || !File.Exists(PagePath(page)) || File.GetLastWriteTimeUtc(PagePath(page)) < sessionStart) return null;
            try { string json = File.ReadAllText(PagePath(page)); using var validate = JsonDocument.Parse(json); return json; }
            catch (Exception ex) when (ex is IOException or JsonException) { return null; }
        }
        // Resume only incomplete runs. Completed runs recheck live source pages on the next explicit update.
        var rows = await ReadPagesAsync(url, ct, async (page, json) => await WriteAtomicAsync(PagePath(page), json, ct), messages, CachedPage);
        bool completeDiscovery = messages.Count == 0;
        await WriteAtomicAsync(statePath, JsonSerializer.Serialize(new { StartedAtUtc = sessionStart, Completed = completeDiscovery }), ct);
        var reports = Parse(ticker, periods, rows, catalog, url);
        var saved = new List<StructuredStatementReport>();
        foreach (var report in reports)
        {
            string path = Path.Combine(directory, $"{ticker}_{report.DetectedYear}_{report.DetectedQuarter}_VNDIRECT{(completeDiscovery ? "" : ".partial")}.json");
            string binPath = Path.Combine(directory, $"{ticker}_{report.DetectedYear}_{report.DetectedQuarter}_VNDIRECT{(completeDiscovery ? "" : ".partial")}.bin");
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(report, FinancialJsonOptions.Snapshot);
            try { await BinaryStorage.WritePayloadBinaryAsync(binPath, bytes, ct); } catch { }
            await WriteAtomicAsync(path, Encoding.UTF8.GetString(bytes), ct);
            saved.Add(new(new(report.DetectedYear, report.DetectedQuarter), report, binPath));
        }
        messages.Add($"VNDIRECT: đã lấy {saved.Count}/{periods.Count} kỳ có dữ liệu bảng. Nguồn chưa khai báo đầy đủ phạm vi/đơn vị/cơ sở cột: giữ số nguyên văn và trạng thái chưa xác minh; chưa tự dùng để tính tỷ số.");
        return new(saved, messages, completeDiscovery);
    }

    public static List<PdfExtractionResult> Parse(string ticker, IReadOnlyCollection<ReportPeriod> requested,
        IEnumerable<JsonElement> rawRows, IEnumerable<JsonElement> catalog, string source)
    {
        static string Text(JsonElement r, string key) => r.TryGetProperty(key, out var v) ? v.ToString() : "";
        static int? Int(JsonElement r, string key) => r.TryGetProperty(key, out var v) && decimal.TryParse(v.ToString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var n)
            && n == decimal.Truncate(n) && n is >= int.MinValue and <= int.MaxValue ? (int)n : null;
        var definitions = catalog.Where(r => Int(r, "modelType").HasValue && Int(r, "itemCode").HasValue)
            .GroupBy(r => (Model: Int(r, "modelType")!.Value, Item: Int(r, "itemCode")!.Value)).ToDictionary(g => g.Key, g => g.First());
        var selected = rawRows.Where(r => Text(r, "code").Equals(ticker, StringComparison.OrdinalIgnoreCase)
            && Text(r, "reportType") is "QUARTER" or "ANNUAL").ToArray();
        var result = new List<PdfExtractionResult>();
        foreach (var period in requested)
        {
            var data = new PdfExtractionResult { FilePath = source, DetectedTicker = ticker, DetectedYear = period.Year, DetectedQuarter = period.Quarter };
            var candidates = selected.Where(r => Text(r, "fiscalDate") == period.EndOfPeriodDate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                && Text(r, "reportType") == (period.IsAnnual ? "ANNUAL" : "QUARTER"))
                .Where(r => Int(r, "modelType").HasValue && Int(r, "itemCode").HasValue)
                .GroupBy(r => Int(r, "modelType")!.Value).ToArray();
            foreach (string statement in new[] { "BS", "IS", "CF" })
            {
                string kind = statement == "BS" ? "BALANCESHEET" : statement == "IS" ? "INCOME" : "CASHFLOW";
                var models = candidates.Where(g => definitions.Any(d => d.Key.Model == g.Key && Text(d.Value, "modelTypeName") == kind));
                // Select one provider model per table. Never merge "WEB" summaries with full models by row position.
                var model = models.OrderByDescending(g => g.Count()).ThenBy(g => g.Key).FirstOrDefault();
                if (model == null) continue;
                var firstDefinition = definitions.First(d => d.Key.Model == model.Key).Value;
                var family = Text(firstDefinition, "companyForm") switch { "NON_FINANCE" => FinancialReportingFamily.Corporate,
                    "BANK" => FinancialReportingFamily.CreditInstitution, "SECURITIES" => FinancialReportingFamily.Securities,
                    "INSURANCE" => FinancialReportingFamily.Insurance, _ => FinancialReportingFamily.Unknown };
                var proof = new StatementEvidence { ExtractionVersion = "structured-v1", SourcePath = source, ReportingFamily = family, SourceColumnHeaders = ["numericValue — kỳ yêu cầu theo nguồn"],
                    Scope = "Chưa xác minh", Unit = "Theo nguồn VNDIRECT — chưa xác minh", PeriodBasis = period.IsAnnual ? "Năm" : "Chưa xác minh" };
                object target = statement == "BS" ? new BalanceSheet { Ticker = ticker, Year = period.Year, Quarter = period.Quarter, Evidence = proof }
                    : statement == "IS" ? new IncomeStatement { Ticker = ticker, Year = period.Year, Quarter = period.Quarter, Evidence = proof }
                    : new CashFlowStatement { Ticker = ticker, Year = period.Year, Quarter = period.Quarter, Evidence = proof };
                var table = new List<BctcStandardRow>();
                foreach (var group in model.GroupBy(r => Int(r, "itemCode")!.Value)
                    .OrderBy(g => definitions.TryGetValue((model.Key, g.Key), out var def) && def.TryGetProperty("displayOrder", out var o) && o.TryGetDecimal(out var order) ? order : g.Key))
                {
                    var record = group.OrderByDescending(r => Text(r, "modifiedDate")).First();
                    definitions.TryGetValue((model.Key, group.Key), out var definition);
                    string label = definition.ValueKind == JsonValueKind.Object ? Text(definition, "itemVnName") : "Chỉ tiêu nguồn chưa có nhãn " + group.Key;
                    decimal? value = record.TryGetProperty("numericValue", out var number) && number.ValueKind == JsonValueKind.Number && number.TryGetDecimal(out var amount) ? amount : null;
                    var row = new BctcStandardRow { RowIndex = table.Count + 1, ItemCode = "VND:" + group.Key, ItemName = label, ReportType = statement,
                        CurrentPeriod = value, SourceColumns = [value], RequiresReview = true, SourceText = record.GetRawText(), SourceCells = [label, group.Key.ToString(), number.ToString()] };
                    table.Add(row);
                    var field = FinancialStatementMapping.Find(statement, label, family);
                    if (field == null || !value.HasValue || proof.Fields.Contains(field.Field)) continue;
                    proof.Fields.Add(field.Field); proof.Values[field.Field] = value.Value; proof.FieldCodes[field.Field] = row.ItemCode;
                    target.GetType().GetProperty(field.Field)?.SetValue(target, value.Value);
                }
                proof.Rows = table;
                if (target is BalanceSheet bs) { bs.StandardRows = table; data.BalanceSheet = bs; }
                if (target is IncomeStatement income) { income.StandardRows = table; data.IncomeStatement = income; }
                if (target is CashFlowStatement cash) { cash.StandardRows = table; data.CashFlowStatement = cash; }
            }
            if (data.BalanceSheet != null || data.IncomeStatement != null || data.CashFlowStatement != null) result.Add(data);
        }
        return result;
    }

    private async Task<List<JsonElement>> ReadPagesAsync(string url, CancellationToken ct, Func<int, string, Task>? checkpoint = null, List<string>? warnings = null, Func<int, string?>? cachedPage = null)
    {
        var result = new List<JsonElement>(); var seen = new HashSet<string>();
        for (int page = 1; page <= 200; page++)
        {
            try
            {
                string? json = cachedPage?.Invoke(page);
                if (json == null)
                {
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(25));
                    using var response = await http.GetAsync(url + "&page=" + page, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                    response.EnsureSuccessStatusCode();
                    await using var input = await response.Content.ReadAsStreamAsync(deadline.Token);
                    using var buffer = new MemoryStream(); byte[] chunk = new byte[32768]; int read;
                    while ((read = await input.ReadAsync(chunk, deadline.Token)) > 0)
                    { if (buffer.Length + read > 16 * 1024 * 1024) throw new InvalidDataException("Trang nguồn vượt 16 MiB."); buffer.Write(chunk, 0, read); }
                    json = System.Text.Encoding.UTF8.GetString(buffer.ToArray());
                }
                using var doc = JsonDocument.Parse(json);
                if (!doc.RootElement.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array) throw new InvalidDataException("Nguồn không trả mảng dữ liệu; không coi là 0 báo cáo.");
                if (data.GetArrayLength() == 0) break;
                string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(data.GetRawText())));
                if (!seen.Add(fingerprint)) throw new InvalidDataException("Nguồn lặp lại trang; chưa lấy hết lịch sử.");
                if (checkpoint != null) await checkpoint(page, json);
                result.AddRange(data.EnumerateArray().Select(x => x.Clone()));
                if (doc.RootElement.TryGetProperty("totalPages", out var pages) && pages.TryGetInt32(out int total) && total > 0 && page >= total) break;
                if (page == 200) throw new InvalidDataException("Vượt 200 trang; chưa xác nhận lịch sử đầy đủ.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (warnings != null && (ex is HttpRequestException or IOException or JsonException or TaskCanceledException))
            { warnings!.Add($"VNDIRECT trang {page}: {ex.Message}; giữ các dòng đã nhận, không đánh dấu lịch sử hoàn tất."); break; }
        }
        return result;
    }
    private static async Task WriteAtomicAsync(string path, string contents, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!); string temporary = path + ".tmp";
        await File.WriteAllTextAsync(temporary, contents, ct); File.Move(temporary, path, true);
    }
}
