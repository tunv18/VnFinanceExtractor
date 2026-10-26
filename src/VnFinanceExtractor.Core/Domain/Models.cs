using System.Text.Json.Serialization;

namespace VnFinanceExtractor.Core.Domain;

/// <summary>Fields actually extracted from a PDF; absent fields are not financial zeroes.</summary>
public sealed class StatementEvidence
{
    public FinancialReportingFamily ReportingFamily { get; set; } = FinancialReportingFamily.Unknown;
    public string ExtractionVersion { get; set; } = "legacy";
    public string SourcePath { get; set; } = "";
    public Dictionary<string, string> FieldCodes { get; set; } = [];
    public HashSet<string> Fields { get; set; } = [];
    public HashSet<string> UnverifiedFields { get; set; } = [];
    public Dictionary<string, decimal> Values { get; set; } = [];
    public Dictionary<string, string> SupplementarySources { get; set; } = [];
    public List<string> SourceColumnHeaders { get; set; } = [];
    public int? CanonicalColumnIndex { get; set; }
    public string ColumnMappingStatus { get; set; } = "Chưa xác minh tiêu đề cột nguồn";
    public string PeriodBasis { get; set; } = "Chưa xác minh";
    public List<BctcStandardRow> Rows { get; set; } = [];
    public string Unit { get; set; } = "Chưa xác minh";
    public decimal? UnitMultiplier { get; set; }
    public string Scope { get; set; } = "Chưa xác minh";
}

/// <summary>
/// Thông tin công ty niêm yết
/// </summary>
public record Company
{
    public required string Ticker { get; init; }
    public string Name { get; init; } = string.Empty;
    public string Exchange { get; init; } = "HOSE"; // HOSE, HNX, UPCOM
    public IndustryType Industry { get; init; } = IndustryType.NonFinancial;
    public string SubIndustry { get; init; } = string.Empty;
}

/// <summary>
/// Một dòng chỉ tiêu tài chính chi tiết (Tidy / Long format)
/// </summary>
public record FinancialItem
{
    public required string Code { get; init; }       // Ví dụ: "100", "110", "200"
    public required string Name { get; init; }       // Ví dụ: "TÀI SẢN NGẮN HẠN"
    public int Level { get; init; } = 1;             // Cấp phân cấp: 1 (Tổng hợp), 2, 3 (Chi tiết)
    public decimal Value { get; init; }              // Giá trị (VNĐ)
    public int Year { get; init; }
    public int Quarter { get; init; }                // 0 nếu là cả năm
}

/// <summary>
/// Dòng bảng Báo Cáo Tài Chính số hóa chuẩn mực theo đúng biểu mẫu BCTC:
/// Cột: Chỉ tiêu | Mã số | Thuyết minh | Số cuối kỳ | Số đầu năm
/// Giữ thứ tự và mã dòng của nguồn; dòng chưa ánh xạ vẫn được lưu độc lập.
/// </summary>
public class BctcStandardRow
{
    /// <summary>Original source line retained even when it cannot be interpreted as numeric cells.</summary>
    public decimal? ConfirmedValue { get; set; }
    public string ConfirmationSource { get; set; } = "";
    public bool IsSourceOnly { get; set; }
    public int SourceLineNumber { get; set; }
    public List<string> SourceCells { get; set; } = [];
    public bool HasOcrSource { get; set; }
    public bool RequiresReview { get; set; }
    public int SourcePage { get; set; }
    public string SourceText { get; set; } = "";
    public List<decimal?> SourceColumns { get; set; } = [];
    public int RowIndex { get; set; }                          // Thứ tự dòng trong bảng nguồn
    public string ItemName { get; set; } = string.Empty;      // Chỉ tiêu
    public string ItemCode { get; set; } = string.Empty;      // Mã số (100, 110, 111, 111.1...)
    public string Note { get; set; } = string.Empty;          // Thuyết minh (3, 4, 11a...)
    public decimal? CurrentPeriod { get; set; }               // Số cuối kỳ (hoặc Kỳ này / Năm nay)
    public decimal? PreviousPeriod { get; set; }              // Số đầu năm (hoặc Kỳ trước / Năm trước)
    public int Level { get; set; } = 1;                       // Cấp bậc thụt lề
    public bool IsBold { get; set; } = false;                 // Dòng tổng in đậm
    public string ReportType { get; set; } = "BS";            // BS = Cân đối kế toán, IS = Kết quả KD, CF = Lưu chuyển tiền tệ
}

/// <summary>
/// Mô hình tình hình tài chính; giữ mã/dòng nguồn theo chế độ và mẫu báo cáo doanh nghiệp công bố.
/// </summary>
public class BalanceSheet
{
    public StatementEvidence Evidence { get; set; } = new();
    public string Ticker { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Quarter { get; set; } // 0 = Cả năm, 1..4 = Quý

    // --- TÀI SẢN (Mã 100 + 200 = Mã 270) ---
    // A. TÀI SẢN NGẮN HẠN (Mã 100)
    public decimal ShortTermAssets { get; set; } // Mã 100
    public decimal CashAndEquivalents { get; set; } // Mã 110: Tiền và tương đương tiền
    public decimal ShortTermInvestments { get; set; } // Mã 120: Đầu tư tài chính ngắn hạn
    public decimal ShortTermReceivables { get; set; } // Mã 130: Phải thu ngắn hạn
    public decimal Inventories { get; set; } // Mã 140: Hàng tồn kho
    public decimal OtherShortTermAssets { get; set; } // Mã 150: Tài sản ngắn hạn khác

    // B. TÀI SẢN DÀI HẠN (Mã 200)
    public decimal LongTermAssets { get; set; } // Mã 200
    public decimal LongTermReceivables { get; set; } // Mã 210: Phải thu dài hạn
    public decimal FixedAssets { get; set; } // Mã 220: Tài sản cố định
    public decimal InvestmentProperty { get; set; } // Mã 230: Bất động sản đầu tư
    public decimal LongTermInProgressAssets { get; set; } // Mã 240: Tài sản dở dang dài hạn
    public decimal LongTermInvestments { get; set; } // Mã 250: Đầu tư tài chính dài hạn
    public decimal OtherLongTermAssets { get; set; } // Mã 260: Tài sản dài hạn khác

    // TỔNG CỘNG TÀI SẢN (Mã 270 = 100 + 200)
    public decimal TotalAssets { get; set; } // Mã 270

    // --- NGUỒN VỐN (Mã 300 + 400 = Mã 440) ---
    // C. NỢ PHẢI TRẢ (Mã 300)
    public decimal Liabilities { get; set; } // Mã 300
    public decimal ShortTermLiabilities { get; set; } // Mã 310: Nợ ngắn hạn
    public decimal ShortTermDebt { get; set; } // Mã 319: Vay và nợ thuê tài chính ngắn hạn
    public decimal LongTermLiabilities { get; set; } // Mã 330: Nợ dài hạn
    public decimal LongTermDebt { get; set; } // Mã 338: Vay và nợ thuê tài chính dài hạn

    // D. VỐN CHỦ SỞ HỮU (Mã 400)
    public decimal Equity { get; set; } // Mã 400
    public decimal ShareCapital { get; set; } // Mã 411: Vốn góp của chủ sở hữu
    public decimal SharePremium { get; set; } // Mã 412: Thặng dư vốn cổ phần
    public decimal UndistributedEarnings { get; set; } // Mã 421: Lợi nhuận sau thuế chưa phân phối

    // TỔNG CỘNG NGUỒN VỐN (Mã 440 = 300 + 400)
    public decimal TotalResources { get; set; } // Mã 440

    // Toàn bộ các dòng chi tiết phụ
    public List<FinancialItem> RawItems { get; set; } = [];
    public List<BctcStandardRow> StandardRows { get; set; } = [];
}

/// <summary>
/// Mô hình kết quả kinh doanh; không áp mã dòng cố định giữa TT200, TT99 và mẫu chuyên ngành.
/// </summary>
public class IncomeStatement
{
    public StatementEvidence Evidence { get; set; } = new();
    public string Ticker { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Quarter { get; set; }

    public decimal GrossRevenue { get; set; } // Mã 01: Doanh thu bán hàng và CCDV
    public decimal RevenueDeductions { get; set; } // Mã 02: Các khoản giảm trừ doanh thu
    public decimal NetRevenue { get; set; } // Mã 10: Doanh thu thuần (01 - 02)
    public decimal CostOfGoodsSold { get; set; } // Mã 11: Giá vốn hàng bán
    public decimal GrossProfit { get; set; } // Mã 20: Lợi nhuận gộp (10 - 11)

    public decimal FinancialIncome { get; set; } // Mã 21: Doanh thu hoạt động tài chính
    public decimal FinancialExpenses { get; set; } // Mã 22: Chi phí tài chính
    public decimal InterestExpense { get; set; } // Mã 23: Chi phí lãi vay (trong 22)

    public decimal SellingExpenses { get; set; } // Mã 25: Chi phí bán hàng
    public decimal GeneralAdminExpenses { get; set; } // Mã 26: Chi phí quản lý doanh nghiệp
    public decimal OperatingProfit { get; set; } // Mã 30: Lợi nhuận thuần từ HĐKD (20 + 21 - 22 - 25 - 26)

    public decimal OtherIncome { get; set; } // Mã 31: Thu nhập khác
    public decimal OtherExpenses { get; set; } // Mã 32: Chi phí khác
    public decimal OtherProfit { get; set; } // Mã 40: Lợi nhuận khác (31 - 32)

    public decimal ProfitBeforeTax { get; set; } // Mã 50: Tổng LN kế toán trước thuế (30 + 40)
    public decimal CurrentTaxExpense { get; set; } // Mã 51: Chi phí thuế TNDN hiện hành
    public decimal DeferredTaxExpense { get; set; } // Mã 52: Chi phí thuế TNDN hoãn lại
    public decimal ProfitAfterTax { get; set; } // Mã 60: Lợi nhuận sau thuế (50 - 51 - 52)

    public decimal BasicEarningsPerShare { get; set; } // Mã 70: Lãi cơ bản trên cổ phiếu (EPS)
    public List<FinancialItem> RawItems { get; set; } = [];
    public List<BctcStandardRow> StandardRows { get; set; } = [];
}

/// <summary>
/// Mô hình lưu chuyển tiền tệ; giữ cơ sở kỳ, phương pháp và dòng nguồn.
/// </summary>
public class CashFlowStatement
{
    public StatementEvidence Evidence { get; set; } = new();
    public string Ticker { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Quarter { get; set; }

    public decimal CapitalExpenditure { get; set; } // Mã 21: chi mua sắm/xây dựng TSCĐ và TSDH, giữ dấu theo PDF
    public decimal OperatingCashFlow { get; set; } // Mã 20: Lưu chuyển tiền thuần từ HĐKD
    public decimal InvestingCashFlow { get; set; } // Mã 30: Lưu chuyển tiền thuần từ HĐ đầu tư
    public decimal FinancingCashFlow { get; set; } // Mã 40: Lưu chuyển tiền thuần từ HĐ tài chính

    public decimal NetCashFlow { get; set; } // Mã 50: Lưu chuyển tiền thuần trong kỳ (20 + 30 + 40)
    public decimal BeginningCash { get; set; } // Mã 60: Tiền và tương đương tiền đầu kỳ
    public decimal EndingCash { get; set; } // Mã 70: Tiền và tương đương tiền cuối kỳ (50 + 60)

    public List<FinancialItem> RawItems { get; set; } = [];
    public List<BctcStandardRow> StandardRows { get; set; } = [];
}

/// <summary>
/// Bộ Chỉ Số Tài Chính & Phân Tích
/// </summary>
public class FinancialRatios
{
    public string Ticker { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Quarter { get; set; }

    // Sinh lời
    public decimal GrossMargin { get; set; } // Biên LN Gộp (%)
    public decimal NetMargin { get; set; } // Biên LN Ròng (%)
    public decimal OperatingMargin { get; set; } // Biên LN Hoạt Động (%)
    public decimal ROE { get; set; } // Lợi nhuận trên Vốn CSH (%)
    public decimal ROA { get; set; } // Lợi nhuận trên Tổng Tài Sản (%)

    // Thanh khoản
    public decimal CurrentRatio { get; set; } // Tỷ số thanh toán hiện hành (TSNH / Nợ NH)
    public decimal QuickRatio { get; set; } // Tỷ số thanh toán nhanh (Tiền + ĐTNH + Phải thu) / Nợ NH
    public decimal CashRatio { get; set; } // Tỷ số tiền mặt (Tiền / Nợ NH)

    // Đòn bẩy tài chính
    public decimal DebtToEquity { get; set; } // Nợ vay / Vốn CSH
    public decimal DebtToAssets { get; set; } // Nợ vay / Tổng tài sản
    public decimal BorrowingsToEquity { get; set; } // Nợ vay / Vốn CSH
    public decimal InterestCoverage { get; set; } // Khả năng trả lãi vay (EBIT / Chi phí lãi vay)
    public decimal FinancialLeverage { get; set; } // Tổng tài sản / Vốn CSH

    // Hiệu quả hoạt động
    public decimal InventoryTurnover { get; set; } // Vòng quay hàng tồn kho
    public decimal ReceivablesTurnover { get; set; } // Vòng quay các khoản phải thu
    public decimal AssetTurnover { get; set; } // Vòng quay tổng tài sản

    // Giá thị trường & định giá
    public decimal EPS { get; set; } // Lãi cơ bản trên mỗi cổ phiếu
    public decimal PE { get; set; } // Hệ số P/E
    public decimal PB { get; set; } // Hệ số P/B

    // Đánh giá sức khỏe & rủi ro tài chính
    public decimal AltmanZScore { get; set; } // Chỉ số Z-Score dự báo nguy cơ phá sản
    public string FinancialHealthRating { get; set; } = "Chưa đánh giá";
}

/// <summary>
/// Báo cáo kiểm định cân đối kế toán & tính toàn vẹn số liệu
/// </summary>
public class AuditReport
{
    public string Ticker { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Quarter { get; set; }
    public IntegrityStatus Status { get; set; } = IntegrityStatus.Balanced;
    public decimal BalanceDiscrepancy { get; set; } // Lệch giữa Tổng Tài Sản và Tổng Nguồn Vốn
    public List<string> Findings { get; set; } = [];
    public bool IsPassed => Status == IntegrityStatus.Balanced || Status == IntegrityStatus.ImbalanceWarning;
    public AuditorOpinion? AuditorOpinion { get; set; }
}

/// <summary>
/// Ý kiến và Báo cáo của Kiểm toán viên độc lập (VSA 700 / 705)
/// </summary>
public class AuditorOpinion
{
    public string Ticker { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Quarter { get; set; }
    public string AuditFirm { get; set; } = string.Empty;              // Tên công ty kiểm toán (vd: PwC, KPMG, EY, Deloitte...)
    public AuditorOpinionType OpinionType { get; set; } = AuditorOpinionType.Unknown;
    public string OpinionTitle { get; set; } = "Chưa xác định ý kiến kiểm toán";    // Tiêu đề ý kiến (vd: "Chấp nhận toàn phần", "Ý kiến ngoại trừ")
    public string OpinionExcerpt { get; set; } = string.Empty;          // Trích đoạn nội dung ý kiến kiểm toán viên
    public bool HasEmphasisOfMatter { get; set; }                     // Có đoạn "Vấn đề cần nhấn mạnh" không
    public string EmphasisOfMatterText { get; set; } = string.Empty;   // Nội dung vấn đề cần nhấn mạnh (nếu có)
    public string AuditorNames { get; set; } = string.Empty;           // Kiểm toán viên hành nghề ký tên
    public string AuditDate { get; set; } = string.Empty;              // Ngày ký báo cáo kiểm toán
}

/// <summary>
/// Bảng phân tích tài chính chuyên sâu đa chiều theo chuẩn Khóa học Phân tích BCTC (VIC Model):
/// Gồm 7 khối chỉ số chuẩn CFA/Phân tích tài chính + Phân tích cơ cấu chi phí, Mô hình DuPont và Xu hướng thanh toán
/// </summary>
public class ComprehensiveFinancialAnalysis
{
    public string Ticker { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Quarter { get; set; }

    // 1. Khả năng thanh toán (Liquidity Ratios)
    public decimal CurrentRatio { get; set; }              // Khả năng thanh toán ngắn hạn (TSNH / Nợ NH)
    public decimal QuickRatio { get; set; }                // Khả năng thanh toán nhanh ((Tiền + ĐTTC ngắn hạn + Phải thu NH) / Nợ NH)
    public decimal CashRatio { get; set; }                 // Khả năng thanh toán bằng tiền (Tiền / Nợ NH)
    public decimal InterestCoverageRatio { get; set; }     // Khả năng thanh toán lãi vay (EBIT / Chi phí lãi vay)

    // 2. Biên lợi nhuận (Profitability Margins)
    public decimal GrossMargin { get; set; }               // Biên lợi nhuận gộp (LN gộp / Doanh thu thuần)
    public decimal OperatingMargin { get; set; }           // Biên lợi nhuận HĐKD (LN HĐKD / Doanh thu thuần)
    public decimal PreTaxMargin { get; set; }              // Biên lợi nhuận trước thuế (LNTT / Doanh thu thuần)
    public decimal NetMargin { get; set; }                 // Biên lợi nhuận ròng (LNST / Doanh thu thuần)

    // 3. Khả năng sinh lợi (Return Ratios)
    public decimal ROA { get; set; }                       // ROA (LNST / Tổng tài sản)
    public decimal ROE { get; set; }                       // ROE (LNST / Vốn chủ sở hữu)
    public decimal ROCE { get; set; }                      // ROCE (EBIT / (VCSH + Nợ dài hạn))

    // 4. Tỷ lệ nợ & Cấu trúc vốn (Leverage / Solvency Ratios)
    public decimal DebtToAssets { get; set; }              // Tỷ lệ Nợ phải trả / Tổng tài sản
    public decimal DebtToEquity { get; set; }              // Tỷ lệ Nợ phải trả / VCSH (D/E)
    public decimal CapitalizationRatio { get; set; }       // Tỷ suất vốn hóa (Nợ dài hạn / (VCSH + Nợ dài hạn))
    public decimal CashFlowToDebt { get; set; }            // Tỷ lệ dòng tiền HĐKD / Nợ phải trả (CFO / Nợ)

    // 5. Hiệu suất hoạt động (Activity / Efficiency Ratios)
    public decimal FixedAssetTurnover { get; set; }        // Vòng quay TSCĐ (Doanh thu thuần / TSCĐ)
    public decimal AssetTurnover { get; set; }             // Vòng quay Tổng TS (Doanh thu thuần / Tổng TS)
    public decimal RevenuePerEmployee { get; set; }        // Doanh thu trên mỗi nhân viên

    // 6. Chỉ báo dòng tiền (Cash Flow Health Ratios)
    public decimal CfoToRevenue { get; set; }              // Dòng tiền HĐKD / Doanh thu (CFO / Revenue)
    public decimal FcfToCfo { get; set; }                  // Dòng tiền tự do / Dòng tiền HĐKD (FCF / CFO)
    public decimal CfoToCurrentLiabilities { get; set; }   // Khả năng chi trả nợ ngắn hạn (CFO / Nợ ngắn hạn)
    public decimal CapExCoverage { get; set; }             // Khả năng đảm bảo chi phí vốn (CFO / Chi phí vốn CapEx)
    public decimal DividendCoverage { get; set; }          // Khả năng chi trả cổ tức (CFO / Cổ tức tiền mặt)
    public decimal DividendPayoutRatio { get; set; }       // Tỷ lệ chia cổ tức (Cổ tức trên mỗi CP / EPS)

    // 7. Chỉ số định giá (Valuation Multiples)
    public decimal MarketPrice { get; set; }               // Thị giá cổ phiếu
    public decimal SharesOutstanding { get; set; }         // Số cổ phiếu đang lưu hành
    public decimal MarketCap { get; set; }                 // Vốn hóa thị trường (VNĐ)
    public decimal PB { get; set; }                        // P/B: Thị giá / Giá trị sổ sách
    public decimal PCF { get; set; }                       // P/CF: Hệ số giá / Dòng tiền (MarketCap / CFO)
    public decimal PE { get; set; }                        // P/E: Hệ số giá / Thu nhập mỗi cổ phần
    public decimal PEG { get; set; }                       // PEG: P/E chia cho Tăng trưởng EPS
    public decimal PS { get; set; }                        // P/S: Hệ số giá / Doanh thu (MarketCap / NetRevenue)
    public decimal DividendYield { get; set; }             // Tỷ suất cổ tức (Cổ tức mỗi CP / Thị giá)

    // 8. Phân tích cơ cấu chi phí (% trên Doanh thu thuần)
    public decimal CogsRatio { get; set; }                 // Giá vốn / Doanh thu thuần
    public decimal SellingExpenseRatio { get; set; }       // Chi phí bán hàng / Doanh thu thuần
    public decimal AdminExpenseRatio { get; set; }         // Chi phí quản lý DN / Doanh thu thuần
    public decimal ProfitRatio { get; set; }               // Lợi nhuận / Doanh thu thuần

    // 9. Mô hình phân tích DuPont 3 nhân tố
    public decimal DuPontNetMargin { get; set; }           // 1. Biên lợi nhuận ròng (%)
    public decimal DuPontAssetTurnover { get; set; }       // 2. Vòng quay tài sản (vòng/năm)
    public decimal DuPontFinancialLeverage { get; set; }   // 3. Đòn bẩy tài chính (Assets / Equity)
    public decimal DuPontROE { get; set; }                 // ROE = Biên LN × Vòng quay TS × Đòn bẩy TC

    // 10. Tỷ lệ cơ cấu vốn
    public decimal EquityToAssets { get; set; }            // VCSH / Tổng tài sản
}

/// <summary>
/// Dòng tổng hợp so sánh các chỉ tiêu chính toàn thị trường (Mỗi mã 1 dòng)
/// </summary>
public class MarketSummaryItem
{
    public string Ticker { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public string Exchange { get; set; } = "Chưa xác minh";
    public string Industry { get; set; } = string.Empty;
    public int Year { get; set; }
    public string Standard { get; set; } = "Chưa xác minh chuẩn mực từ PDF";
    public string AuditFirm { get; set; } = "Chưa xác định";
    public string AuditorOpinion { get; set; } = "Chưa xác định ý kiến kiểm toán";
    public string BalanceStatus { get; set; } = "Chưa đủ dữ liệu kiểm định";
    public decimal? BalanceDiscrepancy { get; set; }
    public decimal? ShortTermAssets { get; set; }
    public decimal? CashAndEquivalents { get; set; }
    public decimal? Inventories { get; set; }
    public decimal? LongTermAssets { get; set; }
    public decimal? FixedAssets { get; set; }
    public decimal? TotalAssets { get; set; }
    public decimal? Liabilities { get; set; }
    public decimal? ShortTermLiabilities { get; set; }
    public decimal? ShortTermDebt { get; set; }
    public decimal? LongTermDebt { get; set; }
    public decimal? Equity { get; set; }
    public decimal? ShareCapital { get; set; }
    public decimal? UndistributedEarnings { get; set; }
    public decimal? TotalResources { get; set; }
    public decimal? NetRevenue { get; set; }
    public decimal? CostOfGoodsSold { get; set; }
    public decimal? GrossProfit { get; set; }
    public decimal? OperatingProfit { get; set; }
    public decimal? ProfitBeforeTax { get; set; }
    public decimal? CurrentTaxExpense { get; set; }
    public decimal? ProfitAfterTax { get; set; }
    public decimal? BasicEarningsPerShare { get; set; }
    public decimal? CapitalExpenditure { get; set; }
    public decimal? OperatingCashFlow { get; set; }
    public decimal? InvestingCashFlow { get; set; }
    public decimal? FinancingCashFlow { get; set; }
    public decimal? NetCashFlow { get; set; }
    public decimal? EndingCash { get; set; }
    public int Quarter { get; set; }
    public string PeriodLabel => new ReportPeriod(Year, Quarter).Label;
    public string BalanceSheetSource { get; set; } = "";
    public string IncomeStatementSource { get; set; } = "";
    public string CashFlowSource { get; set; } = "";
    public string UpdatedAt { get; set; } = "";
    public string ReportScope { get; set; } = "Chưa xác minh";
    public StatementEvidence BalanceEvidence { get; set; } = new();
    public StatementEvidence IncomeEvidence { get; set; } = new();
    public StatementEvidence CashFlowEvidence { get; set; } = new();
    public string DataNotes { get; set; } = "";
    public decimal? ShortTermInvestments { get; set; }
    public decimal? ShortTermReceivables { get; set; }
    public decimal? OtherShortTermAssets { get; set; }
    public decimal? LongTermReceivables { get; set; }
    public decimal? InvestmentProperty { get; set; }
    public decimal? LongTermInProgressAssets { get; set; }
    public decimal? LongTermInvestments { get; set; }
    public decimal? OtherLongTermAssets { get; set; }
    public decimal? LongTermLiabilities { get; set; }
    public decimal? SharePremium { get; set; }
    public decimal? GrossRevenue { get; set; }
    public decimal? RevenueDeductions { get; set; }
    public decimal? FinancialIncome { get; set; }
    public decimal? FinancialExpenses { get; set; }
    public decimal? InterestExpense { get; set; }
    public decimal? SellingExpenses { get; set; }
    public decimal? GeneralAdminExpenses { get; set; }
    public decimal? OtherIncome { get; set; }
    public decimal? OtherExpenses { get; set; }
    public decimal? OtherProfit { get; set; }
    public decimal? DeferredTaxExpense { get; set; }
    public decimal? BeginningCash { get; set; }

}

/// <summary>
/// Một kỳ báo cáo tài chính theo đúng chu kỳ công bố: Quý 1..4, cả năm = 0.
/// Thứ tự thời gian: Q4 năm N &lt; Năm N &lt; Q1 năm N+1.
/// </summary>
public readonly record struct ReportPeriod(int Year, int Quarter) : IComparable<ReportPeriod>
{
    public bool IsAnnual => Quarter == 0;

    public int SortKey => Year * 5 + (Quarter == 0 ? 4 : Quarter - 1);

    public string Label => IsAnnual ? $"Năm {Year}" : $"Quý {Quarter}/{Year}";

    public string ShortLabel => IsAnnual ? Year.ToString() : $"Q{Quarter}/{Year}";

    public string Code => IsAnnual ? $"Y{Year}" : $"Q{Quarter}-{Year}";

    public string FileSuffix => IsAnnual ? Year.ToString() : $"Q{Quarter}_{Year}";

    public DateTime EndOfPeriodDate => IsAnnual
        ? new DateTime(Year, 12, 31)
        : new DateTime(Year, Quarter * 3, DateTime.DaysInMonth(Year, Quarter * 3));

    public int CompareTo(ReportPeriod other) => SortKey.CompareTo(other.SortKey);

    public override string ToString() => Label;
}

/// <summary>Kết quả đồng bộ BCTC của một mã qua nhiều kỳ (đã sắp xếp cũ -&gt; mới).</summary>
public class ReportBatch
{
    public string Ticker { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public List<BalanceSheet> BalanceSheets { get; set; } = [];
    public List<IncomeStatement> IncomeStatements { get; set; } = [];
    public List<CashFlowStatement> CashFlows { get; set; } = [];

    public int PeriodCount => Periods.Count;

    public List<ReportPeriod> Periods => BalanceSheets.Select(b => new ReportPeriod(b.Year, b.Quarter))
        .Concat(IncomeStatements.Select(i => new ReportPeriod(i.Year, i.Quarter)))
        .Concat(CashFlows.Select(c => new ReportPeriod(c.Year, c.Quarter)))
        .Distinct().OrderBy(p => p.SortKey).ToList();

    public ReportPeriod? LatestPeriod => Periods.Count > 0 ? Periods[^1] : null;
}

/// <summary>
/// Dòng tổng hợp thông tin mã cổ phiếu đã được số hóa trong hệ thống.
/// </summary>
public class DigitalizedTickerSummary
{
    public int Index { get; set; }
    public string Ticker { get; set; } = string.Empty;
    public string CompanyName { get; set; } = string.Empty;
    public string Exchange { get; set; } = string.Empty;
    public string Industry { get; set; } = string.Empty;
    public int PeriodCount { get; set; }
    public int QuarterCount { get; set; }
    public int AnnualCount { get; set; }
    public int VerifiedPeriodCount { get; set; }
    public int CompleteTablePeriodCount { get; set; }
    public string DownloadCoverage { get; set; } = "Chưa rà soát";
    public string StatementCoverage { get; set; } = "";
    public string QualityDisplay => $"{CompleteTablePeriodCount}/{PeriodCount} kỳ có ba bảng nguồn · {StatementCoverage}";
    public string PeriodCountDisplay => $"{PeriodCount} kỳ ({QuarterCount}Q, {AnnualCount}Y)";
    public string LatestPeriod { get; set; } = string.Empty;
    public decimal? LatestRevenue { get; set; }
    public decimal? LatestProfit { get; set; }
    public decimal? LatestAssets { get; set; }
    public decimal? Roe { get; set; }
    public decimal? Roa { get; set; }
    public decimal? NetMargin { get; set; }
    public decimal? DebtToEquity { get; set; }
    public string RevenueDisplay => LatestRevenue.HasValue ? $"{LatestRevenue.Value / 1_000_000_000m:N2}" : "-";
    public string ProfitDisplay => LatestProfit.HasValue ? $"{LatestProfit.Value / 1_000_000_000m:N2}" : "-";
    public string AssetsDisplay => LatestAssets.HasValue ? $"{LatestAssets.Value / 1_000_000_000m:N2}" : "-";
    public string RoeDisplay => Roe.HasValue ? Roe.Value.ToString("P1", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")) : "-";
    public string RoaDisplay => Roa.HasValue ? Roa.Value.ToString("P1", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")) : "-";
    public string NetMarginDisplay => NetMargin.HasValue ? NetMargin.Value.ToString("P1", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")) : "-";
    public string DebtToEquityDisplay => DebtToEquity.HasValue ? DebtToEquity.Value.ToString("N2", System.Globalization.CultureInfo.GetCultureInfo("vi-VN")) : "-";
    public int PdfCount { get; set; }
    public string PdfDisplay => PdfCount > 0 ? $"{PdfCount} PDF" : "0 PDF";
    public bool HasExcel { get; set; }
    public string ExcelPath { get; set; } = string.Empty;
    public string ExcelDisplay => HasExcel ? "✔ Có Excel" : "-";
    public bool HasQuyExcel { get; set; }
    public string QuyExcelPath { get; set; } = string.Empty;
    public string QuyExcelDisplay => HasQuyExcel ? "📗 Mở Quý" : "-";
    public bool HasNamExcel { get; set; }
    public string NamExcelPath { get; set; } = string.Empty;
    public string NamExcelDisplay => HasNamExcel ? "📘 Mở Năm" : "-";
}

/// <summary>
/// Bộ lọc kỳ khi đọc lại dữ liệu từ cơ sở dữ liệu.
/// - PrimaryQuarter: chỉ lấy báo cáo quý | YearlyOnly: chỉ lấy báo cáo năm | mặc định: lấy tất cả.
/// </summary>
public sealed record ReportPeriodFilter(PeriodType? PrimaryQuarter = null, bool YearlyOnly = false)
{
    public static ReportPeriodFilter All { get; } = new();

    public bool Accept(ReportPeriod period)
    {
        if (YearlyOnly && !period.IsAnnual) return false;
        if (PrimaryQuarter == PeriodType.Quarter && period.IsAnnual) return false;
        return true;
    }
}

/// <summary>Tiến độ tải dữ liệu theo preset cho danh sách mã.</summary>
public class BatchProgress
{
    public int CompletedTickers { get; set; }
    public int TotalTickers { get; set; }
    public int TotalPeriods { get; set; }
    public string Ticker { get; set; } = string.Empty;
    public int NewlySavedPeriods { get; set; }
    public int SkippedExistingPeriods { get; set; }
    public int ExportedTickers { get; set; }
    public int FailedTickers { get; set; }
    public string StatusMessage { get; set; } = string.Empty;
    public int ThreadId { get; set; }

    public double Percentage => TotalTickers > 0
        ? Math.Min(100.0, Math.Round((double)CompletedTickers / TotalTickers * 100, 1))
        : 0;
}

/// <summary>Tổng kết sau khi chạy xong một preset tải dữ liệu.</summary>
public class BatchDownloadSummary
{
    public int TotalTickers { get; set; }
    public int TickersWithData { get; set; }
    public int TickersWithoutData { get; set; }
    public int NewlySavedPeriods { get; set; }
    public int SkippedExistingPeriods { get; set; }
    public int QuarterlyPeriods { get; set; }
    public int AnnualPeriods { get; set; }
    public int ExportedWorkbooks { get; set; }
    public int FailedTickers { get; set; }
    public long ElapsedMilliseconds { get; set; }
    public int DegreeOfParallelism { get; set; }
    public List<string> Errors { get; set; } = [];

    public string ElapsedText => TimeSpan.FromMilliseconds(ElapsedMilliseconds).ToString(@"hh\:mm\:ss");
}

/// <summary>
/// Trạng thái theo dõi một kỳ báo cáo của mã: lần đầu phát hiện, lần kiểm tra gần nhất.
/// </summary>
public class ReportPeriodState
{
    public string Ticker { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Quarter { get; set; }

    /// <summary>AUTO = tải theo mùa; MANUAL = người dùng tải; FULL = quét lịch sử; PDF = số hóa từ file PDF.</summary>
    public string Kind { get; set; } = "AUTO";

    public string? FirstFetchedAt { get; set; }
    public string? LastCheckedAt { get; set; }
    public string? LastChangedAt { get; set; }
    public string LatestPeriodKnown { get; set; } = string.Empty;

    public ReportPeriod Period => new(Year, Quarter);
}

public record SyncJobRecord(
    string Preset,
    string Mode,
    string SeasonCode,
    string? StartedAt,
    string? FinishedAt,
    int TickerCount,
    int PeriodsSaved,
    string Result);


/// <summary>
/// Trạng thái lưu trữ tiến trình tải để hỗ trợ tự động tải nối tiếp khi mở lại ứng dụng.
/// </summary>
public class DownloadResumeState
{
    public bool IsInProgress { get; set; }
    public DownloadPreset Preset { get; set; }
    public string PresetName { get; set; } = string.Empty;
    public DateTime Timestamp { get; set; }
}
