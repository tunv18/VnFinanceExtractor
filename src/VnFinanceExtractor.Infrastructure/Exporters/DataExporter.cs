using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using CsvHelper;
using MiniExcelLibs;
using VnFinanceExtractor.Core.Analytics;
using VnFinanceExtractor.Core.Domain;
using VnFinanceExtractor.Core.Validation;

namespace VnFinanceExtractor.Infrastructure.Exporters;

/// <summary>
/// Trình xuất bản dữ liệu BCTC chuyên nghiệp:
/// 1. Xuất file Excel (.xlsx) riêng cho từng mã: 1 mã 1 file, nhiều sheets (CĐKT, KQKD, LCTT, Chỉ số, Kiểm toán),
///    bố trí chuẩn cột dọc (Vertical layout) kèm song ngữ Việt / Anh chuẩn mực TT 200 & IFRS.
/// 2. Xuất file tổng hợp thị trường: Mỗi mã 1 dòng so sánh toàn diện các chỉ số.
/// 3. Xuất file định dạng CSV và JSON cho AI/ML.
/// </summary>
public static class DataExporter
{
    private static readonly CultureInfo ViVn = new("vi-VN");

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
    };

    /// <summary>
    /// Xuất trọn bộ BCTC của 1 mã vào 1 file Excel (.xlsx) gồm 5 sheet chuyên nghiệp theo chuẩn cột dọc và song ngữ Việt / Anh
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

        // Sheet 1: Báo Cáo Tình Hình Tài Chính / Cân Đối Kế Toán (Mẫu B 01 - DN / TT 99 & TT 200)
        var bsRows = new List<Dictionary<string, object>>();
        if (bs != null)
        {
            void AddBs(string code, string nameVi, string nameEn, string note, decimal val)
            {
                bsRows.Add(new Dictionary<string, object>
                {
                    ["Mã Số (Code)"] = code,
                    ["Chỉ Tiêu Báo Cáo Tài Chính (TT 99/2025/TT-BTC & TT 200)"] = nameVi,
                    ["Financial Line Item (IFRS / English Standard)"] = nameEn,
                    ["Thuyết Minh (Notes)"] = note,
                    [$"Số Năm {year} (VNĐ)"] = val.ToString("N0", ViVn)
                });
            }

            AddBs("100", "A. TÀI SẢN NGẮN HẠN", "A. CURRENT ASSETS", "V.01", bs.ShortTermAssets);
            AddBs("110", "   I. Tiền và các khoản tương đương tiền", "   I. Cash and cash equivalents", "V.01a", bs.CashAndEquivalents);
            AddBs("120", "   II. Đầu tư tài chính ngắn hạn", "   II. Short-term financial investments", "V.02", bs.ShortTermInvestments);
            AddBs("130", "   III. Các khoản phải thu ngắn hạn", "   III. Short-term receivables", "V.03", bs.ShortTermReceivables);
            AddBs("140", "   IV. Hàng tồn kho", "   IV. Inventories", "V.04", bs.Inventories);
            AddBs("150", "   V. Tài sản sinh học ngắn hạn", "   V. Short-term biological assets", "V.05a", 0m);
            AddBs("160", "   VI. Tài sản ngắn hạn khác", "   VI. Other current assets", "V.05", bs.OtherShortTermAssets);
            AddBs("200", "B. TÀI SẢN DÀI HẠN", "B. NON-CURRENT ASSETS", "V.06", bs.LongTermAssets);
            AddBs("210", "   I. Phải thu dài hạn", "   I. Long-term receivables", "V.07", bs.LongTermReceivables);
            AddBs("220", "   II. Tài sản cố định", "   II. Fixed assets", "V.08", bs.FixedAssets);
            AddBs("230", "   III. Tài sản sinh học dài hạn", "   III. Long-term biological assets", "V.08a", 0m);
            AddBs("240", "   IV. Bất động sản đầu tư", "   IV. Investment property", "V.08b", bs.InvestmentProperty);
            AddBs("250", "   V. Tài sản dở dang dài hạn", "   V. Construction in progress", "V.09", bs.LongTermInProgressAssets);
            AddBs("260", "   VI. Đầu tư tài chính dài hạn", "   VI. Long-term financial investments", "V.10", bs.LongTermInvestments);
            AddBs("270", "   VII. Tài sản dài hạn khác", "   VII. Other non-current assets", "V.11", bs.OtherLongTermAssets);
            AddBs("280", "TỔNG CỘNG TÀI SẢN (100 + 200)", "TOTAL ASSETS (100 + 200)", "", bs.TotalAssets);
            AddBs("300", "C. NỢ PHẢI TRẢ", "C. LIABILITIES", "V.12", bs.Liabilities);
            AddBs("310", "   I. Nợ ngắn hạn", "   I. Current liabilities", "V.13", bs.ShortTermLiabilities);
            AddBs("320", "      - Vay và nợ thuê tài chính ngắn hạn", "      - Short-term borrowings", "V.13a", bs.ShortTermDebt);
            AddBs("330", "   II. Nợ dài hạn", "   II. Non-current liabilities", "V.14", bs.LongTermLiabilities);
            AddBs("338", "      - Vay và nợ thuê tài chính dài hạn", "      - Long-term borrowings", "V.14a", bs.LongTermDebt);
            AddBs("400", "D. VỐN CHỦ SỞ HỮU", "D. OWNER'S EQUITY", "V.15", bs.Equity);
            AddBs("411", "   1. Vốn góp của chủ sở hữu", "   1. Share capital", "V.15a", bs.ShareCapital);
            AddBs("412", "   2. Thặng dư vốn cổ phần", "   2. Share premium", "V.15b", bs.SharePremium);
            AddBs("420", "   3. Lợi nhuận sau thuế chưa phân phối", "   3. Undistributed earnings", "V.15c", bs.UndistributedEarnings);
            AddBs("440", "TỔNG CỘNG NGUỒN VỐN (300 + 400)", "TOTAL RESOURCES & EQUITY (300 + 400)", "", bs.TotalResources);
        }

        // Sheet 2: Báo Cáo Kết Quả Hoạt Động Kinh Doanh (B 02 - DN)
        var incRows = new List<Dictionary<string, object>>();
        if (inc != null)
        {
            void AddInc(string code, string nameVi, string nameEn, string note, decimal val)
            {
                incRows.Add(new Dictionary<string, object>
                {
                    ["Mã Số (Code)"] = code,
                    ["Chỉ Tiêu Kinh Doanh (TT 99/2025/TT-BTC & TT 200)"] = nameVi,
                    ["Line Item (IFRS / English Standard)"] = nameEn,
                    ["Thuyết Minh (Notes)"] = note,
                    [$"Số Năm {year} (VNĐ)"] = val.ToString("N0", ViVn)
                });
            }

            AddInc("01", "1. Doanh thu bán hàng và CCDV", "1. Gross revenue from sales and services", "VI.01", inc.GrossRevenue);
            AddInc("02", "2. Các khoản giảm trừ doanh thu", "2. Revenue deductions", "VI.02", inc.RevenueDeductions);
            AddInc("10", "3. Doanh thu thuần về bán hàng (01 - 02)", "3. Net revenue (01 - 02)", "VI.03", inc.NetRevenue);
            AddInc("11", "4. Giá vốn hàng bán", "4. Cost of goods sold", "VI.04", inc.CostOfGoodsSold);
            AddInc("20", "5. Lợi nhuận gộp về bán hàng (10 - 11)", "5. Gross profit (10 - 11)", "", inc.GrossProfit);
            AddInc("21", "6. Lãi/lỗ bán, thanh lý BĐS đầu tư", "6. Gain/loss from disposal of investment property", "VI.04a", 0m);
            AddInc("22", "7. Doanh thu hoạt động tài chính", "7. Financial income", "VI.05", inc.FinancialIncome);
            AddInc("23", "8. Chi phí tài chính", "8. Financial expenses", "VI.06", inc.FinancialExpenses);
            AddInc("24", "   - Trong đó: Chi phí đi vay (lãi vay)", "   - Of which: Borrowing costs / interest", "VI.06a", inc.InterestExpense);
            AddInc("25", "9. Chi phí bán hàng", "9. Selling expenses", "VI.07", inc.SellingExpenses);
            AddInc("26", "10. Chi phí quản lý doanh nghiệp", "10. General & administrative expenses", "VI.08", inc.GeneralAdminExpenses);
            AddInc("30", "11. Lợi nhuận thuần từ HĐKD", "11. Net operating profit", "", inc.OperatingProfit);
            AddInc("31", "12. Thu nhập khác", "12. Other income", "VI.09", inc.OtherIncome);
            AddInc("32", "13. Chi phí khác", "13. Other expenses", "VI.10", inc.OtherExpenses);
            AddInc("40", "14. Lợi nhuận khác (31 - 32)", "14. Other profit (31 - 32)", "", inc.OtherProfit);
            AddInc("50", "15. Tổng LN kế toán trước thuế (30 + 40)", "15. Profit before tax (30 + 40)", "", inc.ProfitBeforeTax);
            AddInc("51", "16. Chi phí thuế TNDN hiện hành", "16. Current corporate income tax expense", "VI.11", inc.CurrentTaxExpense);
            AddInc("52", "17. Chi phí thuế TNDN hoãn lại", "17. Deferred corporate income tax expense", "VI.12", inc.DeferredTaxExpense);
            AddInc("60", "18. Lợi nhuận sau thuế TNDN (50 - 51 - 52)", "18. Net profit after tax (50 - 51 - 52)", "", inc.ProfitAfterTax);
            AddInc("70", "19. Lãi cơ bản trên cổ phiếu (EPS)", "19. Basic earnings per share (EPS)", "", inc.BasicEarningsPerShare);
        }

        // Sheet 3: Báo Cáo Lưu Chuyển Tiền Tệ (B 03 - DN)
        var cfRows = new List<Dictionary<string, object>>();
        if (cf != null)
        {
            void AddCf(string code, string nameVi, string nameEn, decimal val)
            {
                cfRows.Add(new Dictionary<string, object>
                {
                    ["Mã Số (Code)"] = code,
                    ["Dòng Tiền Thuần (Lưu Chuyển Tiền Tệ TT 99 & TT 200)"] = nameVi,
                    ["Line Item (IFRS / English Standard)"] = nameEn,
                    [$"Số Năm {year} (VNĐ)"] = val.ToString("N0", ViVn)
                });
            }

            AddCf("20", "1. Lưu chuyển tiền thuần từ HĐ kinh doanh", "1. Net cash flows from operating activities", cf.OperatingCashFlow);
            AddCf("30", "2. Lưu chuyển tiền thuần từ HĐ đầu tư", "2. Net cash flows from investing activities", cf.InvestingCashFlow);
            AddCf("40", "3. Lưu chuyển tiền thuần từ HĐ tài chính", "3. Net cash flows from financing activities", cf.FinancingCashFlow);
            AddCf("50", "4. Lưu chuyển tiền thuần trong kỳ (20 + 30 + 40)", "4. Net increase/decrease in cash (20 + 30 + 40)", cf.NetCashFlow);
            AddCf("60", "5. Tiền và tương đương tiền đầu kỳ", "5. Cash and cash equivalents at beginning of year", cf.BeginningCash);
            AddCf("70", "6. Tiền và tương đương tiền cuối kỳ (50 + 60)", "6. Cash and cash equivalents at end of year (50 + 60)", cf.EndingCash);
        }

        // Sheet 4: Báo Cáo & Ý Kiến Kiểm Toán Viên Độc Lập (VSA 700 / 705)
        var auditRows = new List<Dictionary<string, object>>();
        if (opinion != null || audit != null)
        {
            void AddAudit(string titleVi, string titleEn, string contentVi, string contentEn)
            {
                auditRows.Add(new Dictionary<string, object>
                {
                    ["Hạng Mục Kiểm Toán (Audit Section)"] = titleVi,
                    ["Audit Section (English)"] = titleEn,
                    ["Nội Dung Ghi Nhận (Vietnamese)"] = contentVi,
                    ["Details & Remarks (English)"] = contentEn
                });
            }

            if (opinion != null)
            {
                AddAudit("Công Ty Kiểm Toán Độc Lập", "Independent Audit Firm", opinion.AuditFirm, opinion.AuditFirm);
                AddAudit("Chuẩn Mực Kiểm Toán Áp Dụng", "Auditing Framework", "Hệ thống Chuẩn mực Kiểm toán Việt Nam (VSA 700 / 705)", "Vietnamese Standards on Auditing (VSA 700 / 705)");
                AddAudit("Chuẩn Mực Kế Toán Áp Dụng", "Accounting Framework", "Thông tư 99/2025/TT-BTC & Thông tư 200/2014/TT-BTC", "Circular 99/2025/TT-BTC & Circular 200/2014/TT-BTC");
                AddAudit("Loại Ý Kiến Kiểm Toán", "Auditor's Opinion Type", opinion.OpinionTitle, opinion.OpinionType.ToString());
                AddAudit("Trích Đoạn Ý Kiến Kiểm Toán", "Auditor's Opinion Excerpt", opinion.OpinionExcerpt, "Financial statements present fairly, in all material respects, the financial position...");
                AddAudit("Vấn Đề Cần Nhấn Mạnh (Emphasis of Matter)", "Emphasis of Matter", opinion.HasEmphasisOfMatter ? opinion.EmphasisOfMatterText : "Không có vấn đề cần nhấn mạnh", opinion.HasEmphasisOfMatter ? "Present" : "None");
                AddAudit("Kiểm Toán Viên Ký Tên", "Auditor Signatures", opinion.AuditorNames, opinion.AuditorNames);
                AddAudit("Ngày Ký Báo Cáo Kiểm Toán", "Audit Report Date", opinion.AuditDate, opinion.AuditDate);
            }

            if (audit != null)
            {
                string statusText = audit.Status == IntegrityStatus.Balanced
                    ? "CÂN ĐỐI HOÀN HẢO (Tổng Tài sản == Tổng Nguồn vốn, Chênh lệch = 0 VNĐ)"
                    : $"CẢNH BÁO SAI LỆCH (Chênh lệch: {audit.BalanceDiscrepancy:N0} VNĐ)";
                AddAudit("Kiểm Định Cân Đối Kế Toán", "Accounting Integrity Check", statusText, audit.Status.ToString());
            }
        }

        var sheets = new Dictionary<string, object>
        {
            ["Tình Hình Tài Chính"] = bsRows,
            ["Kết Quả Kinh Doanh"] = incRows,
            ["Lưu Chuyển Tiền Tệ"] = cfRows,
            ["Ý Kiến Kiểm Toán"] = auditRows
        };

        await MiniExcel.SaveAsAsync(filePath, sheets, overwriteFile: true);
    }

    /// <summary>
    /// Xuất file Excel (.xlsx) chuỗi thời gian 5 năm cho 1 mã theo chuẩn cột dọc (Mỗi chỉ tiêu 1 hàng, các năm xếp cột ngang bên phải)
    /// </summary>
    public static async Task ExportMultiYearWorkbookAsync(
        string ticker,
        List<BalanceSheet> bsList,
        List<IncomeStatement> incList,
        List<CashFlowStatement> cfList,
        List<FinancialRatios> ratioList,
        string filePath)
    {
        var dir = Path.GetDirectoryName(filePath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var years = bsList.Select(b => b.Year).OrderBy(y => y).ToList();

        // 1. CĐKT 5 năm dọc
        var bsRows = new List<Dictionary<string, object>>();
        void AddBsRow(string code, string nameVi, string nameEn, Func<BalanceSheet, decimal> selector)
        {
            var row = new Dictionary<string, object>
            {
                ["Mã Số"] = code,
                ["Chỉ Tiêu Bảng CĐKT (TT 200)"] = nameVi,
                ["Line Item (IFRS / English)"] = nameEn
            };
            foreach (var bs in bsList.OrderBy(b => b.Year))
            {
                row[$"Năm {bs.Year}"] = selector(bs).ToString("N0", ViVn);
            }
            if (bsList.Count >= 2)
            {
                var first = selector(bsList.OrderBy(b => b.Year).First());
                var last = selector(bsList.OrderBy(b => b.Year).Last());
                decimal growth = first != 0 ? Math.Round(((last - first) / Math.Abs(first)) * 100m, 1) : 0;
                row["Tăng Trưởng (%)"] = $"{growth:+0.0;-0.0;0.0}%";
            }
            bsRows.Add(row);
        }

        AddBsRow("100", "A. TÀI SẢN NGẮN HẠN", "CURRENT ASSETS", b => b.ShortTermAssets);
        AddBsRow("110", "   1. Tiền và tương đương tiền", "Cash and cash equivalents", b => b.CashAndEquivalents);
        AddBsRow("120", "   2. Đầu tư tài chính ngắn hạn", "Short-term financial investments", b => b.ShortTermInvestments);
        AddBsRow("130", "   3. Phải thu ngắn hạn", "Short-term receivables", b => b.ShortTermReceivables);
        AddBsRow("140", "   4. Hàng tồn kho", "Inventories", b => b.Inventories);
        AddBsRow("200", "B. TÀI SẢN DÀI HẠN", "NON-CURRENT ASSETS", b => b.LongTermAssets);
        AddBsRow("220", "   1. Tài sản cố định", "Fixed assets", b => b.FixedAssets);
        AddBsRow("270", "TỔNG CỘNG TÀI SẢN", "TOTAL ASSETS", b => b.TotalAssets);
        AddBsRow("300", "C. NỢ PHẢI TRẢ", "LIABILITIES", b => b.Liabilities);
        AddBsRow("310", "   1. Nợ ngắn hạn", "Current liabilities", b => b.ShortTermLiabilities);
        AddBsRow("320", "      - Vay nợ ngắn hạn", "Short-term debt", b => b.ShortTermDebt);
        AddBsRow("400", "D. VỐN CHỦ SỞ HỮU", "OWNER'S EQUITY", b => b.Equity);
        AddBsRow("411", "   1. Vốn góp chủ sở hữu", "Share capital", b => b.ShareCapital);
        AddBsRow("421", "   2. Lợi nhuận chưa phân phối", "Undistributed earnings", b => b.UndistributedEarnings);
        AddBsRow("440", "TỔNG CỘNG NGUỒN VỐN", "TOTAL RESOURCES", b => b.TotalResources);

        // 2. KQKD 5 năm dọc
        var incRows = new List<Dictionary<string, object>>();
        void AddIncRow(string code, string nameVi, string nameEn, Func<IncomeStatement, decimal> selector)
        {
            var row = new Dictionary<string, object>
            {
                ["Mã Số"] = code,
                ["Chỉ Tiêu KQKD (TT 200)"] = nameVi,
                ["Line Item (IFRS / English)"] = nameEn
            };
            foreach (var inc in incList.OrderBy(i => i.Year))
            {
                row[$"Năm {inc.Year}"] = selector(inc).ToString("N0", ViVn);
            }
            if (incList.Count >= 2)
            {
                var first = selector(incList.OrderBy(i => i.Year).First());
                var last = selector(incList.OrderBy(i => i.Year).Last());
                decimal growth = first != 0 ? Math.Round(((last - first) / Math.Abs(first)) * 100m, 1) : 0;
                row["Tăng Trưởng (%)"] = $"{growth:+0.0;-0.0;0.0}%";
            }
            incRows.Add(row);
        }

        AddIncRow("10", "1. Doanh thu thuần", "Net revenue", i => i.NetRevenue);
        AddIncRow("11", "2. Giá vốn hàng bán", "Cost of goods sold", i => i.CostOfGoodsSold);
        AddIncRow("20", "3. Lợi nhuận gộp", "Gross profit", i => i.GrossProfit);
        AddIncRow("21", "4. Doanh thu tài chính", "Financial income", i => i.FinancialIncome);
        AddIncRow("22", "5. Chi phí tài chính", "Financial expenses", i => i.FinancialExpenses);
        AddIncRow("23", "   - Chi phí lãi vay", "Interest expense", i => i.InterestExpense);
        AddIncRow("25", "6. Chi phí bán hàng", "Selling expenses", i => i.SellingExpenses);
        AddIncRow("26", "7. Chi phí QLDN", "General & administrative expenses", i => i.GeneralAdminExpenses);
        AddIncRow("30", "8. Lợi nhuận thuần từ HĐKD", "Operating profit", i => i.OperatingProfit);
        AddIncRow("50", "9. Tổng LN trước thuế", "Profit before tax", i => i.ProfitBeforeTax);
        AddIncRow("51", "10. Thuế TNDN hiện hành", "Current CIT expense", i => i.CurrentTaxExpense);
        AddIncRow("60", "11. Lợi nhuận sau thuế TNDN", "Profit after tax", i => i.ProfitAfterTax);

        // 3. LCTT 5 năm dọc
        var cfRows = new List<Dictionary<string, object>>();
        void AddCfRow(string code, string nameVi, string nameEn, Func<CashFlowStatement, decimal> selector)
        {
            var row = new Dictionary<string, object>
            {
                ["Mã Số"] = code,
                ["Dòng Tiền Thuần (LCTT)"] = nameVi,
                ["Line Item (IFRS / English)"] = nameEn
            };
            foreach (var cf in cfList.OrderBy(c => c.Year))
            {
                row[$"Năm {cf.Year}"] = selector(cf).ToString("N0", ViVn);
            }
            cfRows.Add(row);
        }

        AddCfRow("20", "1. LCTT thuần từ HĐ kinh doanh", "Operating cash flow", c => c.OperatingCashFlow);
        AddCfRow("30", "2. LCTT thuần từ HĐ đầu tư", "Investing cash flow", c => c.InvestingCashFlow);
        AddCfRow("40", "3. LCTT thuần từ HĐ tài chính", "Financing cash flow", c => c.FinancingCashFlow);
        AddCfRow("50", "4. LCTT thuần trong kỳ", "Net cash flow", c => c.NetCashFlow);
        AddCfRow("60", "5. Tiền đầu kỳ", "Beginning cash", c => c.BeginningCash);
        AddCfRow("70", "6. Tiền cuối kỳ", "Ending cash", c => c.EndingCash);

        // 4. Chỉ số 5 năm
        var ratioRows = new List<Dictionary<string, object>>();
        void AddRatioRow(string cat, string nameVi, string nameEn, Func<FinancialRatios, string> selector, string benchmark)
        {
            var row = new Dictionary<string, object>
            {
                ["Nhóm"] = cat,
                ["Chỉ Số Tài Chính"] = nameVi,
                ["Financial Metric"] = nameEn
            };
            foreach (var r in ratioList.OrderBy(r => r.Year))
            {
                row[$"Năm {r.Year}"] = selector(r);
            }
            row["Chuẩn Mực"] = benchmark;
            ratioRows.Add(row);
        }

        AddRatioRow("Sinh lời", "Biên Lợi Nhuận Gộp (%)", "Gross Margin (%)", r => $"{r.GrossMargin}%", "> 20%");
        AddRatioRow("Sinh lời", "Biên Lợi Nhuận Ròng (%)", "Net Margin (%)", r => $"{r.NetMargin}%", "> 10%");
        AddRatioRow("Sinh lời", "ROE (%)", "Return on Equity (%)", r => $"{r.ROE}%", "> 15% (Tốt)");
        AddRatioRow("Sinh lời", "ROA (%)", "Return on Assets (%)", r => $"{r.ROA}%", "> 7%");
        AddRatioRow("Thanh khoản", "Thanh Toán Hiện Hành", "Current Ratio", r => $"{r.CurrentRatio}x", ">= 1.5x");
        AddRatioRow("Đòn bẩy", "Nợ / Vốn CSH (D/E)", "Debt to Equity", r => $"{r.DebtToEquity}x", "< 1.0x");
        AddRatioRow("Hiệu quả", "Vòng Quay Tài Sản", "Asset Turnover", r => $"{r.AssetTurnover}x", "Vòng/năm");

        var multiSheets = new Dictionary<string, object>
        {
            ["CĐKT 5 Năm"] = bsRows,
            ["KQKD 5 Năm"] = incRows,
            ["LCTT 5 Năm"] = cfRows,
            ["Chỉ Số 5 Năm"] = ratioRows
        };

        await MiniExcel.SaveAsAsync(filePath, multiSheets, overwriteFile: true);
    }

    /// <summary>
    /// Xuất File Tổng Hợp Thị Trường: Mỗi mã 1 dòng (Master Market Summary) so sánh side-by-side toàn bộ các mã chứng khoán
    /// </summary>
    public static async Task ExportMarketSummaryWorkbookAsync(IEnumerable<MarketSummaryItem> items, string excelPath, string? csvPath = null)
    {
        var dir = Path.GetDirectoryName(excelPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tableRows = items.Select(m => new Dictionary<string, object>
        {
            ["Mã CP (Ticker)"] = m.Ticker,
            ["Tên Doanh Nghiệp (Company Name)"] = m.CompanyName,
            ["Sàn Niêm Yết (Exchange)"] = m.Exchange,
            ["Ngành (Industry)"] = m.Industry,
            ["Năm Tài Chính (Year)"] = m.Year,
            ["Chuẩn Mực Kế Toán (Framework)"] = m.Standard,
            ["Công Ty Kiểm Toán Độc Lập"] = m.AuditFirm,
            ["Ý Kiến Kiểm Toán (VSA 700)"] = m.AuditorOpinion,
            ["Cân Đối Kế Toán (Status)"] = m.BalanceStatus,
            ["Chênh Lệch Cân Đối (VNĐ)"] = m.BalanceDiscrepancy.ToString("N0", ViVn),
            ["TÀI SẢN NGẮN HẠN (VNĐ)"] = m.ShortTermAssets.ToString("N0", ViVn),
            ["Tiền & Tương Đương Tiền (VNĐ)"] = m.CashAndEquivalents.ToString("N0", ViVn),
            ["Hàng Tồn Kho (VNĐ)"] = m.Inventories.ToString("N0", ViVn),
            ["TÀI SẢN DÀI HẠN (VNĐ)"] = m.LongTermAssets.ToString("N0", ViVn),
            ["Tài Sản Cố Định (VNĐ)"] = m.FixedAssets.ToString("N0", ViVn),
            ["TỔNG CỘNG TÀI SẢN (VNĐ)"] = m.TotalAssets.ToString("N0", ViVn),
            ["Nợ Ngắn Hạn (VNĐ)"] = m.ShortTermLiabilities.ToString("N0", ViVn),
            ["Vay & Nợ Thuê TC Ngắn Hạn (VNĐ)"] = m.ShortTermDebt.ToString("N0", ViVn),
            ["Nợ Dài Hạn (VNĐ)"] = m.LongTermLiabilities.ToString("N0", ViVn),
            ["TỔNG NỢ PHẢI TRẢ (VNĐ)"] = m.Liabilities.ToString("N0", ViVn),
            ["Vốn Góp CSH (VNĐ)"] = m.ShareCapital.ToString("N0", ViVn),
            ["LNST Chưa Phân Phối (VNĐ)"] = m.UndistributedEarnings.ToString("N0", ViVn),
            ["VỐN CHỦ SỞ HỮU (VNĐ)"] = m.Equity.ToString("N0", ViVn),
            ["TỔNG CỘNG NGUỒN VỐN (VNĐ)"] = m.TotalResources.ToString("N0", ViVn),
            ["DOANH THU THUẦN (VNĐ)"] = m.NetRevenue.ToString("N0", ViVn),
            ["Giá Vốn Hàng Bán (VNĐ)"] = m.CostOfGoodsSold.ToString("N0", ViVn),
            ["LỢI NHUẬN GỘP (VNĐ)"] = m.GrossProfit.ToString("N0", ViVn),
            ["LỢI NHUẬN THUẦN HĐKD (VNĐ)"] = m.OperatingProfit.ToString("N0", ViVn),
            ["TỔNG LN TRƯỚC THUẾ (VNĐ)"] = m.ProfitBeforeTax.ToString("N0", ViVn),
            ["Chi Phí Thuế TNDN (VNĐ)"] = m.CurrentTaxExpense.ToString("N0", ViVn),
            ["LN SAU THUẾ TNDN - PAT (VNĐ)"] = m.ProfitAfterTax.ToString("N0", ViVn),
            ["Lãi Cơ Bản Trên Cổ Phiếu - EPS (VNĐ)"] = m.BasicEarningsPerShare.ToString("N0", ViVn),
            ["LCTT Thuần Từ HĐKD (VNĐ)"] = m.OperatingCashFlow.ToString("N0", ViVn),
            ["LCTT Thuần Từ HĐ Đầu Tư (VNĐ)"] = m.InvestingCashFlow.ToString("N0", ViVn),
            ["LCTT Thuần Từ HĐ Tài Chính (VNĐ)"] = m.FinancingCashFlow.ToString("N0", ViVn),
            ["Lưu Chuyển Tiền Thuần Trong Kỳ (VNĐ)"] = m.NetCashFlow.ToString("N0", ViVn),
            ["Tiền & Tương Đương Tiền Cuối Kỳ (VNĐ)"] = m.EndingCash.ToString("N0", ViVn)
        }).ToList();

        // 1. Lưu file Excel đa mã (.xlsx)
        var sheets = new Dictionary<string, object>
        {
            ["Tổng Hợp Thị Trường BCTC"] = tableRows
        };
        await MiniExcel.SaveAsAsync(excelPath, sheets, overwriteFile: true);

        // 2. Lưu kèm file CSV nếu yêu cầu
        if (!string.IsNullOrWhiteSpace(csvPath))
        {
            using var writer = new StreamWriter(csvPath);
            using var csv = new CsvWriter(writer, CultureInfo.InvariantCulture);
            await csv.WriteRecordsAsync(items);
        }
    }

    public static async Task ExportBalanceSheetsToCsvAsync(IEnumerable<BalanceSheet> items, string filePath)
    {
        using var writer = new StreamWriter(filePath);
        using var csv = new CsvWriter(writer, CultureInfo.InvariantCulture);
        await csv.WriteRecordsAsync(items);
    }

    public static async Task ExportIncomeStatementsToCsvAsync(IEnumerable<IncomeStatement> items, string filePath)
    {
        using var writer = new StreamWriter(filePath);
        using var csv = new CsvWriter(writer, CultureInfo.InvariantCulture);
        await csv.WriteRecordsAsync(items);
    }

    public static async Task ExportRatiosToCsvAsync(IEnumerable<FinancialRatios> items, string filePath)
    {
        using var writer = new StreamWriter(filePath);
        using var csv = new CsvWriter(writer, CultureInfo.InvariantCulture);
        await csv.WriteRecordsAsync(items);
    }

    public static async Task ExportAuditorOpinionsToCsvAsync(IEnumerable<AuditorOpinion> items, string filePath)
    {
        using var writer = new StreamWriter(filePath);
        using var csv = new CsvWriter(writer, CultureInfo.InvariantCulture);
        await csv.WriteRecordsAsync(items);
    }

    public static async Task ExportToJsonAsync<T>(T data, string filePath)
    {
        string json = JsonSerializer.Serialize(data, JsonOptions);
        await File.WriteAllTextAsync(filePath, json);
    }
}

/// <summary>
/// Model dòng tổng hợp thị trường: Mỗi mã 1 dòng theo chuẩn BCTC Thông tư 99/2025/TT-BTC & TT 200
/// </summary>
public class MarketSummaryItem
{
    public string Ticker { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public string Exchange { get; set; } = "HOSE";
    public string Industry { get; set; } = string.Empty;
    public int Year { get; set; }
    public string Standard { get; set; } = "Thông tư 99/2025/TT-BTC & TT 200/2014/TT-BTC";
    public string AuditFirm { get; set; } = string.Empty;
    public string AuditorOpinion { get; set; } = string.Empty;
    public string BalanceStatus { get; set; } = string.Empty;
    public decimal BalanceDiscrepancy { get; set; }

    // Tình hình tài chính / CĐKT
    public decimal ShortTermAssets { get; set; }
    public decimal CashAndEquivalents { get; set; }
    public decimal Inventories { get; set; }
    public decimal LongTermAssets { get; set; }
    public decimal FixedAssets { get; set; }
    public decimal TotalAssets { get; set; }
    public decimal Liabilities { get; set; }
    public decimal ShortTermLiabilities { get; set; }
    public decimal ShortTermDebt { get; set; }
    public decimal LongTermLiabilities { get; set; }
    public decimal LongTermDebt { get; set; }
    public decimal Equity { get; set; }
    public decimal ShareCapital { get; set; }
    public decimal UndistributedEarnings { get; set; }
    public decimal TotalResources { get; set; }

    // Kết quả hoạt động kinh doanh
    public decimal NetRevenue { get; set; }
    public decimal CostOfGoodsSold { get; set; }
    public decimal GrossProfit { get; set; }
    public decimal OperatingProfit { get; set; }
    public decimal ProfitBeforeTax { get; set; }
    public decimal CurrentTaxExpense { get; set; }
    public decimal ProfitAfterTax { get; set; }
    public decimal BasicEarningsPerShare { get; set; }

    // Lưu chuyển tiền tệ
    public decimal OperatingCashFlow { get; set; }
    public decimal InvestingCashFlow { get; set; }
    public decimal FinancingCashFlow { get; set; }
    public decimal NetCashFlow { get; set; }
    public decimal EndingCash { get; set; }
}
