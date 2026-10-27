using System.Reflection;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Analytics;

/// <summary>A read-only projection: unverified OCR values never become ratio or anomaly inputs.</summary>
public static class VerifiedFinancialData
{
    private static readonly PropertyInfo[] Properties = typeof(MarketSummaryItem).GetProperties().Where(p => p.CanRead && p.CanWrite).ToArray();
    private static readonly (FinancialFieldDefinition Field, PropertyInfo Property)[] FinancialProperties = FinancialFieldCatalog.Fields
        .Select(f => (f, typeof(MarketSummaryItem).GetProperty(f.Field)!)).ToArray();
    public static StatementEvidence Evidence(MarketSummaryItem item, string statement)
        => statement == "BS" ? item.BalanceEvidence : statement == "IS" ? item.IncomeEvidence : item.CashFlowEvidence;

    public static bool Has(StatementEvidence evidence, string field)
        => evidence.ExtractionVersion.StartsWith("cafef-", StringComparison.OrdinalIgnoreCase)
           || evidence.ExtractionVersion is "structured-v1" or "manual-v1"
           || (evidence.Fields.Contains(field) && !evidence.UnverifiedFields.Contains(field));

    public static MarketSummaryItem Snapshot(MarketSummaryItem input)
    {
        var result = new MarketSummaryItem();
        foreach (var property in Properties) property.SetValue(result, property.GetValue(input));
        foreach (var (field, property) in FinancialProperties)
        {
            var evidence = Evidence(input, field.Statement);
            property.SetValue(result, !Has(evidence, field.Field) ? null : evidence.Values.TryGetValue(field.Field, out decimal exact) ? exact : property.GetValue(input));
        }
        try { result.BalanceDiscrepancy = result.TotalAssets.HasValue && result.TotalResources.HasValue
            ? Math.Abs(result.TotalAssets.Value - result.TotalResources.Value) : null; }
        catch (OverflowException) { result.BalanceDiscrepancy = null; }
        return result;
    }
}
