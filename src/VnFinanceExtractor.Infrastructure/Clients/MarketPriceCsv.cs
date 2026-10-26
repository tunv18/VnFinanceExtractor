using System.Globalization;
using VnFinanceExtractor.Core.Analytics;

namespace VnFinanceExtractor.Infrastructure.Clients;

/// <summary>Import actual user/provider prices. No example financial data or assumptions about adjustments.</summary>
public static class MarketPriceCsv
{
    public static List<PairedMarketPrice> ReadPaired(string csv, string? ticker = null, string? benchmark = null)
    {
        var (headers, rows) = Read(csv);
        int date = Column(headers, "Date"), stock = Column(headers, "StockAdjustedClose"), market = Column(headers, "BenchmarkAdjustedClose");
        CheckSymbol(headers, rows, ticker, "Ticker", "Symbol"); CheckSymbol(headers, rows, benchmark, "Benchmark");
        return rows.Select(r => new PairedMarketPrice(Date(r[date]), Number(r[stock]), Number(r[market]))).ToList();
    }
    public static Dictionary<DateOnly, decimal> ReadSingle(string csv, string? ticker = null)
    {
        var (headers, rows) = Read(csv); int date = Column(headers, "Date"), price = Column(headers, "AdjustedClose");
        CheckSymbol(headers, rows, ticker, "Ticker", "Symbol");
        var result = new Dictionary<DateOnly, decimal>();
        foreach (var row in rows) if (!result.TryAdd(Date(row[date]), Number(row[price]))) throw new InvalidDataException("CSV có ngày trùng; chưa tự chọn bản giá.");
        return result;
    }
    private static (string[] Headers, List<string[]> Rows) Read(string csv)
    {
        if (csv.Length > 16 * 1024 * 1024) throw new InvalidDataException("CSV giá vượt 16 MiB.");
        var lines = csv.TrimStart('\uFEFF').Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2 || lines.Length > 30001) throw new InvalidDataException("CSV cần header và 1–30000 dòng giá thật.");
        char delimiter = lines[0].Contains(';') ? ';' : ',';
        string[] Split(string line) => line.Split(delimiter).Select(c => c.Trim().Trim('"')).ToArray();
        var header = Split(lines[0]);
        if (header.Distinct(StringComparer.OrdinalIgnoreCase).Count() != header.Length) throw new InvalidDataException("CSV trùng tên cột.");
        var rows = lines.Skip(1).Where(l => !string.IsNullOrWhiteSpace(l)).Select(Split).ToList();
        if (rows.Any(r => r.Length != header.Length)) throw new InvalidDataException("CSV không đều số cột; dùng dấu chấm thập phân, không phân tách hàng nghìn.");
        return (header, rows);
    }
    private static void CheckSymbol(string[] headers, List<string[]> rows, string? expected, params string[] columns)
    {
        if (string.IsNullOrWhiteSpace(expected)) return;
        foreach (string column in columns)
        {
            int index = Array.FindIndex(headers, h => h.Equals(column, StringComparison.OrdinalIgnoreCase));
            if (index >= 0 && rows.Any(r => !r[index].Equals(expected, StringComparison.OrdinalIgnoreCase)))
                throw new InvalidDataException("Mã trong CSV khác mã đang chọn: " + column + ". Không tự đổi tên mã để ghép giá.");
        }
    }
    private static int Column(string[] headers, string name)
    {
        int index = Array.FindIndex(headers, x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
        return index >= 0 ? index : throw new InvalidDataException("Thiếu cột CSV: " + name);
    }
    private static DateOnly Date(string input) => DateOnly.TryParseExact(input, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)
        ? date : throw new InvalidDataException("Ngày giá cần định dạng yyyy-MM-dd.");
    private static decimal Number(string input) => decimal.TryParse(input, NumberStyles.AllowDecimalPoint | NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out decimal price) && price > 0
        ? price : throw new InvalidDataException("Giá cần dương, dùng dấu chấm thập phân, không phân tách hàng nghìn.");
}
