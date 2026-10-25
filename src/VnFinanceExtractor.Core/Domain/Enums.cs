namespace VnFinanceExtractor.Core.Domain;

/// <summary>
/// Loại chu kỳ báo cáo tài chính
/// </summary>
public enum PeriodType
{
    Year = 0,
    Quarter = 1
}

/// <summary>
/// Nhóm báo cáo theo nội dung; không xác định chế độ kế toán chỉ từ tên nhóm.
/// </summary>
public enum FinancialReportType
{
    BalanceSheet = 1,      // Bảng Cân Đối Kế Toán (Mẫu B01-DN)
    IncomeStatement = 2,   // Báo Cáo Kết Quả Hoạt Động Kinh Doanh (Mẫu B02-DN)
    CashFlowDirect = 3,    // Báo Cáo Lưu Chuyển Tiền Tệ Trực Tiếp (Mẫu B03a-DN)
    CashFlowIndirect = 4,  // Báo Cáo Lưu Chuyển Tiền Tệ Gián Tiếp (Mẫu B03b-DN)
    FinancialRatio = 5     // Bộ Chỉ Số Tài Chính
}

/// <summary>
/// Phân loại ngành doanh nghiệp áp dụng mẫu biểu kế toán
/// </summary>
public enum IndustryType
{
    NonFinancial = 1, // Sản xuất, thương mại, dịch vụ; biểu mẫu có thể thay đổi theo kỳ áp dụng.
    Bank = 2,         // Ngân hàng / tổ chức tín dụng: cần mẫu và chỉ số chuyên ngành.
    Securities = 3,   // Công ty chứng khoán: cần mẫu và chỉ số chuyên ngành.
    Insurance = 4     // Công ty bảo hiểm: cần mẫu và chỉ số chuyên ngành.
}

/// <summary>
/// Trạng thái kiểm định cân đối kế toán
/// </summary>
public enum IntegrityStatus
{
    InsufficientData = 3,  // Chưa đủ bằng chứng để kiểm định
    Balanced = 0,          // Cân đối hoàn hảo (Tổng Tài sản == Tổng Nguồn vốn)
    ImbalanceWarning = 1,  // Lệch nhẹ do làm tròn số (<= 1.000 VNĐ)
    CriticalDiscrepancy = 2 // Sai lệch lớn, bất thường số liệu cần rà soát
}

/// <summary>
/// Loại ý kiến của kiểm toán viên độc lập (Chuẩn mực kiểm toán Việt Nam VSA 700, 705)
/// </summary>
public enum AuditorOpinionType
{
    Unmodified = 0, // Chấp nhận toàn phần (Clean Opinion) - Trung thực và hợp lý trên các khía cạnh trọng yếu
    Qualified = 1,  // Ý kiến ngoại trừ (Qualified Opinion) - Ngoại trừ ảnh hưởng của vấn đề...
    Adverse = 2,    // Ý kiến trái ngược (Adverse Opinion) - Không phản ánh trung thực và hợp lý
    Disclaimer = 3, // Từ chối đưa ra ý kiến (Disclaimer of Opinion) - Không thể thu thập đầy đủ bằng chứng
    Unknown = 4     // Chưa xác định / Không tìm thấy báo cáo kiểm toán
}

/// <summary>Ba chế độ tải báo cáo tài chính của phần mềm.</summary>
public enum DownloadPreset
{
    Latest8Quarters = 0, // 8 quý gần nhất (khuyên dùng)
    Latest5Years = 1,    // 5 năm gần nhất (báo cáo năm)
    FullHistory = 2,     // Toàn bộ lịch sử (Quý + Năm)
    LatestSeason = 3,    // Kỳ mới nhất đã tới hạn (dùng cho mùa BCTC)
    Recent8QAnd5Y = 4    // Cả 8 quý gần nhất và 5 năm gần nhất
}

/// <summary>
/// Kỳ báo cáo cần tải cho một mã theo từng preset.
/// </summary>
public sealed record PeriodPlan(PeriodType Kind, List<ReportPeriod> Periods, string Description);

