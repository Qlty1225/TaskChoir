using System.Globalization;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace TaskChoir;

internal static class ReplyPresentation
{
    // Bound the work of the whole results page. Equally large replies get
    // the same treatment regardless of the order in which members finished.
    internal static Dictionary<Part, bool> TableCards(Session run)
    {
        if (run.Probe || run.Project != null) return [];
        var cells = new Dictionary<Part, int>();
        foreach (var part in run.Parts)
        {
            if (part.Status != Step.Done || part.Phase == Phase.Planning || !part.Answer.Contains('|')) continue;
            var text = part.Answer;
            int end = Math.Min(text.Length, TextLimits.Page);
            if (!TextLimits.Boundary(text, end)) end--;
            int count = ReplyDocument.TableCells(text[..end]);
            if (count > 0) cells[part] = count;
        }
        const int budget = 320;
        bool crowded = cells.Count > 1 && cells.Values.Sum() > budget;
        return cells.ToDictionary(kv => kv.Key, kv => crowded && kv.Value > budget / cells.Count);
    }

    internal static RichTextBox TablePreview(string text)
    {
        int end = Math.Min(360, text.Length);
        if (!TextLimits.Boundary(text, end)) end--;
        string shown = string.Join("\n", text[..end].ReplaceLineEndings("\n").Split('\n').Take(5));
        var view = ReplyDocument.Create(shown + "\n…", 13, 150, literal: true);
        view.Name = "ReplyLayout";
        AutomationProperties.SetName(view, Words.T("表格预览", "Table preview"));
        return view;
    }

    // Count a short reply once in its original column order. Reading a wide
    // table in bands repeats labels, and SVG source is not a text body.
    internal static int? BodyLength(string text)
    {
        if (text.Length > TextLimits.Page || text.Contains("<svg", StringComparison.OrdinalIgnoreCase)) return null;
        string plain = Plain(text);
        int count = 0;
        for (int i = 0; i < plain.Length; i += StringInfo.GetNextTextElementLength(plain.AsSpan(i)))
            if (!char.IsWhiteSpace(plain[i])) count++;
        return count;
    }

    internal static string Plain(string text)
    {
        static string Flatten(string value) => string.Concat(PaperLayout.Spans(value).Select(s => s.Text));
        static IEnumerable<string> Lines(string text)
        {
            foreach (var block in PaperLayout.Read(text))
            {
                if (block.Cells is { } rows)
                    foreach (var row in rows) yield return string.Join('\t', row.Select(Flatten));
                else yield return block.Kind == PaperKind.Code ? block.Text : Flatten(block.Text);
            }
        }
        if (ReplyFigure.Read(text) is { } figure)
            return string.Join(Environment.NewLine, Lines(figure.Before)
                .Append(Words.T("［图片］", "[Image]")).Concat(Lines(figure.After)));
        return string.Join(Environment.NewLine, Lines(text));
    }

    // Keep the pager's original text as the data source, including across
    // segment changes. Selection and layout never rewrite an agent's answer.
    internal static FrameworkElement Card(TextBox source, Func<bool>? literal = null)
    {
        var view = ReplyDocument.Create(source.Text, source.FontSize, source.MaxHeight, literal?.Invoke() == true);
        view.Name = "ReplyLayout";
        AutomationProperties.SetName(view, AutomationProperties.GetName(source));
        source.Visibility = Visibility.Collapsed;
        source.TextChanged += (_, _) =>
        {
            ReplyDocument.Render(view, source.Text, source.FontSize, literal?.Invoke() == true);
            view.ScrollToHome();
        };
        var grid = new Grid();
        grid.Children.Add(source);
        grid.Children.Add(view);
        return grid;
    }
}
