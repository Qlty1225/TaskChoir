using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using static TaskChoir.Ui;

namespace TaskChoir;

// Display-only document. All model text enters WPF as literal runs. The owner
// keeps the original answer for search, reproduction, receipts and handoffs.
internal static class ReplyDocument
{
    private static readonly FontFamily Mono = new("Cascadia Mono, Consolas, Microsoft YaHei UI");

    internal static RichTextBox Create(string text, double size, double maxHeight, bool literal = false)
    {
        var view = new RichTextBox
        {
            IsReadOnly = true, IsDocumentEnabled = false, IsUndoEnabled = false, AllowDrop = false,
            IsInactiveSelectionHighlightEnabled = true, SelectionBrush = Paint("#A294F3"),
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Background = Paint(Clear), BorderThickness = new Thickness(0), Padding = new Thickness(0),
            MaxHeight = maxHeight, MinHeight = 0, FontFamily = Font
        };
        Render(view, text, size, literal);
        return view;
    }

    internal static void Render(RichTextBox view, string text, double size, bool literal = false)
    {
        view.FontSize = size;
        var doc = new FlowDocument
        {
            FontFamily = Font, FontSize = size, LineHeight = Math.Ceiling(size * 1.68),
            PagePadding = new Thickness(2, 1, 6, 1), TextAlignment = TextAlignment.Left,
            Foreground = Paint(Ink), Background = Paint(Clear)
        };
        try
        {
            if (literal) Plain();
            else if (text.Length <= 24_000 && ReplyFigure.Read(text) is { } figure)
            {
                if (figure.Before.Length > 0 && !Compose(doc, figure.Before, size)) Plain();
                else
                {
                    var image = new Image { Name = "ReportFigure", Source = figure.Image, Stretch = Stretch.Uniform,
                        MaxHeight = 580, HorizontalAlignment = HorizontalAlignment.Stretch };
                    doc.Blocks.Add(new BlockUIContainer(image) { Margin = new Thickness(0, 10, 0, 10) });
                    if (figure.After.Length > 0 && !Compose(doc, figure.After, size)) Plain();
                }
            }
            else if (!Compose(doc, text, size)) Plain();
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException or FormatException or OverflowException)
        {
            Plain();
        }
        view.Document = doc;
        void Plain()
        {
            doc.Blocks.Clear();
            doc.Blocks.Add(new Paragraph(new Run(text)) { Margin = new Thickness(0), FontFamily = literal ? Mono : Font });
        }
    }

    // The same reply may be shown in a narrow result card or the reader.
    // Keep the first column alongside each band. Clipboard, handoff and
    // export paths still use one table in the original column order.
    private static IEnumerable<PaperBlock> FitTable(PaperBlock block)
    {
        if (block.Cells is not { Length: > 0 } rows || rows[0].Length <= 6 ||
            !block.Wide && rows[0].Sum(s => s.Length) <= 40)
        {
            yield return block;
            yield break;
        }
        int fields = rows[0].Length - 1;
        int groups = (fields + 4) / 5;
        for (int i = 0; i < groups; i++)
        {
            int start = 1 + i * fields / groups;
            int end = 1 + (i + 1) * fields / groups;
            string[] Slice(string[] row) => [row[0], .. row[start..end]];
            yield return new PaperBlock(PaperKind.Table, Cells: rows.Select(Slice).ToArray())
                { Align = block.Align == null ? null : Slice(block.Align) };
        }
    }

    private const int MaxBlocks = 300;

    internal static int TableCells(string text) => PaperLayout.Read(text).SelectMany(FitTable)
        .Take(MaxBlocks).Sum(b => b.Cells?.Sum(row => row.Length) ?? 0);

    private static bool Compose(FlowDocument doc, string text, double size)
    {
        // Bound element counts as well as text size. A short page of pipes,
        // empty cells or one-character spans can otherwise dominate layout.
        if (text.Length > 24_000) return false;
        var blocks = PaperLayout.Read(text).SelectMany(FitTable).Take(MaxBlocks + 1).ToArray();
        if (blocks.Length > MaxBlocks || blocks.Sum(b => b.Cells?.Sum(row => row.Length) ?? 0) > 400)
            return false;
        int runs = 0;
        void AddText(Paragraph p, string value)
        {
            foreach (var span in PaperLayout.Spans(value))
            {
                if (++runs > 1200) return;
                var inline = new Run(span.Text);
                if (span.Strong) inline.FontWeight = FontWeights.Bold;
                if (span.Code)
                {
                    inline.FontFamily = Mono;
                    inline.Foreground = Paint("#42329C");
                    inline.Background = Paint(Tint);
                }
                p.Inlines.Add(inline);
            }
        }
        bool gap = false;
        for (int i = 0; i < blocks.Length; i++)
        {
            var b = blocks[i];
            if (b.Kind == PaperKind.Text && string.IsNullOrWhiteSpace(b.Text)) { gap = true; continue; }
            bool first = doc.Blocks.Count == 0;
            bool heading = b.Kind is PaperKind.Title or PaperKind.Section or PaperKind.Subheading;
            double top = first ? 0 : heading ? size * .85 : gap ? size * .64 : size * .18;
            gap = false;
            if (b.Cells is { Length: > 0 } rows)
            {
                var table = new Table
                {
                    CellSpacing = 0, Margin = new Thickness(0, top + 2, 0, 5),
                    BorderBrush = Paint(BorderColor), BorderThickness = new Thickness(1, 1, 0, 0)
                };
                var align = new TextAlignment[rows[0].Length];
                for (int c = 0; c < align.Length; c++)
                {
                    var column = rows.Select(r => r[c]).ToArray();
                    align[c] = b.Align?[c] switch
                    {
                        "center" => TextAlignment.Center, "right" => TextAlignment.Right, _ => TextAlignment.Left
                    };
                    double width = Math.Clamp(column.Max(s => s.Sum(ch => ch < 128 ? 1 : 2)), 9, 30);
                    table.Columns.Add(new TableColumn { Width = new GridLength(width, GridUnitType.Star) });
                }
                var group = new TableRowGroup();
                table.RowGroups.Add(group);
                for (int r = 0; r < rows.Length; r++)
                {
                    var row = new TableRow();
                    for (int c = 0; c < align.Length; c++)
                    {
                        var content = new Paragraph
                        {
                            TextAlignment = align[c], Margin = new Thickness(0), LineHeight = Math.Ceiling(size * 1.5),
                            FontWeight = r == 0 ? FontWeights.SemiBold : FontWeights.Normal,
                            Foreground = Paint(r == 0 ? "#433798" : Ink)
                        };
                        AddText(content, rows[r][c]);
                        if (runs > 1200) return false;
                        double side = align.Length > 5 ? 4 : 9;
                        row.Cells.Add(new TableCell(content)
                        {
                            Background = Paint(r == 0 ? Tint : r % 2 == 1 ? White : CanvasColor),
                            BorderBrush = Paint(BorderColor), BorderThickness = new Thickness(0, 0, 1, 1),
                            Padding = new Thickness(side, 6, side, 6)
                        });
                    }
                    group.Rows.Add(row);
                }
                doc.Blocks.Add(table);
                continue;
            }

            var p = new Paragraph { Margin = new Thickness(0, top, 0, 0) };
            if (heading)
            {
                p.FontSize = size * (b.Kind == PaperKind.Title ? 1.52 : b.Kind == PaperKind.Section ? 1.28 : 1.12);
                p.LineHeight = Math.Ceiling(p.FontSize * 1.45);
                p.FontWeight = FontWeights.Bold;
                p.Foreground = Paint(b.Kind == PaperKind.Section ? "#4739AB" : Navy);
                p.Margin = new Thickness(0, top, 0, size * .26);
            }
            else if (b.Kind == PaperKind.Rule)
            {
                p.BorderBrush = Paint(BorderColor);
                p.BorderThickness = new Thickness(0, 1, 0, 0);
                p.FontSize = 1;
                p.LineHeight = 2;
                p.Margin = new Thickness(0, top + 5, 0, 3);
            }
            else if (b.Kind == PaperKind.Code)
            {
                p.FontFamily = Mono;
                p.FontSize = size * .94;
                p.LineHeight = Math.Ceiling(size * 1.52);
                p.Background = Paint("#23283F");
                p.Foreground = Paint("#F2F5FF");
                p.Padding = new Thickness(13, 9, 13, 9);
                p.Margin = new Thickness(0, top + 2, 0, 5);
                p.Inlines.Add(new Run(b.Text));
                while (i + 1 < blocks.Length && blocks[i + 1] is { Kind: PaperKind.Code, StartsCode: false })
                {
                    p.Inlines.Add(new LineBreak());
                    p.Inlines.Add(new Run(blocks[++i].Text));
                }
            }
            else if (b.Kind == PaperKind.Equation)
            {
                p.Foreground = Paint("#343265");
                p.Background = Paint("#F5F6FC");
                p.Padding = new Thickness(11, 5, 11, 5);
            }
            else if (b.Kind == PaperKind.Quote)
            {
                p.Foreground = Paint("#474E70");
                p.Background = Paint("#F1F2FA");
                p.BorderBrush = Paint("#8F80EF");
                p.BorderThickness = new Thickness(3, 0, 0, 0);
                p.Padding = new Thickness(11, 6, 9, 6);
            }
            if (b.Kind == PaperKind.Bullet)
            {
                int spaces = b.Text.Length - b.Text.TrimStart(' ').Length;
                int n = spaces;
                while (n < b.Text.Length && char.IsAsciiDigit(b.Text[n])) n++;
                int end = Math.Min(n + 1, b.Text.Length);
                while (end < b.Text.Length && b.Text[end] is ' ' or '\t') end++;
                double indent = size * (1.28 + (n - spaces) * .52);
                p.Margin = new Thickness(indent + spaces * size * .5, top, 0, 0);
                p.TextIndent = -indent;
                p.Inlines.Add(new Run(b.Text[spaces..end]) { Foreground = Paint(Violet), FontWeight = FontWeights.SemiBold });
                AddText(p, b.Text[end..]);
            }
            else if (b.Kind is not (PaperKind.Code or PaperKind.Rule)) AddText(p, b.Text);
            if (runs > 1200) return false;
            doc.Blocks.Add(p);
        }
        return doc.Blocks.Count != 0;
    }
}
