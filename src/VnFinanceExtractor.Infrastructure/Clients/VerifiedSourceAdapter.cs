using System.Text.Json;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Infrastructure.Clients;

/// <summary>Fail closed on ambiguous provider schemas. Never interpret a ratio as a statement amount.</summary>
public static class VerifiedSourceAdapter
{
    public static IEnumerable<FinancialSupplement> Read(JsonElement root, string ticker, string provider, string url)
    {
        if (root.ValueKind == JsonValueKind.Array)
        {
            foreach (var node in root.EnumerateArray()) foreach (var value in Read(node, ticker, provider, url)) yield return value;
            yield break;
        }
        if (root.ValueKind != JsonValueKind.Object) yield break;
        string Text(string name) => root.TryGetProperty(name, out var value) ? value.ToString() : "";
        // These metadata must be explicit on the financial row; no defaults inferred from ticker/provider.
        if (Text("symbol").Equals(ticker, StringComparison.OrdinalIgnoreCase)
            && int.TryParse(Text("yearReport"), out int year) && year is >= 2000 and <= 2100
            && int.TryParse(Text("quarter"), out int quarter) && quarter is >= 0 and <= 4
            && Text("currency") == "VND" && decimal.TryParse(Text("unitMultiplier"), System.Globalization.NumberStyles.Number,
                System.Globalization.CultureInfo.InvariantCulture, out decimal multiplier) && multiplier > 0
            && Text("scope") is "Hợp nhất" or "Riêng lẻ")
        {
            foreach (var definition in FinancialFieldCatalog.Fields.Concat(SectorFinancialCatalog.Fields.Select(f => new FinancialFieldDefinition(f.Key, f.Statement, "", f.Label))))
            {
                if (!root.TryGetProperty(definition.Field, out var amount) || amount.ValueKind != JsonValueKind.Number || !amount.TryGetDecimal(out decimal value)) continue;
                string basis = definition.Statement == "BS" ? "Cuối kỳ" : Text("periodBasis");
                if (definition.Statement != "BS" && (quarter == 0 ? basis != "Năm" : basis is not ("Quý đơn lẻ" or "Lũy kế"))) continue;
                yield return new(ticker, year, quarter, definition.Field, value, Text("unit"), multiplier,
                    Text("scope"), basis, provider, url, DateTime.UtcNow, true,
                    ReportingFamily: Enum.TryParse<FinancialReportingFamily>(Text("reportingFamily"), true, out var family) ? family : FinancialReportingFamily.Unknown);
            }
        }
        foreach (var child in root.EnumerateObject().Where(x => x.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object))
            foreach (var value in Read(child.Value, ticker, provider, url)) yield return value;
    }
}
