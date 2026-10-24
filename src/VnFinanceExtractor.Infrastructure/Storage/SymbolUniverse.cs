using System.Text;
using System.Text.RegularExpressions;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Infrastructure.Storage;

/// <summary>
/// Nguồn danh sách mã cổ phiếu chuẩn của phần mềm.
/// Nguyên tắc: CHỈ tải báo cáo cho các mã có trong file <c>symbols_whatlists.txt</c>.
/// File rỗng (hoặc không tồn tại) sẽ dẫn tới danh sách rỗng: phần mềm tuyệt đối không tự suy diễn,
/// không lấy dữ liệu từ file khác và không tự thêm mã.
/// </summary>
public sealed class SymbolUniverse
{
    public const string PrimaryFileName = "symbols_whatlists.txt";
    public const string FallbackFileName = "symbols_stocks.txt";

    private static readonly Regex TickerPattern = new("^[0-9A-Z]{2,10}$", RegexOptions.Compiled);

    public string WatchlistFilePath { get; }
    public IReadOnlyList<string> Tickers { get; }
    public bool IsEmpty => Tickers.Count == 0;

    public SymbolUniverse(string watchlistFilePath, IReadOnlyList<string> tickers)
    {
        WatchlistFilePath = watchlistFilePath;
        Tickers = tickers;
    }

    /// <summary>
    /// Đọc danh sách mã từ symbols_whatlists.txt. Chỉ khi file này KHÔNG tồn tại mới dùng
    /// symbols_stocks.txt làm danh mục dự phòng; file tồn tại nhưng rỗng thì trả về danh sách rỗng.
    /// </summary>
    public static SymbolUniverse Load(StorageConfig? storageConfig = null)
    {
        var config = storageConfig ?? StorageConfig.Default;

        if (!string.IsNullOrWhiteSpace(config.CustomWatchlistPath) && File.Exists(config.CustomWatchlistPath))
        {
            return new SymbolUniverse(config.CustomWatchlistPath, ParseFile(config.CustomWatchlistPath));
        }

        if (File.Exists(config.WatchlistPath))
        {
            return new SymbolUniverse(config.WatchlistPath, ParseFile(config.WatchlistPath));
        }

        if (File.Exists(config.StockListPath))
        {
            return new SymbolUniverse(config.StockListPath, ParseFile(config.StockListPath));
        }

        return new SymbolUniverse(config.WatchlistPath, []);
    }

    private static IReadOnlyList<string> ParseFile(string path)
    {
        IEnumerable<string> lines;
        try
        {
            lines = File.ReadAllLines(path, Encoding.UTF8);
        }
        catch (IOException)
        {
            lines = File.ReadAllLines(path);
        }

        var set = new HashSet<string>(StringComparer.Ordinal);
        var ordered = new List<string>();
        foreach (var raw in lines)
        {
            string token = Normalise(raw);
            if (token.Length == 0 || !TickerPattern.IsMatch(token)) continue;
            if (set.Add(token)) ordered.Add(token);
        }

        return ordered;
    }

    private static string Normalise(string raw)
    {
        string value = raw.Trim().TrimStart('\uFEFF').ToUpperInvariant();
        if (value.Length == 0 || value.StartsWith('#')) return string.Empty;

        // Chấp nhận cả dạng CSV/TSV: "FPT,CTCP FPT", "FPT|..." hoặc "FPT<TAB>..."
        int cut = value.IndexOfAny([',', ';', '|', '\t']);
        if (cut >= 0) value = value[..cut].Trim();

        // Loại bỏ ký tự không hợp lệ (khoảng trắng, dấu chấm, BOM...)
        return new string(value.Where(char.IsLetterOrDigit).ToArray());
    }

    private sealed record Metadata(Dictionary<string, string> Names, Dictionary<string, string> Exchanges, Dictionary<string, IndustryType> Industries);
    private static readonly System.Collections.Concurrent.ConcurrentDictionary<string, Metadata> MetadataCache = new();
    private static (Dictionary<string, string> names, Dictionary<string, string> exchanges, Dictionary<string, IndustryType> industries) LoadMeta(StorageConfig config)
    {
        var file = new FileInfo(config.SymbolMetaPath);
        string key = file.FullName + ":" + (file.Exists ? $"{file.Length}:{file.LastWriteTimeUtc.Ticks}" : "missing");
        if (!MetadataCache.TryGetValue(key, out var stored))
        {
            var data = ReadMeta(config); stored = new(data.names, data.exchanges, data.industries);
            if (MetadataCache.Count > 8) MetadataCache.Clear();
            MetadataCache[key] = stored;
        }
        return (stored.Names, stored.Exchanges, stored.Industries);
    }

    public static List<Company> ToCompanies(IEnumerable<string> tickers, StorageConfig? storageConfig = null)
    {
        var (names, exchanges, industries) = LoadMeta(storageConfig ?? StorageConfig.Default);
        var companies = new List<Company>();
        foreach (var ticker in tickers)
        {
            companies.Add(new Company
            {
                Ticker = ticker,
                Name = names.TryGetValue(ticker, out var name) ? name : ticker,
                Exchange = exchanges.TryGetValue(ticker, out var exch) ? exch : "Chưa xác minh",
                Industry = industries.TryGetValue(ticker, out var ind) ? ind : IndustryType.NonFinancial
            });
        }
        return companies;
    }

    /// <summary>
    /// Đọc symbols_meta.txt (định dạng: MÃ=Tên công ty|ngành|...). Chỉ dùng để hiển thị tên doanh nghiệp.
    /// </summary>
    private static (Dictionary<string, string> names, Dictionary<string, string> exchanges, Dictionary<string, IndustryType> industries)
        ReadMeta(StorageConfig config)
    {
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var exchanges = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var industries = new Dictionary<string, IndustryType>(StringComparer.OrdinalIgnoreCase);

        if (!File.Exists(config.SymbolMetaPath)) return (names, exchanges, industries);

        foreach (var line in File.ReadLines(config.SymbolMetaPath))
        {
            if (string.IsNullOrWhiteSpace(line)) continue;
            int eq = line.IndexOf('=');
            if (eq <= 0) continue;

            string ticker = line[..eq].Trim().ToUpperInvariant();
            if (ticker.Length == 0 || ticker.StartsWith('#')) continue;

            string[] parts = line[(eq + 1)..].Split('|');
            names[ticker] = parts[0].Trim();
            if (parts.Length > 1 && int.TryParse(parts[1], out int exchangeCode))
            {
                exchanges[ticker] = exchangeCode switch
                {
                    2 => "HNX",
                    3 => "UPCOM",
                    _ => "HOSE"
                };
            }
            if (parts.Length > 2 && int.TryParse(parts[2], out int industryCode) && Enum.IsDefined(typeof(IndustryType), industryCode))
            {
                industries[ticker] = (IndustryType)industryCode;
            }
        }

        return (names, exchanges, industries);
    }
}
