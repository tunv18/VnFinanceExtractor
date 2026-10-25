using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Infrastructure.Exporters;

internal static class FinancialJsonOptions
{
    public static JsonSerializerOptions Database { get; } = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
    public static JsonSerializerOptions Snapshot { get; } = CreateSnapshot();
    private static JsonSerializerOptions CreateSnapshot()
    {
        var resolver = new DefaultJsonTypeInfoResolver();
        resolver.Modifiers.Add(info =>
        {
            if (info.Type == typeof(VnFinanceExtractor.Infrastructure.Parsers.OcrPdfPage))
            {
                var words = info.Properties.FirstOrDefault(p => p.Name == "Words"); if (words != null) info.Properties.Remove(words);
                return;
            }
            if (info.Type != typeof(StatementEvidence)) return;
            var rows = info.Properties.FirstOrDefault(p => p.Name == nameof(StatementEvidence.Rows));
            if (rows != null) info.Properties.Remove(rows); // StandardRows already contains these same source rows in the snapshot.
        });
        return new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, TypeInfoResolver = resolver };
    }
}
