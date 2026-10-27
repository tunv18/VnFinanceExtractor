namespace VnFinanceExtractor.Core.Domain;

public readonly record struct StatementRowIdentity(FinancialReportingFamily Family, string Statement, string Code, string Label);
public sealed record StatementSeriesCell(decimal? Value, string Status);
public sealed record StatementSeriesLine(StatementRowIdentity Identity, BctcStandardRow Source, IReadOnlyDictionary<ReportPeriod, StatementSeriesCell> Cells);

/// <summary>One shared row/column join for the table viewer and Excel. Never joins on row position or a legal-form code alone.</summary>
public static class StatementSeriesMapping
{
    public static string NormalizeItemCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)) return "";
        string trimmed = code.Trim();
        return int.TryParse(trimmed, out int n) ? n.ToString() : trimmed;
    }

    public static StatementRowIdentity Identity(BctcStandardRow row, StatementEvidence proof, FinancialReportingFamily? overrideFamily = null) => new(
        overrideFamily ?? proof.ReportingFamily, row.ReportType.Trim().ToUpperInvariant(), NormalizeItemCode(row.ItemCode),
        FinancialStatementMapping.NormalizeLabel(row.ItemName)
            + (row.ItemName.StartsWith("Chỉ tiêu nguồn chưa có nhãn", StringComparison.Ordinal)
                ? " | Chưa rõ nghĩa tại " + string.Join(" | ", proof.SourceColumnHeaders) + " | " + proof.SourcePath : ""));

    public static StatementSeriesCell ReadCell(BctcStandardRow row, StatementEvidence proof)
    {
        if (row.ConfirmedValue.HasValue) return new(row.ConfirmedValue, "Giá trị đã xác nhận; giữ nguyên số nguồn để đối chiếu");
        if (row.IsSourceOnly) return new(null, "Dòng nguyên văn chưa tách số");
        // Source-table display is independent of eligibility for ratios/valuation. In particular, missing
        // unit declarations must not erase an amount already supplied by CafeF. Numerical zero stays zero.
        bool tableSource = proof.ExtractionVersion.StartsWith("cafef-", StringComparison.OrdinalIgnoreCase) || proof.ExtractionVersion is "structured-v1";
        if (!tableSource && row.RequiresReview) return new(null, "Số chưa xác nhận; xem dòng nguồn");
        int column = proof.CanonicalColumnIndex ?? 0;
        if (column < 0) return new(null, "Chưa xác định cột kỳ hiện tại");
        decimal? amount = row.SourceColumns.Count > 0
            ? column < row.SourceColumns.Count ? row.SourceColumns[column] : null
            : column == 0 ? row.CurrentPeriod : column == 1 ? row.PreviousPeriod : null;
        return new(amount, !amount.HasValue ? "Nguồn không có số tại ô này"
            : row.RequiresReview ? "Số gốc nguồn bảng; còn cần xác minh trước khi tính chỉ số" : "Số nguồn theo cột đã xác định");
    }

    public static IReadOnlyList<StatementSeriesLine> Build<T>(IReadOnlyCollection<ReportPeriod> periods, IEnumerable<T> reports,
        Func<T, ReportPeriod> periodOf, Func<T, StatementEvidence> proofOf, Func<T, List<BctcStandardRow>> rowsOf)
    {
        var selected = reports.Where(r => periods.Contains(periodOf(r))).OrderByDescending(r => periodOf(r)).ToArray();
        var columns = selected.GroupBy(periodOf).ToDictionary(g => g.Key, g => g.ToArray());
        var indexes = selected.Select(r => (Report: r, Rows: rowsOf(r), Proof: proofOf(r))).ToArray();

        var specializedFamily = selected.Select(proofOf).Select(p => p.ReportingFamily)
            .FirstOrDefault(FinancialReportingClassifier.IsSpecialized);
        var unifiedFamily = specializedFamily != FinancialReportingFamily.Unknown
            ? specializedFamily
            : selected.Select(proofOf).Select(p => p.ReportingFamily).FirstOrDefault(f => f != FinancialReportingFamily.Unknown);

        var byPeriod = indexes.GroupBy(x => periodOf(x.Report)).ToDictionary(g => g.Key,
            g => g.SelectMany(x => x.Rows.Select(row => (Row: row, Proof: x.Proof)))
                .GroupBy(x => Identity(x.Row, x.Proof, unifiedFamily)).ToDictionary(x => x.Key, x => x.ToArray()));
        var templates = indexes.SelectMany(x => x.Rows.Select(row => (Row: row, Key: Identity(row, x.Proof, unifiedFamily))))
            .DistinctBy(x => x.Key);
        return templates.Select(template =>
        {
            var cells = new Dictionary<ReportPeriod, StatementSeriesCell>();
            foreach (var period in periods)
            {
                if (!columns.TryGetValue(period, out var column)) cells[period] = new(null, "Chưa có bảng tại kỳ này");
                else if (column.Length != 1) cells[period] = new(null, "Trùng báo cáo cùng kỳ; chưa chọn phạm vi/phiên bản");
                else if (!byPeriod[period].TryGetValue(template.Key, out var matches))
                {
                    var labelMatches = byPeriod[period].Values.SelectMany(v => v)
                        .Where(x => string.Equals(FinancialStatementMapping.NormalizeLabel(x.Row.ItemName),
                                                 FinancialStatementMapping.NormalizeLabel(template.Row.ItemName),
                                                 StringComparison.OrdinalIgnoreCase)
                                 && string.Equals(x.Row.ReportType, template.Row.ReportType, StringComparison.OrdinalIgnoreCase))
                        .ToArray();
                    if (labelMatches.Length == 1)
                        cells[period] = ReadCell(labelMatches[0].Row, labelMatches[0].Proof);
                    else
                        cells[period] = new(null, "Kỳ này không có dòng nguồn tương ứng");
                }
                else cells[period] = matches.Length == 1 ? ReadCell(matches[0].Row, matches[0].Proof)
                    : new(null, "Trùng mã và nhãn chỉ tiêu; giữ các dòng gốc, không tự chọn hay cộng số");
            }
            return new StatementSeriesLine(template.Key, template.Row, cells);
        }).ToArray();
    }
}
