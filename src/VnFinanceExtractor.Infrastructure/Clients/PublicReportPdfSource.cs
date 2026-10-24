using System.Globalization;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Infrastructure.Clients;

public sealed record ReportPdf(
    string Ticker,
    ReportPeriod Period,
    Uri Url,
    string Title,
    string Source,
    string ReportType = "",
    int Priority = 0);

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
public sealed class PublicReportPdfSource : IReportPdfSource
{
    private readonly HttpClient _http;
    private readonly ConcurrentDictionary<string, (DateTime Expires, IReadOnlyList<ReportPdf> Reports)> _discoveryCache = new();
    private readonly SemaphoreSlim _discoveryGate = new(6, 6);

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
        int minYear = periods.Min(p => p.Year);

        // ── Nguồn chính: CafeF CBTT API (trả về LinkFile trực tiếp, lọc ưu tiên Hợp nhất) ──
        try
        {
            reports.AddRange(await FetchCafefBctcAsync(ticker, periods, minYear, ct));
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException or InvalidDataException)
        {
            failures.Add($"CafeF BCTC API: {ex.GetType().Name} — {ex.Message}");
        }

        if (failures.Count > 0 && reports.Count == 0) throw new HttpRequestException(string.Join("; ", failures));

        // Mỗi kỳ chỉ lấy 1 bản tốt nhất theo độ ưu tiên (nếu không tìm thấy thì trả về danh sách rỗng, không ném lỗi giả)
        return reports
            .GroupBy(r => r.Period)
            .Select(g => g.OrderByDescending(r => r.Priority).First())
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
        string ticker, IReadOnlyCollection<ReportPeriod> periods, int minYear, CancellationToken ct)
    {
        var rawCandidates = new List<ReportPdf>();
        const int pageSize = 100;

        for (int page = 1; page <= 50; page++)
        {
            ct.ThrowIfCancellationRequested();
            string url = $"{CafefBctcApi}?symbol={Uri.EscapeDataString(ticker)}&pageindex={page}&pagesize={pageSize}&reporttype=&startdate=&enddate=&center=0";

            string json = await _http.GetStringAsync(url, ct);
            using var doc = JsonDocument.Parse(json);

            if (!doc.RootElement.TryGetProperty("Data", out var data)) break;
            if (!data.TryGetProperty("BctcList", out var list) || list.ValueKind != JsonValueKind.Array) break;
            if (list.GetArrayLength() == 0) break;

            foreach (var entry in list.EnumerateArray())
            {
                int year = entry.TryGetProperty("Year", out var y) ? y.GetInt32() : 0;
                // Quarter=5 trong API CafeF = báo cáo cả năm (annual)
                int apiQuarter = entry.TryGetProperty("Quarter", out var q) ? q.GetInt32() : 0;
                int quarter = apiQuarter == 5 ? 0 : apiQuarter;

                if (year < 2000 || year > 2100) continue;

                var period = new ReportPeriod(year, quarter);
                if (!periods.Contains(period)) continue;

                string linkFile = entry.TryGetProperty("LinkFile", out var lf) ? lf.GetString() ?? "" : "";
                if (string.IsNullOrWhiteSpace(linkFile)) continue;

                Uri? pdfUri = BuildCafefPdfUri(linkFile);
                if (pdfUri == null) continue;

                string content = entry.TryGetProperty("Content", out var c) ? c.GetString() ?? "" : "";
                string reportType = entry.TryGetProperty("ReportType", out var rt) ? rt.GetString() ?? "" : "";
                string title = string.IsNullOrWhiteSpace(content) ? $"BCTC {period.Label}" : content;

                // Loại trừ công văn giải trình (không phải BCTC)
                string lowerContent = content.ToLowerInvariant();
                if (lowerContent.Contains("giải trình") && !lowerContent.Contains("báo cáo tài chính") && !lowerContent.Contains("bctc"))
                    continue;

                int priority = CalculatePriority(reportType, title);
                rawCandidates.Add(new ReportPdf(ticker, period, pdfUri, title, $"CafeF-CBTT[{reportType}]", reportType, priority));
            }

            // Tối ưu tốc độ: Nếu đã tìm đủ tất cả các kỳ trong yêu cầu thì dừng ngay, không cần quét tiếp
            if (periods.All(p => rawCandidates.Any(r => r.Period == p))) break;

            // Kiểm tra tổng số trang
            if (data.TryGetProperty("Count", out var count))
            {
                int totalCount = count.GetInt32();
                int totalPages = (int)Math.Ceiling((double)totalCount / pageSize);
                if (page >= totalPages) break;
            }

            // Dừng nếu toàn bộ các báo cáo trong trang này đều nhỏ hơn minYear
            int pageMaxYear = list.EnumerateArray()
                .Select(e => e.TryGetProperty("Year", out var y) ? y.GetInt32() : 0)
                .Where(y => y > 2000)
                .DefaultIfEmpty(0)
                .Max();

            if (pageMaxYear > 0 && pageMaxYear < minYear) break;

        }

        // Chọn 1 bản tối ưu nhất cho mỗi kỳ
        return rawCandidates
            .GroupBy(r => r.Period)
            .Select(g => g.OrderByDescending(r => r.Priority).First())
            .ToList();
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
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        string temporary = destination + "." + Guid.NewGuid().ToString("N") + ".part";
        try
        {
            using var response = await _http.GetAsync(report.Url, HttpCompletionOption.ResponseHeadersRead, ct);
            response.EnsureSuccessStatusCode();
            const long maxBytes = 100 * 1024 * 1024;
            if (response.Content.Headers.ContentLength > maxBytes) throw new InvalidDataException("PDF vượt quá giới hạn 100 MiB.");
            await using (var input = await response.Content.ReadAsStreamAsync(ct))
            await using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            {
                byte[] buffer = new byte[65536]; long total = 0; int count;
                while ((count = await input.ReadAsync(buffer, ct)) != 0)
                {
                    total += count;
                    if (total > maxBytes) throw new InvalidDataException("PDF vượt quá giới hạn 100 MiB.");
                    await output.WriteAsync(buffer.AsMemory(0, count), ct);
                }
            }
            await using (var file = File.OpenRead(temporary))
            {
                byte[] magic = new byte[5];
                await file.ReadExactlyAsync(magic, ct);
                if (!magic.AsSpan().SequenceEqual("%PDF-"u8)) throw new InvalidDataException("Nguồn trả về nội dung không phải PDF.");
                file.Seek(Math.Max(0, file.Length - 1024), SeekOrigin.Begin);
                byte[] tail = new byte[file.Length - file.Position];
                await file.ReadExactlyAsync(tail, ct);
                if (!Encoding.ASCII.GetString(tail).Contains("%%EOF", StringComparison.Ordinal))
                    throw new InvalidDataException("Tệp PDF bị cắt ngắn, chưa tải xong.");
            }
            ct.ThrowIfCancellationRequested();
            File.Move(temporary, destination, overwrite: true);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
