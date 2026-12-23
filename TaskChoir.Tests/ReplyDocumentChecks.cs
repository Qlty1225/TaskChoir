using System.Windows;
using System.Windows.Documents;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static void TestReplyDocument()
    {
        const string text = """
            # 订单报告
            ## 季度进度
            ### 方法
            按 **净收入** 计算 `estimated_total`。

            - 优先检查
            3. 核对票据
            > 以实付为准。
            ---
            | 门店 | 件数 | 评级 |
            | :--- | ---: | :---: |
            | 星河 | **1,280** | A |
            | 湖畔 | 1,030 | B |
            ```csharp
            # literal
              **keep** `ticks`
            ```
            [source](https://example.invalid/) <img src='file:ignored.svg'>
            """;
        var view = ReplyDocument.Create(text, 15, 360);
        var paragraphs = view.Document.Blocks.OfType<Paragraph>().ToArray();
        static string Read(Block block) => new TextRange(block.ContentStart, block.ContentEnd).Text;
        Check(view.IsReadOnly && !view.IsDocumentEnabled && !view.IsUndoEnabled && !view.AllowDrop &&
            view.MaxHeight == 360 && view.Name == "", "formatted replies are selectable read-only views with no interactive content");
        Check(paragraphs.Length >= 10 && Read(paragraphs[0]) == "订单报告" &&
            paragraphs[0].FontSize > paragraphs[1].FontSize && paragraphs[1].FontSize > paragraphs[2].FontSize &&
            paragraphs[2].FontSize > paragraphs[3].FontSize,
            "reply headings and body have a clear size hierarchy");
        var spans = paragraphs[3].Inlines.OfType<Run>().ToArray();
        Check(spans.Any(r => r.Text == "净收入" && r.FontWeight == FontWeights.Bold) &&
            spans.Any(r => r.Text == "estimated_total" && r.FontFamily.Source.Contains("Consolas")) &&
            !Read(paragraphs[3]).Contains("**"), "strong and inline code syntax becomes typography");
        Check(paragraphs[4].TextIndent < 0 && paragraphs[5].TextIndent < 0 && Read(paragraphs[5]).StartsWith("3.") &&
            paragraphs[6].BorderThickness.Left > 0 && paragraphs[7].BorderThickness.Top > 0,
            "bullets, explicit list numbers, quotes and separators stay distinct");
        var table = view.Document.Blocks.OfType<Table>().Single();
        var rows = table.RowGroups[0].Rows;
        Check(rows.Count == 3 && table.Columns.Count == 3 && rows[0].Cells[0].Background != rows[1].Cells[0].Background &&
            rows[1].Cells[0].Background != rows[2].Cells[0].Background &&
            rows[1].Cells[1].Blocks.FirstBlock!.TextAlignment == TextAlignment.Right &&
            rows[2].Cells[2].Blocks.FirstBlock!.TextAlignment == TextAlignment.Center &&
            Read(rows[1].Cells[1].Blocks.FirstBlock!) == "1,280",
            "formatted reply tables have aligned columns, inline formatting, a header and striped rows");
        Check(Read(paragraphs[^2]).Contains("  **keep** `ticks`") &&
            paragraphs[^2].Inlines.OfType<LineBreak>().Count() == 1 &&
            paragraphs[^2].FontFamily.Source.Contains("Consolas"), "fenced code preserves literal spaces, markup and line breaks");
        Check(Read(paragraphs[^1]).Contains("https://example.invalid/") &&
            Read(paragraphs[^1]).Contains("<img src=") && paragraphs[^1].Inlines.All(i => i is Run),
            "links and HTML stay inert literal text in formatted answers");
        ReplyDocument.Render(view, "正文 😀\nNext", 21);
        view.SelectAll();
        Check(view.Selection.Text.Contains("正文 😀") && view.Selection.Text.Contains("Next") &&
            !view.Selection.Text.Contains("订单报告") && view.Document.FontSize == 21 &&
            view.Document.Blocks.Count == 2, "changing the reply and font replaces the document and keeps selectable text");
        var single = ReplyDocument.Create("正文", 14, 300);
        single.Measure(new Size(420, double.PositiveInfinity));
        Check(single.DesiredSize.Height is > 0 and < 100, "one short reply does not consume the full available height");

        foreach (var excessive in new[]
        {
            string.Concat(Enumerable.Repeat("# 行\n", 320)),
            "| a | b |\n| --- | --- |\n" + string.Concat(Enumerable.Repeat("| a | b |\n", 230)),
            string.Concat(Enumerable.Repeat("**A** ", 710))
        })
        {
            string original = excessive + "末尾内容 😀";
            ReplyDocument.Render(view, original, 15);
            Check(view.Document.Blocks.Count == 1 && Read(view.Document.Blocks.FirstBlock!).ReplaceLineEndings() == original.ReplaceLineEndings(),
                "excessive layout complexity falls back to the complete source without clipping the tail");
        }
    }
}
