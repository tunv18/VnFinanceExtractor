using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VnFinanceExtractor.Core.Domain;

/// <summary>Reporting form family, distinct from consolidated/separate scope and the fiscal period.</summary>
public enum FinancialReportingFamily
{
    Unknown = 0,
    Corporate = 1,
    CreditInstitution = 2,
    Securities = 3,
    Insurance = 4
}

public static class FinancialReportingClassifier
{
    public static readonly HashSet<string> BankTickers = new(StringComparer.OrdinalIgnoreCase)
    {
        "ACB", "BID", "CTG", "HDB", "MBB", "MSB", "OCB", "SHB", "STB", "TCB",
        "TPB", "VCB", "VIB", "VPB", "EIB", "LPB", "SSB", "NAB", "BVB", "VBB",
        "KLB", "PGB", "BAB", "NVB", "SGB", "ABB", "EVF"
    };

    public static readonly HashSet<string> SecuritiesTickers = new(StringComparer.OrdinalIgnoreCase)
    {
        "AGR", "SSI", "VND", "VCI", "HCM", "SHS", "MBS", "BSI", "CTS", "FTS",
        "VIX", "ORS", "TVS", "APG", "BVS", "EVS", "PSI", "VDS", "WSS", "APS",
        "IVS", "HBS", "ABW", "DSC", "TCI", "SBS", "VIG", "AAS", "BMS", "CSI",
        "VCK", "DSE"
    };

    public static readonly HashSet<string> InsuranceTickers = new(StringComparer.OrdinalIgnoreCase)
    {
        "BVH", "BMI", "PVI", "MIG", "BIC", "PRE", "VNR", "PTI", "BLI", "AIC", "PGI", "ABI"
    };

    public static FinancialReportingFamily DetectByTicker(string ticker)
    {
        ticker = (ticker ?? "").Trim().ToUpperInvariant();
        if (BankTickers.Contains(ticker)) return FinancialReportingFamily.CreditInstitution;
        if (SecuritiesTickers.Contains(ticker)) return FinancialReportingFamily.Securities;
        if (InsuranceTickers.Contains(ticker)) return FinancialReportingFamily.Insurance;
        return FinancialReportingFamily.Unknown;
    }

    private static string Normalize(string text) => new(text.Normalize(NormalizationForm.FormD)
        .Where(c => CharUnicodeInfo.GetUnicodeCategory(c) != UnicodeCategory.NonSpacingMark)
        .Select(c => c == 'đ' ? 'd' : c == 'Đ' ? 'D' : c).ToArray());

    /// <summary>Use issuer headings, form codes and explicit industry metadata, not individual investment rows.</summary>
    public static FinancialReportingFamily Detect(string headers)
    {
        string text = Normalize(headers).ToUpperInvariant();
        if (Regex.IsMatch(text, @"\b(?:TCTD|NHNN)\b|^\s*NGAN HANG\b|\bCONG TY\s+(?:(?:CO PHAN|CP|TNHH(?: MOT THANH VIEN| MTV)?|TRACH NHIEM HUU HAN(?: MOT THANH VIEN)?)\s+)?TAI CHINH\b|\bBANK(?:ING)?\b", RegexOptions.Multiline))
            return FinancialReportingFamily.CreditInstitution;
        if (Regex.IsMatch(text, @"\bCONG TY\s+(?:(?:CO PHAN|CP|TNHH(?: MOT THANH VIEN| MTV)?|TRACH NHIEM HUU HAN(?: MOT THANH VIEN)?)\s+)?CHUNG KHOAN\b|\bSECURITIES\b"))
            return FinancialReportingFamily.Securities;
        if (Regex.IsMatch(text, @"\b(?:BAO HIEM|INSURANCE)\b")) return FinancialReportingFamily.Insurance;
        if (Regex.IsMatch(text, @"\bB[.\s]*0[123][A-Z]?\s*[-–_/]\s*DN\b|\bNONFINANCIAL\b"))
            return FinancialReportingFamily.Corporate;
        return FinancialReportingFamily.Unknown;
    }

    public static bool IsSpecialized(FinancialReportingFamily family)
        => family is FinancialReportingFamily.CreditInstitution or FinancialReportingFamily.Securities or FinancialReportingFamily.Insurance;

    public static string Label(FinancialReportingFamily family) => family switch
    {
        FinancialReportingFamily.Corporate => "Doanh nghiệp phi tài chính",
        FinancialReportingFamily.CreditInstitution => "Ngân hàng / tổ chức tín dụng",
        FinancialReportingFamily.Securities => "Chứng khoán",
        FinancialReportingFamily.Insurance => "Bảo hiểm",
        _ => "Chưa xác định biểu mẫu"
    };
}
