with open(r'E:\VnFinanceExtractor\src\VnFinanceExtractor.Core\Analytics\FinancialRatioCalculator.cs', 'rb') as f:
    c = f.read().decode('utf-8')

c = c.replace('new("ROAAverage", "ROA trên TS bình quân"', 'new("ROAAverage", "ROA năm trên TS bình quân"')
c = c.replace('new("ROEAverage", "ROE trên VCSH bình quân"', 'new("ROEAverage", "ROE năm trên VCSH bình quân"')
c = c.replace('new("AssetTurnoverAverage", "Vòng quay TS bình quân"', 'new("AssetTurnoverAverage", "Vòng quay TS bình quân năm"')
c = c.replace('new("LeverageAverage", "Đòn bẩy bình quân"', 'new("LeverageAverage", "Đòn bẩy bình quân năm"')
c = c.replace('new("DuPontROE", "ROE DuPont"', 'new("DuPontROE", "ROE DuPont năm"')

with open(r'E:\VnFinanceExtractor\src\VnFinanceExtractor.Core\Analytics\FinancialRatioCalculator.cs', 'wb') as f:
    f.write(c.encode('utf-8'))
print('FinancialRatioCalculator updated')

with open(r'E:\VnFinanceExtractor\src\VnFinanceExtractor.Infrastructure\Storage\SqliteDatabase.cs', 'rb') as f:
    s = f.read().decode('utf-8')

old_code = """            decimal? Value(string col, string field, StatementEvidence evidence)
                => evidence.Values.TryGetValue(field, out var exact) ? exact
                    : !reader.IsDBNull(reader.GetOrdinal(col)) ? ReadDecimal(reader, col) : null;"""

new_code = """            decimal? Value(string col, string field, StatementEvidence evidence)
                => evidence.Values.TryGetValue(field, out var exact) ? exact
                    : (evidence.ExtractionVersion == "cafef-v1" || (evidence.Fields.Contains(field) && !evidence.UnverifiedFields.Contains(field))) && !reader.IsDBNull(reader.GetOrdinal(col))
                        ? ReadDecimal(reader, col)
                        : null;"""

s = s.replace(old_code.replace('\r\n', '\n'), new_code.replace('\r\n', '\n'))
s = s.replace(old_code, new_code)

with open(r'E:\VnFinanceExtractor\src\VnFinanceExtractor.Infrastructure\Storage\SqliteDatabase.cs', 'wb') as f:
    f.write(s.encode('utf-8'))
print('SqliteDatabase updated')

with open(r'E:\VnFinanceExtractor\src\VnFinanceExtractor.Infrastructure\Services\AutomaticReportService.cs', 'rb') as f:
    a = f.read().decode('utf-8')

old_auto = """                        var existing = await _db.GetStoredPeriodsAsync(ticker, pdfOnly: false).ConfigureAwait(false);
                        if (existing.Count >= 8)
                        {
                            Interlocked.Increment(ref completeFiles);"""

new_auto = """                        var existing = await _db.GetStoredPeriodsAsync(ticker, pdfOnly: false).ConfigureAwait(false);
                        if (existing.Count >= 8)
                        {
                            Interlocked.Add(ref convertedFiles, existing.Count);
                            Interlocked.Increment(ref completeFiles);"""

a = a.replace(old_auto.replace('\r\n', '\n'), new_auto.replace('\r\n', '\n'))
a = a.replace(old_auto, new_auto)

with open(r'E:\VnFinanceExtractor\src\VnFinanceExtractor.Infrastructure\Services\AutomaticReportService.cs', 'wb') as f:
    f.write(a.encode('utf-8'))
print('AutomaticReportService updated')
