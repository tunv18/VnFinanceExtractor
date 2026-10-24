using System.IO.Compression;
using System.Xml.Linq;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Infrastructure.Exporters;

namespace VnFinanceExtractor.Tests;

public class MarketSummaryWorkbookTests
{
    [Fact]
    public async Task Empty_Real_Dataset_Should_Export_Headers_And_Guide_Without_Inventing_Rows()
    {
        string path = Path.Combine(Path.GetTempPath(), "master-empty-" + Guid.NewGuid().ToString("N") + ".xlsx");
        try
        {
            await DataExporter.ExportMarketSummaryWorkbookAsync([], path);
            using var zip = ZipFile.OpenRead(path);
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            XDocument Read(string entry) { using var stream = zip.GetEntry(entry)!.Open(); return XDocument.Load(stream); }
            var workbook = Read("xl/workbook.xml");
            Assert.Equal(new[] { "Tong hop Quy", "Tong hop Nam", "Lich su BCTC", "Cong thuc va huong dan" },
                workbook.Descendants(ns + "sheet").Select(s => (string)s.Attribute("name")!).ToArray());
            string[] shared = zip.GetEntry("xl/sharedStrings.xml") == null ? [] : Read("xl/sharedStrings.xml")
                .Descendants(ns + "si").Select(si => string.Concat(si.Descendants(ns + "t").Select(t => t.Value))).ToArray();
            string CellText(XElement c) => (string?)c.Attribute("t") == "s" ? shared[int.Parse(c.Element(ns + "v")!.Value)]
                : (string?)c.Attribute("t") == "inlineStr" ? string.Concat(c.Descendants(ns + "t").Select(t => t.Value)) : c.Element(ns + "v")?.Value ?? "";
            foreach (int sheet in new[] { 1, 2, 3 })
            {
                var document = Read($"xl/worksheets/sheet{sheet}.xml");
                var rows = document.Descendants(ns + "row").ToArray();
                Assert.Equal(2, rows.Length);
                var headers = rows.Single(r => (int)r.Attribute("r")! == 2).Elements(ns + "c").Select(CellText).ToArray();
                Assert.Equal("STT", headers[0]);
                Assert.Equal("Mã CP", headers[1]);
                Assert.Contains("ĐVT CĐKT", headers);
                Assert.Contains("Chi phí lãi vay", headers);
                Assert.Contains("ROA năm trên TS bình quân (%)", headers);
                Assert.Contains("ROE DuPont năm (%)", headers);
                Assert.Contains("PDF nguồn CĐKT", headers);
                Assert.True(headers.Length >= 90);
                var pane = document.Descendants(ns + "pane").Single();
                Assert.Equal("5", (string?)pane.Attribute("xSplit"));
                Assert.Equal("2", (string?)pane.Attribute("ySplit"));
                Assert.Single(document.Descendants(ns + "autoFilter"));
            }
            Assert.Contains(Read("xl/styles.xml").Descendants(ns + "numFmt"), f => ((string?)f.Attribute("formatCode"))?.Contains('%') == true);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void Missing_Inputs_Should_Not_Produce_Zero_Ratios()
    {
        var ratios = FinancialRatioCalculator.ComputeSummary(new MarketSummaryItem());
        Assert.All(ratios.Values, value => Assert.Null(value));
        Assert.Contains("InterestCoverage", ratios.Keys);
        Assert.Contains("ROEAverage", ratios.Keys);
        Assert.Contains("DuPontROE", ratios.Keys);
        Assert.Null(ratios["PE"]);
        Assert.Null(ratios["FCF"]);
    }
}
