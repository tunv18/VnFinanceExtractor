using System.Text;
using System.Text.RegularExpressions;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Infrastructure.Storage;

/// <summary>
/// Nguồn danh sách mã cổ phiếu chuẩn của phần mềm.
/// Nguyên tắc: CHỈ tải báo cáo cho các mã có trong file <c>symbols_whatlists.txt</c> hoặc định dạng nhị phân <c>.bin</c>.
/// Tối ưu hóa đọc nhị phân .bin siêu tốc giúp phần mềm khởi động ngay lập tức,
/// tự động đối chiếu và đồng bộ lại nếu file .txt được người dùng chỉnh sửa.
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
    public bool IsEmpty => Tickers.Count == 0;

    public SymbolUniverse(string watchlistFilePath, IReadOnlyList<string> tickers)
    {
        WatchlistFilePath = watchlistFilePath;
        Tickers = tickers;
    }

    /// <summary>
    /// Đọc danh sách mã từ symbols_whatlists.bin / symbols_whatlists.txt.
    /// Ưu tiên file nhị phân .bin để nạp tức thì trong &lt; 1ms khi khởi động.
    /// Tự động cập nhật .bin khi phát hiện file .txt mới hơn.
    /// </summary>
    public static SymbolUniverse Load(StorageConfig? storageConfig = null)
    {
        var config = storageConfig ?? StorageConfig.Default;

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
                var (path, tickers) = LoadWithBinaryPreference(customTxt, customBin);
                return new SymbolUniverse(path, tickers);
            }
        }

        if (File.Exists(config.WatchlistBinPath) || File.Exists(config.WatchlistPath))
        {
            var (path, tickers) = LoadWithBinaryPreference(config.WatchlistPath, config.WatchlistBinPath);
            return new SymbolUniverse(path, tickers);
        }

        if (File.Exists(config.StockListBinPath) || File.Exists(config.StockListPath))
        {
            var (path, tickers) = LoadWithBinaryPreference(config.StockListPath, config.StockListBinPath);
            return new SymbolUniverse(path, tickers);
        }

        return new SymbolUniverse(config.WatchlistPath, []);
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
