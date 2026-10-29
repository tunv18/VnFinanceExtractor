using System.Globalization;
using System.Text;
using VnFinanceExtractor.Core.Analytics;
using System.IO.Compression;
using System.Text.Json;
using MiniExcelLibs;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Clients;

public sealed record SourceReference(string Provider, string Period, string Field, string ReportedValue, string Source, string Assessment);
public sealed record SourceCheckResult(string WorkbookPath, IReadOnlyList<SourceReference> References, IReadOnlyList<string> Messages)
{
    public IReadOnlyList<FinancialSupplement> VerifiedValues { get; init; } = [];
}

/// <summary>
/// Collects source evidence for reconciliation. Provider figures without verified scope/units/period basis
/// are never silently merged into PDF financial statements or substituted for locally calculated ratios.
/// </summary>
public sealed class SupplementalSourceClient(HttpClient http, StorageConfig storage)
{
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, SemaphoreSlim> Gates = new();
    public async Task<SourceCheckResult> CollectAsync(string ticker, CancellationToken ct = default)
    {
        var gate = Gates.GetOrAdd(Path.Combine(storage.ExtractedDirectory, ticker), _ => new(1, 1));
        await gate.WaitAsync(ct);
        try { return await CollectCoreAsync(ticker, ct); }
        finally { gate.Release(); }
    }

    private async Task<SourceCheckResult> CollectCoreAsync(string ticker, CancellationToken ct)
    {
        if (!System.Text.RegularExpressions.Regex.IsMatch(ticker, "^[A-Z0-9]{2,10}$")) throw new ArgumentException("Mã không hợp lệ.");
        string directory = Path.Combine(storage.ExtractedDirectory, "sources", ticker); Directory.CreateDirectory(directory);
        var providers = new[]
        {
            (Name: "SSI", Url: $"https://iboard-api.ssi.com.vn/statistics/company/ssmi/finance-indicator?symbol={ticker}&page=1&pageSize=100"),
            (Name: "VCI", Url: $"https://iq.vietcap.com.vn/api/iq-insight-service/v1/company/{ticker}/financial-statement?section=BALANCE_SHEET"),
            (Name: "VCI_INCOME", Url: $"https://iq.vietcap.com.vn/api/iq-insight-service/v1/company/{ticker}/financial-statement?section=INCOME_STATEMENT"),
            (Name: "VCI_CASHFLOW", Url: $"https://iq.vietcap.com.vn/api/iq-insight-service/v1/company/{ticker}/financial-statement?section=CASH_FLOW"),
            (Name: "VNDIRECT", Url: $"https://api-finfo.vndirect.com.vn/v4/financial_statements?sort=fiscalDate&size=100&q=code:{ticker}")
        };
        var verified = new System.Collections.Concurrent.ConcurrentBag<FinancialSupplement>();
        var results = await Task.WhenAll(providers.Select(async provider =>
        {
            var references = new List<SourceReference>();
            try
            {
                string path = Path.Combine(directory, provider.Name + ".json");
                string binPath = Path.Combine(directory, provider.Name + ".bin");
                string json;
                if (File.Exists(binPath) && File.GetLastWriteTimeUtc(binPath) > DateTime.UtcNow.AddHours(-6))
                {
                    byte[]? binData = await BinaryStorage.ReadPayloadBinaryAsync(binPath, ct);
                    json = binData != null ? Encoding.UTF8.GetString(binData) : await File.ReadAllTextAsync(path, ct);
                }
                else if (File.Exists(path) && File.GetLastWriteTimeUtc(path) > DateTime.UtcNow.AddHours(-6))
                    json = await File.ReadAllTextAsync(path, ct);
                else
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, provider.Url);
                    request.Headers.UserAgent.ParseAdd("VnFinanceExtractor/1.0");
                    request.Headers.TryAddWithoutValidation("Accept-Encoding", "gzip, deflate");
                    using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct); deadline.CancelAfter(TimeSpan.FromSeconds(20));
                    using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token);
                    response.EnsureSuccessStatusCode();
                    await using var rawStream = await response.Content.ReadAsStreamAsync(deadline.Token);
                    // VCI và một số nguồn trả về Gzip; tự giải nén nếu cần.
                    string? contentEncoding = response.Content.Headers.ContentEncoding.FirstOrDefault();
                    await using Stream input = contentEncoding != null && contentEncoding.Contains("gzip", StringComparison.OrdinalIgnoreCase)
                        ? new GZipStream(rawStream, CompressionMode.Decompress)
                        : rawStream;
                    using var buffer = new MemoryStream(); byte[] chunk = new byte[32768]; int read;
                    while ((read = await input.ReadAsync(chunk, deadline.Token)) > 0)
                    {
                        if (buffer.Length + read > 8 * 1024 * 1024) throw new InvalidDataException("Phản hồi nguồn vượt 8 MiB.");
                        buffer.Write(chunk, 0, read);
                    }
                    byte[] rawBytes = buffer.ToArray();
                    json = System.Text.Encoding.UTF8.GetString(rawBytes);
                    using var validate = JsonDocument.Parse(json);
                    try { await BinaryStorage.WritePayloadBinaryAsync(binPath, rawBytes, ct); } catch { }
                    string temporary = path + ".tmp"; await File.WriteAllTextAsync(temporary, json, ct); File.Move(temporary, path, true);
                }
                using var document = JsonDocument.Parse(json);
                foreach (var candidate in VerifiedSourceAdapter.Read(document.RootElement, ticker, provider.Name, provider.Url)) verified.Add(candidate);
                var root = document.RootElement;
                if (provider.Name == "SSI" && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
                {
                    // SSI: {"data":[{yearReport,lengthReport,revenue,profit,...}]}
                    foreach (var row in data.EnumerateArray())
                    {
                        string year = row.TryGetProperty("yearReport", out var y) ? y.ToString() : "Chưa xác minh";
                        string period = row.TryGetProperty("lengthReport", out var q) ? q.ToString() : "Chưa xác minh";
                        foreach (var field in row.EnumerateObject().Where(x => x.Name is not ("yearReport" or "lengthReport") && x.Value.ValueKind != JsonValueKind.Null))
                            references.Add(new(provider.Name, $"{year} / lengthReport={period}", field.Name, field.Value.ToString(), provider.Url,
                                "Số nguồn công bố để đối chiếu; chưa đủ đơn vị/phạm vi/cơ sở kỳ để tự bù. Chỉ số nguồn có thể khác công thức nội bộ."));
                    }
                }
                else if (provider.Name.StartsWith("VCI", StringComparison.Ordinal) && root.TryGetProperty("data", out var vciData))
                {
                    // VCI: {"data":{"years":[{organCode,ticker,yearReport,lengthReport,bsa1...bsa96,...}]}}
                    var years = vciData.ValueKind == JsonValueKind.Object && vciData.TryGetProperty("years", out var yr) ? yr
                              : vciData.ValueKind == JsonValueKind.Array ? vciData
                              : default;
                    if (years.ValueKind == JsonValueKind.Array)
                        foreach (var row in years.EnumerateArray())
                        {
                            string year = row.TryGetProperty("yearReport", out var y) ? y.ToString() : "Chưa xác minh";
                            string period = row.TryGetProperty("lengthReport", out var q) ? q.ToString() : "Chưa xác minh";
                            foreach (var field in row.EnumerateObject().Where(x => x.Name is not ("organCode" or "ticker" or "yearReport" or "lengthReport") && x.Value.ValueKind != JsonValueKind.Null))
                                references.Add(new(provider.Name, $"{year} / lengthReport={period}", field.Name, field.Value.ToString(), provider.Url,
                                    "Số nguồn VCI để đối chiếu BCĐKT; chưa xác minh đơn vị và phạm vi hợp nhất/riêng lẻ."));
                        }
                    else
                        references.Add(new(provider.Name, "Chưa chuẩn hóa", "VCI — cấu trúc JSON không nhận dạng được", path, provider.Url,
                            "Đã lưu bản gốc; kiểm tra file JSON để ánh xạ thủ công."));
                }
                else if (provider.Name == "VNDIRECT" && root.TryGetProperty("data", out var vnData) && vnData.ValueKind == JsonValueKind.Array)
                {
                    // VNDIRECT: {"data":[{code,itemCode,reportType,numericValue,fiscalDate,...}]}
                    foreach (var row in vnData.EnumerateArray())
                    {
                        string itemCode = row.TryGetProperty("itemCode", out var ic) ? ic.GetString() ?? "" : "";
                        string reportType = row.TryGetProperty("reportType", out var rt) ? rt.GetString() ?? "" : "";
                        string fiscalDate = row.TryGetProperty("fiscalDate", out var fd) ? fd.GetString() ?? "" : "";
                        string value = row.TryGetProperty("numericValue", out var nv) ? nv.ToString() : "";
                        if (!string.IsNullOrEmpty(itemCode) && !string.IsNullOrEmpty(value))
                            references.Add(new(provider.Name, $"{fiscalDate} / {reportType}", itemCode, value, provider.Url,
                                "Số nguồn VNDIRECT để đối chiếu; chưa xác minh đơn vị và phạm vi hợp nhất/riêng lẻ."));
                    }
                }
                else
                    references.Add(new(provider.Name, "Chưa chuẩn hóa", "Bản phản hồi nguồn", path, provider.Url,
                        "Đã lưu phản hồi gốc; chưa xác minh ánh xạ, đơn vị và phạm vi nên không tự bù vào BCTC."));
                return (Rows: references, Message: $"{provider.Name}: {references.Count} mục tham chiếu; bản gốc {path}");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or OperationCanceledException)
            { return (Rows: references, Message: $"{provider.Name}: chưa lấy được dữ liệu thật — {ex.Message}"); }
        }));
        var rows = results.SelectMany(x => x.Rows).ToList();
        var messages = results.Select(x => x.Message).Append("KBS/KBSV: chưa có endpoint BCTC và ánh xạ đã xác minh; chưa kích hoạt tự lấy số liệu.").ToList();
        var sheet = rows.Select((row, index) => new Dictionary<string, object>
        {
            ["STT"] = index + 1, ["Nguồn"] = row.Provider, ["Kỳ nguồn công bố"] = row.Period, ["Trường nguồn"] = row.Field,
            ["Giá trị gốc (chưa chuẩn hóa)"] = row.ReportedValue, ["URL"] = row.Source, ["Kiểm định"] = row.Assessment
        }).ToArray();
        string workbook = Path.Combine(directory, $"{ticker}_DoiChieu_Nguon.xlsx");
        await MiniExcel.SaveAsAsync(workbook, new Dictionary<string, object>
        {
            ["Du lieu tham chieu"] = sheet,
            ["Trang thai ket noi"] = messages.Select(message => new Dictionary<string, object> { ["Trạng thái"] = message }).ToArray()
        }, overwriteFile: true);
        DataExporter.PreserveExcelPrecision(workbook);
        return new(workbook, rows, messages) { VerifiedValues = verified.ToArray() };
    }
    public async Task<SourceCheckResult> ReconcileAsync(string ticker, SqliteDatabase database, CancellationToken ct = default)
    {
        var result = await CollectAsync(ticker, ct);
        var messages = result.Messages.ToList();
        int applied = 0;
        var current = await database.GetMarketSummaryItemsAsync(ticker: ticker);
        foreach (var candidate in result.VerifiedValues)
        {
            ct.ThrowIfCancellationRequested();
            var target = current.FirstOrDefault(x => x.Year == candidate.Year && x.Quarter == candidate.Quarter);
            if (target == null)
            {
                var expected = VnFinanceExtractor.Infrastructure.Services.ReportBatchDownloader.BuildPlan(
                    VnFinanceExtractor.Core.Domain.DownloadPreset.Recent8QAnd5Y, VnFinanceExtractor.Infrastructure.Services.FilingCalendar.VietnamNow).Periods;
                if (!expected.Contains(new(candidate.Year, candidate.Quarter))) continue;
                target = new() { Ticker = ticker, Year = candidate.Year, Quarter = candidate.Quarter };
                current.Add(target);
            }
            var property = typeof(VnFinanceExtractor.Core.Domain.MarketSummaryItem).GetProperty(candidate.Field)!;
            if (property.GetValue(target) != null) continue;
            try
            {
                await database.SaveSupplementsAsync([candidate]);
                FinancialSupplementMerger.Apply(target, candidate);
                applied++;
            }
            catch (ArgumentException ex) { messages.Add($"{candidate.Provider}/{candidate.Field}: {ex.Message}"); }
        }
        messages.Add($"Đã bù {applied} ô có đủ metadata. Số nguồn thiếu ánh xạ/đơn vị/phạm vi/kỳ vẫn là tham chiếu, không coi là đã bù.");
        return result with { Messages = messages };
    }

}
