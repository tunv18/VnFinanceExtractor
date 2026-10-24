using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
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

    public static string FormatMoney(decimal? val)
    {
        if (!val.HasValue || val.Value == 0m) return "-";
        if (val.Value < 0) return $"({Math.Abs(val.Value):N0})";
        return val.Value.ToString("N0", ViVn);
    }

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
        string filePath)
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
                    [$"Số cuối kỳ ({year})"] = FormatMoney(r.CurrentPeriod),
                    [$"Số đầu năm ({year - 1})"] = FormatMoney(r.PreviousPeriod)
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
                    [$"Năm nay ({year})"] = FormatMoney(r.CurrentPeriod),
                    [$"Năm trước ({year - 1})"] = FormatMoney(r.PreviousPeriod)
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
                    [$"Năm nay ({year})"] = FormatMoney(r.CurrentPeriod),
                    [$"Năm trước ({year - 1})"] = FormatMoney(r.PreviousPeriod)
                });
            }
        }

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
                ? "CÂN ĐỐI HOÀN HẢO (Tổng Tài sản == Tổng Nguồn vốn, Chênh lệch = 0 VNĐ)"
                : $"CẢNH BÁO SAI LỆCH (Chênh lệch: {audit.BalanceDiscrepancy:N0} VNĐ)";
            AddAudit("Kiểm định Cân đối kế toán (Tài sản == Nguồn vốn)", statusStr);
        }

        var sheets = new Dictionary<string, object>
        {
            ["Cân Đối Kế Toán"] = bsRows,
            ["Kết Quả Kinh Doanh"] = incRows,
            ["Lưu Chuyển Tiền Tệ"] = cfRows,
            ["Ý Kiến Kiểm Toán"] = auditRows
        };

        await MiniExcel.SaveAsAsync(filePath, sheets, overwriteFile: true);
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
                    row[$"Năm {b.Year}"] = FormatMoney(matched?.CurrentPeriod ?? 0m);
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
                    row[$"Năm {inc.Year}"] = FormatMoney(matched?.CurrentPeriod ?? 0m);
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
                    row[$"Năm {cf.Year}"] = FormatMoney(matched?.CurrentPeriod ?? 0m);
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
    }

    /// <summary>
    /// Xuất File Tổng Hợp Thị Trường: Mỗi mã 1 dòng (Master Market Summary)
    /// </summary>
    public static async Task ExportMarketSummaryWorkbookAsync(IEnumerable<MarketSummaryItem> items, string excelPath)
    {
        var dir = Path.GetDirectoryName(excelPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tableRows = items.Select(m => new Dictionary<string, object>
        {
            ["Mã CP"] = m.Ticker,
            ["Tên Doanh Nghiệp"] = m.CompanyName,
            ["Sàn"] = m.Exchange,
            ["Năm"] = m.Year,
            ["Chuẩn Mực"] = m.Standard,
            ["Công Ty Kiểm Toán"] = m.AuditFirm,
            ["Ý Kiến Kiểm Toán"] = m.AuditorOpinion,
            ["Cân Đối Kế Toán"] = m.BalanceStatus,
            ["TÀI SẢN NGẮN HẠN (VNĐ)"] = m.ShortTermAssets.ToString("N0", ViVn),
            ["Tiền & Tương Đương Tiền (VNĐ)"] = m.CashAndEquivalents.ToString("N0", ViVn),
            ["Hàng Tồn Kho (VNĐ)"] = m.Inventories.ToString("N0", ViVn),
            ["TÀI SẢN DÀI HẠN (VNĐ)"] = m.LongTermAssets.ToString("N0", ViVn),
            ["Tài Sản Cố Định (VNĐ)"] = m.FixedAssets.ToString("N0", ViVn),
            ["TỔNG CỘNG TÀI SẢN (VNĐ)"] = m.TotalAssets.ToString("N0", ViVn),
            ["Nợ Ngắn Hạn (VNĐ)"] = m.ShortTermLiabilities.ToString("N0", ViVn),
            ["Vay & Nợ Thuê TC (VNĐ)"] = m.ShortTermDebt.ToString("N0", ViVn),
            ["TỔNG NỢ PHẢI TRẢ (VNĐ)"] = m.Liabilities.ToString("N0", ViVn),
            ["Vốn Góp CSH (VNĐ)"] = m.ShareCapital.ToString("N0", ViVn),
            ["LNST Chưa Phân Phối (VNĐ)"] = m.UndistributedEarnings.ToString("N0", ViVn),
            ["VỐN CHỦ SỞ HỮU (VNĐ)"] = m.Equity.ToString("N0", ViVn),
            ["TỔNG CỘNG NGUỒN VỐN (VNĐ)"] = m.TotalResources.ToString("N0", ViVn),
            ["DOANH THU THUẦN (VNĐ)"] = m.NetRevenue.ToString("N0", ViVn),
            ["LỢI NHUẬN GỘP (VNĐ)"] = m.GrossProfit.ToString("N0", ViVn),
            ["LỢI NHUẬN THUẦN HĐKD (VNĐ)"] = m.OperatingProfit.ToString("N0", ViVn),
            ["TỔNG LN TRƯỚC THUẾ (VNĐ)"] = m.ProfitBeforeTax.ToString("N0", ViVn),
            ["LỢI NHUẬN SAU THUẾ (VNĐ)"] = m.ProfitAfterTax.ToString("N0", ViVn),
            ["LƯU CHUYỂN TIỀN THUẦN HĐKD (VNĐ)"] = m.OperatingCashFlow.ToString("N0", ViVn),
            ["TIỀN CUỐI KỲ (VNĐ)"] = m.EndingCash.ToString("N0", ViVn)
        }).ToList();

        var sheets = new Dictionary<string, object>
        {
            ["Tổng Hợp Thị Trường BCTC"] = tableRows
        };

        await MiniExcel.SaveAsAsync(excelPath, sheets, overwriteFile: true);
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

    // Các phương thức phụ trợ tương thích ngược (deprecated - không còn tự động gọi trong pipeline)
    public static async Task ExportBalanceSheetsToCsvAsync(IEnumerable<BalanceSheet> items, string filePath) => await Task.CompletedTask;
    public static async Task ExportIncomeStatementsToCsvAsync(IEnumerable<IncomeStatement> items, string filePath) => await Task.CompletedTask;
    public static async Task ExportAuditorOpinionsToCsvAsync(IEnumerable<AuditorOpinion> items, string filePath) => await Task.CompletedTask;
    public static async Task ExportRatiosToCsvAsync(IEnumerable<FinancialRatios> items, string filePath) => await Task.CompletedTask;
    public static async Task ExportToJsonAsync<T>(T data, string filePath) => await Task.CompletedTask;
    public static async Task ExportFinancialAnalysisWorkbookAsync(string ticker, int year, BalanceSheet bs, IncomeStatement inc, CashFlowStatement cf, FinancialRatios ratios, string filePath) => await Task.CompletedTask;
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
    }
}
