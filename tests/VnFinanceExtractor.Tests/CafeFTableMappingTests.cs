using System.Collections.Concurrent;
using System.Net;
using System.IO.Compression;
using System.Globalization;
using System.Xml.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Clients;
using VnFinanceExtractor.Infrastructure.Services;
using VnFinanceExtractor.Infrastructure.Exporters;
using VnFinanceExtractor.Infrastructure.Storage;

namespace VnFinanceExtractor.Tests;

public sealed class RealCafeFTablesFactAttribute : FactAttribute
{
    public RealCafeFTablesFactAttribute()
    {
        string? directory = Environment.GetEnvironmentVariable("VNFINANCE_TEST_CAFEF_TABLES_DIR");
        if (string.IsNullOrWhiteSpace(directory) || !File.Exists(Path.Combine(directory, "manifest.json")))
            Skip = "Cần manifest và phản hồi bảng CafeF thật; không sinh dữ liệu tài chính mẫu.";
    }
}

public class CafeFTableMappingTests
{
    private static string DirectoryPath => Environment.GetEnvironmentVariable("VNFINANCE_TEST_CAFEF_TABLES_DIR")!;
    private static JsonNode Manifest => JsonNode.Parse(File.ReadAllText(Path.Combine(DirectoryPath, "manifest.json")))!;
    private static string Ticker => Manifest["Ticker"]!.GetValue<string>();
    private static (int Year, int Quarter, StatementEvidence Proof) Describe(object model) => model switch
    {
        BalanceSheet b => (b.Year, b.Quarter, b.Evidence),
        IncomeStatement i => (i.Year, i.Quarter, i.Evidence),
        CashFlowStatement c => (c.Year, c.Quarter, c.Evidence),
        _ => throw new ArgumentException()
    };
    private static JsonNode Page(string statement, string type, int page = 1) => Manifest["Pages"]!.AsArray().Single(p =>
        p!["Statement"]!.GetValue<string>() == statement && p["TimeType"]!.GetValue<string>() == type && p["Page"]!.GetValue<int>() == page)!.DeepClone();
    private static JsonNode ReadPage(JsonNode entry) => JsonNode.Parse(File.ReadAllText(Path.Combine(DirectoryPath, entry["File"]!.GetValue<string>())))!;
    private static List<object> Parse(JsonNode response, string statement, string type, string source = "Captured CafeF table") =>
        CafeFFinancialClient.ParseTable(Ticker, statement, type, JsonSerializer.SerializeToElement(response["value"]), source);

    [Theory]
    [InlineData("Q1-2026-extra")]
    [InlineData("Q0-2026")]
    [InlineData("Q5-2026")]
    public void Invalid_Periods_Must_Not_Be_Assigned_To_A_Column(string period)
        => Assert.False(CafeFFinancialClient.TryParsePeriod(period, out _, out _));

    [Fact]
    public void Parent_Profit_And_Total_Profit_And_Different_Reporting_Forms_Are_Distinct_Rows()
    {
        var total = new BctcStandardRow { ReportType = "IS", ItemCode = "60", ItemName = "Lợi nhuận sau thuế" };
        var parent = new BctcStandardRow { ReportType = "IS", ItemCode = "60", ItemName = "Lợi nhuận sau thuế của công ty mẹ" };
        var corporate = new StatementEvidence { ReportingFamily = FinancialReportingFamily.Corporate };
        var bank = new StatementEvidence { ReportingFamily = FinancialReportingFamily.CreditInstitution };
        Assert.NotEqual(StatementSeriesMapping.Identity(total, corporate), StatementSeriesMapping.Identity(parent, corporate));
        Assert.NotEqual(StatementSeriesMapping.Identity(total, corporate), StatementSeriesMapping.Identity(total, bank));
        Assert.Null(StatementSeriesMapping.ReadCell(total, corporate).Value);
    }

    [RealCafeFTablesFact]
    public void Every_Actual_Source_Fact_Must_Survive_With_Its_Period_Variant_Section_And_Raw_Value()
    {
        foreach (var entry in Manifest["Pages"]!.AsArray())
        {
            var page = ReadPage(entry!); string statement = entry!["Statement"]!.GetValue<string>(), type = entry["TimeType"]!.GetValue<string>();
            var models = Parse(page, statement, type, entry["Url"]!.GetValue<string>());
            foreach (var model in models)
            {
                var (year, quarter, proof) = Describe(model);
                string variant = proof.Rows[0].SourceCells[4];
                var expected = new List<(string Section, string Code, string Raw)>();
                void Append(string section, JsonArray periods)
                {
                    foreach (var period in periods.Where(p => p!["year"]!.GetValue<int>() == year && p["quater"]!.GetValue<int>() == quarter
                        && p["type"]!.GetValue<string>() == variant && p["symbol"]!.GetValue<string>() == Ticker))
                        foreach (var fact in period!["data"]!.AsArray())
                            expected.Add((section, fact!["code"]!.GetValue<string>(), fact["value"]?.ToString() ?? ""));
                }
                if (statement == "IS") Append("KQKD", page["value"]!["data"]!.AsArray());
                else foreach (var section in page["value"]!["data"]!.AsArray()) Append(section!["code"]!.GetValue<string>(), section["data"]!.AsArray());
                var actual = proof.Rows.Select(r => JsonNode.Parse(r.SourceText)!).Where(r => r["RawValue"] != null)
                    .Select(r => (Section: r["Section"]!.GetValue<string>(), Code: r["Code"]!.GetValue<string>(), Raw: r["RawValue"]!.GetValue<string>())).ToList();
                Assert.Equal(expected.OrderBy(x => x), actual.OrderBy(x => x));
                Assert.All(proof.Fields, f => Assert.Contains(f, proof.UnverifiedFields));
                if (statement == "BS") Assert.Equal("Cuối kỳ", proof.PeriodBasis);
                Assert.All(proof.Rows, row => Assert.Equal(row.CurrentPeriod, StatementSeriesMapping.ReadCell(row, proof).Value));
            }
        }
    }

    [RealCafeFTablesFact]
    public async Task Full_History_Replay_Must_Read_All_Six_Streams_And_Match_Source_Period_Counts()
    {
        using var handler = new CaptureHandler(); using var http = new HttpClient(handler);
        var data = await new CafeFFinancialClient(http).FetchTickerFinancialsAsync(Ticker, fullHistory: true);
        Assert.True(data.DiscoveryComplete, string.Join("; ", data.Messages));
        Assert.Equal(Manifest["Pages"]!.AsArray().Count, handler.Requests.Count);
        foreach (string type in new[] { "QUY", "NAM" })
        {
            int Expected(string kind) => ReadPage(Page(kind, type))["value"]!["count"]!.GetValue<int>();
            Assert.Equal(Expected("BS"), data.BalanceSheets.Count(x => (x.Quarter == 0) == (type == "NAM")));
            Assert.Equal(Expected("IS"), data.IncomeStatements.Count(x => (x.Quarter == 0) == (type == "NAM")));
            Assert.Equal(Expected("CF"), data.CashFlows.Count(x => (x.Quarter == 0) == (type == "NAM")));
        }
        var periods = data.IncomeStatements.Select(i => new ReportPeriod(i.Year, i.Quarter)).ToArray();
        var before = StatementSeriesMapping.Build(periods, data.IncomeStatements, x => new(x.Year, x.Quarter), x => x.Evidence, x => x.StandardRows);
        Assert.Contains(before.SelectMany(x => x.Cells.Values), c => c.Value.HasValue); // Review status must not blank all table amounts.
        foreach (var income in data.IncomeStatements) income.StandardRows.Reverse();
        data.IncomeStatements.Reverse();
        var after = StatementSeriesMapping.Build(periods, data.IncomeStatements, x => new(x.Year, x.Quarter), x => x.Evidence, x => x.StandardRows).ToDictionary(x => x.Identity);
        foreach (var line in before) foreach (var cell in line.Cells) Assert.Equal(cell.Value.Value, after[line.Identity].Cells[cell.Key].Value);
    }

    [RealCafeFTablesFact]
    public void Conflicting_Metadata_Duplicate_Codes_And_Missing_Facts_Must_Not_Silently_Map()
    {
        var page = ReadPage(Page("IS", "QUY"));
        var original = Parse(page, "IS", "QUY").Cast<IncomeStatement>().First();
        var period = page["value"]!["data"]!.AsArray().First()!;
        period["year"] = period["year"]!.GetValue<int>() + 1;
        Assert.Throws<InvalidDataException>(() => Parse(page, "IS", "QUY"));
        page = ReadPage(Page("IS", "QUY")); period = page["value"]!["data"]!.AsArray().First()!;
        var facts = period["data"]!.AsArray(); var duplicated = facts.First()!.DeepClone(); facts.Add(duplicated);
        var duplicate = Parse(page, "IS", "QUY").Cast<IncomeStatement>().First();
        var lines = StatementSeriesMapping.Build(new[] { new ReportPeriod(duplicate.Year, duplicate.Quarter) }, new[] { duplicate },
            x => new(x.Year, x.Quarter), x => x.Evidence, x => x.StandardRows);
        Assert.Contains(lines.SelectMany(l => l.Cells.Values), c => c.Value == null && c.Status.StartsWith("Trùng"));
        Assert.False(StructuredStatementService.CanReplace(original.Evidence, new StatementEvidence()));
        page = ReadPage(Page("IS", "QUY")); facts = page["value"]!["data"]!.AsArray().First()!["data"]!.AsArray();
        string missingCode = facts.First()!["code"]!.GetValue<string>(); facts.RemoveAt(0);
        var missing = Parse(page, "IS", "QUY").Cast<IncomeStatement>().First();
        Assert.Null(Assert.Single(missing.StandardRows.Where(r => r.ItemCode == missingCode)).CurrentPeriod);
        Assert.False(StructuredStatementService.CanReplace(original.Evidence, missing.Evidence));
        Assert.Contains(original.StandardRows, r => r.CurrentPeriod == 0m && StatementSeriesMapping.ReadCell(r, original.Evidence).Value == 0m);
    }

    [RealCafeFTablesFact]
    public async Task Full_Table_Source_Must_Retain_Discovered_Years_Before_The_Planner_Floor()
    {
        using var handler = new CaptureHandler(); using var http = new HttpClient(handler);
        var client = new CafeFFinancialClient(http);
        var archive = await client.FetchTickerFinancialsAsync(Ticker, fullHistory: true);
        int oldest = archive.Periods.Min(p => p.Year), newest = archive.Periods.Max(p => p.Year);
        var requested = archive.Periods.Where(p => p.Year > oldest).ToArray();
        Assert.True(requested.Length > 13); // Exercise the full-history branch with actual capture periods.
        string directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        try
        {
            var source = new PreferredStructuredStatementSource(client, new EmptySecondary(), new StorageConfig(directory));
            var received = await source.ReadAsync(Ticker, requested, CancellationToken.None);
            Assert.Contains(received.Reports, r => r.Period.Year == oldest);
            Assert.DoesNotContain(received.Reports, r => r.Period.Year > newest);
            Assert.Equal(archive.Periods.Count, received.Reports.Count);
        }
        finally { if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true); }
    }

    [RealCafeFTablesFact]
    public void Foreign_Ticker_Rows_And_Sections_Outside_The_Template_Must_Not_Overwrite_Or_Disappear()
    {
        var page = ReadPage(Page("IS", "QUY"));
        var expected = Parse(page, "IS", "QUY").Cast<IncomeStatement>().First();
        var periods = page["value"]!["data"]!.AsArray();
        var foreign = periods.First()!.DeepClone(); foreign["symbol"] = "FOREIGN";
        foreign["data"] = periods[1]!["data"]!.DeepClone(); periods.Insert(0, foreign);
        var actual = Parse(page, "IS", "QUY").Cast<IncomeStatement>().First();
        Assert.Equal(expected.StandardRows.Select(r => r.CurrentPeriod), actual.StandardRows.Select(r => r.CurrentPeriod));
        page = ReadPage(Page("CF", "QUY"));
        int before = Describe(Parse(page, "CF", "QUY").First()).Proof.Rows.Count;
        var extra = page["value"]!["data"]!.AsArray().First()!.DeepClone(); extra["code"] = "UNLABELLED_SOURCE_SECTION";
        page["value"]!["data"]!.AsArray().Add(extra);
        var proof = Describe(Parse(page, "CF", "QUY").First()).Proof;
        Assert.Equal(before + extra["data"]!.AsArray().First()!["data"]!.AsArray().Count, proof.Rows.Count);
        Assert.Contains(proof.Rows, r => r.SourceCells[3] == "UNLABELLED_SOURCE_SECTION");
    }

    [RealCafeFTablesFact]
    public async Task Excel_Series_Must_Contain_Source_Amounts_Even_When_Not_Eligible_For_Ratios()
    {
        var income = Parse(ReadPage(Page("IS", "QUY")), "IS", "QUY").Cast<IncomeStatement>().First();
        var batch = new ReportBatch { Ticker = Ticker, IncomeStatements = [income] };
        string path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            await DataExporter.ExportPeriodSeriesWorkbookAsync(Ticker, batch, path);
            using var zip = ZipFile.OpenRead(path);
            using var stream = zip.GetEntry("xl/worksheets/sheet2.xml")!.Open();
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var sheet = XDocument.Load(stream);
            var numbers = sheet.Descendants(ns + "c").Where(c => c.Attribute("t") == null || (string?)c.Attribute("t") == "n")
                .Select(c => c.Element(ns + "v")?.Value).Where(v => v != null)
                .Select(v => decimal.Parse(v!, NumberStyles.Float, CultureInfo.InvariantCulture)).ToArray();
            var lines = StatementSeriesMapping.Build(batch.Periods, batch.IncomeStatements, x => new(x.Year, x.Quarter), x => x.Evidence, x => x.StandardRows);
            foreach (var cell in lines.SelectMany(l => l.Cells.Values).Where(c => c.Value.HasValue)) Assert.Contains(cell.Value!.Value, numbers);
        }
        finally { File.Delete(path); }
    }

    [RealCafeFTablesFact]
    public async Task Replayed_Pages_With_Changed_Json_Must_Remain_Incomplete_And_Keep_Received_Periods()
    {
        using var handler = new CaptureHandler(replayFirst: true); using var http = new HttpClient(handler);
        var data = await new CafeFFinancialClient(http).FetchTickerFinancialsAsync(Ticker, fullHistory: true);
        Assert.False(data.DiscoveryComplete);
        Assert.NotEmpty(data.Periods);
        Assert.Equal(12, handler.Requests.Count); // First page, then detected period replay for each of six streams.
        Assert.Contains(data.Messages, m => m.Contains("lặp các kỳ"));
    }

    private sealed class CaptureHandler(bool replayFirst = false) : HttpMessageHandler
    {
        public ConcurrentBag<string> Requests { get; } = [];
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            string url = request.RequestUri!.AbsoluteUri; Requests.Add(url);
            var entry = Manifest["Pages"]!.AsArray().Single(p => p!["Url"]!.GetValue<string>() == url)!;
            if (replayFirst && entry["Page"]!.GetValue<int>() > 1)
            {
                var replay = ReadPage(Page(entry["Statement"]!.GetValue<string>(), entry["TimeType"]!.GetValue<string>()));
                replay["value"]!["ReplayMarker"] = true; // Mutate metadata only; actual financial facts are unchanged.
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(replay.ToJsonString()) });
            }
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(ReadPage(entry).ToJsonString()) });
        }
    }

    private sealed class EmptySecondary : IStructuredStatementSource
    {
        public Task<StructuredStatementResult> ReadAsync(string ticker, IReadOnlyCollection<ReportPeriod> periods, CancellationToken ct)
            => Task.FromResult(new StructuredStatementResult([], []));
    }
}

public class CafeFPreferredSourceMigrationTests
{
    [RealCafeFTablesFact]
    public void Tables_Can_Replace_Parser_Caches_But_Cannot_Overwrite_User_Confirmed_Cells()
    {
        string directory = Environment.GetEnvironmentVariable("VNFINANCE_TEST_CAFEF_TABLES_DIR")!;
        using var manifest = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "manifest.json")));
        var entry = manifest.RootElement.GetProperty("Pages").EnumerateArray().First(p => p.GetProperty("Statement").GetString() == "IS");
        using var actual = JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, entry.GetProperty("File").GetString()!)));
        var income = CafeFFinancialClient.ParseTable(manifest.RootElement.GetProperty("Ticker").GetString()!, "IS", entry.GetProperty("TimeType").GetString()!,
            actual.RootElement.GetProperty("value"), entry.GetProperty("Url").GetString()!).Cast<IncomeStatement>().First();
        // Change provenance only to exercise an old parser cache; amounts remain from the actual provider capture.
        var old = JsonSerializer.Deserialize<StatementEvidence>(JsonSerializer.Serialize(income.Evidence))!;
        old.ExtractionVersion = "pdf-v9"; old.UnverifiedFields.Clear();
        Assert.True(StructuredStatementService.CanReplace(old, income.Evidence));
        var value = old.Rows.First(r => r.CurrentPeriod.HasValue); value.ConfirmedValue = value.CurrentPeriod;
        Assert.False(StructuredStatementService.CanReplace(old, income.Evidence));
        value.ConfirmedValue = null; old.SupplementarySources[old.Fields.First()] = "Manual verification reference";
        Assert.False(StructuredStatementService.CanReplace(old, income.Evidence));
    }
}
