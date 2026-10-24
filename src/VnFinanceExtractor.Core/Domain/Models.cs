using System.Text.Json.Serialization;

namespace VnFinanceExtractor.Core.Domain;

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
/// Bảng Cân Đối Kế Toán (Mẫu B01-DN theo Thông tư 200/2014/TT-BTC)
/// </summary>
public class BalanceSheet
{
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
    public decimal ShortTermDebt { get; set; } // Mã 320: Vay và nợ thuê tài chính ngắn hạn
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
}

/// <summary>
/// Báo Cáo Kết Quả Hoạt Động Kinh Doanh (Mẫu B02-DN theo TT 200)
/// </summary>
public class IncomeStatement
{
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
}

/// <summary>
/// Báo Cáo Lưu Chuyển Tiền Tệ (Mẫu B03-DN theo TT 200)
/// </summary>
public class CashFlowStatement
{
    public string Ticker { get; set; } = string.Empty;
    public int Year { get; set; }
    public int Quarter { get; set; }

    public decimal OperatingCashFlow { get; set; } // Mã 20: Lưu chuyển tiền thuần từ HĐKD
    public decimal InvestingCashFlow { get; set; } // Mã 30: Lưu chuyển tiền thuần từ HĐ đầu tư
    public decimal FinancingCashFlow { get; set; } // Mã 40: Lưu chuyển tiền thuần từ HĐ tài chính

    public decimal NetCashFlow { get; set; } // Mã 50: Lưu chuyển tiền thuần trong kỳ (20 + 30 + 40)
    public decimal BeginningCash { get; set; } // Mã 60: Tiền và tương đương tiền đầu kỳ
    public decimal EndingCash { get; set; } // Mã 70: Tiền và tương đương tiền cuối kỳ (50 + 60)

    public List<FinancialItem> RawItems { get; set; } = [];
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
    public decimal FinancialLeverage { get; set; } // Tổng tài sản / Vốn CSH

    // Hiệu quả hoạt động
    public decimal AssetTurnover { get; set; } // Vòng quay tổng tài sản

    // Đánh giá sức khỏe & rủi ro tài chính
    public decimal AltmanZScore { get; set; } // Chỉ số Z-Score dự báo nguy cơ phá sản
    public string FinancialHealthRating { get; set; } = "An toàn";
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
    public AuditorOpinionType OpinionType { get; set; } = AuditorOpinionType.Unmodified;
    public string OpinionTitle { get; set; } = "Chấp nhận toàn phần";    // Tiêu đề ý kiến (vd: "Chấp nhận toàn phần", "Ý kiến ngoại trừ")
    public string OpinionExcerpt { get; set; } = string.Empty;          // Trích đoạn nội dung ý kiến kiểm toán viên
    public bool HasEmphasisOfMatter { get; set; }                     // Có đoạn "Vấn đề cần nhấn mạnh" không
    public string EmphasisOfMatterText { get; set; } = string.Empty;   // Nội dung vấn đề cần nhấn mạnh (nếu có)
    public string AuditorNames { get; set; } = string.Empty;           // Kiểm toán viên hành nghề ký tên
    public string AuditDate { get; set; } = string.Empty;              // Ngày ký báo cáo kiểm toán
}

