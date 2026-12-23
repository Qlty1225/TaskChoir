using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace TaskChoir;

internal static class ReplyPresentation
{
    internal static bool HasTable(string text) => text.Contains('|') &&
        PaperLayout.Read(text[..Math.Min(text.Length, TextLimits.Page)]).Take(300).Any(b => b.Kind == PaperKind.Table);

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
    internal static FrameworkElement Card(TextBox source)
    {
        var view = ReplyDocument.Create(source.Text, source.FontSize, source.MaxHeight);
        view.Name = "ReplyLayout";
        AutomationProperties.SetName(view, AutomationProperties.GetName(source));
        source.Visibility = Visibility.Collapsed;
        source.TextChanged += (_, _) =>
        {
            ReplyDocument.Render(view, source.Text, source.FontSize);
            view.ScrollToHome();
        };
        var grid = new Grid();
        grid.Children.Add(source);
        grid.Children.Add(view);
        return grid;
    }
}
