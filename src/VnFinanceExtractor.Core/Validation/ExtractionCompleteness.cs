using VnFinanceExtractor.Core.Domain;

namespace VnFinanceExtractor.Core.Validation;

public sealed record ExtractionCompleteness(bool IsComplete, int VerifiedFields, int SupportedFields, List<string> Missing, string Status)
{
    public static ExtractionCompleteness Assess(BalanceSheet? bs, IncomeStatement? income, CashFlowStatement? cash)
    {
        var missing = new List<string>();
        int verified = 0, supported = 0;
        void Check<T>(T? statement, StatementEvidence? evidence, string name) where T : class
        {
            var fields = typeof(T).GetProperties().Where(p => p.PropertyType == typeof(decimal)).ToArray();
            supported += fields.Length;
            if (statement == null) { missing.Add("Thiếu bảng " + name); return; }
            foreach (var field in fields)
                if (evidence!.Fields.Contains(field.Name) && !evidence.UnverifiedFields.Contains(field.Name)) verified++;
                else missing.Add(name + ": " + field.Name);
            if (evidence!.UnitMultiplier is not > 0) missing.Add(name + ": chưa xác minh đơn vị tiền");
            if (evidence.Scope is not ("Hợp nhất" or "Riêng lẻ")) missing.Add(name + ": chưa xác minh phạm vi");
        }
        Check(bs, bs?.Evidence, "CĐKT"); Check(income, income?.Evidence, "KQKD"); Check(cash, cash?.Evidence, "LCTT");
        if (bs != null && income != null && bs.Evidence.Scope != income.Evidence.Scope) missing.Add("CĐKT/KQKD khác phạm vi");
        if (bs != null && cash != null && bs.Evidence.Scope != cash.Evidence.Scope) missing.Add("CĐKT/LCTT khác phạm vi");
        if (bs != null && bs.Evidence.Fields.Contains(nameof(BalanceSheet.TotalAssets)) && bs.Evidence.Fields.Contains(nameof(BalanceSheet.TotalResources))
            && bs.TotalAssets != bs.TotalResources) missing.Add("Tổng tài sản và tổng nguồn vốn còn chênh lệch; cần đối chiếu PDF");
        bool complete = missing.Count == 0;
        return new(complete, verified, supported, missing,
            complete ? $"Đủ {supported} trường mô hình; cần lưu bản đối chiếu trước khi xóa PDF" : $"Đã lưu một phần: {verified}/{supported} trường; giữ PDF để đối chiếu");
    }
}
