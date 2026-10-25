using VnFinanceExtractor.Core.Runtime;
using System.Globalization;
using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Clients;

public sealed record ReportPdf(
    string Ticker,
    ReportPeriod Period,
    Uri Url,
    string Title,
    string Source,
    string ReportType = "",
    int Priority = 0,
    DateTimeOffset? PublishedAt = null);

public interface IReportPdfSource
{
    Task<IReadOnlyList<ReportPdf>> FindAsync(string ticker, IReadOnlyCollection<ReportPeriod> periods, CancellationToken ct);
    Task DownloadAsync(ReportPdf report, string destination, CancellationToken ct);
}

/// <summary>
/// Tải trực tiếp PDF BCTC từ API CafeF CBTT (ajaxcongbothongtin.ashx) — không đi qua trang tin tức.
/// Chuẩn hóa theo tiêu chuẩn tài chính và thư viện vnquant:
/// - Ưu tiên tuyệt đối BCTC HỢP NHẤT (HK > HS > H) trước BCTC Công ty mẹ (MK > MS > M).
/// - Mỗi kỳ báo cáo chỉ chọn DUY NHẤT 1 bản báo cáo chuẩn nhất có giá trị pháp lý cao nhất (Kiểm toán > Soát xét > Tự lập).
/// - Tránh tình trạng tải đè bản riêng lẻ lên bản hợp nhất hoặc tải nhầm file giải trình.
/// </summary>
public sealed record DownloadTransfer(string Ticker, string FilePath, long Bytes, long? TotalBytes, bool Resuming);
public interface IDownloadProgressSource { event Action<DownloadTransfer>? TransferProgress; }

public interface IReportDiscoveryDiagnostics
{
    IReadOnlyList<string> GetDiscoveryWarnings(string ticker);
}

public sealed class PublicReportPdfSource : IReportPdfSource, IDownloadProgressSource, IReportDiscoveryDiagnostics
{
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, IReadOnlyList<string>> _discoveryWarnings = new(StringComparer.OrdinalIgnoreCase);
    public IReadOnlyList<string> GetDiscoveryWarnings(string ticker) => _discoveryWarnings.GetValueOrDefault(ticker) ?? [];
    public event Action<DownloadTransfer>? TransferProgress;
    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DownloadLocks = new(StringComparer.OrdinalIgnoreCase);
    private sealed record ResumeMetadata(string Url, string? ETag, DateTimeOffset? LastModified, long? Length);
    private readonly ConcurrentDictionary<string, (DateTime Expires, IReadOnlyList<ReportPdf> Reports)> _discoveryCache = new();
    private readonly SemaphoreSlim _discoveryGate = new(ProcessingParallelism.Current.DownloadWorkers, ProcessingParallelism.Current.DownloadWorkers);

    // API chính: danh sách BCTC có LinkFile trực tiếp
    private const string CafefBctcApi = "https://cafef.vn/du-lieu/ajax/ajaxcongbothongtin.ashx";
    private const string CafefCdn = "https://cafefnew.mediacdn.vn/";

    private static readonly Regex Anchors = new("<a\\b[^>]*href\\s*=\\s*['\"](?<url>[^'\"]+)['\"][^>]*>(?<text>.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex Tags = new("<[^>]+>", RegexOptions.Singleline);

    public PublicReportPdfSource(HttpClient http) => _http = http;

    public async Task<IReadOnlyList<ReportPdf>> FindAsync(string ticker, IReadOnlyCollection<ReportPeriod> periods, CancellationToken ct)
    {
        ticker = ticker.Trim().ToUpperInvariant();
        string key = ticker + ":" + string.Join(',', periods.OrderBy(p => p.SortKey).Select(p => p.Code));
        if (_discoveryCache.TryGetValue(key, out var cached) && cached.Expires > DateTime.UtcNow) return cached.Reports;
        await _discoveryGate.WaitAsync(ct);
        try
        {
            if (_discoveryCache.TryGetValue(key, out cached) && cached.Expires > DateTime.UtcNow) return cached.Reports;
            var found = await FindCoreAsync(ticker, periods, ct);
            if (_discoveryCache.Count > 256) _discoveryCache.Clear();
            if (GetDiscoveryWarnings(ticker).Count == 0)
                _discoveryCache[key] = (DateTime.UtcNow.AddMinutes(found.Count > 0 ? 5 : 1), found);
            return found;
        }
        finally { _discoveryGate.Release(); }
    }

    private async Task<IReadOnlyList<ReportPdf>> FindCoreAsync(string ticker, IReadOnlyCollection<ReportPeriod> periods, CancellationToken ct)
    {
        if (periods.Count == 0) return [];
        if (!Regex.IsMatch(ticker, "^[A-Z0-9]{2,10}$")) throw new ArgumentException("Mã cổ phiếu không hợp lệ.", nameof(ticker));

        var reports = new List<ReportPdf>();
        var failures = new List<string>();

        // ── Nguồn chính: CafeF CBTT API (trả về LinkFile trực tiếp, lọc ưu tiên Hợp nhất) ──
        try
        {
            reports.AddRange(await FetchCafefBctcAsync(ticker, periods, failures, ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or InvalidDataException)
        {
            failures.Add($"CafeF BCTC API: {ex.GetType().Name} — {ex.Message}");
        }

        _discoveryWarnings[ticker] = failures.ToArray();
        if (failures.Count > 0 && reports.Count == 0) throw new HttpRequestException(string.Join("; ", failures));

        // Mỗi kỳ chỉ lấy 1 bản tốt nhất theo độ ưu tiên (nếu không tìm thấy thì trả về danh sách rỗng, không ném lỗi giả)
        return reports
            .GroupBy(r => r.Period)
            .Select(g => g.OrderByDescending(r => r.Priority).ThenByDescending(r => r.PublishedAt).First())
            .ToList();
    }

    /// <summary>
    /// Điểm ưu tiên của BCTC (càng cao càng có giá trị pháp lý và chuẩn mực kế toán):
    /// - HK: Hợp nhất kiểm toán (100)
    /// - HS: Hợp nhất soát xét (90)
    /// - H: Hợp nhất tự lập (80)
    /// - MK: Công ty mẹ kiểm toán (50)
    /// - MS: Công ty mẹ soát xét (40)
    /// - M: Công ty mẹ tự lập (30)
    /// </summary>
    public static int CalculatePriority(string reportType, string title)
    {
        string rt = (reportType ?? "").Trim().ToUpperInvariant();
        string t = (title ?? "").ToLowerInvariant();

        // Ưu tiên BCTC Hợp nhất
        if (rt == "HK") return 100;
        if (rt == "HS") return 90;
        if (rt == "H") return 80;

        if (t.Contains("hợp nhất") || t.Contains("hop nhat"))
        {
            if (t.Contains("kiểm toán") || t.Contains("kiem toan")) return 95;
            if (t.Contains("soát xét") || t.Contains("soat xet")) return 85;
            return 75;
        }

        // BCTC Công ty mẹ / Riêng lẻ
        if (rt == "MK") return 50;
        if (rt == "MS") return 40;
        if (rt == "M") return 30;

        if (t.Contains("kiểm toán") || t.Contains("kiem toan")) return 45;
        if (t.Contains("soát xét") || t.Contains("soat xet")) return 35;

        return 10;
    }

    /// <summary>
    /// Gọi API CafeF CBTT (ajaxcongbothongtin.ashx) để lấy danh sách BCTC và LinkFile trực tiếp.
    /// Quarter=5 trong API CafeF tương đương với báo cáo năm (quarter=0 trong hệ thống này).
    /// </summary>
    private async Task<List<ReportPdf>> FetchCafefBctcAsync(
        string ticker, IReadOnlyCollection<ReportPeriod> periods, List<string> warnings, CancellationToken ct)
    {
        var rawCandidates = new List<ReportPdf>();
        var fingerprints = new HashSet<string>(StringComparer.Ordinal);
        const int pageSize = 100, maxPages = 50;
        for (int page = 1; page <= maxPages; page++)
        {
            ct.ThrowIfCancellationRequested();
            string url = $"{CafefBctcApi}?symbol={Uri.EscapeDataString(ticker)}&pageindex={page}&pagesize={pageSize}&reporttype=&startdate=&enddate=&center=0";
            try
            {
                string json = await ReadDiscoveryPageAsync(url, ct);
                var parsed = ParseCafefPage(json, ticker);
                if (parsed.EntryCount == 0) break;
                if (!fingerprints.Add(parsed.Fingerprint))
                {
                    warnings.Add($"CafeF lặp lại trang {page}; chưa xác nhận đã quét hết lịch sử.");
                    break;
                }
                rawCandidates.AddRange(parsed.Reports.Where(r => periods.Contains(r.Period)));
                // Publication order is not fiscal order: amended old reports may appear first.
                // Do not stop merely because one page contains old fiscal years.
                // Read the remaining pages too: a better audited/consolidated revision can be published later.
                if (parsed.TotalCount is > 0 && page * pageSize >= parsed.TotalCount && parsed.EntryCount < pageSize) break;
                if (page == maxPages) warnings.Add("CafeF chạm giới hạn 50 trang; lịch sử chưa được xác nhận đầy đủ.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or InvalidDataException)
            {
                // Retain reports already found on earlier pages instead of returning an artificial zero.
                warnings.Add($"CafeF trang {page}: {ex.Message}; giữ {rawCandidates.Select(r => r.Period).Distinct().Count()} kỳ đã tìm được, các kỳ còn lại chưa xác minh.");
                break;
            }
        }
        return rawCandidates.GroupBy(r => r.Period)
            .Select(g => g.OrderByDescending(r => r.Priority).ThenByDescending(r => r.PublishedAt).First()).ToList();
    }

    private async Task<string> ReadDiscoveryPageAsync(string url, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url);
                request.Headers.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) VnFinance/1.0");
                request.Headers.Accept.ParseAdd("application/json");
                using var response = await _http.SendAsync(request, ct);
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadAsStringAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (attempt < 2 && (ex is TaskCanceledException || ex is HttpRequestException http &&
                (!http.StatusCode.HasValue || http.StatusCode == HttpStatusCode.TooManyRequests || (int)http.StatusCode.Value >= 500)))
            { await Task.Delay(TimeSpan.FromMilliseconds(500 * (attempt + 1)), ct); }
        }
    }

    public sealed record CafefDiscoveryPage(IReadOnlyList<ReportPdf> Reports, int EntryCount, int? TotalCount, string Fingerprint);

    /// <summary>Parse disclosure metadata only. Lnstctm/Lnstctm2 are not statement amounts and are never imported.</summary>
    public static CafefDiscoveryPage ParseCafefPage(string json, string ticker)
    {
        using var document = JsonDocument.Parse(json);
        static JsonElement Property(JsonElement value, string name) => value.ValueKind == JsonValueKind.Object
            ? value.EnumerateObject().FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).Value : default;
        static string Text(JsonElement value) => value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined ? "" : value.ToString();
        static int? Number(JsonElement value) => int.TryParse(Text(value), NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) ? n : null;
        var root = document.RootElement;
        string success = Text(Property(root, "Success"));
        if (success.Equals("false", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("CafeF báo không thành công: " + Text(Property(root, "Message")));
        var data = Property(root, "Data");
        // Some deployments encode Data as a JSON string.
        using var nested = data.ValueKind == JsonValueKind.String ? JsonDocument.Parse(data.GetString()!) : null;
        if (nested != null) data = nested.RootElement;
        var list = Property(data, "BctcList");
        if (list.ValueKind != JsonValueKind.Array) throw new InvalidDataException("CafeF không trả danh sách BctcList hợp lệ; không coi đây là 0 báo cáo.");
        var reports = new List<ReportPdf>();
        foreach (var entry in list.EnumerateArray())
        {
            if (entry.ValueKind != JsonValueKind.Object) continue;
            string symbol = Text(Property(entry, "Symbol"));
            if (symbol.Length > 0 && !symbol.Equals(ticker, StringComparison.OrdinalIgnoreCase)) continue;
            int? year = Number(Property(entry, "Year")), apiQuarter = Number(Property(entry, "Quarter"));
            if (year is not (>= 2000 and <= 2100) || apiQuarter is not (>= 0 and <= 5)) continue;
            string content = Text(Property(entry, "Content")), reportType = Text(Property(entry, "ReportType")).Trim().ToUpperInvariant();
            string normalized = VnFinanceExtractor.Infrastructure.Parsers.PdfFinancialParser.RemoveDiacritics(content).ToUpperInvariant();
            // A missing/invalid quarter must not silently become the annual report.
            if (apiQuarter == 0 && (normalized.Contains("QUY") || normalized.Contains("BAN NIEN") || !normalized.Contains("NAM"))) continue;
            int quarter = apiQuarter == 5 ? 0 : apiQuarter.Value;
            var period = new ReportPeriod(year.Value, quarter);
            Uri? uri = BuildCafefPdfUri(Text(Property(entry, "LinkFile")));
            if (uri == null || normalized.Contains("GIAI TRINH") && !normalized.Contains("BAO CAO TAI CHINH") && !normalized.Contains("BCTC")) continue;
            string title = content.Length > 0 ? content : $"BCTC {period.Label}";
            DateTimeOffset? published = null;
            var milliseconds = Regex.Match(Text(Property(entry, "CreateDate")), @"/Date\((?<ms>-?\d+)(?:[+-]\d+)?\)/");
            if (milliseconds.Success && long.TryParse(milliseconds.Groups["ms"].Value, out long ms) && ms is >= -62135596800000 and <= 253402300799999)
                published = DateTimeOffset.FromUnixTimeMilliseconds(ms);
            reports.Add(new(ticker, period, uri, title, $"CafeF-CBTT[{reportType}]", reportType, CalculatePriority(reportType, title), published));
        }
        string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(list.GetRawText())));
        return new(reports, list.GetArrayLength(), Number(Property(data, "Count")), fingerprint);
    }

    /// <summary>
    /// Chuyển LinkFile (từ API CafeF) thành URL CDN đầy đủ.
    /// Logic theo hàm getDownloadUrl() trên trang CafeF.
    /// </summary>
    private static Uri? BuildCafefPdfUri(string linkFile)
    {
        string v = linkFile.Trim();
        if (string.IsNullOrEmpty(v)) return null;

        string fullUrl;
        int idx = v.IndexOf("cafefnew.mediacdn.vn/", StringComparison.OrdinalIgnoreCase);
        if (idx >= 0)
        {
            fullUrl = "https://" + v[idx..];
        }
        else if ((idx = v.IndexOf("cafef1.mediacdn.vn/", StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            fullUrl = "https://" + v[idx..];
        }
        else if (v.StartsWith("http://", StringComparison.OrdinalIgnoreCase) || v.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            fullUrl = v.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                ? "https://" + v[7..]
                : v;
        }
        else if (v.StartsWith("//", StringComparison.OrdinalIgnoreCase))
        {
            fullUrl = "https:" + v;
        }
        else
        {
            fullUrl = CafefCdn + v.TrimStart('/');
        }

        return Uri.TryCreate(fullUrl, UriKind.Absolute, out var uri)
               && uri.Scheme == "https"
               && uri.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase)
            ? uri : null;
    }

    // ── Hàm hỗ trợ chung (dùng cho Vietstock và parse HTML) ──

    public static IReadOnlyList<ReportPdf> ParseLinks(string html, Uri page, string ticker)
    {
        var reports = new List<ReportPdf>();
        foreach (Match match in Anchors.Matches(html))
        {
            if (!Uri.TryCreate(page, WebUtility.HtmlDecode(match.Groups["url"].Value), out var uri) || !IsPdf(uri)) continue;
            string title = WebUtility.HtmlDecode(Tags.Replace(match.Groups["text"].Value, " ")).Trim();
            string label = title + " " + Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
            if (TryReadPeriod(label, out var period))
            {
                int priority = CalculatePriority("", title);
                reports.Add(new ReportPdf(ticker, period, uri, title, page.Host, "", priority));
            }
        }
        return reports;
    }

    private static bool IsPdf(Uri uri) => uri.Scheme == "https" && uri.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

    public static bool TryReadPeriod(string label, out ReportPeriod period)
    {
        string text = new string(label.Normalize(NormalizationForm.FormD).Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark).ToArray())
            .ToUpperInvariant().Replace('Đ', 'D').Replace('_', ' ');
        period = default;
        if (text.Contains("HOP DONG") || text.Contains("LUA CHON DON VI") || text.Contains("GIA HAN")) return false;
        if (!text.Contains("BCTC") && !text.Contains("BAO CAO TAI CHINH")) return false;
        var years = Regex.Matches(text, @"(?<!\d)(20\d{2})(?!\d)").Select(m => int.Parse(m.Value)).Distinct().ToArray();
        if (years.Length != 1) return false;
        var quarter = Regex.Match(text, @"(?:QUY|Q)\s*[.\-]?\s*(IV|III|II|I|[1-4])(?=\W|20\d{2}|$)");
        int q;
        if (quarter.Success) q = quarter.Groups[1].Value switch { "I" => 1, "II" => 2, "III" => 3, "IV" => 4, var number => int.Parse(number) };
        else if (text.Contains("BAN NIEN") || Regex.IsMatch(text, @"\b6\s*THANG")) q = 2;
        else if (Regex.IsMatch(text, @"\b9\s*THANG")) q = 3;
        else if (text.Contains("NAM") || text.Contains("KIEM TOAN")) q = 0;
        else return false;
        period = new ReportPeriod(years[0], q);
        return true;
    }

    public async Task DownloadAsync(ReportPdf report, string destination, CancellationToken ct)
    {
        var gate = DownloadLocks.GetOrAdd(Path.GetFullPath(destination), _ => new(1, 1));
        await gate.WaitAsync(ct);
        try { await DownloadWithRetriesAsync(report, destination, ct); }
        finally { gate.Release(); }
    }

    private async Task DownloadWithRetriesAsync(ReportPdf report, string destination, CancellationToken ct)
    {
        var candidate = report;
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
                deadline.CancelAfter(TimeSpan.FromMinutes(2));
                await DownloadOnceAsync(candidate, destination, deadline.Token);
                return;
            }
            catch (OperationCanceledException) when (!ct.IsCancellationRequested && attempt < 1)
            { await Task.Delay(TimeSpan.FromSeconds(1), ct); }
            catch (IOException ex) when (ex is not InvalidDataException && attempt < 1 && !ct.IsCancellationRequested)
            { await Task.Delay(TimeSpan.FromSeconds(1), ct); }
            catch (HttpRequestException ex) when (attempt < 1 && !ct.IsCancellationRequested
                && (ex.StatusCode == null || ex.StatusCode is HttpStatusCode.TooManyRequests or HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout))
            {
                // Public CafeF CDNs can differ in availability. Preserve the supplied URL, then try its CDN mirror on a transient server failure.
                if (ex.StatusCode != HttpStatusCode.TooManyRequests && candidate.Url.Host is "cafefnew.mediacdn.vn" or "cafef1.mediacdn.vn")
                {
                    var mirror = new UriBuilder(candidate.Url) { Host = candidate.Url.Host == "cafefnew.mediacdn.vn" ? "cafef1.mediacdn.vn" : "cafefnew.mediacdn.vn" };
                    candidate = candidate with { Url = mirror.Uri };
                }
                await Task.Delay(TimeSpan.FromSeconds(1), ct);
            }
        }
    }

    private async Task DownloadOnceAsync(ReportPdf report, string destination, CancellationToken ct)
    {
        if (!IsPdf(report.Url)) throw new InvalidDataException("Nguồn tải phải là liên kết PDF HTTPS.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(destination))!);
        // Keep mirrors separate: their byte representations/validators may differ.
        string key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(Encoding.UTF8.GetBytes(report.Url.AbsoluteUri)))[..12];
        string temporary = destination + "." + key + ".part";
        string metadataPath = temporary + ".json";
        const long maxBytes = 100 * 1024 * 1024;
        ResumeMetadata? saved = null;
        if (File.Exists(metadataPath))
            try { saved = JsonSerializer.Deserialize<ResumeMetadata>(await File.ReadAllTextAsync(metadataPath, ct)); }
            catch (Exception ex) when (ex is IOException or JsonException) { }
        long offset = File.Exists(temporary) ? new FileInfo(temporary).Length : 0;
        bool strongEtag = saved?.ETag != null && !saved.ETag.StartsWith("W/", StringComparison.Ordinal);
        if (offset > maxBytes || saved?.Url != report.Url.AbsoluteUri || !strongEtag && saved?.LastModified == null)
        { offset = 0; saved = null; }
        try
        {
            if (offset > 0 && saved?.Length == offset && PdfFileValidation.IsComplete(temporary))
            { File.Move(temporary, destination, true); File.Delete(metadataPath); return; }
            using var request = new HttpRequestMessage(HttpMethod.Get, report.Url);
            request.Headers.TryAddWithoutValidation("Accept-Encoding", "identity");
            if (offset > 0)
            {
                request.Headers.Range = new RangeHeaderValue(offset, null);
                request.Headers.IfRange = strongEtag ? new RangeConditionHeaderValue(EntityTagHeaderValue.Parse(saved!.ETag!))
                    : new RangeConditionHeaderValue(saved!.LastModified!.Value);
            }
            using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable && offset > 0)
            { File.Delete(temporary); File.Delete(metadataPath); throw new IOException("Máy chủ từ chối phần tải dở; lượt thử sau sẽ tải bản hiện tại."); }
            response.EnsureSuccessStatusCode();
            bool append = response.StatusCode == HttpStatusCode.PartialContent && offset > 0;
            if (response.StatusCode == HttpStatusCode.PartialContent)
            {
                var range = response.Content.Headers.ContentRange;
                if (!append || range?.From != offset || range.Unit != "bytes" || range.To == null
                    || range.Length == null || range.To < range.From || range.To >= range.Length
                    || response.Content.Headers.ContentLength != null && response.Content.Headers.ContentLength != range.To - range.From + 1)
                    throw new InvalidDataException("Content-Range không khớp; không ghép dữ liệu khác vị trí.");
                if (strongEtag && response.Headers.ETag?.ToString() != null && response.Headers.ETag.ToString() != saved!.ETag)
                    throw new InvalidDataException("ETag đổi khi tải tiếp; không ghép hai bản PDF.");
                if (!strongEtag && response.Content.Headers.LastModified != null && response.Content.Headers.LastModified != saved!.LastModified)
                    throw new InvalidDataException("Last-Modified đổi khi tải tiếp; không ghép hai bản PDF.");
            }
            if (!append) offset = 0; // A server ignoring Range returns 200: truncate instead of corrupt append.
            long? expected = append ? response.Content.Headers.ContentRange?.Length : response.Content.Headers.ContentLength;
            if (expected > maxBytes) throw new InvalidDataException("PDF vượt quá giới hạn 100 MiB.");
            var metadata = new ResumeMetadata(report.Url.AbsoluteUri, response.Headers.ETag?.ToString() ?? (append ? saved?.ETag : null),
                response.Content.Headers.LastModified ?? (append ? saved?.LastModified : null), expected);
            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(temporary, append ? FileMode.Append : FileMode.Create, FileAccess.Write, FileShare.None, 65536, true))
            {
                // Truncate stale bytes before changing the validator metadata.
                string metaTemp = metadataPath + ".tmp";
                await File.WriteAllTextAsync(metaTemp, JsonSerializer.Serialize(metadata), ct); File.Move(metaTemp, metadataPath, true);
                byte[] buffer = new byte[65536]; long total = offset; int count;
                long notified = 0;
                TransferProgress?.Invoke(new(report.Ticker, destination, total, expected, append));
                while ((count = await input.ReadAsync(buffer, ct)) != 0)
                {
                    total += count;
                    if (total > maxBytes || expected.HasValue && total > expected.Value) throw new InvalidDataException("Kích thước tải vượt chiều dài PDF công bố.");
                    await output.WriteAsync(buffer.AsMemory(0, count), ct);
                    long now = Environment.TickCount64;
                    if (now - notified >= 250) { TransferProgress?.Invoke(new(report.Ticker, destination, total, expected, append)); notified = now; }
                }
                await output.FlushAsync(ct);
                if (expected.HasValue && total != expected.Value) throw new IOException("PDF chưa nhận đủ byte; giữ phần đã tải để tiếp tục.");
                TransferProgress?.Invoke(new(report.Ticker, destination, total, expected, append));
            }
            if (!PdfFileValidation.IsComplete(temporary)) throw new InvalidDataException("Tệp chưa phải PDF hoàn chỉnh; không đổi tên thành file đã tải xong.");
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
            File.Delete(metadataPath);
        }
        catch (InvalidDataException)
        {
            if (File.Exists(temporary)) File.Delete(temporary);
            if (File.Exists(metadataPath)) File.Delete(metadataPath);
            throw;
        }
        // Cancellation/network failure preserves .part and validators for the next run.
    }
}
