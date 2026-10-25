using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.Json;
using System.Threading.Channels;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Parsers;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Infrastructure.Services;

/// <summary>
/// Tiến độ chạy tự động cập nhật BCTC.
/// </summary>
public sealed record AutomaticReportProgress(
    long Sequence,
    int Existing,
    int FoundFiles,
    int AvailableFiles,
    int Downloaded,
    int Digitized,
    int LocalProcessed,
    int LocalTotal,
    int FailedTickers,
    int TargetPeriods,
    bool DiscoveryComplete,
    string Status);

public sealed class AutomaticReportResult
{
    public int CheckedTickers { get; set; }
    public int DownloadedFiles { get; set; }
    public int ConvertedFiles { get; set; }
    public int CompleteFiles { get; set; }
    public int PartialFiles { get; set; }
    public int PendingPdfFiles { get; set; }
    public int FailedTickers { get; set; }
    public PdfDigitalizeResult LocalFiles { get; set; } = new();
    public List<string> Messages { get; } = [];
}

/// <summary>
/// Dịch vụ tự động cập nhật báo cáo tài chính.
/// Nguồn CHÍNH: Lấy trực tiếp từ CafeF Web API (8 quý gần nhất + 5 năm gần nhất, 3 sheet BCTC + 30 chỉ số TC).
/// Số hóa PDF: Là nguồn phụ trợ / lưu trữ thủ công khi cần. Không tự động tải hàng nghìn tệp PDF gây quá tải dung lượng.
/// </summary>
public sealed class AutomaticReportService
{
    private sealed class CallbackProgress<T>(Action<T> report) : IProgress<T>
    {
        public void Report(T value) => report(value);
    }

    public IProgress<AutomaticReportProgress>? LiveProgress { get; set; }
    private long _progressSequence;
    private readonly StorageConfig _storage;
    private readonly SqliteDatabase _db;
    private readonly PdfDigitalizer _digitalizer;
    private readonly IReportPdfSource _source;
    private readonly CafeFFinancialClient _cafefClient;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string StampPath => Path.Combine(_storage.BaseDirectory, "pdf_scan_state.json");

    public AutomaticReportService(
        StorageConfig storage,
        SqliteDatabase db,
        PdfDigitalizer digitalizer,
        IReportPdfSource source,
        CafeFFinancialClient? cafefClient = null)
    {
        _storage = storage;
        _db = db;
        _digitalizer = digitalizer;
        _source = source;
        _cafefClient = cafefClient ?? new CafeFFinancialClient();
    }

    public async Task<AutomaticReportResult> RunAsync(
        DateTime asOf,
        DownloadPreset? manualPreset = null,
        IEnumerable<string>? customTickers = null,
        IProgress<(int Downloaded, int Total, string Status)>? progress = null,
        CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        using var pipeline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        ct = pipeline.Token;

        try
        {
            var result = new AutomaticReportResult();
            var tickersList = customTickers == null
                ? SymbolUniverse.Load(_storage).Tickers
                : customTickers.Where(t => !string.IsNullOrWhiteSpace(t)).Select(t => t.Trim().ToUpperInvariant()).Distinct().ToList();

            if (tickersList.Count == 0)
            {
                progress?.Report((0, 0, "Không có mã cổ phiếu nào trong danh mục."));
                return result;
            }

            int checkedTickers = 0, convertedFiles = 0, completeFiles = 0;
            var messages = new ConcurrentQueue<string>();
            var failedTickers = new ConcurrentDictionary<string, byte>();
            bool discoveryComplete = false;

            void Publish(string status)
            {
                LiveProgress?.Report(new(
                    Interlocked.Increment(ref _progressSequence),
                    Existing: 0,
                    FoundFiles: tickersList.Count,
                    AvailableFiles: checkedTickers,
                    Downloaded: 0,
                    Digitized: Volatile.Read(ref completeFiles),
                    LocalProcessed: checkedTickers,
                    LocalTotal: tickersList.Count,
                    FailedTickers: failedTickers.Count,
                    TargetPeriods: tickersList.Count * 13, // 8 quý + 5 năm = 13 kỳ
                    DiscoveryComplete: discoveryComplete,
                    Status: status));
            }

            Publish("Đang kết nối API CafeF để lấy BCTC 8 quý & 5 năm gần nhất...");

            int parallelWorkers = Math.Min(4, Math.Max(1, Environment.ProcessorCount));

            string extractedDir = _storage.ExtractedDirectory;
            string quyDir = Path.Combine(extractedDir, "BCTC_Theo_Quy");
            string namDir = Path.Combine(extractedDir, "BCTC_Theo_Nam");
            string toanBoKyDir = Path.Combine(extractedDir, "BCTC_ToanBoKy");
            Directory.CreateDirectory(quyDir);
            Directory.CreateDirectory(namDir);
            Directory.CreateDirectory(toanBoKyDir);

            await Parallel.ForEachAsync(tickersList, new ParallelOptions
            {
                MaxDegreeOfParallelism = parallelWorkers,
                CancellationToken = ct
            }, async (ticker, token) =>
            {
                int currentChecked = Interlocked.Increment(ref checkedTickers);
                try
                {
                    string quyFile = Path.Combine(quyDir, $"{ticker}_BCTC_TheoQuy.xlsx");
                    string namFile = Path.Combine(namDir, $"{ticker}_BCTC_TheoNam.xlsx");
                    bool isFull = manualPreset == DownloadPreset.FullHistory;

                    // KIỂM TRA THÔNG MINH: Chỉ tải khi chưa có BCTC mới (tránh tải liên tục)
                    // Nếu mã đã có các file Excel và đã có đủ các kỳ trong DB thì bỏ qua không tải lại
                    bool filesExist = File.Exists(quyFile) && File.Exists(namFile)
                        && new FileInfo(quyFile).Length > 2000 && new FileInfo(namFile).Length > 2000;
                    if (!isFull && filesExist)
                    {
                        var existing = await _db.GetStoredPeriodsAsync(ticker, pdfOnly: false).ConfigureAwait(false);
                        if (existing.Count >= 8)
                        {
                            Interlocked.Add(ref convertedFiles, existing.Count);
                            Interlocked.Increment(ref completeFiles);
                            if (messages.Count < 200)
                                messages.Enqueue($"[CafeF] {ticker}: Đã có đầy đủ BCTC mới nhất & Excel Quý/Năm (bỏ qua tải mạng).");
                            return;
                        }
                    }

                    progress?.Report((currentChecked, tickersList.Count,
                        $"[{ticker}] Đang nạp BCTC CafeF ({currentChecked}/{tickersList.Count} mã)..."));
                    Publish($"[{ticker}] Đang nạp 8 quý & 5 năm từ CafeF...");

                    var tickerData = await _cafefClient.FetchTickerFinancialsAsync(ticker, fullHistory: isFull, token).ConfigureAwait(false);
                    if (tickerData.Periods.Count == 0)
                    {
                        failedTickers.TryAdd(ticker, 0);
                        messages.Enqueue($"[{ticker}] Chưa tìm thấy BCTC từ CafeF.");
                        return;
                    }

                    // Lưu vào cơ sở dữ liệu SQLite
                    foreach (var bs in tickerData.BalanceSheets)
                    {
                        await _db.SaveBalanceSheetAsync(bs, $"CafeF: {ticker} {new ReportPeriod(bs.Year, bs.Quarter).Label}").ConfigureAwait(false);
                    }
                    foreach (var inc in tickerData.IncomeStatements)
                    {
                        await _db.SaveIncomeStatementAsync(inc, $"CafeF: {ticker} {new ReportPeriod(inc.Year, inc.Quarter).Label}").ConfigureAwait(false);
                    }
                    foreach (var cf in tickerData.CashFlows)
                    {
                        await _db.SaveCashFlowAsync(cf, $"CafeF: {ticker} {new ReportPeriod(cf.Year, cf.Quarter).Label}").ConfigureAwait(false);
                    }

                    // Xuất Excel 4 sheet tách riêng folder Quý và Năm
                    var batch = new ReportBatch
                    {
                        Ticker = ticker,
                        BalanceSheets = tickerData.BalanceSheets,
                        IncomeStatements = tickerData.IncomeStatements,
                        CashFlows = tickerData.CashFlows
                    };

                    try
                    {
                        // 1. File Quý riêng vào folder BCTC_Theo_Quy
                        await DataExporter.ExportQuarterlySeriesWorkbookAsync(ticker, batch, quyFile).ConfigureAwait(false);

                        // 2. File Năm riêng vào folder BCTC_Theo_Nam
                        await DataExporter.ExportAnnualSeriesWorkbookAsync(ticker, batch, namFile).ConfigureAwait(false);

                        // 3. File Toàn bộ kỳ vào thư mục gốc extracted
                        string allFile = Path.Combine(toanBoKyDir, $"{ticker}_BCTC_ToanBoKy.xlsx");
                        await DataExporter.ExportPeriodSeriesWorkbookAsync(ticker, batch, allFile).ConfigureAwait(false);
                    }
                    catch (Exception ex)
                    {
                        Debug.WriteLine($"[Excel Export] {ticker}: {ex.Message}");
                    }

                    Interlocked.Add(ref convertedFiles, tickerData.Periods.Count);
                    Interlocked.Increment(ref completeFiles);
                    if (messages.Count < 200)
                        messages.Enqueue($"[CafeF] {ticker}: Đã nạp {tickerData.Periods.Count} kỳ BCTC (tách folder Quý & Năm, đơn vị Tỷ đồng).");
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    failedTickers.TryAdd(ticker, 0);
                    if (messages.Count < 200) messages.Enqueue($"[{ticker}] CafeF: {ex.Message}");
                }
            });

            discoveryComplete = true;
            Publish("Đang cập nhật bảng tổng hợp danh mục BCTC_TongHop_ToanDanhMuc.xlsx...");
            await _digitalizer.RefreshMasterWorkbookAsync(ct).ConfigureAwait(false);

            result.CheckedTickers = checkedTickers;
            result.DownloadedFiles = 0; // Không tải PDF tự động
            result.ConvertedFiles = convertedFiles;
            result.CompleteFiles = completeFiles;
            result.PartialFiles = 0;
            result.PendingPdfFiles = 0;
            result.FailedTickers = failedTickers.Count;
            result.Messages.AddRange(messages);

            Publish($"Hoàn tất: Đã nạp BCTC cho {completeFiles}/{tickersList.Count} mã ({convertedFiles} kỳ báo cáo).");
            progress?.Report((tickersList.Count, tickersList.Count,
                $"Hoàn tất cập nhật {completeFiles}/{tickersList.Count} mã từ CafeF ({convertedFiles} kỳ BCTC, Excel 4 sheet đã tạo)."));

            return result;
        }
        finally
        {
            _gate.Release();
        }
    }
}
