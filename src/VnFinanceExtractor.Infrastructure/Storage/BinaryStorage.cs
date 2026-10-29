using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Services;

namespace VnFinanceExtractor.Infrastructure.Storage;

/// <summary>
/// Động cơ lưu trữ và đọc file nhị phân (.bin) siêu tốc cho VnFinance.
/// Tối ưu hóa thời gian khởi động (startup) và nạp dữ liệu (data loading):
/// - Định dạng nhị phân thuần túy với Magic Header và Version Check
/// - Đọc/ghi tuần tự tốc độ cao với BinaryReader / BinaryWriter
/// - Hỗ trợ ghi nguyên tử (atomic write qua file tạm .tmp)
/// - Tự động đồng bộ và fallback an toàn khi có thay đổi
/// </summary>
public static class BinaryStorage
{
    // Magic headers (4 bytes ASCII)
    public const uint MagicWatchlist = 0x57534E56;    // 'VNSW'
    public const uint MagicMeta = 0x4D534E56;         // 'VNSM'
    public const uint MagicAcquisition = 0x51414E56;  // 'VNAQ'
    public const uint MagicScanState = 0x53534E56;    // 'VNSS'
    public const uint MagicResumeState = 0x53524E56;  // 'VNRS'
    public const uint MagicBinaryData = 0x44424E56;   // 'VNBD'
    public const uint MagicPayload = 0x44534E56;      // 'VNSD'
    public const byte FormatVersion = 1;

    // =================================================================================
    // 1. DANH SÁCH MÃ CHỨNG KHOÁN (symbols_*.bin)
    // =================================================================================

    public static void WriteTickersBinary(string path, IReadOnlyList<string> tickers)
    {
        string directory = Path.GetDirectoryName(path) ?? "";
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        string tempPath = path + ".tmp";
        using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan))
        using (var writer = new BinaryWriter(stream, Encoding.UTF8))
        {
            writer.Write(MagicWatchlist);
            writer.Write(FormatVersion);
            writer.Write(tickers.Count);
            foreach (var ticker in tickers)
            {
                writer.Write(ticker);
            }
        }
        File.Move(tempPath, path, overwrite: true);
    }

    public static bool TryReadTickersBinary(string path, out IReadOnlyList<string> tickers)
    {
        tickers = [];
        if (!File.Exists(path)) return false;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream, Encoding.UTF8);

            uint magic = reader.ReadUInt32();
            if (magic != MagicWatchlist) return false;

            byte version = reader.ReadByte();
            if (version != FormatVersion) return false;

            int count = reader.ReadInt32();
            if (count < 0 || count > 100_000) return false;

            var list = new List<string>(count);
            for (int i = 0; i < count; i++)
            {
                list.Add(reader.ReadString());
            }

            tickers = list;
            return true;
        }
        catch
        {
            return false;
        }
    }

    // =================================================================================
    // 2. METADATA DOANH NGHIỆP (symbols_meta.bin)
    // =================================================================================

    public static void WriteMetaBinary(string path, Dictionary<string, string> names, Dictionary<string, string> exchanges, Dictionary<string, IndustryType> industries)
    {
        string directory = Path.GetDirectoryName(path) ?? "";
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        string tempPath = path + ".tmp";
        using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 16384, FileOptions.SequentialScan))
        using (var writer = new BinaryWriter(stream, Encoding.UTF8))
        {
            writer.Write(MagicMeta);
            writer.Write(FormatVersion);
            writer.Write(names.Count);

            foreach (var kvp in names)
            {
                string ticker = kvp.Key;
                string name = kvp.Value;
                string exchange = exchanges.TryGetValue(ticker, out var ex) ? ex : "HOSE";
                int industry = industries.TryGetValue(ticker, out var ind) ? (int)ind : (int)IndustryType.NonFinancial;

                writer.Write(ticker);
                writer.Write(name);
                writer.Write(exchange);
                writer.Write(industry);
            }
        }
        File.Move(tempPath, path, overwrite: true);
    }

    public static bool TryReadMetaBinary(string path,
        out Dictionary<string, string> names,
        out Dictionary<string, string> exchanges,
        out Dictionary<string, IndustryType> industries)
    {
        names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        exchanges = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        industries = new Dictionary<string, IndustryType>(StringComparer.OrdinalIgnoreCase);

        if (!File.Exists(path)) return false;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16384, FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream, Encoding.UTF8);

            uint magic = reader.ReadUInt32();
            if (magic != MagicMeta) return false;

            byte version = reader.ReadByte();
            if (version != FormatVersion) return false;

            int count = reader.ReadInt32();
            if (count < 0 || count > 500_000) return false;

            for (int i = 0; i < count; i++)
            {
                string ticker = reader.ReadString();
                string name = reader.ReadString();
                string exchange = reader.ReadString();
                int industryCode = reader.ReadInt32();

                names[ticker] = name;
                exchanges[ticker] = exchange;
                industries[ticker] = Enum.IsDefined(typeof(IndustryType), industryCode) ? (IndustryType)industryCode : IndustryType.NonFinancial;
            }

            return true;
        }
        catch
        {
            names.Clear();
            exchanges.Clear();
            industries.Clear();
            return false;
        }
    }

    // =================================================================================
    // 3. TIẾN ĐỘ TẢI BÁO CÁO (last_report_acquisition.bin)
    // =================================================================================

    public static async Task SaveAcquisitionItemsBinaryAsync(string path, IEnumerable<ReportAcquisitionItem> items, CancellationToken ct = default)
    {
        string directory = Path.GetDirectoryName(path) ?? "";
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        var list = items as IReadOnlyList<ReportAcquisitionItem> ?? items.ToList();
        string tempPath = path + ".tmp";

        await Task.Run(() =>
        {
            using var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 16384, FileOptions.SequentialScan);
            using var writer = new BinaryWriter(stream, Encoding.UTF8);

            writer.Write(MagicAcquisition);
            writer.Write(FormatVersion);
            writer.Write(list.Count);

            foreach (var item in list)
            {
                ct.ThrowIfCancellationRequested();
                writer.Write(item.Ticker ?? "");
                writer.Write(item.Year);
                writer.Write(item.Quarter);
                writer.Write(item.Period ?? "");
                writer.Write(item.Status ?? "");
                writer.Write(item.Source ?? "");
                writer.Write(item.Detail ?? "");
                writer.Write(item.UpdatedAt.ToUniversalTime().Ticks);
            }
        }, ct);

        File.Move(tempPath, path, overwrite: true);
    }

    public static async Task<List<ReportAcquisitionItem>?> LoadAcquisitionItemsBinaryAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) return null;

        return await Task.Run(() =>
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16384, FileOptions.SequentialScan);
                using var reader = new BinaryReader(stream, Encoding.UTF8);

                uint magic = reader.ReadUInt32();
                if (magic != MagicAcquisition) return null;

                byte version = reader.ReadByte();
                if (version != FormatVersion) return null;

                int count = reader.ReadInt32();
                if (count < 0 || count > 1_000_000) return null;

                var list = new List<ReportAcquisitionItem>(count);
                for (int i = 0; i < count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    string ticker = reader.ReadString();
                    int year = reader.ReadInt32();
                    int quarter = reader.ReadInt32();
                    string period = reader.ReadString();
                    string status = reader.ReadString();
                    string source = reader.ReadString();
                    string detail = reader.ReadString();
                    long ticks = reader.ReadInt64();
                    DateTime updated = new DateTime(ticks, DateTimeKind.Utc);

                    list.Add(new ReportAcquisitionItem(ticker, year, quarter, period, status, source, detail, updated));
                }

                return list;
            }
            catch
            {
                return null;
            }
        }, ct);
    }

    // =================================================================================
    // 4. TRẠNG THÁI QUÉT BẢNG VÀ RETRY (table_scan_state.bin)
    // =================================================================================

    public sealed record RetryStateItem(string Targets, int Misses, DateTime NextCheckAt);

    public static async Task SaveTableScanStateBinaryAsync(string path, Dictionary<string, RetryStateItem> retries, CancellationToken ct = default)
    {
        string directory = Path.GetDirectoryName(path) ?? "";
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        string tempPath = path + ".tmp";
        await Task.Run(() =>
        {
            using var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 4096, FileOptions.SequentialScan);
            using var writer = new BinaryWriter(stream, Encoding.UTF8);

            writer.Write(MagicScanState);
            writer.Write(FormatVersion);
            writer.Write(retries.Count);

            foreach (var kvp in retries)
            {
                ct.ThrowIfCancellationRequested();
                writer.Write(kvp.Key);
                writer.Write(kvp.Value.Targets ?? "");
                writer.Write(kvp.Value.Misses);
                writer.Write(kvp.Value.NextCheckAt.ToUniversalTime().Ticks);
            }
        }, ct);

        File.Move(tempPath, path, overwrite: true);
    }

    public static async Task<Dictionary<string, RetryStateItem>?> LoadTableScanStateBinaryAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) return null;

        return await Task.Run(() =>
        {
            try
            {
                using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 4096, FileOptions.SequentialScan);
                using var reader = new BinaryReader(stream, Encoding.UTF8);

                uint magic = reader.ReadUInt32();
                if (magic != MagicScanState) return null;

                byte version = reader.ReadByte();
                if (version != FormatVersion) return null;

                int count = reader.ReadInt32();
                if (count < 0 || count > 500_000) return null;

                var result = new Dictionary<string, RetryStateItem>(count, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < count; i++)
                {
                    ct.ThrowIfCancellationRequested();
                    string ticker = reader.ReadString();
                    string targets = reader.ReadString();
                    int misses = reader.ReadInt32();
                    long ticks = reader.ReadInt64();
                    DateTime next = new DateTime(ticks, DateTimeKind.Utc);
                    result[ticker] = new RetryStateItem(targets, misses, next);
                }

                return result;
            }
            catch
            {
                return null;
            }
        }, ct);
    }

    // =================================================================================
    // 5. TRẠNG THÁI TIẾP TỤC TẢI (download_resume_state.bin)
    // =================================================================================

    public static void SaveResumeStateBinary(string path, DownloadResumeState state)
    {
        string directory = Path.GetDirectoryName(path) ?? "";
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        string tempPath = path + ".tmp";
        using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 1024, FileOptions.SequentialScan))
        using (var writer = new BinaryWriter(stream, Encoding.UTF8))
        {
            writer.Write(MagicResumeState);
            writer.Write(FormatVersion);
            writer.Write(state.IsInProgress);
            writer.Write((int)state.Preset);
            writer.Write(state.PresetName ?? "");
            writer.Write(state.Timestamp.ToUniversalTime().Ticks);
        }
        File.Move(tempPath, path, overwrite: true);
    }

    public static bool TryReadResumeStateBinary(string path, out DownloadResumeState? state)
    {
        state = null;
        if (!File.Exists(path)) return false;

        try
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024, FileOptions.SequentialScan);
            using var reader = new BinaryReader(stream, Encoding.UTF8);

            uint magic = reader.ReadUInt32();
            if (magic != MagicResumeState) return false;

            byte version = reader.ReadByte();
            if (version != FormatVersion) return false;

            bool inProgress = reader.ReadBoolean();
            int preset = reader.ReadInt32();
            string presetName = reader.ReadString();
            long ticks = reader.ReadInt64();

            state = new DownloadResumeState
            {
                IsInProgress = inProgress,
                Preset = (DownloadPreset)preset,
                PresetName = presetName,
                Timestamp = new DateTime(ticks, DateTimeKind.Utc).ToLocalTime()
            };
            return true;
        }
        catch
        {
            return false;
        }
    }

    // =================================================================================
    // 6. LƯU TRỮ VÀ TẢI NỘI DUNG NHỊ PHÂN TỔNG QUÁT (.bin CONTAINER CHO TÀI LIỆU NGUỒN)
    // =================================================================================

    public static async Task WritePayloadBinaryAsync(string path, byte[] payload, CancellationToken ct = default)
    {
        string directory = Path.GetDirectoryName(path) ?? "";
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);

        string tempPath = path + ".tmp";
        await using (var stream = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, 16384, FileOptions.SequentialScan))
        {
            byte[] header = new byte[9];
            BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0, 4), MagicPayload);
            header[4] = FormatVersion;
            BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(5, 4), payload.Length);

            await stream.WriteAsync(header, ct);
            await stream.WriteAsync(payload, ct);
        }
        File.Move(tempPath, path, overwrite: true);
    }

    public static async Task<byte[]?> ReadPayloadBinaryAsync(string path, CancellationToken ct = default)
    {
        if (!File.Exists(path)) return null;

        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 16384, FileOptions.SequentialScan);
            if (stream.Length < 9) return null;

            byte[] header = new byte[9];
            await stream.ReadExactlyAsync(header, ct);

            uint magic = BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(0, 4));
            if (magic != MagicPayload) return null;

            byte version = header[4];
            if (version != FormatVersion) return null;

            int length = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(5, 4));
            if (length < 0 || length > 100 * 1024 * 1024) return null;

            byte[] payload = new byte[length];
            await stream.ReadExactlyAsync(payload, ct);
            return payload;
        }
        catch
        {
            return null;
        }
    }

    // =================================================================================
    // 7. BỘ NHỚ ĐỆM NHỊ PHÂN DỮ LIỆU TÀI CHÍNH MÃ (FAST BINARY TICKER DATA CACHE)
    // =================================================================================

    public static string GetTickerCachePath(StorageConfig storage, string ticker)
    {
        string cacheDir = Path.Combine(storage.ExtractedDirectory, ".cache");
        return Path.Combine(cacheDir, $"{ticker.Trim().ToUpperInvariant()}_batch.bin");
    }

    public static string GetMarketSummaryCachePath(StorageConfig storage)
    {
        string cacheDir = Path.Combine(storage.ExtractedDirectory, ".cache");
        return Path.Combine(cacheDir, "market_summary.bin");
    }

    public static async Task<ReportBatch> GetOrLoadReportBatchAsync(StorageConfig storage, SqliteDatabase db, string ticker, bool pdfOnly = false)
    {
        ticker = ticker.Trim().ToUpperInvariant();
        string cachePath = GetTickerCachePath(storage, ticker);

        // Kiểm tra cache nhị phân .bin
        if (!pdfOnly && File.Exists(cachePath) && File.Exists(db.DatabasePath))
        {
            var cacheTime = File.GetLastWriteTimeUtc(cachePath);
            var dbTime = File.GetLastWriteTimeUtc(db.DatabasePath);
            if (cacheTime >= dbTime)
            {
                byte[]? bytes = await ReadPayloadBinaryAsync(cachePath);
                if (bytes != null && bytes.Length > 0)
                {
                    try
                    {
                        var cachedBatch = JsonSerializer.Deserialize<ReportBatch>(bytes, FinancialJsonOptions.Snapshot);
                        if (cachedBatch != null && cachedBatch.Ticker.Equals(ticker, StringComparison.OrdinalIgnoreCase))
                        {
                            return cachedBatch;
                        }
                    }
                    catch
                    {
                        // Fallback nạp lại từ SQLite nếu cache không khớp
                    }
                }
            }
        }

        // Đọc từ SQLite và tự động cập nhật cache nhị phân .bin
        var batch = await db.GetReportBatchAsync(ticker, pdfOnly: pdfOnly) ?? new ReportBatch { Ticker = ticker };
        if (!pdfOnly && batch.PeriodCount > 0)
        {
            _ = Task.Run(async () =>
            {
                try
                {
                    byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(batch, FinancialJsonOptions.Snapshot);
                    await WritePayloadBinaryAsync(cachePath, bytes);
                }
                catch
                {
                    // Cache nền không gây cản trở nghiệp vụ chính
                }
            });
        }

        return batch;
    }

    public static async Task<List<MarketSummaryItem>> GetOrLoadMarketSummaryAsync(StorageConfig storage, SqliteDatabase db, string? ticker = null)
    {
        if (string.IsNullOrWhiteSpace(ticker))
        {
            string cachePath = GetMarketSummaryCachePath(storage);
            if (File.Exists(cachePath) && File.Exists(db.DatabasePath))
            {
                var cacheTime = File.GetLastWriteTimeUtc(cachePath);
                var dbTime = File.GetLastWriteTimeUtc(db.DatabasePath);
                if (cacheTime >= dbTime)
                {
                    byte[]? bytes = await ReadPayloadBinaryAsync(cachePath);
                    if (bytes != null && bytes.Length > 0)
                    {
                        try
                        {
                            var cachedItems = JsonSerializer.Deserialize<List<MarketSummaryItem>>(bytes, FinancialJsonOptions.Snapshot);
                            if (cachedItems != null) return cachedItems;
                        }
                        catch
                        {
                            // Fallback SQLite
                        }
                    }
                }
            }

            var items = await db.GetMarketSummaryItemsAsync(pdfOnly: false, includeEvidence: false);
            _ = Task.Run(async () =>
            {
                try
                {
                    byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(items, FinancialJsonOptions.Snapshot);
                    await WritePayloadBinaryAsync(cachePath, bytes);
                }
                catch { }
            });
            return items;
        }

        return await db.GetMarketSummaryItemsAsync(ticker: ticker, pdfOnly: false);
    }

    public static void InvalidateTickerCache(StorageConfig storage, string ticker)
    {
        try
        {
            string cachePath = GetTickerCachePath(storage, ticker);
            if (File.Exists(cachePath)) File.Delete(cachePath);
            string summaryPath = GetMarketSummaryCachePath(storage);
            if (File.Exists(summaryPath)) File.Delete(summaryPath);
        }
        catch { }
    }

    public static void InvalidateAllTickerCaches(StorageConfig storage)
    {
        try
        {
            string cacheDir = Path.Combine(storage.ExtractedDirectory, ".cache");
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, recursive: true);
            }
        }
        catch { }
    }
}
