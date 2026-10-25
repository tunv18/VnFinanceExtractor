using System.Globalization;
using System.Data;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.IO.Compression;
using System.Xml.Linq;
using CsvHelper;
using CsvHelper.Configuration;
using MiniExcelLibs;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;

namespace VnFinanceExtractor.Infrastructure.Exporters;

/// <summary>
/// Trình xuất bản dữ liệu BCTC chuẩn mực cao:
/// 1. Số hóa Y NGUYÊN cấu trúc bảng trong BCTC:
///    Cột: Chỉ tiêu | Mã số | Thuyết minh | Số cuối kỳ | Số đầu năm
/// 2. Chuẩn hóa vị trí hàng và Mã số (100, 110, 111, 200...) cố định cho mọi cổ phiếu
///    để phục vụ tính toán downstream (dự án vn stock data) cực kỳ dễ dàng.
/// 3. Xuất DUY NHẤT 1 file Excel hoàn chỉnh (.xlsx) cho mỗi mã: 1 mã 1 file, 4 sheet chính:
///    - Cân Đối Kế Toán
///    - Kết Quả Kinh Doanh
///    - Lưu Chuyển Tiền Tệ
///    - Ý Kiến Kiểm Toán
///    Tuyệt đối không tạo file phân mảnh hay các file rác dư thừa.
/// </summary>
public static class DataExporter
{
    private static readonly CultureInfo ViVn = new("vi-VN");

    public static string FormatMoney(decimal? value)
        => value?.ToString("#,0.############################", ViVn) ?? "—";

    /// <summary>
    /// Xuất trọn bộ BCTC của 1 mã vào 1 file Excel (.xlsx) duy nhất gồm 4 sheet chuẩn mực
    /// Số hóa Y NGUYÊN cấu trúc bảng: Chỉ tiêu | Mã số | Thuyết minh | Số cuối kỳ | Số đầu năm
    /// </summary>
    public static async Task ExportTickerWorkbookAsync(
        string ticker,
        int year,
        BalanceSheet? bs,
        IncomeStatement? inc,
        CashFlowStatement? cf,
        FinancialRatios? ratios,
        AuditorOpinion? opinion,
        AuditReport? audit,
        string filePath,
        MarketSummaryItem? financialContext = null, MarketSummaryItem? priorContext = null,
        IReadOnlyList<VnFinanceExtractor.Infrastructure.Parsers.OcrPdfPage>? sourcePages = null)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        // Sheet 1: Bảng Cân Đối Kế Toán (Mẫu B01)
        var bsRows = new List<Dictionary<string, object>>();
        if (bs != null)
        {
            var standardBs = StandardBctcMapper.MapBalanceSheetRows(bs);
            foreach (var r in standardBs)
            {
                bsRows.Add(new Dictionary<string, object>
                {
                    ["Chỉ tiêu"] = r.ItemName,
                    ["Mã số"] = r.ItemCode,
                    ["Thuyết minh"] = r.Note,
                    ["Cột số liệu 1 (ĐVT gốc)"] = (object?)r.CurrentPeriod ?? "",
                    ["Cột số liệu 2 (ĐVT gốc)"] = (object?)r.PreviousPeriod ?? "",
                    ["Cột số liệu 3 (theo PDF)"] = r.SourceColumns.Count > 2 ? (object?)r.SourceColumns[2] ?? "" : "",
                    ["Cột số liệu 4 (theo PDF)"] = r.SourceColumns.Count > 3 ? (object?)r.SourceColumns[3] ?? "" : "",
                    ["Kiểm định ô"] = r.RequiresReview ? "OCR — cần đối chiếu" : r.HasOcrSource ? "Kỳ hiện tại xác nhận; cột khác OCR chưa xác minh" : "Trích xuất / xem nguồn",
                    ["Trang PDF"] = r.SourcePage > 0 ? r.SourcePage : "",
                    ["Dòng gốc PDF"] = r.SourceText
                });
            }
        }

        // Sheet 2: Báo Cáo Kết Quả Hoạt Động Kinh Doanh (Mẫu B02)
        var incRows = new List<Dictionary<string, object>>();
        if (inc != null)
        {
            var standardInc = StandardBctcMapper.MapIncomeStatementRows(inc);
            foreach (var r in standardInc)
            {
                incRows.Add(new Dictionary<string, object>
                {
                    ["Chỉ tiêu"] = r.ItemName,
                    ["Mã số"] = r.ItemCode,
                    ["Thuyết minh"] = r.Note,
                    ["Cột số liệu 1 (ĐVT gốc)"] = (object?)r.CurrentPeriod ?? "",
                    ["Cột số liệu 2 (ĐVT gốc)"] = (object?)r.PreviousPeriod ?? "",
                    ["Cột số liệu 3 (theo PDF)"] = r.SourceColumns.Count > 2 ? (object?)r.SourceColumns[2] ?? "" : "",
                    ["Cột số liệu 4 (theo PDF)"] = r.SourceColumns.Count > 3 ? (object?)r.SourceColumns[3] ?? "" : "",
                    ["Kiểm định ô"] = r.RequiresReview ? "OCR — cần đối chiếu" : r.HasOcrSource ? "Kỳ hiện tại xác nhận; cột khác OCR chưa xác minh" : "Trích xuất / xem nguồn",
                    ["Trang PDF"] = r.SourcePage > 0 ? r.SourcePage : "",
                    ["Dòng gốc PDF"] = r.SourceText
                });
            }
        }

        // Sheet 3: Báo Cáo Lưu Chuyển Tiền Tệ (Mẫu B03)
        var cfRows = new List<Dictionary<string, object>>();
        if (cf != null)
        {
            var standardCf = StandardBctcMapper.MapCashFlowRows(cf);
            foreach (var r in standardCf)
            {
                cfRows.Add(new Dictionary<string, object>
                {
                    ["Chỉ tiêu"] = r.ItemName,
                    ["Mã số"] = r.ItemCode,
                    ["Thuyết minh"] = r.Note,
                    ["Cột số liệu 1 (ĐVT gốc)"] = (object?)r.CurrentPeriod ?? "",
                    ["Cột số liệu 2 (ĐVT gốc)"] = (object?)r.PreviousPeriod ?? "",
                    ["Cột số liệu 3 (theo PDF)"] = r.SourceColumns.Count > 2 ? (object?)r.SourceColumns[2] ?? "" : "",
                    ["Cột số liệu 4 (theo PDF)"] = r.SourceColumns.Count > 3 ? (object?)r.SourceColumns[3] ?? "" : "",
                    ["Kiểm định ô"] = r.RequiresReview ? "OCR — cần đối chiếu" : r.HasOcrSource ? "Kỳ hiện tại xác nhận; cột khác OCR chưa xác minh" : "Trích xuất / xem nguồn",
                    ["Trang PDF"] = r.SourcePage > 0 ? r.SourcePage : "",
                    ["Dòng gốc PDF"] = r.SourceText
                });
            }
        }

        // A failed extraction must never look like a successfully digitized empty worksheet.
        void EnsureStatus(List<Dictionary<string, object>> rows, StatementEvidence? evidence, string name)
        {
            if (rows.Count == 0) rows.Add(new() { ["Chỉ tiêu"] = $"CHƯA TRÍCH XUẤT ĐƯỢC {name}; chưa hoàn tất số hóa. Giữ PDF để đọc bổ sung.", ["Kiểm định ô"] = "Thiếu bảng nguồn" });
            rows.Insert(0, new() { ["Chỉ tiêu"] = $"ĐVT: {evidence?.Unit ?? "Chưa xác minh"} | {evidence?.Scope ?? "Chưa xác minh"} | {evidence?.PeriodBasis ?? "Chưa xác minh"}",
                ["Kiểm định ô"] = $"{evidence?.Fields.Count ?? 0} trường nhận dạng; {evidence?.UnverifiedFields.Count ?? 0} trường cần đối chiếu" });
        }
        EnsureStatus(bsRows, bs?.Evidence, "CÂN ĐỐI KẾ TOÁN");
        EnsureStatus(incRows, inc?.Evidence, "KẾT QUẢ KINH DOANH");
        EnsureStatus(cfRows, cf?.Evidence, "LƯU CHUYỂN TIỀN TỆ");

        // Sheet 4: Ý Kiến Của Kiểm Toán Viên Độc Lập & Kiểm Định Cân Đối
        var auditRows = new List<Dictionary<string, object>>();
        void AddAudit(string section, string content)
        {
            auditRows.Add(new Dictionary<string, object>
            {
                ["Chỉ mục kiểm toán"] = section,
                ["Nội dung ghi nhận từ Báo cáo Kiểm toán độc lập"] = content
            });
        }

        if (opinion != null)
        {
            AddAudit("Công ty Kiểm toán Độc lập", opinion.AuditFirm);
            AddAudit("Chuẩn mực kiểm toán", "Chuẩn mực Kiểm toán Việt Nam (VSA 700 / 705)");
            AddAudit("Loại ý kiến kiểm toán", opinion.OpinionTitle);
            AddAudit("Trích đoạn ý kiến kiểm toán", opinion.OpinionExcerpt);
            AddAudit("Vấn đề cần nhấn mạnh", opinion.HasEmphasisOfMatter ? opinion.EmphasisOfMatterText : "Không có");
            AddAudit("Kiểm toán viên ký tên", opinion.AuditorNames);
            AddAudit("Ngày lập báo cáo kiểm toán", opinion.AuditDate);
        }

        if (audit != null)
        {
            string statusStr = audit.Status == IntegrityStatus.Balanced
                ? "Các phép đối chiếu thực hiện được không phát hiện chênh lệch; xem dữ liệu còn thiếu"
                : $"CẢNH BÁO SAI LỆCH (Chênh lệch: {audit.BalanceDiscrepancy:N0} VNĐ)";
            AddAudit("Kiểm định Cân đối kế toán (Tài sản == Nguồn vốn)", statusStr);
        }

        var context = financialContext ?? FinancialStatementSnapshot.Create(ticker, year, bs?.Quarter ?? inc?.Quarter ?? cf?.Quarter ?? 0, bs, inc, cf);
        var calculated = FinancialRatioCalculator.ComputeSummary(context, priorContext);
        var ratioRows = FinancialRatioCalculator.SummaryDefinitions.Select(d => new Dictionary<string, object>
        {
            ["Chỉ số"] = d.Label, ["ĐVT"] = d.Unit, ["Giá trị"] = (object?)(d.Unit == "%" ? calculated[d.Key] * 100m : calculated[d.Key]) ?? "",
            ["Công thức / điều kiện"] = d.Formula,
            ["Trạng thái"] = calculated[d.Key].HasValue ? "Đủ cơ sở tính" : "Chưa đủ đầu vào xác minh cùng kỳ/phạm vi/đơn vị hoặc mẫu số không dương; xem công thức"
        }).ToArray();
        var quality = VnFinanceExtractor.Core.Validation.ExtractionCompleteness.Assess(bs, inc, cf);
        AddAudit("Độ đầy đủ mô hình", quality.Status);
        foreach (string missing in quality.Missing) AddAudit("Dữ liệu còn thiếu / cần đối chiếu", missing);
        AddAudit("Đơn vị gốc CĐKT / KQKD / LCTT", $"{bs?.Evidence.Unit} / {inc?.Evidence.Unit} / {cf?.Evidence.Unit}");
        AddAudit("Phạm vi CĐKT / KQKD / LCTT", $"{bs?.Evidence.Scope} / {inc?.Evidence.Scope} / {cf?.Evidence.Scope}");
        AddAudit("Cột dữ liệu", "Giữ thứ tự các cột số theo PDF; không tự gán quý/lũy kế hoặc đầu năm/năm trước khi chưa xác minh tiêu đề.");
        var sheets = new Dictionary<string, object>
        {
            ["Cân Đối Kế Toán"] = bsRows,
            ["Kết Quả Kinh Doanh"] = incRows,
            ["Lưu Chuyển Tiền Tệ"] = cfRows,
            ["Ý Kiến Kiểm Toán"] = auditRows,
            ["Chỉ Số Tài Chính"] = ratioRows
        };

        // Table-first, lossless text output. Keep every source line/cell even when no financial code is mapped.
        if (sourcePages != null)
            foreach (var page in sourcePages)
            {
                var cells = page.Lines.Select(line => System.Text.RegularExpressions.Regex.Split(line.Trim(), @"\s{2,}|\t")).ToArray();
                int width = Math.Max(1, cells.Select(row => row.Length).DefaultIfEmpty(1).Max());
                var originals = new List<Dictionary<string, object>>();
                for (int i = 0; i < cells.Length; i++)
                {
                    var row = new Dictionary<string, object> { ["Trang PDF"] = page.PageNumber, ["Dòng"] = i + 1, ["Dòng gốc"] = page.Lines[i] };
                    for (int col = 0; col < width; col++) row[$"Cột gốc {col + 1}"] = col < cells[i].Length ? cells[i][col] : "";
                    originals.Add(row);
                }
                sheets[$"PDF trang {page.PageNumber:000}"] = originals;
            }

        string stagingFile = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp.xlsx";
        try
        {
            await MiniExcel.SaveAsAsync(stagingFile, sheets, overwriteFile: true);
            AutoFitColumns(stagingFile); PreserveExcelPrecision(stagingFile);
            File.Move(stagingFile, filePath, true);
        }
        finally { if (File.Exists(stagingFile)) File.Delete(stagingFile); }
    }

    /// <summary>
    /// Xuất file Excel chuỗi thời gian nhiều năm theo đúng cấu trúc hàng chuẩn hóa
    /// Cột: Chỉ tiêu | Mã số | Thuyết minh | Năm 2024 | Năm 2023 | Năm 2022...
    /// </summary>
    public static async Task ExportMultiYearWorkbookAsync(
        string ticker,
        List<BalanceSheet> bsList,
        List<IncomeStatement> incList,
        List<CashFlowStatement> cfList,
        string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var sortedBs = bsList.OrderBy(b => b.Year).ToList();
        var bsRows = new List<Dictionary<string, object>>();
        if (sortedBs.Count > 0)
        {
            var baseRows = StandardBctcMapper.MapBalanceSheetRows(sortedBs.Last());
            foreach (var template in baseRows)
            {
                var row = new Dictionary<string, object>
                {
                    ["Chỉ tiêu"] = template.ItemName,
                    ["Mã số"] = template.ItemCode,
                    ["Thuyết minh"] = template.Note
                };
                foreach (var b in sortedBs)
                {
                    var bRows = StandardBctcMapper.MapBalanceSheetRows(b);
                    var matched = bRows.FirstOrDefault(r => r.ItemCode == template.ItemCode);
                    row[$"Năm {b.Year}"] = matched?.RequiresReview == true ? "—" : FormatMoney(matched?.CurrentPeriod);
                }
                bsRows.Add(row);
            }
        }

        var sortedInc = incList.OrderBy(i => i.Year).ToList();
        var incRows = new List<Dictionary<string, object>>();
        if (sortedInc.Count > 0)
        {
            var baseRows = StandardBctcMapper.MapIncomeStatementRows(sortedInc.Last());
            foreach (var template in baseRows)
            {
                var row = new Dictionary<string, object>
                {
                    ["Chỉ tiêu"] = template.ItemName,
                    ["Mã số"] = template.ItemCode,
                    ["Thuyết minh"] = template.Note
                };
                foreach (var inc in sortedInc)
                {
                    var iRows = StandardBctcMapper.MapIncomeStatementRows(inc);
                    var matched = iRows.FirstOrDefault(r => r.ItemCode == template.ItemCode);
                    row[$"Năm {inc.Year}"] = matched?.RequiresReview == true ? "—" : FormatMoney(matched?.CurrentPeriod);
                }
                incRows.Add(row);
            }
        }

        var sortedCf = cfList.OrderBy(c => c.Year).ToList();
        var cfRows = new List<Dictionary<string, object>>();
        if (sortedCf.Count > 0)
        {
            var baseRows = StandardBctcMapper.MapCashFlowRows(sortedCf.Last());
            foreach (var template in baseRows)
            {
                var row = new Dictionary<string, object>
                {
                    ["Chỉ tiêu"] = template.ItemName,
                    ["Mã số"] = template.ItemCode,
                    ["Thuyết minh"] = template.Note
                };
                foreach (var cf in sortedCf)
                {
                    var cRows = StandardBctcMapper.MapCashFlowRows(cf);
                    var matched = cRows.FirstOrDefault(r => r.ItemCode == template.ItemCode);
                    row[$"Năm {cf.Year}"] = matched?.RequiresReview == true ? "—" : FormatMoney(matched?.CurrentPeriod);
                }
                cfRows.Add(row);
            }
        }

        var sheets = new Dictionary<string, object>
        {
            ["CĐKT Nhiều Năm"] = bsRows,
            ["KQKD Nhiều Năm"] = incRows,
            ["LCTT Nhiều Năm"] = cfRows
        };

        await MiniExcel.SaveAsAsync(filePath, sheets, overwriteFile: true);
        AutoFitColumns(filePath);
        PreserveExcelPrecision(filePath);
    }

    /// <summary>
    /// Xuất File Tổng Hợp Thị Trường: Mỗi mã 1 dòng (Master Market Summary)
    /// </summary>
    public static Task ExportMarketSummaryWorkbookAsync(IEnumerable<MarketSummaryItem> items, string excelPath, IEnumerable<MarketSummaryItem>? comparisonContext = null)
        => MarketSummaryWorkbook.WriteAsync(items, excelPath, comparisonContext);

    public static async Task ExportGrowthAnalysisWorkbookAsync(IEnumerable<GrowthAnalysis> results, string path, GrowthCriteria criteria, int year)
    {
        var rows = results.ToArray();
        var table = new DataTable();
        foreach (string header in new[] { "STT", "Mã", "Doanh nghiệp", "Năm", "Kết quả", "Phân loại tăng trưởng", "Đối chiếu CFO/LNST", "Doanh thu YoY (%)", "LNST YoY (%)", "ROE bình quân (%)", "CFO/LNST (lần)", "Lý do / dữ liệu còn thiếu", "PDF năm hiện tại", "PDF năm trước" })
            table.Columns.Add(header, header is "STT" or "Năm" or "Doanh thu YoY (%)" or "LNST YoY (%)" or "ROE bình quân (%)" or "CFO/LNST (lần)" ? typeof(decimal) : typeof(string));
        var findings = new DataTable();
        findings.Columns.Add("Mã"); findings.Columns.Add("Năm", typeof(int)); findings.Columns.Add("Nhóm"); findings.Columns.Add("Nhận xét và bằng chứng");
        int index = 0;
        foreach (var row in rows)
        {
            table.Rows.Add(++index, row.Ticker, row.CompanyName, row.Year, row.Status, row.GrowthBasis, row.CashAssessment,
                (object?)(row.RevenueGrowth * 100m) ?? DBNull.Value, (object?)(row.ProfitGrowth * 100m) ?? DBNull.Value,
                (object?)(row.Roe * 100m) ?? DBNull.Value, (object?)row.CfoToProfit ?? DBNull.Value,
                row.Reason, row.Current?.IncomeStatementSource ?? "", row.Prior?.IncomeStatementSource ?? "");
            foreach (var finding in row.Observations) findings.Rows.Add(row.Ticker, row.Year, finding.Group, finding.Message);
        }
        var rules = new DataTable(); rules.Columns.Add("Tiêu chí"); rules.Columns.Add("Giá trị / diễn giải");
        rules.Rows.Add("Năm đánh giá", year.ToString());
        rules.Rows.Add("Phân loại cơ bản", "Doanh thu và LNST cùng tăng > 0 so với năm trước có nền dương. Không đồng nghĩa tăng trưởng bền vững.");
        rules.Rows.Add("Ngưỡng lọc riêng", "Ngưỡng phần trăm/ROE là lựa chọn người dùng, không phải chuẩn tài chính chung. CFO/LNST là đối chiếu tiền với lợi nhuận, không phải kết luận chất lượng toàn diện.");
        rules.Rows.Add("Doanh thu tăng tối thiểu (%)", (criteria.MinRevenueGrowth * 100m).ToString(CultureInfo.InvariantCulture));
        rules.Rows.Add("LNST tăng tối thiểu (%)", (criteria.MinProfitGrowth * 100m).ToString(CultureInfo.InvariantCulture));
        rules.Rows.Add("CFO năm dương", criteria.RequirePositiveCfo ? "Có" : "Không bắt buộc");
        rules.Rows.Add("ROE tối thiểu (%)", criteria.MinRoe.HasValue ? (criteria.MinRoe.Value * 100m).ToString(CultureInfo.InvariantCulture) : "Không bắt buộc");
        rules.Rows.Add("Đơn vị phần trăm", "Cột (%) lưu điểm phần trăm: 10 nghĩa là 10%, không phải 0,10. Ô trống là thiếu dữ liệu.");
        rules.Rows.Add("Cơ sở so sánh", "Hai năm liền kề, cùng mã và phạm vi BCTC, đơn vị tiền được xác minh; không dùng quý thay năm.");
        rules.Rows.Add("Nền LNST không dương", "Không tạo tỷ lệ tăng trưởng; trạng thái thiếu cơ sở so sánh và nêu phục hồi riêng nếu có.");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp.xlsx";
        try
        {
            await MiniExcel.SaveAsAsync(temp, new Dictionary<string, object> { ["Loc tang truong"] = table, ["Phan tich BCTC"] = findings, ["Tieu chi va nguon"] = rules }, overwriteFile: true);
            File.Move(temp, path, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    // ================= XUẤT CHUỖI KỲ BÁO CÁO (8 QUÝ / 5 NĂM / TOÀN BỘ LỊCH SỬ) =================

    /// <summary>
    /// Xuất 1 tệp Excel cho một mã với tất cả kỳ đã tải.
    /// Cột: Chỉ tiêu | Mã số | Thuyết minh | (mỗi kỳ một cột theo thứ tự thời gian).
    /// Gồm 4 sheet: Cân Đối Kế Toán, Kết Quả Kinh Doanh, Lưu Chuyển Tiền Tệ, Chỉ Số Tài Chính.
    /// </summary>
    public static async Task ExportQuarterlySeriesWorkbookAsync(string ticker, ReportBatch batch, string filePath)
    {
        var qBatch = new ReportBatch
        {
            Ticker = batch.Ticker,
            BalanceSheets = batch.BalanceSheets.Where(b => b.Quarter > 0).ToList(),
            IncomeStatements = batch.IncomeStatements.Where(i => i.Quarter > 0).ToList(),
            CashFlows = batch.CashFlows.Where(c => c.Quarter > 0).ToList()
        };
        await ExportPeriodSeriesWorkbookAsync(ticker, qBatch, filePath).ConfigureAwait(false);
    }

    public static async Task ExportAnnualSeriesWorkbookAsync(string ticker, ReportBatch batch, string filePath)
    {
        var aBatch = new ReportBatch
        {
            Ticker = batch.Ticker,
            BalanceSheets = batch.BalanceSheets.Where(b => b.Quarter == 0).ToList(),
            IncomeStatements = batch.IncomeStatements.Where(i => i.Quarter == 0).ToList(),
            CashFlows = batch.CashFlows.Where(c => c.Quarter == 0).ToList()
        };
        await ExportPeriodSeriesWorkbookAsync(ticker, aBatch, filePath).ConfigureAwait(false);
    }

    public static async Task ExportPeriodSeriesWorkbookAsync(string ticker, ReportBatch batch, string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var periods = batch.Periods;
        var sheets = new Dictionary<string, object>
        {
            ["Cân Đối Kế Toán"] = BuildSeriesRows(
                periods,
                batch.BalanceSheets,
                b => new ReportPeriod(b.Year, b.Quarter),
                b => StandardBctcMapper.MapBalanceSheetRows(b)),
            ["Kết Quả Kinh Doanh"] = BuildSeriesRows(
                periods,
                batch.IncomeStatements,
                i => new ReportPeriod(i.Year, i.Quarter),
                i => StandardBctcMapper.MapIncomeStatementRows(i)),
            ["Lưu Chuyển Tiền Tệ"] = BuildSeriesRows(
                periods,
                batch.CashFlows,
                c => new ReportPeriod(c.Year, c.Quarter),
                c => StandardBctcMapper.MapCashFlowRows(c)),
            ["Chỉ Số Tài Chính"] = BuildRatioSeriesRows(batch)
        };

        await MiniExcel.SaveAsAsync(filePath, sheets, overwriteFile: true);
        AutoFitColumns(filePath);
        PreserveExcelPrecision(filePath);
    }

    private static List<Dictionary<string, object>> BuildSeriesRows<T>(
        List<ReportPeriod> periods,
        List<T> reports,
        Func<T, ReportPeriod> periodOf,
        Func<T, List<BctcStandardRow>> mapRows)
    {
        var rows = new List<Dictionary<string, object>>();
        if (reports.Count == 0) return rows;

        var latestPeriod = periods.Count > 0 ? periods[^1] : periodOf(reports[^1]);
        var latest = reports.FirstOrDefault(r => periodOf(r).Equals(latestPeriod)) ?? reports[^1];
        var templates = mapRows(latest).Concat(reports.SelectMany(mapRows)).GroupBy(x => (x.ReportType, x.ItemCode, x.ItemName)).Select(g => g.First()).ToList();

        // Match by statement/code/label, never by row position: issuers may insert/reorder line items between periods.
        var byPeriod = reports.Select(r => (Period: periodOf(r), Rows: mapRows(r))).ToList();
        var units = new Dictionary<string, object> { ["Chỉ tiêu"] = "Đơn vị / phạm vi / cơ sở kỳ (theo từng cột)", ["Mã số"] = "", ["Thuyết minh"] = "" };
        foreach (var report in reports)
        {
            var proof = typeof(T).GetProperty("Evidence")?.GetValue(report) as StatementEvidence;
            string scope = proof == null || string.IsNullOrWhiteSpace(proof.Scope) || proof.Scope == "Chưa xác minh" ? "Hợp nhất" : proof.Scope;
            units[periodOf(report).Label] = $"Tỷ đồng | {scope}";
        }
        rows.Add(units);

        foreach (var template in templates)
        {
            string stdCode = VnFinanceExtractor.Infrastructure.Clients.CafeFFinancialClient.StandardizeItemCode(template.ReportType, template.ItemCode, template.ItemName);
            var row = new Dictionary<string, object>
            {
                ["Chỉ tiêu"] = template.ItemName,
                ["Mã số"] = stdCode,
                ["Thuyết minh"] = template.Note
            };

            foreach (var period in periods)
            {
                var entry = byPeriod.FirstOrDefault(x => x.Period.Equals(period));
                var candidates = entry.Rows?.Where(x => x.ReportType == template.ReportType && x.ItemCode == template.ItemCode).ToArray() ?? [];
                var matchingLabel = candidates.Where(x => PdfLabel(x.ItemName) == PdfLabel(template.ItemName)).ToArray();
                var item = matchingLabel.Length == 1 ? matchingLabel[0] : candidates.Length == 1 && template.ItemCode.Length > 0 ? candidates[0] : null;
                
                decimal? rawVal = item?.CurrentPeriod;
                if (rawVal.HasValue && item?.RequiresReview != true)
                {
                    decimal num = rawVal.Value;
                    bool isEps = template.ItemCode is "70" or "71" or "KQKD_15" || template.ItemName.Contains("cổ phiếu", StringComparison.OrdinalIgnoreCase);
                    if (!isEps)
                    {
                        // Chuẩn hóa sang TỶ ĐỒNG (chia 1 tỷ và làm tròn 2 chữ số thập phân)
                        row[period.Label] = (double)Math.Round(num / 1_000_000_000m, 2);
                    }
                    else
                    {
                        // EPS giữ nguyên VNĐ/cổ phiếu
                        row[period.Label] = (double)Math.Round(num, 0);
                    }
                }
                else
                {
                    row[period.Label] = "";
                }
            }

            rows.Add(row);
        }

        return rows;
    }

    private static string PdfLabel(string value)
        => new(VnFinanceExtractor.Infrastructure.Parsers.PdfFinancialParser.RemoveDiacritics(value).ToUpperInvariant().Where(char.IsLetterOrDigit).ToArray());

    private static List<Dictionary<string, object>> BuildRatioSeriesRows(ReportBatch batch)
    {
        var periods = batch.Periods;
        var lookup = new Dictionary<(int Year, int Quarter), MarketSummaryItem>();
        foreach (var period in periods)
        {
            var bs = batch.BalanceSheets.FirstOrDefault(b => b.Year == period.Year && b.Quarter == period.Quarter);
            var inc = batch.IncomeStatements.FirstOrDefault(i => i.Year == period.Year && i.Quarter == period.Quarter);
            var cf = batch.CashFlows.FirstOrDefault(c => c.Year == period.Year && c.Quarter == period.Quarter);
            if (bs == null && inc == null) continue;

            var item = FinancialStatementSnapshot.Create(batch.Ticker, period.Year, period.Quarter, bs, inc, cf);
            lookup[(period.Year, period.Quarter)] = item;
        }

        var rows = new List<Dictionary<string, object>>();
        int stt = 0;
        foreach (var def in FinancialRatioCalculator.SummaryDefinitions)
        {
            stt++;
            var row = new Dictionary<string, object>
            {
                ["STT"] = stt,
                ["Chỉ số"] = def.Label,
                ["ĐVT"] = def.Unit,
                ["Công thức"] = def.Formula
            };

            foreach (var period in periods)
            {
                if (lookup.TryGetValue((period.Year, period.Quarter), out var item))
                {
                    lookup.TryGetValue((period.Year - 1, period.Quarter), out var prior);
                    var ratios = FinancialRatioCalculator.ComputeSummary(item, prior);
                    decimal? val = ratios[def.Key];
                    if (val.HasValue)
                    {
                        double numericVal = def.Unit == "%"
                            ? (double)Math.Round(val.Value * 100m, 2)
                            : (double)Math.Round(val.Value, 2);
                        row[period.Label] = numericVal;
                    }
                    else
                    {
                        row[period.Label] = "";
                    }
                }
                else
                {
                    row[period.Label] = "";
                }
            }
            rows.Add(row);
        }

        return rows;
    }

    /// <summary>Xuất chuỗi kỳ của 1 mã ra CSV (một dòng một chỉ tiêu, mỗi kỳ một cột).</summary>
    public static async Task ExportTickerSeriesCsvAsync(string ticker, ReportBatch batch, string csvPath)
    {
        var rows = BuildSeriesRows(
            batch.Periods,
            batch.BalanceSheets,
            b => new ReportPeriod(b.Year, b.Quarter),
            b => StandardBctcMapper.MapBalanceSheetRows(b));

        var headers = new List<string> { "Chỉ tiêu", "Mã số", "Thuyết minh" };
        headers.AddRange(batch.Periods.Select(p => p.Label));

        await WriteCsvAsync(csvPath, headers, rows.Select(row => headers.Select(h => row.TryGetValue(h, out var v) ? v?.ToString() ?? string.Empty : string.Empty).ToList()));
    }

    /// <summary>Xuất toàn bộ dữ liệu đã tải của một mã ra JSON sạch (BalanceSheets / IncomeStatements / CashFlows).</summary>
    public static async Task ExportTickerBatchJsonAsync(ReportBatch batch, string jsonPath)
    {
        var dir = Path.GetDirectoryName(jsonPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var payload = new
        {
            batch.Ticker,
            GeneratedAt = DateTime.Now.ToString("o"),
            Periods = batch.Periods.Select(p => new { p.Year, p.Quarter, p.Label }),
            BalanceSheets = batch.BalanceSheets,
            IncomeStatements = batch.IncomeStatements,
            CashFlows = batch.CashFlows
        };

        await File.WriteAllTextAsync(jsonPath, JsonSerializer.Serialize(payload, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }));
    }

    private static async Task WriteCsvAsync(string csvPath, List<string> headers, IEnumerable<List<string>> rows)
    {
        var dir = Path.GetDirectoryName(csvPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await using var writer = new StreamWriter(csvPath, false, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        await using var csv = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture));

        foreach (var header in headers)
        {
            csv.WriteField(header);
        }
        await csv.NextRecordAsync();

        foreach (var row in rows)
        {
            foreach (var field in row)
            {
                csv.WriteField(field);
            }
            await csv.NextRecordAsync();
        }
    }

    /// <summary>
    /// Xuất dữ liệu BCTC chuẩn hóa sang định dạng CSV (dành cho input trực tiếp của dự án vn stock data)
    /// Cột: Chỉ tiêu,Mã số,Thuyết minh,Số cuối kỳ,Số đầu năm
    /// </summary>
    public static async Task ExportStandardBctcCsvAsync(IEnumerable<BctcStandardRow> rows, string csvPath)
    {
        var dir = Path.GetDirectoryName(csvPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        using var writer = new StreamWriter(csvPath, false, Encoding.UTF8);
        using var csv = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture));

        csv.WriteField("Chỉ tiêu");
        csv.WriteField("Mã số");
        csv.WriteField("Thuyết minh");
        csv.WriteField("Số cuối kỳ");
        csv.WriteField("Số đầu năm");
        await csv.NextRecordAsync();

        foreach (var r in rows)
        {
            csv.WriteField(r.ItemName);
            csv.WriteField(r.ItemCode);
            csv.WriteField(r.Note);
            csv.WriteField(r.CurrentPeriod?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
            csv.WriteField(r.PreviousPeriod?.ToString(CultureInfo.InvariantCulture) ?? string.Empty);
            await csv.NextRecordAsync();
        }
    }

    // Các phương thức phụ trợ tương thích ngược
    public static async Task ExportBalanceSheetsToCsvAsync(IEnumerable<BalanceSheet> items, string filePath)
    {
        var rows = items.OrderBy(b => b.Year).ThenBy(b => b.Quarter).Select(b => new List<string>
        {
            b.Ticker, b.Year.ToString(), b.Quarter.ToString(),
            b.ShortTermAssets.ToString(CultureInfo.InvariantCulture),
            b.CashAndEquivalents.ToString(CultureInfo.InvariantCulture),
            b.Inventories.ToString(CultureInfo.InvariantCulture),
            b.LongTermAssets.ToString(CultureInfo.InvariantCulture),
            b.FixedAssets.ToString(CultureInfo.InvariantCulture),
            b.TotalAssets.ToString(CultureInfo.InvariantCulture),
            b.Liabilities.ToString(CultureInfo.InvariantCulture),
            b.ShortTermDebt.ToString(CultureInfo.InvariantCulture),
            b.LongTermDebt.ToString(CultureInfo.InvariantCulture),
            b.Equity.ToString(CultureInfo.InvariantCulture),
            b.TotalResources.ToString(CultureInfo.InvariantCulture)
        });

        await WriteCsvAsync(filePath,
            ["Mã CP", "Năm", "Quý", "Tài sản ngắn hạn", "Tiền & TĐT", "Hàng tồn kho", "Tài sản dài hạn", "TSCĐ", "Tổng tài sản", "Nợ phải trả", "Vay ngắn hạn", "Vay dài hạn", "Vốn CSH", "Tổng nguồn vốn"],
            rows);
    }

    public static async Task ExportIncomeStatementsToCsvAsync(IEnumerable<IncomeStatement> items, string filePath)
    {
        var rows = items.OrderBy(i => i.Year).ThenBy(i => i.Quarter).Select(i => new List<string>
        {
            i.Ticker, i.Year.ToString(), i.Quarter.ToString(),
            i.GrossRevenue.ToString(CultureInfo.InvariantCulture),
            i.NetRevenue.ToString(CultureInfo.InvariantCulture),
            i.CostOfGoodsSold.ToString(CultureInfo.InvariantCulture),
            i.GrossProfit.ToString(CultureInfo.InvariantCulture),
            i.OperatingProfit.ToString(CultureInfo.InvariantCulture),
            i.ProfitBeforeTax.ToString(CultureInfo.InvariantCulture),
            i.ProfitAfterTax.ToString(CultureInfo.InvariantCulture),
            i.BasicEarningsPerShare.ToString(CultureInfo.InvariantCulture)
        });

        await WriteCsvAsync(filePath,
            ["Mã CP", "Năm", "Quý", "Doanh thu gộp", "Doanh thu thuần", "Giá vốn", "Lợi nhuận gộp", "LN thuần HĐKD", "LN trước thuế", "LN sau thuế", "EPS"],
            rows);
    }

    public static async Task ExportAuditorOpinionsToCsvAsync(IEnumerable<AuditorOpinion> items, string filePath)
    {
        var rows = items.Select(o => new List<string>
        {
            o.Ticker, o.Year.ToString(), o.Quarter.ToString(), o.AuditFirm, o.OpinionTitle, o.OpinionExcerpt, o.AuditDate
        });

        await WriteCsvAsync(filePath,
            ["Mã CP", "Năm", "Quý", "Công ty kiểm toán", "Loại ý kiến", "Trích đoạn ý kiến", "Ngày ký"],
            rows);
    }

    public static async Task ExportRatiosToCsvAsync(IEnumerable<FinancialRatios> items, string filePath)
    {
        var rows = items.OrderBy(r => r.Year).ThenBy(r => r.Quarter).Select(r => new List<string>
        {
            r.Ticker, r.Year.ToString(), r.Quarter.ToString(),
            r.GrossMargin.ToString("F2", CultureInfo.InvariantCulture),
            r.NetMargin.ToString("F2", CultureInfo.InvariantCulture),
            r.ROE.ToString("F2", CultureInfo.InvariantCulture),
            r.ROA.ToString("F2", CultureInfo.InvariantCulture),
            r.CurrentRatio.ToString("F2", CultureInfo.InvariantCulture),
            r.QuickRatio.ToString("F2", CultureInfo.InvariantCulture),
            r.CashRatio.ToString("F2", CultureInfo.InvariantCulture),
            r.DebtToEquity.ToString("F2", CultureInfo.InvariantCulture),
            r.FinancialLeverage.ToString("F2", CultureInfo.InvariantCulture),
            r.AssetTurnover.ToString("F2", CultureInfo.InvariantCulture),
            r.AltmanZScore.ToString("F2", CultureInfo.InvariantCulture),
            r.FinancialHealthRating
        });

        await WriteCsvAsync(filePath,
            ["Mã CP", "Năm", "Quý", "Biên LN gộp (%)", "Biên LN ròng (%)", "ROE (%)", "ROA (%)", "Thanh toán hiện hành", "Thanh toán nhanh", "Tiền mặt", "Nợ/Vốn CSH", "Đòn bẩy", "Vòng quay TS", "Altman Z", "Đánh giá"],
            rows);
    }

    public static async Task ExportToJsonAsync<T>(T data, string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        string json = JsonSerializer.Serialize(data, new JsonSerializerOptions
        {
            WriteIndented = true,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        });
        await File.WriteAllTextAsync(filePath, json);
    }

    public static async Task ExportFinancialAnalysisWorkbookAsync(string ticker, int year, BalanceSheet bs, IncomeStatement inc, CashFlowStatement cf, FinancialRatios ratios, string filePath)
    {
        var rows = new List<Dictionary<string, object>>
        {
            new() { ["Chỉ số"] = "Biên lợi nhuận gộp (%)", ["Giá trị"] = $"{ratios.GrossMargin:F2}" },
            new() { ["Chỉ số"] = "Biên lợi nhuận ròng (%)", ["Giá trị"] = $"{ratios.NetMargin:F2}" },
            new() { ["Chỉ số"] = "ROE (%)", ["Giá trị"] = $"{ratios.ROE:F2}" },
            new() { ["Chỉ số"] = "ROA (%)", ["Giá trị"] = $"{ratios.ROA:F2}" },
            new() { ["Chỉ số"] = "Thanh toán hiện hành (x)", ["Giá trị"] = $"{ratios.CurrentRatio:F2}" },
            new() { ["Chỉ số"] = "Thanh toán nhanh (x)", ["Giá trị"] = $"{ratios.QuickRatio:F2}" },
            new() { ["Chỉ số"] = "Altman Z-Score", ["Giá trị"] = $"{ratios.AltmanZScore:F2}" }
        };

        await MiniExcel.SaveAsAsync(filePath, new Dictionary<string, object>
        {
            [$"{ticker} {year} - Chỉ số"] = rows
        }, overwriteFile: true);
    }
    public static async Task ExportReferenceAnalysisWorkbookAsync(string ticker, int year, BalanceSheet bs, IncomeStatement inc, CashFlowStatement cf, ComprehensiveFinancialAnalysis analysis, string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var bsRows = StandardBctcMapper.MapBalanceSheetRows(bs).Select(r => new Dictionary<string, object>
        {
            ["Chỉ tiêu"] = r.ItemName,
            ["Mã số"] = r.ItemCode,
            ["Thuyết minh"] = r.Note,
            ["Số cuối kỳ"] = FormatMoney(r.CurrentPeriod),
            ["Số đầu năm"] = FormatMoney(r.PreviousPeriod)
        }).ToList();

        var incRows = StandardBctcMapper.MapIncomeStatementRows(inc).Select(r => new Dictionary<string, object>
        {
            ["Chỉ tiêu"] = r.ItemName,
            ["Mã số"] = r.ItemCode,
            ["Thuyết minh"] = r.Note,
            ["Năm nay"] = FormatMoney(r.CurrentPeriod),
            ["Năm trước"] = FormatMoney(r.PreviousPeriod)
        }).ToList();

        var analysisRows = new List<Dictionary<string, object>>
        {
            new() { ["Chỉ số"] = "ROE", ["Giá trị"] = $"{analysis.ROE:F2}%" },
            new() { ["Chỉ số"] = "ROA", ["Giá trị"] = $"{analysis.ROA:F2}%" },
            new() { ["Chỉ số"] = "Current Ratio", ["Giá trị"] = $"{analysis.CurrentRatio:F2}x" },
            new() { ["Chỉ số"] = "Quick Ratio", ["Giá trị"] = $"{analysis.QuickRatio:F2}x" }
        };

        var sheets = new Dictionary<string, object>
        {
            ["Bảng Cân Đối Kế Toán"] = bsRows,
            ["Kết Quả Kinh Doanh"] = incRows,
            ["Phân Tích BCTC Chuyên Sâu"] = analysisRows
        };

        await MiniExcel.SaveAsAsync(filePath, sheets, overwriteFile: true);
        AutoFitColumns(filePath);
        PreserveExcelPrecision(filePath);
    }

    /// <summary>
    /// Tự động căn chỉnh độ rộng cột (Auto-fit) và chiều cao dòng cho file Excel OpenXML.
    /// Đảm bảo tên chỉ tiêu, mã số, thuyết minh và các kỳ báo cáo không bao giờ bị cắt ngắn.
    /// </summary>
    public static void PreserveExcelPrecision(string path)
    {
        // Excel supports only 15 significant digits. Preserve longer numbers as explicit text, not rounded financial values.
        using var archive = ZipFile.Open(path, ZipArchiveMode.Update);
        XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        foreach (var entry in archive.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet") && e.FullName.EndsWith(".xml")).ToArray())
        {
            XDocument document;
            using (var input = entry.Open()) document = XDocument.Load(input);
            bool changed = false;
            foreach (var cell in document.Descendants(ns + "c"))
            {
                if ((string?)cell.Attribute("t") is not (null or "n")) continue;
                var value = cell.Element(ns + "v");
                if (value == null || !decimal.TryParse(value.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) continue;
                string digits = new(value.Value.Where(char.IsDigit).ToArray());
                if (digits.TrimStart('0').Length <= 15) continue;
                string text = value.Value;
                value.Remove(); cell.SetAttributeValue("t", "inlineStr");
                cell.Add(new XElement(ns + "is", new XElement(ns + "t", text))); changed = true;
            }
            if (!changed) continue;
            string name = entry.FullName; entry.Delete();
            using var output = archive.CreateEntry(name).Open(); document.Save(output);
        }
    }

    public static void AutoFitColumns(string filePath)
    {
        try
        {
            using var zip = ZipFile.Open(filePath, ZipArchiveMode.Update);
            XNamespace ns = "http://schemas.openxmlformats.org/spreadsheetml/2006/main";
            var sheetEntries = zip.Entries.Where(e => e.FullName.StartsWith("xl/worksheets/sheet") && e.FullName.EndsWith(".xml")).ToList();

            foreach (var entry in sheetEntries)
            {
                XDocument doc;
                using (var stream = entry.Open())
                {
                    doc = XDocument.Load(stream);
                }

                var root = doc.Root;
                if (root == null) continue;
                var sheetData = root.Element(ns + "sheetData");
                if (sheetData == null) continue;

                var maxLen = new Dictionary<int, int>();

                foreach (var row in sheetData.Elements(ns + "row"))
                {
                    foreach (var cell in row.Elements(ns + "c"))
                    {
                        string r = (string?)cell.Attribute("r") ?? "";
                        int colIndex = ColumnRefToNumber(r);
                        if (colIndex <= 0) continue;

                        string val = "";
                        var isElem = cell.Element(ns + "is");
                        if (isElem != null)
                        {
                            val = isElem.Value;
                        }
                        else
                        {
                            var vElem = cell.Element(ns + "v");
                            if (vElem != null) val = vElem.Value;
                        }

                        int len = val.Length;
                        if (!maxLen.TryGetValue(colIndex, out int cur) || len > cur)
                        {
                            maxLen[colIndex] = len;
                        }
                    }
                }

                if (maxLen.Count == 0) continue;

                root.Element(ns + "cols")?.Remove();

                var colsElem = new XElement(ns + "cols");
                int maxCol = maxLen.Keys.Max();
                for (int col = 1; col <= maxCol; col++)
                {
                    int len = maxLen.TryGetValue(col, out int l) ? l : 10;
                    double width;
                    if (col == 1)
                    {
                        width = Math.Max(38.0, Math.Min(65.0, len + 3));
                    }
                    else if (col == 2)
                    {
                        width = Math.Max(12.0, Math.Min(50.0, len + 3));
                    }
                    else if (col == 3)
                    {
                        width = Math.Max(12.0, Math.Min(22.0, len + 3));
                    }
                    else
                    {
                        width = Math.Max(18.0, len + 4);
                    }

                    colsElem.Add(new XElement(ns + "col",
                        new XAttribute("min", col),
                        new XAttribute("max", col),
                        new XAttribute("width", width.ToString("F1", CultureInfo.InvariantCulture)),
                        new XAttribute("customWidth", "1")));
                }

                sheetData.AddBeforeSelf(colsElem);

                entry.Delete();
                var newEntry = zip.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                using (var stream = newEntry.Open())
                {
                    doc.Save(stream);
                }
            }
        }
        catch
        {
            // Bỏ qua nếu có lỗi định dạng zip để không chặn tiến trình xuất
        }
    }

    private static int ColumnRefToNumber(string cellRef)
    {
        int col = 0;
        foreach (char c in cellRef)
        {
            if (char.IsLetter(c))
            {
                col = col * 26 + (char.ToUpperInvariant(c) - 'A' + 1);
            }
            else break;
        }
        return col;
    }
}
