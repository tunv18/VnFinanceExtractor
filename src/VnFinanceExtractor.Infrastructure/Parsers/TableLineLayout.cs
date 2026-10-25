using System.Text;

namespace VnFinanceExtractor.Infrastructure.Parsers;

public sealed record TableWord(string Text, double Left, double Top, double Width, double Height);

/// <summary>Clusters by distance to a baseline, avoiding fixed bucket boundaries splitting one printed row.</summary>
public static class TableLineLayout
{
    public static List<string> Read(IEnumerable<TableWord> words)
    {
        var rows = new List<List<TableWord>>();
        foreach (var word in words.Where(w => w.Height > 0).OrderBy(w => w.Top + w.Height / 2))
        {
            double center = word.Top + word.Height / 2;
            var row = rows.LastOrDefault(r => Math.Abs(r.Average(w => w.Top + w.Height / 2) - center)
                <= Math.Min(r.Average(w => w.Height), word.Height) * .45);
            if (row == null) rows.Add([word]); else row.Add(word);
        }
        return rows.Select(row =>
        {
            var ordered = row.OrderBy(w => w.Left).ToArray();
            var text = new StringBuilder();
            for (int i = 0; i < ordered.Length; i++)
            {
                if (i > 0) text.Append(ordered[i].Left - ordered[i - 1].Left - ordered[i - 1].Width > ordered[i].Height * .7 ? "  " : " ");
                text.Append(ordered[i].Text);
            }
            return text.ToString();
        }).ToList();
    }
}
