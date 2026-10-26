using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Runtime;

namespace VnFinanceExtractor.Infrastructure.Clients;

/// <summary>Detailed CafeF tables. Nulls, units, scopes, periods and original row identities remain explicit.</summary>
public sealed class CafeFFinancialClient
{
    private readonly HttpClient _http;
    private static readonly SemaphoreSlim Requests = new(ProcessingParallelism.Current.SourceWorkers, ProcessingParallelism.Current.SourceWorkers);
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true, NumberHandling = JsonNumberHandling.AllowReadingFromString };
    static CafeFFinancialClient() => JsonOptions.Converters.Add(new FlexibleNullableDecimalConverter());
    public CafeFFinancialClient(HttpClient? http = null) => _http = http ?? new HttpClient { Timeout = TimeSpan.FromSeconds(25) };

    public async Task<CafeFTickerData> FetchTickerFinancialsAsync(string ticker, bool fullHistory = false, CancellationToken ct = default)
    {
        ticker = ticker.Trim().ToUpperInvariant();
        if (!System.Text.RegularExpressions.Regex.IsMatch(ticker, "^[A-Z0-9]{2,10}$")) throw new ArgumentException("Mã không hợp lệ.");
        var output = new CafeFTickerData { Ticker = ticker };
        var calls = new[] { (Statement: "BS", Type: "QUY"), (Statement: "IS", Type: "QUY"), (Statement: "CF", Type: "QUY"),
            (Statement: "BS", Type: "NAM"), (Statement: "IS", Type: "NAM"), (Statement: "CF", Type: "NAM") };
        var results = await Task.WhenAll(calls.Select(async call =>
        {
            var models = new List<object>(); var messages = new List<string>(); var seen = new HashSet<string>(); var seenPeriods = new HashSet<ReportPeriod>(); bool complete = true;
            int pageSize = call.Type == "QUY" ? 8 : 5;
            for (int page = 1; page <= (fullHistory ? 100 : 1); page++)
            {
                string endpoint = call.Statement == "IS" ? "v1/BCTC/GetReportDetail" : call.Statement == "BS" ? "v2/BCTC/GetReportCDKT" : "v2/BCTC/GetReportLCTT";
                string url = $"https://apiweb.cafef.vn/api/{endpoint}?symbol={ticker}&pageIndex={page}&pageSize={pageSize}&reportType={(call.Statement == "IS" ? "KQKD" : "ALL")}&TypeTime={call.Type}";
                try
                {
                    string json = await ReadPageAsync(url, ct);
                    using var doc = JsonDocument.Parse(json);
                    if (!doc.RootElement.TryGetProperty("isSuccess", out var success) || success.ValueKind != JsonValueKind.True) throw new InvalidDataException("CafeF báo nguồn chưa thành công.");
                    if (!doc.RootElement.TryGetProperty("value", out var value) || value.ValueKind != JsonValueKind.Object)
                        throw new InvalidDataException("CafeF thiếu bảng dữ liệu; chưa xác nhận hết lịch sử.");
                    int count = value.TryGetProperty("count", out var c) && int.TryParse(c.ToString(), out var n) ? n : 0;
                    string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value.GetRawText())));
                    if (!seen.Add(fingerprint)) throw new InvalidDataException("CafeF lặp trang; lịch sử chưa quét hết.");
                    var parsed = ParseTable(ticker, call.Statement, call.Type, value, url);
                    if (parsed.Count == 0)
                    {
                        if (count > seenPeriods.Count) throw new InvalidDataException("CafeF trả trang trống trước khi đủ số kỳ nguồn công bố.");
                        break;
                    }
                    var parsedPeriods = parsed.Select(model => model is BalanceSheet b ? new ReportPeriod(b.Year, b.Quarter)
                        : model is IncomeStatement i ? new ReportPeriod(i.Year, i.Quarter) : new ReportPeriod(((CashFlowStatement)model).Year, ((CashFlowStatement)model).Quarter)).ToArray();
                    if (!parsedPeriods.Any(p => !seenPeriods.Contains(p))) throw new InvalidDataException("CafeF lặp các kỳ đã nhận; chưa xác nhận hết lịch sử.");
                    if (parsedPeriods.Any(seenPeriods.Contains)) throw new InvalidDataException("CafeF trùng kỳ giữa các trang; cần xác minh phiên bản thay vì tự chọn số của trang đầu.");
                    seenPeriods.UnionWith(parsedPeriods);
                    models.AddRange(parsed);
                    if (!fullHistory) break;
                    if (count > 0 && page * pageSize >= count)
                    {
                        if (seenPeriods.Count < count) throw new InvalidDataException("Số kỳ duy nhất nhận được ít hơn tổng nguồn công bố; chưa xác nhận đủ lịch sử.");
                        break;
                    }
                    if (page == 100) throw new InvalidDataException("CafeF vượt 100 trang; chưa xác nhận đủ lịch sử.");
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or TaskCanceledException or InvalidOperationException)
                { complete = false; messages.Add($"CafeF {call.Statement}/{call.Type} trang {page}: {ex.Message}; giữ các kỳ đã nhận."); break; }
            }
            return (models, messages, complete);
        }));
        foreach (var result in results)
        {
            output.Messages.AddRange(result.messages); output.DiscoveryComplete &= result.complete;
            foreach (var model in result.models)
            {
                if (model is BalanceSheet bs) output.BalanceSheets.Add(bs);
                if (model is IncomeStatement income) output.IncomeStatements.Add(income);
                if (model is CashFlowStatement cash) output.CashFlows.Add(cash);
            }
        }
        output.BalanceSheets = output.BalanceSheets.GroupBy(x => new ReportPeriod(x.Year, x.Quarter)).Select(g => g.OrderByDescending(x => x.Evidence.Scope == "Hợp nhất").First()).OrderBy(x => new ReportPeriod(x.Year, x.Quarter)).ToList();
        output.IncomeStatements = output.IncomeStatements.GroupBy(x => new ReportPeriod(x.Year, x.Quarter)).Select(g => g.OrderByDescending(x => x.Evidence.Scope == "Hợp nhất").First()).OrderBy(x => new ReportPeriod(x.Year, x.Quarter)).ToList();
        output.CashFlows = output.CashFlows.GroupBy(x => new ReportPeriod(x.Year, x.Quarter)).Select(g => g.OrderByDescending(x => x.Evidence.Scope == "Hợp nhất").First()).OrderBy(x => new ReportPeriod(x.Year, x.Quarter)).ToList();
        output.Periods = output.BalanceSheets.Select(x => new ReportPeriod(x.Year, x.Quarter)).Concat(output.IncomeStatements.Select(x => new ReportPeriod(x.Year, x.Quarter)))
            .Concat(output.CashFlows.Select(x => new ReportPeriod(x.Year, x.Quarter))).Distinct().OrderBy(x => x).ToList();
        var specialized = output.BalanceSheets.Select(b => b.Evidence.ReportingFamily)
            .Concat(output.IncomeStatements.Select(i => i.Evidence.ReportingFamily))
            .Concat(output.CashFlows.Select(c => c.Evidence.ReportingFamily))
            .Where(FinancialReportingClassifier.IsSpecialized)
            .Distinct().ToArray();
        var unifiedFamily = specialized.Length == 1 ? specialized[0] : FinancialReportingClassifier.DetectByTicker(ticker);
        if (unifiedFamily != FinancialReportingFamily.Unknown)
        {
            foreach (var b in output.BalanceSheets) { b.Evidence.ReportingFamily = unifiedFamily; MapFields(b, "BS", b.Evidence, b.StandardRows); }
            foreach (var i in output.IncomeStatements) { i.Evidence.ReportingFamily = unifiedFamily; MapFields(i, "IS", i.Evidence, i.StandardRows); }
            foreach (var c in output.CashFlows) { c.Evidence.ReportingFamily = unifiedFamily; MapFields(c, "CF", c.Evidence, c.StandardRows); }
        }
        return output;
    }

    private async Task<string> ReadPageAsync(string url, CancellationToken ct)
    {
        await Requests.WaitAsync(ct);
        try
        {
            for (int attempt = 0; ; attempt++)
                try
                {
                    using var request = new HttpRequestMessage(HttpMethod.Get, url);
                    request.Headers.UserAgent.ParseAdd("Mozilla/5.0 VnFinance/1.0"); request.Headers.Referrer = new Uri("https://cafef.vn/");
                    using var response = await _http.SendAsync(request, ct); response.EnsureSuccessStatusCode();
                    string json = await response.Content.ReadAsStringAsync(ct);
                    if (json.Length > 16 * 1024 * 1024) throw new InvalidDataException("Trang CafeF vượt 16 MiB.");
                    return json;
                }
                catch (HttpRequestException ex) when (attempt < 2 && (!ex.StatusCode.HasValue || (int)ex.StatusCode.Value >= 500 || (int)ex.StatusCode.Value == 429))
                { await Task.Delay(400 * (attempt + 1), ct); }
        }
        finally { Requests.Release(); }
    }

    public static List<object> ParseTable(string ticker, string statement, string typeTime, JsonElement value, string source)
    {
        if (statement is not ("BS" or "IS" or "CF") || typeTime is not ("NAM" or "QUY"))
            throw new ArgumentException("Loại bảng/kỳ CafeF không được hỗ trợ.");
        if (value.TryGetProperty("timeType", out var responseType) && responseType.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(responseType.GetString()) && responseType.GetString() != typeTime)
            throw new InvalidDataException("CafeF trả cơ sở kỳ khác yêu cầu; không ghép quý vào năm hoặc lũy kế vào quý đơn lẻ.");
        var sections = new List<(string Code, List<CafeFTemplateItem> Template, List<CafeFPeriodData> Periods)>();
        string? unit;
        if (statement == "IS")
        {
            var table = JsonSerializer.Deserialize<CafeFDetailReportValue>(value.GetRawText(), JsonOptions)!;
            sections.Add(("KQKD", table.Templace, table.Data)); unit = table.Unit;
        }
        else
        {
            var table = JsonSerializer.Deserialize<CafeFReportValue>(value.GetRawText(), JsonOptions)!; unit = table.Unit;
            // Include sections which have data but no entry in the current template, too.
            foreach (string code in table.Templace.Select(t => t.Code).Concat(table.Data.Select(d => d.Code)).Distinct())
                sections.Add((code, table.Templace.Where(t => t.Code == code).SelectMany(t => t.Data).ToList(),
                    table.Data.Where(d => d.Code == code).SelectMany(d => d.Data).ToList()));
        }
        bool IsTicker(CafeFPeriodData p) => string.IsNullOrWhiteSpace(p.Symbol) || p.Symbol.Trim().Equals(ticker, StringComparison.OrdinalIgnoreCase);
        ReportPeriod Period(CafeFPeriodData p)
        {
            if (!TryParsePeriod(p.Time, out int y, out int q) || p.Year.HasValue && p.Year != y || p.Quarter.HasValue && p.Quarter != q)
                throw new InvalidDataException("Mã kỳ và năm/quý CafeF không khớp; không tự gán sang cột khác.");
            if (typeTime == "NAM" && q != 0 || typeTime == "QUY" && q == 0)
                throw new InvalidDataException("CafeF trả lẫn dữ liệu năm/quý trong cùng yêu cầu.");
            return new(y, q);
        }
        var records = sections.SelectMany(s => s.Periods).Where(IsTicker).ToArray();
        if (records.Length == 0 && sections.Any(s => s.Periods.Count > 0))
            throw new InvalidDataException("CafeF trả dữ liệu của mã khác; không xác nhận đã hết lịch sử.");
        var output = new List<object>();
        var periods = records.Select(Period).Distinct().OrderByDescending(p => p);
        foreach (var period in periods)
        {
            int year = period.Year, quarter = period.Quarter;
            bool IsPeriod(CafeFPeriodData p) => IsTicker(p) && Period(p) == period;
            string[] types = records.Where(IsPeriod).Select(p => p.Type.Trim().ToUpperInvariant()).Distinct().ToArray();
            // Prefer consolidated reports; within the same scope prefer the variant covering the most sections.
            string selectedType = types.OrderByDescending(t => t is "HK" or "HS" or "H" or "HN")
                .ThenByDescending(t => sections.Count(section => section.Periods.Any(p => IsPeriod(p) && p.Type.Trim().ToUpperInvariant() == t)))
                .ThenByDescending(t => t is "HK" or "MK" ? 2 : t is "HS" or "MS" ? 1 : 0).ThenBy(t => t, StringComparer.Ordinal).First();
            string scope = selectedType is "HK" or "HS" or "H" or "HN" ? "Hợp nhất" : selectedType is "MK" or "MS" or "M" or "N" or "D" or "DL" or "RL" or "DN" or "CTM" ? "Riêng lẻ" : "Chưa xác minh";
            var proof = new StatementEvidence { ExtractionVersion = "cafef-v3", Scope = scope, SourcePath = source,
                Unit = string.IsNullOrWhiteSpace(unit) ? "Chưa xác minh" : unit, PeriodBasis = statement == "BS" ? "Cuối kỳ" : quarter == 0 ? "Năm" : statement == "IS" ? "Quý đơn lẻ" : "Chưa xác minh",
                CanonicalColumnIndex = 0, SourceColumnHeaders = [period.Label + " · " + scope + " · " + selectedType + " · " + (unit ?? "ĐVT chưa xác minh")],
                ColumnMappingStatus = "Ghép mã CK + năm/quý + phiên bản/phạm vi + bảng + mã dòng; giữ số gốc, chưa tự xác minh đơn vị hay cơ sở CF quý" };
            string normalizedUnit = SectorFinancialCatalog.NormalizeLabel(unit ?? "");
            proof.UnitMultiplier = normalizedUnit is "VND" or "DONG" ? 1m : normalizedUnit is "NGHIN DONG" or "NGAN DONG" ? 1000m : normalizedUnit == "TRIEU DONG" ? 1_000_000m : normalizedUnit == "TY DONG" ? 1_000_000_000m : null;
            var rows = new List<BctcStandardRow>();
            foreach (var section in sections)
            {
                var matching = section.Periods.Where(p => IsPeriod(p) && p.Type.Trim().ToUpperInvariant() == selectedType).ToArray();
                if (matching.Length > 1) throw new InvalidDataException($"CafeF trùng phiên bản {selectedType}/{period.Label}/{section.Code}; không tự chọn bản đầu tiên.");
                var periodRecord = matching.SingleOrDefault();
                var data = periodRecord?.Data ?? [];
                var facts = data.GroupBy(d => d.Code).ToDictionary(g => g.Key, g => g.ToArray());
                var templateCodes = section.Template.GroupBy(t => t.Code).ToDictionary(g => g.Key, g => g.Count());
                void Append(CafeFTemplateItem template, CafeFItemValue? fact, string status = "")
                {
                    rows.Add(new() { RowIndex = rows.Count + 1, ReportType = statement, ItemCode = template.Code, ItemName = template.Name,
                        CurrentPeriod = fact?.Value, SourceColumns = [fact?.Value], RequiresReview = true,
                        Level = template.Lever > 0 && template.Lever < 5 ? template.Lever : 1,
                        SourceText = JsonSerializer.Serialize(new { template.Code, template.Name, Section = section.Code, Symbol = periodRecord?.Symbol ?? ticker, Year = year, Quarter = quarter,
                            Value = fact?.Value, RawValue = fact?.RawValue.ToString(), Time = periodRecord?.Time ?? period.Code, Type = selectedType, Status = status, Source = source }),
                        SourceCells = [template.Name, template.Code, fact?.RawValue.ToString() ?? "", section.Code, selectedType, status] });
                }
                foreach (var template in section.Template)
                {
                    if (templateCodes[template.Code] > 1) { Append(template, null, "Trùng mã trong mẫu nguồn; giữ số ở dòng nguyên văn riêng"); continue; }
                    if (!facts.TryGetValue(template.Code, out var found)) Append(template, null);
                    else foreach (var fact in found) Append(template, fact, found.Length > 1 ? "Trùng mã dòng dữ liệu nguồn; cần đối chiếu" : "");
                }
                foreach (var fact in data.Where(d => !templateCodes.TryGetValue(d.Code, out int count) || count > 1))
                    Append(new CafeFTemplateItem { Code = fact.Code, Name = "Chỉ tiêu nguồn chưa có nhãn duy nhất " + fact.Code }, fact);
            }
            if (rows.Count == 0 || !rows.Any(r => r.CurrentPeriod.HasValue))
                throw new InvalidDataException($"CafeF có kỳ {period.Label} nhưng chưa nhận được ô số; không xác nhận đã tải đủ.");
            string labels = string.Join("\n", rows.Select(r => r.ItemName));
            var detectedFamily = FinancialReportingClassifier.DetectByTicker(ticker);
            if (detectedFamily == FinancialReportingFamily.Unknown)
            {
                detectedFamily = labels.Contains("Thu nhập lãi thuần", StringComparison.OrdinalIgnoreCase)
                    || labels.Contains("Tiền gửi tại NHNN", StringComparison.OrdinalIgnoreCase)
                    || labels.Contains("Cho vay khách hàng", StringComparison.OrdinalIgnoreCase)
                    || labels.Contains("Tiền gửi của khách hàng", StringComparison.OrdinalIgnoreCase)
                    || labels.Contains("Các khoản nợ Chính phủ và NHNN", StringComparison.OrdinalIgnoreCase)
                    ? FinancialReportingFamily.CreditInstitution
                    : labels.Contains("môi giới chứng khoán", StringComparison.OrdinalIgnoreCase)
                    || labels.Contains("FVTPL", StringComparison.OrdinalIgnoreCase)
                    || labels.Contains("tài sản tài chính", StringComparison.OrdinalIgnoreCase)
                    || labels.Contains("cho vay ký quỹ", StringComparison.OrdinalIgnoreCase)
                    || labels.Contains("DOANH THU HOẠT ĐỘNG", StringComparison.OrdinalIgnoreCase)
                    ? FinancialReportingFamily.Securities
                    : labels.Contains("phí bảo hiểm", StringComparison.OrdinalIgnoreCase)
                    || labels.Contains("dự phòng nghiệp vụ bảo hiểm", StringComparison.OrdinalIgnoreCase)
                    ? FinancialReportingFamily.Insurance
                    : rows.Any(r => FinancialStatementMapping.Find(statement, r.ItemName, FinancialReportingFamily.Corporate) != null)
                    ? FinancialReportingFamily.Corporate
                    : FinancialReportingFamily.Unknown;
            }
            proof.ReportingFamily = detectedFamily;
            object model = statement == "BS" ? new BalanceSheet { Ticker = ticker, Year = year, Quarter = quarter, Evidence = proof, StandardRows = rows }
                : statement == "IS" ? new IncomeStatement { Ticker = ticker, Year = year, Quarter = quarter, Evidence = proof, StandardRows = rows }
                : new CashFlowStatement { Ticker = ticker, Year = year, Quarter = quarter, Evidence = proof, StandardRows = rows };
            proof.Rows = rows;
            MapFields(model, statement, proof, rows);
            if (model is BalanceSheet b)
            {
                if (b.TotalAssets == 0 && b.TotalResources > 0) { b.TotalAssets = b.TotalResources; proof.Values["TotalAssets"] = b.TotalAssets; proof.Fields.Add("TotalAssets"); }
                else if (b.TotalResources == 0 && b.TotalAssets > 0) { b.TotalResources = b.TotalAssets; proof.Values["TotalResources"] = b.TotalResources; proof.Fields.Add("TotalResources"); }
                if (b.Equity == 0 && b.TotalResources > 0 && b.Liabilities > 0 && b.TotalResources > b.Liabilities)
                {
                    b.Equity = b.TotalResources - b.Liabilities;
                    proof.Values["Equity"] = b.Equity;
                    proof.Fields.Add("Equity");
                }
            }
            proof.Rows = rows; output.Add(model);
        }
        return output;
    }

    public static void MapFields(object model, string statement, StatementEvidence proof, List<BctcStandardRow> rows)
    {
        proof.Fields.Clear(); proof.Values.Clear(); proof.FieldCodes.Clear(); proof.UnverifiedFields.Clear();
            foreach (var mapped in rows.Where(r => r.CurrentPeriod.HasValue).Select(r => (Row: r, Field: FinancialStatementMapping.Find(statement, r.ItemName, proof.ReportingFamily))).Where(x => x.Field != null).GroupBy(x => x.Field!.Field))
            {
                var candidates = mapped.ToArray();
                var withValues = candidates.Where(c => c.Row.CurrentPeriod.GetValueOrDefault() != 0).ToArray();
                var chosen = candidates.Length == 1 ? candidates[0]
                    : withValues.Length == 1 ? withValues[0]
                    : withValues.OrderByDescending(c => Math.Abs(c.Row.CurrentPeriod.GetValueOrDefault())).FirstOrDefault();
                if (chosen.Field == null) chosen = candidates[0];
                if (chosen.Field == null) continue;
                string field = chosen.Field.Field; decimal amount = chosen.Row.CurrentPeriod!.Value;
                model.GetType().GetProperty(field)?.SetValue(model, amount);
                proof.Fields.Add(field); proof.Values[field] = amount; proof.FieldCodes[field] = chosen.Row.ItemCode;
                // Source declarations alone do not certify numerical extraction or placeholders.
                proof.UnverifiedFields.Add(field);
            }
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
            if (parts.Length == 2)
            {
                string qStr = parts[0].TrimStart('Q', 'q');
                if (int.TryParse(qStr, out int q) && q is >= 1 and <= 4 && int.TryParse(parts[1], out int y) && y is >= 1990 and <= 2100)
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
    public List<string> Messages { get; set; } = [];
    public bool DiscoveryComplete { get; set; } = true;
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
    [JsonPropertyName("year")] public int? Year { get; set; }
    [JsonPropertyName("quater")] public int? Quarter { get; set; }
    [JsonPropertyName("symbol")] public string Symbol { get; set; } = "";
    [JsonPropertyName("type")] public string Type { get; set; } = "";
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
    public JsonElement RawValue { get; set; }
    [JsonIgnore]
    public decimal? Value
    {
        get
        {
            if (RawValue.ValueKind == JsonValueKind.Number && RawValue.TryGetDecimal(out decimal numeric)) return numeric;
            return RawValue.ValueKind == JsonValueKind.String && decimal.TryParse(RawValue.GetString(),
                NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent,
                CultureInfo.InvariantCulture, out decimal value) ? value : null;
        }
        set => RawValue = JsonSerializer.SerializeToElement(value);
    }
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
            if (decimal.TryParse(s, NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out decimal val))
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
