using System.Globalization;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Infrastructure.Clients;

public sealed record ReportPdf(string Ticker, ReportPeriod Period, Uri Url, string Title, string Source);

public interface IReportPdfSource
{
    Task<IReadOnlyList<ReportPdf>> FindAsync(string ticker, IReadOnlyCollection<ReportPeriod> periods, CancellationToken ct);
    Task DownloadAsync(ReportPdf report, string destination, CancellationToken ct);
}

/// <summary>Read public disclosure listings and their PDF attachments. Never infer financial values from a missing PDF.</summary>
public sealed class PublicReportPdfSource : IReportPdfSource
{
    private readonly HttpClient _http;
    private static readonly Regex Anchors = new("<a\\b[^>]*href\\s*=\\s*['\"](?<url>[^'\"]+)['\"][^>]*>(?<text>.*?)</a>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
    private static readonly Regex Tags = new("<[^>]+>", RegexOptions.Singleline);

    public PublicReportPdfSource(HttpClient http) => _http = http;

    public async Task<IReadOnlyList<ReportPdf>> FindAsync(string ticker, IReadOnlyCollection<ReportPeriod> periods, CancellationToken ct)
    {
        if (periods.Count == 0) return [];
        if (!Regex.IsMatch(ticker, "^[A-Z0-9]{2,10}$")) throw new ArgumentException("Mã cổ phiếu không hợp lệ.", nameof(ticker));
        var reports = new List<ReportPdf>();
        var failures = new List<string>();
        var visitedArticles = new HashSet<string>();
        for (int pageIndex = 1; pageIndex <= 100; pageIndex++)
        {
            var listing = new Uri($"https://cafef.vn/du-lieu/Ajax/PageNew/News.ashx?Symbol={ticker}&NewsType=0&PageIndex={pageIndex}&PageSize=30");
            try
            {
                string json = await _http.GetStringAsync(listing, ct);
                using var document = JsonDocument.Parse(json);
                if (!document.RootElement.TryGetProperty("Data", out var data) || data.ValueKind != JsonValueKind.Array)
                    throw new InvalidDataException("CafeF thay đổi cấu trúc danh sách công bố.");
                if (data.GetArrayLength() == 0) break;
                bool olderThanScope = false;
                foreach (var entry in data.EnumerateArray())
                {
                    string title = entry.GetProperty("Title").GetString() ?? "";
                    if (entry.TryGetProperty("DeployDate", out var date))
                    {
                        var epoch = Regex.Match(date.GetString() ?? "", @"Date\((\d+)");
                        if (epoch.Success && long.TryParse(epoch.Groups[1].Value, out long ms))
                            olderThanScope = DateTimeOffset.FromUnixTimeMilliseconds(ms).Year < periods.Min(p => p.Year);
                    }
                    if (!TryReadPeriod(title, out var period) || !periods.Contains(period)) continue;
                    if (!Uri.TryCreate(listing, entry.GetProperty("LinkDetail").GetString(), out var article)
                        || !IsProviderPage(article) || !visitedArticles.Add(article.AbsoluteUri)) continue;
                    string body = await _http.GetStringAsync(article, ct);
                    reports.AddRange(ReadPdfLinks(body, article).Select(url => new ReportPdf(ticker, period, url, title, "CafeF")));
                }
                if (olderThanScope || periods.All(p => reports.Any(r => r.Period == p))) break;
                if (pageIndex == 100) throw new InvalidDataException("CafeF vượt giới hạn 100 trang; chưa xác minh đầy đủ lịch sử.");
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or JsonException or TaskCanceledException)
            {
                failures.Add("CafeF: " + ex.GetType().Name);
                break;
            }
        }
        var vietstock = new Uri($"https://finance.vietstock.vn/{ticker}/tai-tai-lieu.htm");
        if (periods.Any(p => !reports.Any(r => r.Period == p)))
        {
            try
            {
                string html = await _http.GetStringAsync(vietstock, ct);
                reports.AddRange(ParseLinks(html, vietstock, ticker).Where(r => periods.Contains(r.Period)));
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException) { failures.Add("Vietstock: không truy cập được trang tài liệu công khai"); }
        }
        if (reports.Count == 0 && failures.Count > 0)
            throw new HttpRequestException("Chưa truy cập được nguồn PDF: " + string.Join("; ", failures));
        return reports.DistinctBy(r => r.Url.AbsoluteUri).ToList();
    }

    public static IReadOnlyList<ReportPdf> ParseLinks(string html, Uri page, string ticker)
    {
        var reports = new List<ReportPdf>();
        foreach (Match match in Anchors.Matches(html))
        {
            if (!Uri.TryCreate(page, WebUtility.HtmlDecode(match.Groups["url"].Value), out var uri) || !IsPdf(uri)) continue;
            string title = WebUtility.HtmlDecode(Tags.Replace(match.Groups["text"].Value, " ")).Trim();
            // Use only the disclosure title/filename, never a publication date elsewhere on the page.
            string label = title + " " + Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
            if (TryReadPeriod(label, out var period)) reports.Add(new ReportPdf(ticker, period, uri, title, page.Host));
        }
        return reports;
    }

    private static IEnumerable<Uri> ReadPdfLinks(string html, Uri page)
        => Regex.Matches(html, "(?:href|src|data)\\s*=\\s*['\"]([^'\"]+\\.pdf(?:\\?[^'\"]*)?)['\"]", RegexOptions.IgnoreCase)
            .Select(m => Uri.TryCreate(page, WebUtility.HtmlDecode(m.Groups[1].Value), out var uri) ? uri : null)
            .Where(uri => uri != null && IsPdf(uri)).Select(uri => uri!).Distinct();

    private static bool IsPdf(Uri uri) => uri.Scheme == "https" && uri.AbsolutePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);
    private static bool IsProviderPage(Uri uri) => uri.Scheme == "https" && new[] { "cafef.vn", "vietstock.vn" }
        .Any(host => uri.Host.Equals(host, StringComparison.OrdinalIgnoreCase) || uri.Host.EndsWith("." + host, StringComparison.OrdinalIgnoreCase));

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
            File.Move(temporary, destination, overwrite: false);
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
    }
}
