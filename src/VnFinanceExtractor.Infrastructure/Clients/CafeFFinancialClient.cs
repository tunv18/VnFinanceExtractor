using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Infrastructure.Clients;

/// <summary>
/// Client kết nối trực tiếp đến API báo cáo tài chính đầy đủ của CafeF (apiweb.cafef.vn)
/// Cung cấp toàn bộ 3 sheet BCTC chuẩn mực kế toán TT200:
/// 1. Cân đối kế toán (GetReportCDKT - 133 dòng chi tiết, mã TT200: 100, 110, 111...)
/// 2. Kết quả KD (GetReportDetail - 24 dòng chi tiết, bao gồm Chi phí lãi vay mã 24)
/// 3. Lưu chuyển tiền tệ (GetReportLCTT - HDKD, HDDT, HDTC, HDMG)
/// Cho 8 quý gần nhất (TypeTime=QUY) và 5 năm gần nhất (TypeTime=NAM).
/// </summary>
public sealed class CafeFFinancialClient
{
    private readonly HttpClient _http;
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        NumberHandling = JsonNumberHandling.AllowReadingFromString
    };

    static CafeFFinancialClient()
    {
        JsonOptions.Converters.Add(new FlexibleNullableDecimalConverter());
    }

    public CafeFFinancialClient(HttpClient? http = null)
    {
        _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(30) };
        if (!_http.DefaultRequestHeaders.Contains("User-Agent"))
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/120.0.0.0 Safari/537.36");
        }
        if (!_http.DefaultRequestHeaders.Contains("Referer"))
        {
            _http.DefaultRequestHeaders.Add("Referer", "https://cafef.vn/");
        }
    }

    /// <summary>
    /// Lấy trọn bộ dữ liệu tài chính của 1 mã từ CafeF.
    /// Mặc định: 8 quý và 5 năm gần nhất (fullHistory = false).
    /// Toàn bộ lịch sử: tất cả các quý và năm có trên CafeF (fullHistory = true).
    /// </summary>
    public async Task<CafeFTickerData> FetchTickerFinancialsAsync(string ticker, bool fullHistory = false, CancellationToken ct = default)
    {
        ticker = ticker.Trim().ToUpperInvariant();
        var result = new CafeFTickerData { Ticker = ticker };

        int quarterPageSize = fullHistory ? 100 : 8;
        int annualPageSize = fullHistory ? 100 : 8;
        int quarterLimit = fullHistory ? 100 : 8;
        int annualLimit = fullHistory ? 100 : 5;

        // 1. Lấy dữ liệu quý (TypeTime=QUY)
        var quyCdkt = await GetCdktReportAsync(ticker, typeTime: "QUY", pageSize: quarterPageSize, ct).ConfigureAwait(false);
        var quyKqkd = await GetKqkdDetailReportAsync(ticker, typeTime: "QUY", pageSize: quarterPageSize, ct).ConfigureAwait(false);
        var quyLctt = await GetLcttReportAsync(ticker, typeTime: "QUY", pageSize: quarterPageSize, ct).ConfigureAwait(false);
        var quySummary = (quyCdkt == null || quyKqkd == null)
            ? await GetSummaryReportAsync(ticker, typeTime: "QUY", pageSize: quarterPageSize, ct).ConfigureAwait(false)
            : null;

        ProcessPeriods(ticker, quyCdkt, quyKqkd, quyLctt, quySummary, isQuarterly: true, maxPeriods: quarterLimit, result);

        // 2. Lấy dữ liệu năm (TypeTime=NAM)
        var namCdkt = await GetCdktReportAsync(ticker, typeTime: "NAM", pageSize: annualPageSize, ct).ConfigureAwait(false);
        var namKqkd = await GetKqkdDetailReportAsync(ticker, typeTime: "NAM", pageSize: annualPageSize, ct).ConfigureAwait(false);
        var namLctt = await GetLcttReportAsync(ticker, typeTime: "NAM", pageSize: annualPageSize, ct).ConfigureAwait(false);
        var namSummary = (namCdkt == null || namKqkd == null)
            ? await GetSummaryReportAsync(ticker, typeTime: "NAM", pageSize: annualPageSize, ct).ConfigureAwait(false)
            : null;

        ProcessPeriods(ticker, namCdkt, namKqkd, namLctt, namSummary, isQuarterly: false, maxPeriods: annualLimit, result);

        // Sắp xếp periods theo thứ tự thời gian chuẩn
        result.BalanceSheets.Sort((a, b) => new ReportPeriod(a.Year, a.Quarter).CompareTo(new ReportPeriod(b.Year, b.Quarter)));
        result.IncomeStatements.Sort((a, b) => new ReportPeriod(a.Year, a.Quarter).CompareTo(new ReportPeriod(b.Year, b.Quarter)));
        result.CashFlows.Sort((a, b) => new ReportPeriod(a.Year, a.Quarter).CompareTo(new ReportPeriod(b.Year, b.Quarter)));

        return result;
    }

    private async Task<CafeFReportValue?> GetCdktReportAsync(string ticker, string typeTime, int pageSize, CancellationToken ct)
    {
        string url = $"https://apiweb.cafef.vn/api/v2/BCTC/GetReportCDKT?symbol={ticker}&pageIndex=1&pageSize={pageSize}&reportType=ALL&TypeTime={typeTime}";
        try
        {
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var body = await resp.Content.ReadFromJsonAsync<CafeFReportResponse>(JsonOptions, ct).ConfigureAwait(false);
            return body?.IsSuccess == true && body.Value?.Templace.Count > 0 ? body.Value : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CafeF] Lỗi tải CDKT v2 {ticker} ({typeTime}): {ex.Message}");
            return null;
        }
    }

    private async Task<CafeFDetailReportValue?> GetKqkdDetailReportAsync(string ticker, string typeTime, int pageSize, CancellationToken ct)
    {
        string url = $"https://apiweb.cafef.vn/api/v1/BCTC/GetReportDetail?symbol={ticker}&pageIndex=1&pageSize={pageSize}&reportType=KQKD&TypeTime={typeTime}";
        try
        {
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var body = await resp.Content.ReadFromJsonAsync<CafeFDetailReportResponse>(JsonOptions, ct).ConfigureAwait(false);
            return body?.IsSuccess == true && body.Value?.Templace.Count > 0 ? body.Value : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CafeF] Lỗi tải KQKD Detail {ticker} ({typeTime}): {ex.Message}");
            return null;
        }
    }

    private async Task<CafeFReportValue?> GetLcttReportAsync(string ticker, string typeTime, int pageSize, CancellationToken ct)
    {
        string url = $"https://apiweb.cafef.vn/api/v2/BCTC/GetReportLCTT?symbol={ticker}&pageIndex=1&pageSize={pageSize}&reportType=ALL&TypeTime={typeTime}";
        try
        {
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var body = await resp.Content.ReadFromJsonAsync<CafeFReportResponse>(JsonOptions, ct).ConfigureAwait(false);
            return body?.IsSuccess == true ? body.Value : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CafeF] Lỗi tải LCTT {ticker} ({typeTime}): {ex.Message}");
            return null;
        }
    }

    private async Task<CafeFReportValue?> GetSummaryReportAsync(string ticker, string typeTime, int pageSize, CancellationToken ct)
    {
        string url = $"https://apiweb.cafef.vn/api/v1/BCTC/GetReportSummary?symbol={ticker}&pageIndex=1&pageSize={pageSize}&reportType=ALL&TypeTime={typeTime}";
        try
        {
            using var resp = await _http.GetAsync(url, ct).ConfigureAwait(false);
            if (!resp.IsSuccessStatusCode) return null;
            var body = await resp.Content.ReadFromJsonAsync<CafeFReportResponse>(JsonOptions, ct).ConfigureAwait(false);
            return body?.IsSuccess == true ? body.Value : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            Debug.WriteLine($"[CafeF] Lỗi tải Summary {ticker} ({typeTime}): {ex.Message}");
            return null;
        }
    }

    private static void ProcessPeriods(
        string ticker,
        CafeFReportValue? cdkt,
        CafeFDetailReportValue? kqkd,
        CafeFReportValue? lctt,
        CafeFReportValue? fallbackSummary,
        bool isQuarterly,
        int maxPeriods,
        CafeFTickerData outData)
    {
        var periodsSet = new List<string>();

        void CollectTimes(IEnumerable<string?> times)
        {
            foreach (var t in times)
            {
                if (!string.IsNullOrWhiteSpace(t) && !periodsSet.Contains(t))
                    periodsSet.Add(t);
            }
        }

        if (cdkt?.Data != null)
            CollectTimes(cdkt.Data.SelectMany(s => s.Data.Select(p => p.Time)));
        if (kqkd?.Data != null)
            CollectTimes(kqkd.Data.Select(p => p.Time));
        if (lctt?.Data != null)
            CollectTimes(lctt.Data.SelectMany(s => s.Data.Select(p => p.Time)));
        if (fallbackSummary?.Data != null)
            CollectTimes(fallbackSummary.Data.SelectMany(s => s.Data.Select(p => p.Time)));

        var selectedPeriods = periodsSet.Take(maxPeriods).ToList();

        foreach (string timeStr in selectedPeriods)
        {
            if (!TryParsePeriod(timeStr, out int year, out int quarter)) continue;
            if (isQuarterly && quarter == 0) continue;
            if (!isQuarterly && quarter > 0) continue;

            var period = new ReportPeriod(year, quarter);
            if (!outData.Periods.Any(p => p.Year == year && p.Quarter == quarter))
                outData.Periods.Add(period);

            // 1. CÂN ĐỐI KẾ TOÁN
            var bs = MapBalanceSheet(ticker, year, quarter, cdkt, fallbackSummary, timeStr);
            if (bs != null) outData.BalanceSheets.Add(bs);

            // 2. KẾT QUẢ KINH DOANH
            var inc = MapIncomeStatement(ticker, year, quarter, kqkd, fallbackSummary, timeStr);
            if (inc != null) outData.IncomeStatements.Add(inc);

            // 3. LƯU CHUYỂN TIỀN TỆ
            if (lctt != null)
            {
                var cf = MapCashFlow(ticker, year, quarter, lctt, timeStr);
                outData.CashFlows.Add(cf);
            }
        }
    }

    private static BalanceSheet? MapBalanceSheet(
        string ticker,
        int year,
        int quarter,
        CafeFReportValue? cdkt,
        CafeFReportValue? fallbackSummary,
        string timeStr)
    {
        var bs = new BalanceSheet
        {
            Ticker = ticker,
            Year = year,
            Quarter = quarter
        };

        var mappedFields = new HashSet<string>();
        int rowIndex = 0;

        // Ưu tiên dùng GetReportCDKT đầy đủ (133 dòng, TN và NV)
        if (cdkt?.Templace != null && cdkt.Templace.Count > 0)
        {
            var valLookup = new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);
            if (cdkt.Data != null)
            {
                foreach (var sec in cdkt.Data)
                {
                    var periodData = sec.Data?.FirstOrDefault(p => p.Time.Equals(timeStr, StringComparison.OrdinalIgnoreCase));
                    if (periodData?.Data == null) continue;
                    foreach (var item in periodData.Data)
                    {
                        if (item.Value.HasValue) valLookup[item.Code] = item.Value.Value;
                    }
                }
            }

            foreach (var sec in cdkt.Templace)
            {
                if (sec.Data == null) continue;
                foreach (var item in sec.Data)
                {
                    decimal? val = valLookup.TryGetValue(item.Code, out decimal v) ? v : null;
                    bs.StandardRows.Add(new BctcStandardRow
                    {
                        RowIndex = ++rowIndex,
                        ReportType = "BS",
                        ItemCode = item.Code,
                        ItemName = item.Name,
                        CurrentPeriod = val,
                        IsBold = item.Lever == 1
                    });

                    if (!val.HasValue) continue;
                    decimal num = val.Value;
                    string code = item.Code.Trim();
                    string name = item.Name.ToLowerInvariant();

                    if (code == "100" || (code == "CDKT_17" || name.Contains("tài sản ngắn hạn") && item.Lever == 1))
                    {
                        bs.ShortTermAssets = num; mappedFields.Add(nameof(BalanceSheet.ShortTermAssets));
                    }
                    else if (code == "110" || code == "CDKT_18" || name.Contains("tiền và các khoản tương đương tiền"))
                    {
                        bs.CashAndEquivalents = num; mappedFields.Add(nameof(BalanceSheet.CashAndEquivalents));
                    }
                    else if (code == "120" || code == "CDKT_19" || name.Contains("đầu tư tài chính ngắn hạn"))
                    {
                        bs.ShortTermInvestments = num; mappedFields.Add(nameof(BalanceSheet.ShortTermInvestments));
                    }
                    else if (code == "130" || code == "CDKT_20" || name.Contains("phải thu ngắn hạn"))
                    {
                        bs.ShortTermReceivables = num; mappedFields.Add(nameof(BalanceSheet.ShortTermReceivables));
                    }
                    else if (code == "140" || code == "CDKT_21" || name.Contains("hàng tồn kho"))
                    {
                        bs.Inventories = num; mappedFields.Add(nameof(BalanceSheet.Inventories));
                    }
                    else if (code == "150" || code == "CDKT_22" || name.Contains("tài sản ngắn hạn khác"))
                    {
                        bs.OtherShortTermAssets = num; mappedFields.Add(nameof(BalanceSheet.OtherShortTermAssets));
                    }
                    else if (code == "200" || (code == "CDKT_23" || name.Contains("tài sản dài hạn") && item.Lever == 1))
                    {
                        bs.LongTermAssets = num; mappedFields.Add(nameof(BalanceSheet.LongTermAssets));
                    }
                    else if (code == "210" || name.Contains("phải thu dài hạn"))
                    {
                        bs.LongTermReceivables = num; mappedFields.Add(nameof(BalanceSheet.LongTermReceivables));
                    }
                    else if (code == "220" || code == "CDKT_24" || name.Contains("tài sản cố định"))
                    {
                        bs.FixedAssets = num; mappedFields.Add(nameof(BalanceSheet.FixedAssets));
                    }
                    else if (code == "230" || code == "CDKT_25" || name.Contains("bất động sản đầu tư"))
                    {
                        bs.InvestmentProperty = num; mappedFields.Add(nameof(BalanceSheet.InvestmentProperty));
                    }
                    else if (code == "240" || name.Contains("tài sản dở dang dài hạn"))
                    {
                        bs.LongTermInProgressAssets = num; mappedFields.Add(nameof(BalanceSheet.LongTermInProgressAssets));
                    }
                    else if (code == "250" || code == "CDKT_26" || name.Contains("đầu tư tài chính dài hạn"))
                    {
                        bs.LongTermInvestments = num; mappedFields.Add(nameof(BalanceSheet.LongTermInvestments));
                    }
                    else if (code == "260" || name.Contains("tài sản dài hạn khác"))
                    {
                        bs.OtherLongTermAssets = num; mappedFields.Add(nameof(BalanceSheet.OtherLongTermAssets));
                    }
                    else if (code == "270" || code == "CDKT_27" || name.Contains("tổng cộng tài sản"))
                    {
                        bs.TotalAssets = num; mappedFields.Add(nameof(BalanceSheet.TotalAssets));
                    }
                    else if (code == "300" || code == "CDKT_28" || (name.Contains("nợ phải trả") && item.Lever == 1))
                    {
                        bs.Liabilities = num; mappedFields.Add(nameof(BalanceSheet.Liabilities));
                    }
                    else if (code == "310" || code == "CDKT_29" || name.Contains("nợ ngắn hạn"))
                    {
                        bs.ShortTermLiabilities = num; mappedFields.Add(nameof(BalanceSheet.ShortTermLiabilities));
                    }
                    else if (code is "319" or "320" || (name.Contains("vay") && name.Contains("ngắn hạn")))
                    {
                        bs.ShortTermDebt = num; mappedFields.Add(nameof(BalanceSheet.ShortTermDebt));
                    }
                    else if (code == "330" || code == "CDKT_30" || name.Contains("nợ dài hạn"))
                    {
                        bs.LongTermLiabilities = num; mappedFields.Add(nameof(BalanceSheet.LongTermLiabilities));
                    }
                    else if (code is "338" or "340" || (name.Contains("vay") && name.Contains("dài hạn")))
                    {
                        bs.LongTermDebt = num; mappedFields.Add(nameof(BalanceSheet.LongTermDebt));
                    }
                    else if (code == "400" || code == "CDKT_31" || (name.Contains("vốn chủ sở hữu") && item.Lever == 1))
                    {
                        bs.Equity = num; mappedFields.Add(nameof(BalanceSheet.Equity));
                    }
                    else if (code == "411" || code == "CDKT_32" || name.Contains("vốn đầu tư của chủ sở hữu") || name.Contains("vốn góp"))
                    {
                        bs.ShareCapital = num; mappedFields.Add(nameof(BalanceSheet.ShareCapital));
                    }
                    else if (code == "412" || code == "CDKT_33" || name.Contains("thặng dư vốn cổ phần"))
                    {
                        bs.SharePremium = num; mappedFields.Add(nameof(BalanceSheet.SharePremium));
                    }
                    else if (code == "421" || code == "CDKT_34" || name.Contains("lợi nhuận sau thuế chưa phân phối"))
                    {
                        bs.UndistributedEarnings = num; mappedFields.Add(nameof(BalanceSheet.UndistributedEarnings));
                    }
                    else if (code == "440" || code == "CDKT_36" || name.Contains("tổng cộng nguồn vốn"))
                    {
                        bs.TotalResources = num; mappedFields.Add(nameof(BalanceSheet.TotalResources));
                    }
                }
            }
        }
        else if (fallbackSummary != null)
        {
            // Fallback sang GetReportSummary
            var cdktSection = fallbackSummary.Templace?.FirstOrDefault(t => t.Code.Equals("CDKT", StringComparison.OrdinalIgnoreCase));
            var periodData = fallbackSummary.Data?.FirstOrDefault(d => d.Code.Equals("CDKT", StringComparison.OrdinalIgnoreCase))
                ?.Data?.FirstOrDefault(p => p.Time.Equals(timeStr, StringComparison.OrdinalIgnoreCase));

            var valLookup = periodData?.Data?.Where(d => d.Value.HasValue)
                .ToDictionary(d => d.Code, d => d.Value!.Value, StringComparer.OrdinalIgnoreCase)
                ?? new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

            if (cdktSection?.Data != null)
            {
                foreach (var item in cdktSection.Data)
                {
                    decimal? val = valLookup.TryGetValue(item.Code, out decimal v) ? v : null;
                    bs.StandardRows.Add(new BctcStandardRow
                    {
                        RowIndex = ++rowIndex,
                        ReportType = "BS",
                        ItemCode = StandardizeItemCode("BS", item.Code, item.Name),
                        ItemName = item.Name,
                        CurrentPeriod = val,
                        IsBold = item.Lever == 1
                    });

                    if (!val.HasValue) continue;
                    decimal num = val.Value;
                    string code = item.Code.ToUpperInvariant();
                    string name = item.Name.ToLowerInvariant();

                    if (code == "CDKT_27" || name.Contains("tổng cộng tài sản"))
                    {
                        bs.TotalAssets = num; mappedFields.Add(nameof(BalanceSheet.TotalAssets));
                    }
                    else if (code == "CDKT_17" || name.Contains("tài sản ngắn hạn"))
                    {
                        bs.ShortTermAssets = num; mappedFields.Add(nameof(BalanceSheet.ShortTermAssets));
                    }
                    else if (code == "CDKT_18" || name.Contains("tiền và các khoản tương đương tiền"))
                    {
                        bs.CashAndEquivalents = num; mappedFields.Add(nameof(BalanceSheet.CashAndEquivalents));
                    }
                    else if (code == "CDKT_19" || name.Contains("đầu tư tài chính ngắn hạn"))
                    {
                        bs.ShortTermInvestments = num; mappedFields.Add(nameof(BalanceSheet.ShortTermInvestments));
                    }
                    else if (code == "CDKT_20" || name.Contains("phải thu ngắn hạn"))
                    {
                        bs.ShortTermReceivables = num; mappedFields.Add(nameof(BalanceSheet.ShortTermReceivables));
                    }
                    else if (code == "CDKT_21" || name.Contains("hàng tồn kho"))
                    {
                        bs.Inventories = num; mappedFields.Add(nameof(BalanceSheet.Inventories));
                    }
                    else if (code == "CDKT_22" || name.Contains("tài sản ngắn hạn khác"))
                    {
                        bs.OtherShortTermAssets = num; mappedFields.Add(nameof(BalanceSheet.OtherShortTermAssets));
                    }
                    else if (code == "CDKT_23" || name.Contains("tài sản dài hạn"))
                    {
                        bs.LongTermAssets = num; mappedFields.Add(nameof(BalanceSheet.LongTermAssets));
                    }
                    else if (code == "CDKT_24" || name.Contains("tài sản cố định"))
                    {
                        bs.FixedAssets = num; mappedFields.Add(nameof(BalanceSheet.FixedAssets));
                    }
                    else if (code == "CDKT_25" || name.Contains("bất động sản đầu tư"))
                    {
                        bs.InvestmentProperty = num; mappedFields.Add(nameof(BalanceSheet.InvestmentProperty));
                    }
                    else if (code == "CDKT_26" || name.Contains("đầu tư tài chính dài hạn"))
                    {
                        bs.LongTermInvestments = num; mappedFields.Add(nameof(BalanceSheet.LongTermInvestments));
                    }
                    else if (code == "CDKT_28" || name.Contains("nợ phải trả"))
                    {
                        bs.Liabilities = num; mappedFields.Add(nameof(BalanceSheet.Liabilities));
                    }
                    else if (code == "CDKT_29" || name.Contains("nợ ngắn hạn"))
                    {
                        bs.ShortTermLiabilities = num; mappedFields.Add(nameof(BalanceSheet.ShortTermLiabilities));
                    }
                    else if (code == "CDKT_30" || name.Contains("nợ dài hạn"))
                    {
                        bs.LongTermLiabilities = num; mappedFields.Add(nameof(BalanceSheet.LongTermLiabilities));
                    }
                    else if (code == "CDKT_31" || name.Contains("vốn chủ sở hữu"))
                    {
                        bs.Equity = num; mappedFields.Add(nameof(BalanceSheet.Equity));
                    }
                    else if (code == "CDKT_32" || name.Contains("vốn đầu tư của chủ sở hữu"))
                    {
                        bs.ShareCapital = num; mappedFields.Add(nameof(BalanceSheet.ShareCapital));
                    }
                    else if (code == "CDKT_33" || name.Contains("thặng dư vốn cổ phần"))
                    {
                        bs.SharePremium = num; mappedFields.Add(nameof(BalanceSheet.SharePremium));
                    }
                    else if (code == "CDKT_34" || name.Contains("lợi nhuận sau thuế chưa phân phối"))
                    {
                        bs.UndistributedEarnings = num; mappedFields.Add(nameof(BalanceSheet.UndistributedEarnings));
                    }
                    else if (code == "CDKT_36" || name.Contains("tổng cộng nguồn vốn"))
                    {
                        bs.TotalResources = num; mappedFields.Add(nameof(BalanceSheet.TotalResources));
                    }
                }
            }
        }

        if (bs.TotalResources == 0 && (bs.Liabilities > 0 || bs.Equity > 0))
        {
            bs.TotalResources = bs.Liabilities + bs.Equity;
            mappedFields.Add(nameof(BalanceSheet.TotalResources));
        }

        bs.Evidence = new StatementEvidence
        {
            ExtractionVersion = "cafef-v1",
            Unit = "VNĐ",
            UnitMultiplier = 1m,
            Scope = "Hợp nhất",
            Fields = [.. mappedFields]
        };
        foreach (var f in mappedFields)
        {
            var prop = typeof(BalanceSheet).GetProperty(f);
            if (prop != null) bs.Evidence.Values[f] = (decimal)prop.GetValue(bs)!;
        }

        return bs;
    }

    private static IncomeStatement? MapIncomeStatement(
        string ticker,
        int year,
        int quarter,
        CafeFDetailReportValue? kqkd,
        CafeFReportValue? fallbackSummary,
        string timeStr)
    {
        var inc = new IncomeStatement
        {
            Ticker = ticker,
            Year = year,
            Quarter = quarter
        };

        var mappedFields = new HashSet<string>();
        int rowIndex = 0;

        // Ưu tiên dùng GetReportDetail (24 dòng chi tiết, mã 1, 2, 10, 11, 20, 22, 23, 24...)
        if (kqkd?.Templace != null && kqkd.Templace.Count > 0)
        {
            var periodData = kqkd.Data?.FirstOrDefault(p => p.Time.Equals(timeStr, StringComparison.OrdinalIgnoreCase));
            var valLookup = periodData?.Data?.Where(d => d.Value.HasValue)
                .ToDictionary(d => d.Code, d => d.Value!.Value, StringComparer.OrdinalIgnoreCase)
                ?? new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

            foreach (var item in kqkd.Templace)
            {
                decimal? val = valLookup.TryGetValue(item.Code, out decimal v) ? v : null;
                string stdCode = StandardizeItemCode("IS", item.Code, item.Name);
                inc.StandardRows.Add(new BctcStandardRow
                {
                    RowIndex = ++rowIndex,
                    ReportType = "IS",
                    ItemCode = stdCode,
                    ItemName = item.Name,
                    CurrentPeriod = val,
                    IsBold = item.Lever == 1
                });

                if (!val.HasValue) continue;
                decimal num = val.Value;
                string code = item.Code.Trim();
                string name = item.Name.ToLowerInvariant();

                if (code == "1" || name.Contains("doanh thu bán hàng và cung cấp dịch vụ"))
                {
                    inc.GrossRevenue = num; mappedFields.Add(nameof(IncomeStatement.GrossRevenue));
                }
                else if (code == "2" || name.Contains("giảm trừ doanh thu"))
                {
                    inc.RevenueDeductions = num; mappedFields.Add(nameof(IncomeStatement.RevenueDeductions));
                }
                else if (code == "10" || code == "KQKD_2" || name.Contains("doanh thu thuần"))
                {
                    inc.NetRevenue = num; mappedFields.Add(nameof(IncomeStatement.NetRevenue));
                }
                else if (code == "11" || code == "KQKD_3" || name.Contains("giá vốn hàng bán"))
                {
                    inc.CostOfGoodsSold = num; mappedFields.Add(nameof(IncomeStatement.CostOfGoodsSold));
                }
                else if (code == "20" || code == "KQKD_4" || name.Contains("lợi nhuận gộp"))
                {
                    inc.GrossProfit = num; mappedFields.Add(nameof(IncomeStatement.GrossProfit));
                }
                else if (code == "22" || code == "KQKD_5" || name.Contains("doanh thu hoạt động tài chính"))
                {
                    inc.FinancialIncome = num; mappedFields.Add(nameof(IncomeStatement.FinancialIncome));
                }
                else if (code == "23" || code == "KQKD_6" || (name.Contains("chi phí tài chính") && !name.Contains("lãi vay")))
                {
                    inc.FinancialExpenses = num; mappedFields.Add(nameof(IncomeStatement.FinancialExpenses));
                }
                else if (code == "24" || name.Contains("chi phí lãi vay") || name.Contains("lãi vay"))
                {
                    inc.InterestExpense = num; mappedFields.Add(nameof(IncomeStatement.InterestExpense));
                }
                else if (code == "25" || code == "KQKD_7" || name.Contains("chi phí bán hàng"))
                {
                    inc.SellingExpenses = num; mappedFields.Add(nameof(IncomeStatement.SellingExpenses));
                }
                else if (code == "26" || code == "KQKD_8" || name.Contains("chi phí quản lý doanh nghiệp"))
                {
                    inc.GeneralAdminExpenses = num; mappedFields.Add(nameof(IncomeStatement.GeneralAdminExpenses));
                }
                else if (code == "30" || code == "KQKD_9" || name.Contains("lợi nhuận thuần từ hoạt động kinh doanh"))
                {
                    inc.OperatingProfit = num; mappedFields.Add(nameof(IncomeStatement.OperatingProfit));
                }
                else if (code == "31" || name.Contains("thu nhập khác"))
                {
                    inc.OtherIncome = num; mappedFields.Add(nameof(IncomeStatement.OtherIncome));
                }
                else if (code == "32" || name.Contains("chi phí khác"))
                {
                    inc.OtherExpenses = num; mappedFields.Add(nameof(IncomeStatement.OtherExpenses));
                }
                else if (code == "40" || code == "KQKD_10" || name.Contains("lợi nhuận khác"))
                {
                    inc.OtherProfit = num; mappedFields.Add(nameof(IncomeStatement.OtherProfit));
                }
                else if (code == "50" || code == "KQKD_12" || (name.Contains("lợi nhuận") && name.Contains("trước thuế")))
                {
                    inc.ProfitBeforeTax = num; mappedFields.Add(nameof(IncomeStatement.ProfitBeforeTax));
                }
                else if (code == "51" || name.Contains("thuế tndn hiện hành"))
                {
                    inc.CurrentTaxExpense = num; mappedFields.Add(nameof(IncomeStatement.CurrentTaxExpense));
                }
                else if (code == "52" || name.Contains("thuế tndn hoãn lại"))
                {
                    inc.DeferredTaxExpense = num; mappedFields.Add(nameof(IncomeStatement.DeferredTaxExpense));
                }
                else if (code == "60" || code == "KQKD_13" || (name.Contains("lợi nhuận") && name.Contains("sau thuế")))
                {
                    inc.ProfitAfterTax = num; mappedFields.Add(nameof(IncomeStatement.ProfitAfterTax));
                }
                else if (code == "70" || code == "KQKD_15" || name.Contains("lãi cơ bản trên cổ phiếu"))
                {
                    inc.BasicEarningsPerShare = num; mappedFields.Add(nameof(IncomeStatement.BasicEarningsPerShare));
                }
            }
        }
        else if (fallbackSummary != null)
        {
            // Fallback sang GetReportSummary
            var kqkdSection = fallbackSummary.Templace?.FirstOrDefault(t => t.Code.Equals("KQKD", StringComparison.OrdinalIgnoreCase));
            var periodData = fallbackSummary.Data?.FirstOrDefault(d => d.Code.Equals("KQKD", StringComparison.OrdinalIgnoreCase))
                ?.Data?.FirstOrDefault(p => p.Time.Equals(timeStr, StringComparison.OrdinalIgnoreCase));

            var valLookup = periodData?.Data?.Where(d => d.Value.HasValue)
                .ToDictionary(d => d.Code, d => d.Value!.Value, StringComparer.OrdinalIgnoreCase)
                ?? new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

            if (kqkdSection?.Data != null)
            {
                foreach (var item in kqkdSection.Data)
                {
                    decimal? val = valLookup.TryGetValue(item.Code, out decimal v) ? v : null;
                    string stdCode = StandardizeItemCode("IS", item.Code, item.Name);
                    inc.StandardRows.Add(new BctcStandardRow
                    {
                        RowIndex = ++rowIndex,
                        ReportType = "IS",
                        ItemCode = stdCode,
                        ItemName = item.Name,
                        CurrentPeriod = val,
                        IsBold = item.Lever == 1
                    });

                    if (!val.HasValue) continue;
                    decimal num = val.Value;
                    string code = item.Code.ToUpperInvariant();
                    string name = item.Name.ToLowerInvariant();

                    if (code == "KQKD_2" || name.Contains("doanh thu thuần"))
                    {
                        inc.NetRevenue = num; mappedFields.Add(nameof(IncomeStatement.NetRevenue));
                    }
                    else if (code == "KQKD_3" || name.Contains("giá vốn hàng bán"))
                    {
                        inc.CostOfGoodsSold = num; mappedFields.Add(nameof(IncomeStatement.CostOfGoodsSold));
                    }
                    else if (code == "KQKD_4" || name.Contains("lợi nhuận gộp"))
                    {
                        inc.GrossProfit = num; mappedFields.Add(nameof(IncomeStatement.GrossProfit));
                    }
                    else if (code == "KQKD_5" || name.Contains("doanh thu hoạt động tài chính"))
                    {
                        inc.FinancialIncome = num; mappedFields.Add(nameof(IncomeStatement.FinancialIncome));
                    }
                    else if (code == "KQKD_6" || name.Contains("chi phí tài chính"))
                    {
                        inc.FinancialExpenses = num; mappedFields.Add(nameof(IncomeStatement.FinancialExpenses));
                    }
                    else if (code == "KQKD_7" || name.Contains("chi phí bán hàng"))
                    {
                        inc.SellingExpenses = num; mappedFields.Add(nameof(IncomeStatement.SellingExpenses));
                    }
                    else if (code == "KQKD_8" || name.Contains("chi phí quản lý doanh nghiệp"))
                    {
                        inc.GeneralAdminExpenses = num; mappedFields.Add(nameof(IncomeStatement.GeneralAdminExpenses));
                    }
                    else if (code == "KQKD_9" || name.Contains("lợi nhuận thuần từ hoạt động kinh doanh"))
                    {
                        inc.OperatingProfit = num; mappedFields.Add(nameof(IncomeStatement.OperatingProfit));
                    }
                    else if (code == "KQKD_10" || name.Contains("lợi nhuận khác"))
                    {
                        inc.OtherProfit = num; mappedFields.Add(nameof(IncomeStatement.OtherProfit));
                    }
                    else if (code == "KQKD_12" || (name.Contains("lợi nhuận") && name.Contains("trước thuế")))
                    {
                        inc.ProfitBeforeTax = num; mappedFields.Add(nameof(IncomeStatement.ProfitBeforeTax));
                    }
                    else if (code == "KQKD_13" || (name.Contains("lợi nhuận") && name.Contains("sau thuế")))
                    {
                        inc.ProfitAfterTax = num; mappedFields.Add(nameof(IncomeStatement.ProfitAfterTax));
                    }
                    else if (code == "KQKD_15" || name.Contains("lãi cơ bản trên cổ phiếu"))
                    {
                        inc.BasicEarningsPerShare = num; mappedFields.Add(nameof(IncomeStatement.BasicEarningsPerShare));
                    }
                }
            }
        }

        // Tự suy diễn lợi nhuận gộp nếu có doanh thu và giá vốn mà chưa có LN gộp
        if (inc.GrossProfit == 0 && inc.NetRevenue > 0 && inc.CostOfGoodsSold > 0)
        {
            inc.GrossProfit = inc.NetRevenue - inc.CostOfGoodsSold;
            mappedFields.Add(nameof(IncomeStatement.GrossProfit));
        }

        inc.Evidence = new StatementEvidence
        {
            ExtractionVersion = "cafef-v1",
            Unit = "VNĐ",
            UnitMultiplier = 1m,
            Scope = "Hợp nhất",
            Fields = [.. mappedFields]
        };
        foreach (var f in mappedFields)
        {
            var prop = typeof(IncomeStatement).GetProperty(f);
            if (prop != null) inc.Evidence.Values[f] = (decimal)prop.GetValue(inc)!;
        }

        return inc;
    }

    private static CashFlowStatement MapCashFlow(string ticker, int year, int quarter, CafeFReportValue lctt, string timeStr)
    {
        var cf = new CashFlowStatement
        {
            Ticker = ticker,
            Year = year,
            Quarter = quarter
        };

        var mappedFields = new HashSet<string>();
        int rowIndex = 0;

        foreach (var sec in lctt.Data)
        {
            var periodData = sec.Data?.FirstOrDefault(p => p.Time.Equals(timeStr, StringComparison.OrdinalIgnoreCase));
            var valLookup = periodData?.Data?.Where(d => d.Value.HasValue)
                .ToDictionary(d => d.Code, d => d.Value!.Value, StringComparer.OrdinalIgnoreCase)
                ?? new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase);

            var template = lctt.Templace?.FirstOrDefault(t => t.Code.Equals(sec.Code, StringComparison.OrdinalIgnoreCase));
            if (template?.Data == null) continue;

            foreach (var item in template.Data)
            {
                decimal? val = valLookup.TryGetValue(item.Code, out decimal v) ? v : null;
                string stdCode = StandardizeItemCode("CF", item.Code, item.Name);
                cf.StandardRows.Add(new BctcStandardRow
                {
                    RowIndex = ++rowIndex,
                    ReportType = "CF",
                    ItemCode = stdCode,
                    ItemName = item.Name,
                    CurrentPeriod = val,
                    IsBold = item.Lever == 1
                });

                if (!val.HasValue) continue;
                decimal num = val.Value;
                string name = item.Name.ToLowerInvariant();
                string code = item.Code.ToUpperInvariant();

                if (code == "HDKD_20" || name.Contains("lưu chuyển tiền thuần từ hoạt động kinh doanh"))
                {
                    cf.OperatingCashFlow = num; mappedFields.Add(nameof(CashFlowStatement.OperatingCashFlow));
                }
                else if (code == "HDDT_22" || (name.Contains("mua sắm") && name.Contains("tscđ")))
                {
                    cf.CapitalExpenditure = num; mappedFields.Add(nameof(CashFlowStatement.CapitalExpenditure));
                }
                else if (code == "HDDT_29" || name.Contains("lưu chuyển tiền thuần từ hoạt động đầu tư"))
                {
                    cf.InvestingCashFlow = num; mappedFields.Add(nameof(CashFlowStatement.InvestingCashFlow));
                }
                else if (code == "HDTC_38" || name.Contains("lưu chuyển tiền thuần từ hoạt động tài chính"))
                {
                    cf.FinancingCashFlow = num; mappedFields.Add(nameof(CashFlowStatement.FinancingCashFlow));
                }
                else if (code == "HDTC_39" || name.Contains("lưu chuyển tiền thuần trong kỳ"))
                {
                    cf.NetCashFlow = num; mappedFields.Add(nameof(CashFlowStatement.NetCashFlow));
                }
                else if (code == "HDTC_40" || name.Contains("tiền và tương đương tiền đầu kỳ"))
                {
                    cf.BeginningCash = num; mappedFields.Add(nameof(CashFlowStatement.BeginningCash));
                }
                else if (code == "HDTC_42" || name.Contains("tiền và tương đương tiền cuối kỳ"))
                {
                    cf.EndingCash = num; mappedFields.Add(nameof(CashFlowStatement.EndingCash));
                }
            }
        }

        cf.Evidence = new StatementEvidence
        {
            ExtractionVersion = "cafef-v1",
            Unit = "VNĐ",
            UnitMultiplier = 1m,
            Scope = "Hợp nhất",
            Fields = [.. mappedFields]
        };
        foreach (var f in mappedFields)
        {
            var prop = typeof(CashFlowStatement).GetProperty(f);
            if (prop != null) cf.Evidence.Values[f] = (decimal)prop.GetValue(cf)!;
        }

        return cf;
    }

    /// <summary>
    /// Chuẩn hóa mã chỉ tiêu sang chuẩn TT200:
    /// Nếu mã gốc đã là số (100, 110, 10, 20...) thì giữ nguyên.
    /// Nếu mã gốc dạng CDKT_17, KQKD_2... thì ánh xạ sang mã TT200 chính thức.
    /// </summary>
    public static string StandardizeItemCode(string reportType, string code, string name)
    {
        code = code.Trim();
        if (int.TryParse(code, out int num) && num > 0)
        {
            // Đã là mã TT200 (ví dụ: 100, 110, 111, 10, 20, 24...)
            return num < 10 ? $"0{num}" : code;
        }

        // Ánh xạ mã CafeF v1 sang TT200
        return (reportType, code.ToUpperInvariant()) switch
        {
            ("BS", "CDKT_17") => "100",
            ("BS", "CDKT_18") => "110",
            ("BS", "CDKT_19") => "120",
            ("BS", "CDKT_20") => "130",
            ("BS", "CDKT_21") => "140",
            ("BS", "CDKT_22") => "150",
            ("BS", "CDKT_23") => "200",
            ("BS", "CDKT_24") => "220",
            ("BS", "CDKT_25") => "230",
            ("BS", "CDKT_26") => "250",
            ("BS", "CDKT_27") => "270",
            ("BS", "CDKT_28") => "300",
            ("BS", "CDKT_29") => "310",
            ("BS", "CDKT_30") => "330",
            ("BS", "CDKT_31") => "400",
            ("BS", "CDKT_32") => "411",
            ("BS", "CDKT_33") => "412",
            ("BS", "CDKT_34") => "421",
            ("BS", "CDKT_35") => "429",
            ("BS", "CDKT_36") => "440",

            ("IS", "KQKD_1") => "01",
            ("IS", "KQKD_2") => "10",
            ("IS", "KQKD_3") => "11",
            ("IS", "KQKD_4") => "20",
            ("IS", "KQKD_5") => "21",
            ("IS", "KQKD_6") => "22",
            ("IS", "KQKD_7") => "25",
            ("IS", "KQKD_8") => "26",
            ("IS", "KQKD_9") => "30",
            ("IS", "KQKD_10") => "40",
            ("IS", "KQKD_11") => "27",
            ("IS", "KQKD_12") => "50",
            ("IS", "KQKD_13") => "60",
            ("IS", "KQKD_14") => "61",
            ("IS", "KQKD_15") => "70",

            ("CF", "HDKD_20") => "20",
            ("CF", "HDDT_22") => "21",
            ("CF", "HDDT_29") => "30",
            ("CF", "HDTC_38") => "40",
            ("CF", "HDTC_39") => "50",
            ("CF", "HDTC_40") => "60",
            ("CF", "HDTC_42") => "70",

            _ => code
        };
    }

    public static bool TryParsePeriod(string time, out int year, out int quarter)
    {
        year = 0;
        quarter = 0;
        if (string.IsNullOrWhiteSpace(time)) return false;
        time = time.Trim();

        if (time.StartsWith("Q", StringComparison.OrdinalIgnoreCase))
        {
            var parts = time.Split(['-', ' ', '/'], StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length >= 2)
            {
                string qStr = parts[0].TrimStart('Q', 'q');
                if (int.TryParse(qStr, out int q) && int.TryParse(parts[1], out int y))
                {
                    year = y;
                    quarter = q;
                    return true;
                }
            }
        }
        else if (int.TryParse(time, out int y) && y >= 1990 && y <= 2100)
        {
            year = y;
            quarter = 0;
            return true;
        }

        return false;
    }
}

public sealed class CafeFTickerData
{
    public string Ticker { get; set; } = string.Empty;
    public List<ReportPeriod> Periods { get; set; } = [];
    public List<BalanceSheet> BalanceSheets { get; set; } = [];
    public List<IncomeStatement> IncomeStatements { get; set; } = [];
    public List<CashFlowStatement> CashFlows { get; set; } = [];
}

public sealed class CafeFReportResponse
{
    [JsonPropertyName("isSuccess")]
    public bool IsSuccess { get; set; }

    [JsonPropertyName("value")]
    public CafeFReportValue? Value { get; set; }
}

public sealed class CafeFDetailReportResponse
{
    [JsonPropertyName("isSuccess")]
    public bool IsSuccess { get; set; }

    [JsonPropertyName("value")]
    public CafeFDetailReportValue? Value { get; set; }
}

public sealed class CafeFReportValue
{
    [JsonPropertyName("count")]
    public int Count { get; set; }

    [JsonPropertyName("unit")]
    public string? Unit { get; set; }

    [JsonPropertyName("templace")]
    public List<CafeFTemplateSection> Templace { get; set; } = [];

    [JsonPropertyName("data")]
    public List<CafeFDataSection> Data { get; set; } = [];
}

public sealed class CafeFDetailReportValue
{
    [JsonPropertyName("count")]
    public int Count { get; set; }

    [JsonPropertyName("unit")]
    public string? Unit { get; set; }

    [JsonPropertyName("templace")]
    public List<CafeFTemplateItem> Templace { get; set; } = [];

    [JsonPropertyName("data")]
    public List<CafeFPeriodData> Data { get; set; } = [];
}

public sealed class CafeFTemplateSection
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("number")]
    public int Number { get; set; }

    [JsonPropertyName("data")]
    public List<CafeFTemplateItem> Data { get; set; } = [];
}

public sealed class CafeFTemplateItem
{
    [JsonPropertyName("lever")]
    public int Lever { get; set; }

    [JsonPropertyName("number")]
    public int Number { get; set; }

    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("static")]
    public bool Static { get; set; }
}

public sealed class CafeFDataSection
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("name")]
    public string Name { get; set; } = string.Empty;

    [JsonPropertyName("number")]
    public int Number { get; set; }

    [JsonPropertyName("data")]
    public List<CafeFPeriodData> Data { get; set; } = [];
}

public sealed class CafeFPeriodData
{
    [JsonPropertyName("time")]
    public string Time { get; set; } = string.Empty;

    [JsonPropertyName("content")]
    public string? Content { get; set; }

    [JsonPropertyName("data")]
    public List<CafeFItemValue> Data { get; set; } = [];
}

public sealed class CafeFItemValue
{
    [JsonPropertyName("code")]
    public string Code { get; set; } = string.Empty;

    [JsonPropertyName("value")]
    public decimal? Value { get; set; }
}

public sealed class FlexibleNullableDecimalConverter : JsonConverter<decimal?>
{
    public override decimal? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Null) return null;
        if (reader.TokenType == JsonTokenType.Number) return reader.GetDecimal();
        if (reader.TokenType == JsonTokenType.String)
        {
            string? s = reader.GetString();
            if (string.IsNullOrWhiteSpace(s)) return null;
            if (decimal.TryParse(s, NumberStyles.Any, CultureInfo.InvariantCulture, out decimal val))
                return val;
            if (decimal.TryParse(s, NumberStyles.Any, new CultureInfo("vi-VN"), out val))
                return val;
        }
        return null;
    }

    public override void Write(Utf8JsonWriter writer, decimal? value, JsonSerializerOptions options)
    {
        if (value.HasValue) writer.WriteNumberValue(value.Value);
        else writer.WriteNullValue();
    }
}
