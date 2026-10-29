using System.Text;
using System.Text.RegularExpressions;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Infrastructure.Storage;

/// <summary>
/// Nguồn danh sách mã cổ phiếu chuẩn của phần mềm.
/// Hỗ trợ nạp nhị phân .bin siêu tốc và linh hoạt theo các phạm vi:
/// - "watchlist": Danh mục theo dõi (symbols_whatlists.bin / symbols_whatlists.txt, mặc định 199 mã)
/// - "all": Toàn bộ thị trường 3 sàn (symbols_stocks.bin / symbols_stocks.txt, ~1.767 mã)
/// - "hose": Cổ phiếu niêm yết trên HOSE (~451 mã)
/// - "hnx": Cổ phiếu niêm yết trên HNX (~299 mã)
/// - "upcom": Cổ phiếu đăng ký giao dịch UPCoM (~1.015 mã)
/// - "custom": Tệp do người dùng chỉ định
/// </summary>
public sealed class SymbolUniverse
{
    public const string PrimaryFileName = "symbols_whatlists.txt";
    public const string PrimaryBinFileName = "symbols_whatlists.bin";
    public const string FallbackFileName = "symbols_stocks.txt";
    public const string FallbackBinFileName = "symbols_stocks.bin";
    public const string MetaFileName = "symbols_meta.txt";
    public const string MetaBinFileName = "symbols_meta.bin";

    private static readonly Regex TickerPattern = new("^[0-9A-Z]{2,10}$", RegexOptions.Compiled);

    public string WatchlistFilePath { get; }
    public IReadOnlyList<string> Tickers { get; }
    public string ScopeName { get; }
    public bool IsEmpty => Tickers.Count == 0;

    public SymbolUniverse(string watchlistFilePath, IReadOnlyList<string> tickers, string scopeName = "Danh mục theo dõi")
    {
        WatchlistFilePath = watchlistFilePath;
        Tickers = tickers;
        ScopeName = scopeName;
    }

    /// <summary>
    /// Đọc danh sách mã theo phạm vi yêu cầu:
    /// - "watchlist": symbols_whatlists.bin / .txt (mặc định 199 mã) hoặc CustomWatchlistPath nếu có
    /// - "all": toàn bộ thị trường từ symbols_stocks.bin / .txt (~1.767 mã)
    /// - "hose": các mã niêm yết trên HOSE (~451 mã)
    /// - "hnx": các mã niêm yết trên HNX (~299 mã)
    /// - "upcom": các mã đăng ký giao dịch trên UPCoM (~1.015 mã)
    /// - "custom": CustomWatchlistPath do người dùng chọn
    /// </summary>
    public static SymbolUniverse Load(StorageConfig? storageConfig = null, string? scope = null)
    {
        var config = storageConfig ?? StorageConfig.Default;
        string activeScope = (scope ?? config.ActiveScope ?? "watchlist").Trim().ToLowerInvariant();

        switch (activeScope)
        {
            case "all":
            case "allmarket":
            case "market":
                if (File.Exists(config.StockListBinPath) || File.Exists(config.StockListPath))
                {
                    var (p, t) = LoadWithBinaryPreference(config.StockListPath, config.StockListBinPath);
                    return new SymbolUniverse(p, t, "Toàn bộ 3 sàn");
                }
                break;

            case "hose":
            case "hnx":
            case "upcom":
            {
                string targetExch = activeScope.ToUpperInvariant();
                var (_, allTickers) = LoadWithBinaryPreference(config.StockListPath, config.StockListBinPath);
                var (_, exchanges, _) = LoadMeta(config);
                var filtered = allTickers.Where(t => exchanges.TryGetValue(t, out var ex) && string.Equals(ex, targetExch, StringComparison.OrdinalIgnoreCase)).ToList();
                string displayExch = targetExch == "UPCOM" ? "UPCoM" : targetExch;
                return new SymbolUniverse(config.StockListPath, filtered, $"Sàn {displayExch}");
            }

            case "custom":
                if (!string.IsNullOrWhiteSpace(config.CustomWatchlistPath))
                {
                    string customPath = config.CustomWatchlistPath;
                    string customBin = customPath.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) 
                        ? customPath 
                        : Path.ChangeExtension(customPath, ".bin");
                    string customTxt = customPath.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) 
                        ? Path.ChangeExtension(customPath, ".txt") 
                        : customPath;

                    if (File.Exists(customBin) || File.Exists(customTxt))
                    {
                        var (p, t) = LoadWithBinaryPreference(customTxt, customBin);
                        return new SymbolUniverse(p, t, "File tùy chọn");
                    }
                }
                break;
        }

        if (!string.IsNullOrWhiteSpace(config.CustomWatchlistPath))
        {
            string customPath = config.CustomWatchlistPath;
            string customBin = customPath.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) 
                ? customPath 
                : Path.ChangeExtension(customPath, ".bin");
            string customTxt = customPath.EndsWith(".bin", StringComparison.OrdinalIgnoreCase) 
                ? Path.ChangeExtension(customPath, ".txt") 
                : customPath;

            if (File.Exists(customBin) || File.Exists(customTxt))
            {
                var (p, t) = LoadWithBinaryPreference(customTxt, customBin);
                return new SymbolUniverse(p, t, "File tùy chọn");
            }
        }

        if (File.Exists(config.WatchlistBinPath) || File.Exists(config.WatchlistPath))
        {
            var (path, tickers) = LoadWithBinaryPreference(config.WatchlistPath, config.WatchlistBinPath);
            return new SymbolUniverse(path, tickers, "Danh mục theo dõi");
        }

        if (File.Exists(config.StockListBinPath) || File.Exists(config.StockListPath))
        {
            var (path, tickers) = LoadWithBinaryPreference(config.StockListPath, config.StockListBinPath);
            return new SymbolUniverse(path, tickers, "Toàn bộ 3 sàn");
        }

        return new SymbolUniverse(config.WatchlistPath, [], "Trống");
    }

    /// <summary>
    /// Lấy toàn bộ mã hợp lệ có trên thị trường (ưu tiên đọc file nhị phân .bin hoặc .txt).
    /// </summary>
    public static IReadOnlyList<string> LoadAllTickers(StorageConfig? storageConfig = null)
    {
        var config = storageConfig ?? StorageConfig.Default;
        if (File.Exists(config.StockListBinPath) || File.Exists(config.StockListPath))
        {
            var (_, tickers) = LoadWithBinaryPreference(config.StockListPath, config.StockListBinPath);
            if (tickers.Count > 0) return tickers;
        }
        if (File.Exists(config.WatchlistBinPath) || File.Exists(config.WatchlistPath))
        {
            var (_, tickers) = LoadWithBinaryPreference(config.WatchlistPath, config.WatchlistBinPath);
            return tickers;
        }
        return [];
    }

    /// <summary>
    /// Thống kê số lượng mã theo từng phạm vi.
    /// </summary>
    public static (int watchlist, int all, int hose, int hnx, int upcom) GetScopeCounts(StorageConfig? storageConfig = null)
    {
        var config = storageConfig ?? StorageConfig.Default;
        int watchlistCount = (File.Exists(config.WatchlistBinPath) || File.Exists(config.WatchlistPath))
            ? LoadWithBinaryPreference(config.WatchlistPath, config.WatchlistBinPath).Tickers.Count
            : 0;
        var allStocks = (File.Exists(config.StockListBinPath) || File.Exists(config.StockListPath))
            ? LoadWithBinaryPreference(config.StockListPath, config.StockListBinPath).Tickers
            : [];
        var (_, exchanges, _) = LoadMeta(config);
        int hoseCount = allStocks.Count(t => exchanges.TryGetValue(t, out var ex) && ex == "HOSE");
        int hnxCount = allStocks.Count(t => exchanges.TryGetValue(t, out var ex) && ex == "HNX");
        int upcomCount = allStocks.Count(t => exchanges.TryGetValue(t, out var ex) && ex == "UPCOM");
        return (watchlistCount, allStocks.Count, hoseCount, hnxCount, upcomCount);
    }

    private static (string Path, IReadOnlyList<string> Tickers) LoadWithBinaryPreference(string txtPath, string binPath)
    {
        bool hasBin = File.Exists(binPath);
        bool hasTxt = File.Exists(txtPath);

        // 1. Nếu có file .bin và (không có .txt hoặc .bin mới hơn hoặc bằng .txt) -> Đọc nhị phân siêu tốc
        if (hasBin && (!hasTxt || File.GetLastWriteTimeUtc(binPath) >= File.GetLastWriteTimeUtc(txtPath)))
        {
            if (BinaryStorage.TryReadTickersBinary(binPath, out var binTickers))
            {
                return (binPath, binTickers);
            }
        }

        // 2. Nếu file .txt tồn tại (hoặc file .bin hỏng/cũ) -> Đọc .txt và tự động ghi cache .bin
        if (hasTxt)
        {
            var tickers = ParseFile(txtPath);
            try
            {
                BinaryStorage.WriteTickersBinary(binPath, tickers);
            }
            catch
            {
                // Không chặn chương trình nếu không thể ghi file .bin
            }
            return (txtPath, tickers);
        }

        // 3. Dự phòng nếu chỉ có .bin dù Parse lỗi
        if (hasBin && BinaryStorage.TryReadTickersBinary(binPath, out var fallbackTickers))
        {
            return (binPath, fallbackTickers);
        }

        return (txtPath, []);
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
        var binFile = new FileInfo(config.SymbolMetaBinPath);
        var txtFile = new FileInfo(config.SymbolMetaPath);

        string key = (binFile.Exists ? $"bin:{binFile.Length}:{binFile.LastWriteTimeUtc.Ticks}" : "bin:none") + "|" +
                     (txtFile.Exists ? $"txt:{txtFile.Length}:{txtFile.LastWriteTimeUtc.Ticks}" : "txt:none");

        if (!MetadataCache.TryGetValue(key, out var stored))
        {
            var data = ReadMetaWithBinaryPreference(config);
            stored = new(data.names, data.exchanges, data.industries);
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

    private static (Dictionary<string, string> names, Dictionary<string, string> exchanges, Dictionary<string, IndustryType> industries)
        ReadMetaWithBinaryPreference(StorageConfig config)
    {
        bool hasBin = File.Exists(config.SymbolMetaBinPath);
        bool hasTxt = File.Exists(config.SymbolMetaPath);

        // 1. Đọc nhị phân nếu .bin tồn tại và mới hơn hoặc bằng file .txt
        if (hasBin && (!hasTxt || File.GetLastWriteTimeUtc(config.SymbolMetaBinPath) >= File.GetLastWriteTimeUtc(config.SymbolMetaPath)))
        {
            if (BinaryStorage.TryReadMetaBinary(config.SymbolMetaBinPath, out var n, out var ex, out var ind))
            {
                return (n, ex, ind);
            }
        }

        // 2. Đọc file .txt truyền thống và tự động lưu .bin để tăng tốc các lần khởi động kế tiếp
        var result = ReadMeta(config);
        if (result.names.Count > 0)
        {
            try
            {
                BinaryStorage.WriteMetaBinary(config.SymbolMetaBinPath, result.names, result.exchanges, result.industries);
            }
            catch
            {
                // Không chặn ứng dụng nếu ghi file lỗi
            }
        }
        return result;
    }

    /// <summary>
    /// Đọc symbols_meta.txt (định dạng: MÃ=Tên công ty|sàn|ngành|...).
    /// Mã sàn: 0 = HOSE, 1 = HNX, 2 = UPCOM.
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
                    1 => "HNX",
                    2 => "UPCOM",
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
