using System.Text;

namespace VnFinanceExtractor.Infrastructure.Parsers;

/// <summary>
/// Trình tạo file PDF báo cáo tài chính chuẩn mực để kiểm thử bóc tách theo Thông tư 200/2014/TT-BTC
/// </summary>
public static class SamplePdfGenerator
{
    public static async Task CreateSampleFinancialStatementPdfAsync(string outputPath)
    {
        var sb = new StringBuilder();
        sb.AppendLine("%PDF-1.4");
        sb.AppendLine("1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj");
        sb.AppendLine("2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj");
        sb.AppendLine("3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 595 842] /Contents 4 0 R /Resources << /Font << /F1 5 0 R >> >> >> endobj");
        sb.AppendLine("5 0 obj << /Type /Font /Subtype /Type1 /BaseFont /Helvetica >> endobj");

        // Nội dung trang PDF chứa bảng Cân đối kế toán chuẩn
        string streamContent = 
            "BT /F1 12 Tf 50 800 Td (CONG TY CO PHAN FPT - MA CHUNG KHOAN: FPT) Tj ET " +
            "BT /F1 14 Tf 150 770 Td (BANG CAN DOI KE TOAN) Tj ET " +
            "BT /F1 10 Tf 180 755 Td (Cho ky ke toan nam 2023 - Mau B 01 - DN) Tj ET " +
            "BT /F1 9 Tf 50 720 Td (CHITIET                              MA SO   SO CUOI NAM) Tj ET " +
            "BT /F1 9 Tf 50 700 Td (A. TAI SAN NGAN HAN                   100    42.920.000.000.000) Tj ET " +
            "BT /F1 9 Tf 50 680 Td (1. Tien va tuong duong tien           110    24.380.000.000.000) Tj ET " +
            "BT /F1 9 Tf 50 660 Td (2. Dau tu tai chinh ngan han          120     5.120.000.000.000) Tj ET " +
            "BT /F1 9 Tf 50 640 Td (3. Cac khoan phai thu ngan han        130     9.450.000.000.000) Tj ET " +
            "BT /F1 9 Tf 50 620 Td (4. Hang ton kho                       140     2.150.000.000.000) Tj ET " +
            "BT /F1 9 Tf 50 600 Td (B. TAI SAN DAI HAN                    200    19.980.000.000.000) Tj ET " +
            "BT /F1 9 Tf 50 580 Td (1. Tai san co dinh                    220    12.800.000.000.000) Tj ET " +
            "BT /F1 9 Tf 50 550 Td (TONG CONG TAI SAN (100 + 200)         270    62.900.000.000.000) Tj ET " +
            "BT /F1 9 Tf 50 520 Td (C. NO PHAI TRA                        300    27.400.000.000.000) Tj ET " +
            "BT /F1 9 Tf 50 500 Td (1. No ngan han                        310    24.600.000.000.000) Tj ET " +
            "BT /F1 9 Tf 50 480 Td (   Vay va no thue tai chinh ngan han  320    11.200.000.000.000) Tj ET " +
            "BT /F1 9 Tf 50 450 Td (D. VON CHU SO HUU                     400    35.500.000.000.000) Tj ET " +
            "BT /F1 9 Tf 50 430 Td (1. Von gop cua chu so huu             411    12.700.000.000.000) Tj ET " +
            "BT /F1 9 Tf 50 400 Td (TONG CONG NGUON VON (300 + 400)       440    62.900.000.000.000) Tj ET ";

        sb.AppendLine($"4 0 obj << /Length {streamContent.Length} >> stream");
        sb.AppendLine(streamContent);
        sb.AppendLine("endstream endobj");
        sb.AppendLine("xref");
        sb.AppendLine("0 6");
        sb.AppendLine("0000000000 65535 f ");
        sb.AppendLine("0000000010 00000 n ");
        sb.AppendLine("0000000068 00000 n ");
        sb.AppendLine("0000000125 00000 n ");
        sb.AppendLine("0000000300 00000 n ");
        sb.AppendLine("0000000240 00000 n ");
        sb.AppendLine("trailer << /Size 6 /Root 1 0 R >>");
        sb.AppendLine("startxref");
        sb.AppendLine("1200");
        sb.AppendLine("%%EOF");

        await File.WriteAllTextAsync(outputPath, sb.ToString(), Encoding.ASCII);
    }
}
