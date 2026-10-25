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
            var models = new List<object>(); var messages = new List<string>(); var seen = new HashSet<string>(); bool complete = true;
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
                    var value = doc.RootElement.GetProperty("value");
                    string fingerprint = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(value.GetRawText())));
                    if (!seen.Add(fingerprint)) throw new InvalidDataException("CafeF lặp trang; lịch sử chưa quét hết.");
                    var parsed = ParseTable(ticker, call.Statement, call.Type, value, url);
                    models.AddRange(parsed);
                    if (parsed.Count == 0) break;
                    int count = value.TryGetProperty("count", out var c) && int.TryParse(c.ToString(), out var n) ? n : 0;
                    if (!fullHistory || count > 0 && page * pageSize >= count) break;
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
        foreach (var period in output.Periods)
        {
            var models = output.BalanceSheets.Where(x => x.Year == period.Year && x.Quarter == period.Quarter).Select(x => (Model: (object)x, Proof: x.Evidence, Rows: x.StandardRows, Kind: "BS"))
                .Concat(output.IncomeStatements.Where(x => x.Year == period.Year && x.Quarter == period.Quarter).Select(x => (Model: (object)x, Proof: x.Evidence, Rows: x.StandardRows, Kind: "IS")))
                .Concat(output.CashFlows.Where(x => x.Year == period.Year && x.Quarter == period.Quarter).Select(x => (Model: (object)x, Proof: x.Evidence, Rows: x.StandardRows, Kind: "CF"))).ToArray();
            var specialized = models.Select(x => x.Proof.ReportingFamily).Where(f => f is FinancialReportingFamily.CreditInstitution or FinancialReportingFamily.Securities or FinancialReportingFamily.Insurance).Distinct().ToArray();
            if (specialized.Length == 1)
                foreach (var model in models)
                { model.Proof.ReportingFamily = specialized[0]; MapFields(model.Model, model.Kind, model.Proof, model.Rows); }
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
        var sections = new List<(List<CafeFTemplateItem> Template, List<CafeFPeriodData> Periods)>();
        string? unit;
        if (statement == "IS")
        {
            var table = JsonSerializer.Deserialize<CafeFDetailReportValue>(value.GetRawText(), JsonOptions)!;
            sections.Add((table.Templace, table.Data)); unit = table.Unit;
        }
        else
        {
            var table = JsonSerializer.Deserialize<CafeFReportValue>(value.GetRawText(), JsonOptions)!; unit = table.Unit;
            foreach (var section in table.Templace)
                sections.Add((section.Data, table.Data.FirstOrDefault(d => d.Code == section.Code)?.Data ?? []));
        }
        var output = new List<object>();
        var periods = sections.SelectMany(s => s.Periods).Where(p => p.Symbol.Length == 0 || p.Symbol.Equals(ticker, StringComparison.OrdinalIgnoreCase))
            .Where(p => TryParsePeriod(p.Time, out _, out _)).GroupBy(p => p.Time).OrderByDescending(g => { TryParsePeriod(g.Key, out int y, out int q); return new ReportPeriod(y, q).SortKey; });
        foreach (var group in periods)
        {
            TryParsePeriod(group.Key, out int year, out int quarter);
            if (typeTime == "NAM" && quarter != 0 || typeTime == "QUY" && quarter == 0) continue;
            string[] types = group.Select(p => p.Type.Trim().ToUpperInvariant()).Distinct().ToArray();
            string selectedType = types.FirstOrDefault(t => t is "HK" or "HS" or "H") ?? types.FirstOrDefault() ?? "";
            string scope = selectedType is "HK" or "HS" or "H" ? "Hợp nhất" : selectedType is "MK" or "MS" or "M" ? "Riêng lẻ" : "Chưa xác minh";
            var proof = new StatementEvidence { ExtractionVersion = "cafef-v2", Scope = scope, SourcePath = source,
                Unit = string.IsNullOrWhiteSpace(unit) ? "Chưa xác minh" : unit, PeriodBasis = quarter == 0 ? "Năm" : statement == "BS" ? "Cuối kỳ" : statement == "IS" ? "Quý đơn lẻ" : "Chưa xác minh",
                CanonicalColumnIndex = 0, SourceColumnHeaders = [group.Key + " · " + scope + " · " + (unit ?? "ĐVT chưa xác minh")], ColumnMappingStatus = "Mã kỳ và phạm vi lấy từ metadata CafeF; CF quý chưa mặc định là quý đơn lẻ" };
            string normalizedUnit = SectorFinancialCatalog.NormalizeLabel(unit ?? "");
            proof.UnitMultiplier = normalizedUnit is "VND" or "DONG" ? 1m : normalizedUnit is "NGHIN DONG" or "NGAN DONG" ? 1000m : normalizedUnit == "TRIEU DONG" ? 1_000_000m : normalizedUnit == "TY DONG" ? 1_000_000_000m : null;
            var rows = new List<BctcStandardRow>();
            foreach (var section in sections)
            {
                var data = section.Periods.FirstOrDefault(p => p.Time == group.Key && p.Type.Trim().ToUpperInvariant() == selectedType)?.Data;
                if (data == null) continue;
                foreach (var template in section.Template.Concat(data.Where(d => !section.Template.Any(t => t.Code == d.Code)).Select(d => new CafeFTemplateItem { Code = d.Code, Name = "Chỉ tiêu nguồn chưa có nhãn " + d.Code })))
                {
                    var fact = data.FirstOrDefault(d => d.Code == template.Code);
                    rows.Add(new() { RowIndex = rows.Count + 1, ReportType = statement, ItemCode = template.Code, ItemName = template.Name,
                        CurrentPeriod = fact?.Value, SourceColumns = [fact?.Value], RequiresReview = true, Level = template.Lever > 0 && template.Lever < 5 ? template.Lever : 1,
                        SourceText = JsonSerializer.Serialize(new { template.Code, template.Name, Value = fact?.Value, RawValue = fact?.RawValue.ToString(), Time = group.Key, Type = selectedType, Source = source }),
                        SourceCells = [template.Name, template.Code, fact?.RawValue.ToString() ?? ""] });
                }
            }
            if (rows.Count == 0) continue;
            string labels = string.Join("\n", rows.Select(r => r.ItemName));
            proof.ReportingFamily = labels.Contains("Thu nhập lãi thuần", StringComparison.OrdinalIgnoreCase) ? FinancialReportingFamily.CreditInstitution
                : labels.Contains("môi giới chứng khoán", StringComparison.OrdinalIgnoreCase) ? FinancialReportingFamily.Securities
                : labels.Contains("phí bảo hiểm", StringComparison.OrdinalIgnoreCase) ? FinancialReportingFamily.Insurance
                : rows.Any(r => FinancialStatementMapping.Find(statement, r.ItemName, FinancialReportingFamily.Corporate) != null) ? FinancialReportingFamily.Corporate : FinancialReportingFamily.Unknown;
            object model = statement == "BS" ? new BalanceSheet { Ticker = ticker, Year = year, Quarter = quarter, Evidence = proof, StandardRows = rows }
                : statement == "IS" ? new IncomeStatement { Ticker = ticker, Year = year, Quarter = quarter, Evidence = proof, StandardRows = rows }
                : new CashFlowStatement { Ticker = ticker, Year = year, Quarter = quarter, Evidence = proof, StandardRows = rows };
            proof.Rows = rows;
            MapFields(model, statement, proof, rows);
            proof.Rows = rows; output.Add(model);
        }
        return output;
    }

    private static void MapFields(object model, string statement, StatementEvidence proof, List<BctcStandardRow> rows)
    {
        proof.Fields.Clear(); proof.Values.Clear(); proof.FieldCodes.Clear(); proof.UnverifiedFields.Clear();
            foreach (var mapped in rows.Where(r => r.CurrentPeriod.HasValue).Select(r => (Row: r, Field: FinancialStatementMapping.Find(statement, r.ItemName, proof.ReportingFamily))).Where(x => x.Field != null).GroupBy(x => x.Field!.Field))
            {
                var candidates = mapped.ToArray();
                var matchingCode = candidates.Where(c => c.Row.ItemCode.TrimStart('0') == c.Field!.Code.TrimStart('0')).ToArray();
                var chosen = matchingCode.Length == 1 ? matchingCode[0] : candidates.Length == 1 ? candidates[0] : default;
                if (chosen.Field == null) continue;
                string field = chosen.Field.Field; decimal amount = chosen.Row.CurrentPeriod!.Value;
                model.GetType().GetProperty(field)?.SetValue(model, amount);
                proof.Fields.Add(field); proof.Values[field] = amount; proof.FieldCodes[field] = chosen.Row.ItemCode;
                // Source declarations alone do not certify numerical extraction or placeholders.
                proof.UnverifiedFields.Add(field);
            }
    }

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
