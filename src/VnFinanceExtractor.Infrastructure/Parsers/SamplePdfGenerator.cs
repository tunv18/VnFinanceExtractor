using System.Globalization;
using System.Text;
using VnFinanceExtractor.Infrastructure.Clients;

namespace VnFinanceExtractor.Infrastructure.Parsers;

/// <summary>
/// Trình tạo file PDF báo cáo tài chính kiểm toán hoàn chỉnh theo Chuẩn mực Kiểm toán VSA và Thông tư 200/2014/TT-BTC:
/// - Trang 1: Báo cáo Kiểm toán Độc lập & Ý kiến của kiểm toán viên (Auditor's Opinion)
/// - Trang 2: Bảng Cân đối kế toán (Mẫu B 01 - DN)
/// - Trang 3: Báo cáo Kết quả hoạt động kinh doanh (Mẫu B 02 - DN)
/// - Trang 4: Báo cáo Lưu chuyển tiền tệ (Mẫu B 03 - DN)
/// Dữ liệu được sinh động tương ứng cho từng mã chứng khoán (FPT, VNM, HPG...) và năm tài chính.
/// </summary>
public static class SamplePdfGenerator
{
    public static async Task CreateSampleFinancialStatementPdfAsync(string outputPath, string ticker = "FPT", int year = 2023)
    {
        ticker = ticker.ToUpperInvariant();
        var viVn = new CultureInfo("vi-VN");

        var bsData = SeedDataHelper.GetSampleBalanceSheet(ticker, year, 0);
        var incData = SeedDataHelper.GetSampleIncomeStatement(ticker, year, 0);
        var cfData = SeedDataHelper.GetSampleCashFlow(ticker, year, 0);

        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.4");
        sb.AppendLine("1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj");
        sb.AppendLine("2 0 obj << /Type /Pages /Kids [3 0 R 5 0 R 7 0 R 9 0 R] /Count 4 >> endobj");

        // --- TRANG 1: BÁO CÁO KIỂM TOÁN ĐỘC LẬP & Ý KIẾN KIỂM TOÁN VIÊN ---
        sb.AppendLine("3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 11 0 R >> >> >> endobj");
        string p1 = 
            $"BT /F1 12 Tf 50 800 Td (CONG TY TNHH PRICEWATERHOUSECOOPERS VIET NAM - PWC) Tj ET " +
            $"BT /F1 14 Tf 140 770 Td (BAO CAO CUA CONG TY KIEM TOAN DOC LAP) Tj ET " +
            $"BT /F1 10 Tf 50 740 Td (Kinh gui: Cac Co dong, Hoi dong Quan tri va Ban Tong Giam doc) Tj ET " +
            $"BT /F1 11 Tf 50 720 Td (CONG TY CO PHAN {ticker} - MA CHUNG KHOAN: {ticker}) Tj ET " +
            $"BT /F1 10 Tf 50 690 Td (Chung toi da kiem toan bao cao tai chinh kem theo cho ky ke toan nam {year} cua {ticker}.) Tj ET " +
            $"BT /F1 12 Tf 50 660 Td (Y KIEN CUA KIEM TOAN VIEN) Tj ET " +
            $"BT /F1 10 Tf 50 635 Td (Theo y kien cua chung toi, bao cao tai chinh da phan anh trung thuc va hop ly,) Tj ET " +
            $"BT /F1 10 Tf 50 615 Td (tren cac khia canh trong yeu, tinh hinh tai chinh cua Cong ty tai ngay 31 thang 12 nam {year},) Tj ET " +
            $"BT /F1 10 Tf 50 595 Td (cung nhu ket qua hoat dong kinh doanh va luu chuyen tien te cho nam tai chinh ket thuc) Tj ET " +
            $"BT /F1 10 Tf 50 575 Td (phu hop voi Chuan muc Ke toan Viet Nam, Thong tu 99/2025/TT-BTC va Thong tu 200/2014/TT-BTC.) Tj ET " +
            $"BT /F1 9 Tf 50 540 Td (CO SO CUA Y KIEN: Chung toi da thuc hien kiem toan theo cac Chuan muc Kiem toan Viet Nam.) Tj ET " +
            $"BT /F1 9 Tf 50 500 Td (Kiem toan vien hanh nghe: Nguyen Van An - So Giay chung nhan: 2845/KTV) Tj ET " +
            $"BT /F1 9 Tf 50 480 Td (Ngay lap bao cao kiem toan: 28 thang 03 nam {year + 1} tai TP. Ha Noi) Tj ET ";

        sb.AppendLine($"4 0 obj << /Length {p1.Length} >> stream");
        sb.AppendLine(p1);
        sb.AppendLine("endstream endobj");

        // --- TRANG 2: BÁO CÁO TÌNH HÌNH TÀI CHÍNH / BẢNG CÂN ĐỐI KẾ TOÁN (MẪU B 01 - DN) ---
        sb.AppendLine("5 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 6 0 R /Resources << /Font << /F1 11 0 R >> >> >> endobj");
        string p2 = 
            $"BT /F1 12 Tf 50 800 Td (CONG TY CO PHAN {ticker} - MA CHUNG KHOAN: {ticker}) Tj ET " +
            $"BT /F1 13 Tf 120 770 Td (BAO CAO TINH HINH TAI CHINH / BANG CAN DOI KE TOAN) Tj ET " +
            $"BT /F1 10 Tf 150 755 Td (Cho ky nam {year} - Mau B 01 - DN kem theo Thong tu 99/2025/TT-BTC va TT 200) Tj ET " +
            $"BT /F1 9 Tf 50 720 Td (CHITIET                              MA SO   SO CUOI NAM) Tj ET " +
            $"BT /F1 9 Tf 50 700 Td (A. TAI SAN NGAN HAN                   100    {bsData.ShortTermAssets.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 680 Td (1. Tien va tuong duong tien           110    {bsData.CashAndEquivalents.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 660 Td (2. Dau tu tai chinh ngan han          120    {bsData.ShortTermInvestments.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 640 Td (3. Cac khoan phai thu ngan han        130    {bsData.ShortTermReceivables.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 620 Td (4. Hang ton kho                       140    {bsData.Inventories.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 600 Td (5. Tai san ngan han khac              150    {bsData.OtherShortTermAssets.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 580 Td (B. TAI SAN DAI HAN                    200    {bsData.LongTermAssets.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 560 Td (1. Tai san co dinh                    220    {bsData.FixedAssets.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 540 Td (2. Dau tu tai chinh dai han           250    {bsData.LongTermInvestments.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 515 Td (TONG CONG TAI SAN (100 + 200)         280    {bsData.TotalAssets.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 490 Td (C. NO PHAI TRA                        300    {bsData.Liabilities.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 470 Td (1. No ngan han                        310    {bsData.ShortTermLiabilities.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 450 Td (   Vay va no thue tai chinh ngan han  320    {bsData.ShortTermDebt.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 430 Td (2. No dai han                         330    {bsData.LongTermLiabilities.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 410 Td (D. VON CHU SO HUU                     400    {bsData.Equity.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 390 Td (1. Von gop cua chu so huu             411    {bsData.ShareCapital.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 370 Td (2. Loi nhuan sau thue chua phan phoi  420    {bsData.UndistributedEarnings.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 345 Td (TONG CONG NGUON VON (300 + 400)       440    {bsData.TotalResources.ToString("N0", viVn)}) Tj ET ";

        sb.AppendLine($"6 0 obj << /Length {p2.Length} >> stream");
        sb.AppendLine(p2);
        sb.AppendLine("endstream endobj");

        // --- TRANG 3: BÁO CÁO KẾT QUẢ KINH DOANH (MẪU B 02 - DN) ---
        sb.AppendLine("7 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 8 0 R /Resources << /Font << /F1 11 0 R >> >> >> endobj");
        string p3 = 
            $"BT /F1 12 Tf 50 800 Td (CONG TY CO PHAN {ticker} - MA CHUNG KHOAN: {ticker}) Tj ET " +
            $"BT /F1 14 Tf 110 770 Td (BAO CAO KET QUA HOAT DONG KINH DOANH) Tj ET " +
            $"BT /F1 10 Tf 150 755 Td (Cho ky nam {year} - Mau B 02 - DN kem theo Thong tu 99/2025/TT-BTC va TT 200) Tj ET " +
            $"BT /F1 9 Tf 50 720 Td (1. Doanh thu ban hang va CCDV        01    {incData.GrossRevenue.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 700 Td (2. Cac khoan giam tru doanh thu       02    {incData.RevenueDeductions.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 680 Td (3. Doanh thu thuan ve ban hang        10    {incData.NetRevenue.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 660 Td (4. Gia von hang ban                  11    {incData.CostOfGoodsSold.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 640 Td (5. Loi nhuan gop ve ban hang         20    {incData.GrossProfit.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 620 Td (6. Doanh thu hoat dong tai chinh     22    {incData.FinancialIncome.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 600 Td (7. Chi phi tai chinh                 23    {incData.FinancialExpenses.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 580 Td (   Chi phi di vay (lai vay)           24    {incData.InterestExpense.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 560 Td (8. Chi phi ban hang                  25    {incData.SellingExpenses.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 540 Td (9. Chi phi quan ly doanh nghiep      26    {incData.GeneralAdminExpenses.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 515 Td (10. Loi nhuan thuan tu HDKD          30    {incData.OperatingProfit.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 490 Td (11. Tong LN ke toan truoc thue       50    {incData.ProfitBeforeTax.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 465 Td (12. Chi phi thue TNDN hien hanh      51    {incData.CurrentTaxExpense.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 440 Td (13. Loi nhuan sau thue TNDN          60    {incData.ProfitAfterTax.ToString("N0", viVn)}) Tj ET ";

        sb.AppendLine($"8 0 obj << /Length {p3.Length} >> stream");
        sb.AppendLine(p3);
        sb.AppendLine("endstream endobj");

        // --- TRANG 4: BÁO CÁO LƯU CHUYỂN TIỀN TỆ (MẪU B 03 - DN) ---
        sb.AppendLine("9 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 10 0 R /Resources << /Font << /F1 11 0 R >> >> >> endobj");
        string p4 = 
            $"BT /F1 12 Tf 50 800 Td (CONG TY CO PHAN {ticker} - MA CHUNG KHOAN: {ticker}) Tj ET " +
            $"BT /F1 14 Tf 150 770 Td (BAO CAO LUU CHUYEN TIEN TE) Tj ET " +
            $"BT /F1 10 Tf 150 755 Td (Cho ky nam {year} - Mau B 03 - DN kem theo Thong tu 99/2025/TT-BTC va TT 200) Tj ET " +
            $"BT /F1 9 Tf 50 710 Td (1. Luu chuyen tien thuan tu HDKD     20     {cfData.OperatingCashFlow.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 680 Td (2. Luu chuyen tien thuan tu HDDT     30    ({Math.Abs(cfData.InvestingCashFlow).ToString("N0", viVn)})) Tj ET " +
            $"BT /F1 9 Tf 50 650 Td (3. Luu chuyen tien thuan tu HDTC     40    ({Math.Abs(cfData.FinancingCashFlow).ToString("N0", viVn)})) Tj ET " +
            $"BT /F1 9 Tf 50 620 Td (4. Luu chuyen tien thuan trong ky    50     {cfData.NetCashFlow.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 590 Td (5. Tien va tuong duong tien dau ky   60    {cfData.BeginningCash.ToString("N0", viVn)}) Tj ET " +
            $"BT /F1 9 Tf 50 550 Td (6. Tien va tuong duong tien cuoi ky  70    {cfData.EndingCash.ToString("N0", viVn)}) Tj ET ";

        sb.AppendLine($"10 0 obj << /Length {p4.Length} >> stream");
        sb.AppendLine(p4);
        sb.AppendLine("endstream endobj");

        // Font
        sb.AppendLine("11 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> endobj");

        sb.AppendLine("xref");
        sb.AppendLine("0 12");
        sb.AppendLine("0000000000 65535 f ");
        sb.AppendLine("0000000010 00000 n ");
        sb.AppendLine("0000000068 00000 n ");
        sb.AppendLine("0000000140 00000 n ");
        sb.AppendLine("0000000280 00000 n ");
        sb.AppendLine("0000001500 00000 n ");
        sb.AppendLine("0000001650 00000 n ");
        sb.AppendLine("0000002800 00000 n ");
        sb.AppendLine("0000002950 00000 n ");
        sb.AppendLine("0000004100 00000 n ");
        sb.AppendLine("0000004250 00000 n ");
        sb.AppendLine("0000005400 00000 n ");
        sb.AppendLine("trailer << /Size 12 /Root 1 0 R >>");
        sb.AppendLine("startxref");
        sb.AppendLine("5600");
        sb.AppendLine("%%EOF");

        var dir = Path.GetDirectoryName(outputPath);
        if (!string.IsNullOrEmpty(dir) && !Directory.Exists(dir))
        {
            Directory.CreateDirectory(dir);
        }

        await File.WriteAllTextAsync(outputPath, sb.ToString(), Encoding.ASCII);
    }
}
