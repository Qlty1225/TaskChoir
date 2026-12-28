using System.IO;
using System.IO.Compression;
using System.Xml.Linq;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Threading;
using System.Windows.Controls;
using System.Windows.Documents;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestReaderBoundaries()
    {
        Zh = true;
        const string expression = "unit_price = 2 ** 3 + 5 ** 2";
        foreach (var (fence, newline, pad) in new[] { ("```", "\n", 0), ("~~~~", "\r\n", -1), ("````", "\r\n", 1) })
        {
            var store = new Store(Path.Combine(sandbox, "reader-boundary-" + (pad + 1)));
            var agents = Voters();
            var run = ReadableExample(agents, false);
            string start = fence + "python" + newline;
            string first = start + new string('x', TextLimits.Page + pad - newline.Length - start.Length) + newline;
            string code = expression + newline + "# 😀 **unchanged**" + newline;
            string source = first + code + fence + newline + "## end";
            run.Parts[^1].Answer = source;
            store.Write(run);
            var runner = new Fixture();
            var shell = new Workbench(store, new Settings { Chinese = true, Agents = agents }, runner);
            var ui = new DesktopView(() => shell);
            await ui.Layout(); await ui.Press(run.Title); await ui.Press("阅读汇总");
            TextBox Raw() => Walk<TextBox>(shell).Single(t => t.Name == "ReadingText");
            RichTextBox Layout() => Walk<RichTextBox>(shell).Single(t => t.Name == "ReadingLayout");
            string Formatted()
            {
                var block = Layout().Document.Blocks.Single();
                return new TextRange(block.ContentStart, block.ContentEnd).Text.ReplaceLineEndings("\n");
            }
            var query = Walk<TextBox>(shell).Single(t => t.Name == "ReplyQuery");
            query.Text = "xxx" + newline + "unit_price";
            await ui.Layout();
            Check(Raw().SelectedText.Contains("unit_price") && Raw().Text.Length > TextLimits.Page,
                "a match may temporarily extend a segment into the next code line");
            await ui.Press("清除查找");
            string before = Raw().Text, displayed = Formatted();
            await ui.Press("下一段");
            // With a -1 offset the "u" is on page 1. Compare all text on both pages.
            Check(before + Raw().Text == source && displayed + Formatted() == source.ReplaceLineEndings("\n"),
                $"clear search restores disjoint pages and preserves operators at offset {first.Length}");
            var p = Layout().Document.Blocks.FirstBlock!;
            Layout().Selection.Select(p.ContentStart, p.ContentEnd);
            await ui.Press("摘录到新草稿");
            var draft = Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "共同任务").Text;
            Check(draft.EndsWith(source[before.Length..], StringComparison.Ordinal) && runner.Calls.IsEmpty,
                "a formatted cross-page excerpt uses the exact original line endings, punctuation and surrogate pair");
        }
        string multi = new string('a', TextLimits.Page - 3) + "\n````js\r\n" +
            new string('b', 2 * TextLimits.Page - 7) + "😀\n```\n**literal**\n````\n" + new string('c', 2 * TextLimits.Page);
        var pages = TextLimits.Pages(multi).ToArray();
        var literal = PaperLayout.LiteralPages(multi, pages);
        Check(pages[3].Start == 3 * TextLimits.Page - 1 && literal.Take(4).All(v => v) && !literal.Skip(4).Any(v => v) &&
            string.Concat(pages.Select(p => multi.Substring(p.Start, p.Length))) == multi,
            "a split opener, shorter closing marker and split emoji preserve all fenced pages and restore styling afterwards");
    }

    private static async Task TestShortCards()
    {
        var store = new Store(Path.Combine(sandbox, "short-results"));
        var agents = Enumerable.Range(1, 6).Select(i => A("quick" + i)).ToList();
        var run = Conductor.Create("查看六份答复", store.Workspace, Flow.Parallel, 3, agents.Select(a => new Seat(a.Id)).ToList(),
            "", agents, true, HistoryMode.Encrypted);
        for (int i = 0; i < run.Parts.Count; ++i)
        {
            run.Parts[i].Answer = $"答复 {i + 1}";
            run.Parts[i].Status = Step.Done;
        }
        store.Write(run);
        var shell = new Workbench(store, new Settings { Chinese = true, Agents = agents }, new Fixture());
        var ui = new DesktopView(() => shell);
        await ui.Layout();
        var open = ui.Buttons().First(b => AutomationProperties.GetName(b) == run.Title ||
            Walk<TextBlock>(b).Any(t => t.Text == run.Title));
        RichTextBox[] Cards() => Walk<RichTextBox>(shell).Where(v => v.Name == "ReplyLayout").ToArray();
        bool OverviewReady() => ui.Buttons().Any(b => AutomationProperties.GetAutomationId(b) == "ReadAnswers");
        bool earlyTools = true;
        var firstInput = shell.Dispatcher.InvokeAsync(() =>
        {
            earlyTools = OverviewReady();
            return Cards().Length;
        }, DispatcherPriority.Input);
        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await ui.Layout();
        int initial = await firstInput.Task;
        Check(initial is > 0 and <= 2, $"a six-member short reply page accepts input after the first row (drawn {initial})");
        Check(!earlyTools && OverviewReady(), "the first replies are usable before secondary reading controls are built");
        Check(Cards().Select(c => new TextRange(c.Document.ContentStart, c.Document.ContentEnd).Text.Trim())
            .SequenceEqual(run.Parts.Select(p => p.Answer)), "short reply cards finish in member order without truncation");
    }

    private static async Task TestTableBudget()
    {
        var store = new Store(Path.Combine(sandbox, "table-budget"));
        var agents = Enumerable.Range(1, 6).Select(i => A("tab" + i)).ToList();
        var run = Conductor.Create("查看订单明细", store.Workspace, Flow.Parallel, 3, agents.Select(a => new Seat(a.Id)).ToList(),
            "", agents, true, HistoryMode.Encrypted);
        string table = "门店 | 金额 | 收入 | 订单\n---|---|---|---\n" +
            string.Join('\n', Enumerable.Range(1, 99).Select(i => $"店{i:D3} | {123+i}.00 | {321+i}.00 | {1000+i}"));
        foreach (var part in run.Parts)
        {
            part.Answer = table;
            part.Status = Step.Done;
        }
        store.Write(run);
        string copied = "";
        var shell = new Workbench(store, new Settings { Chinese = true, Agents = agents }, new Fixture()) { CopyReplyText = t => copied = t };
        var ui = new DesktopView(() => shell);
        await ui.Layout();
        var open = ui.Buttons().First(b => AutomationProperties.GetName(b) == run.Title ||
            Walk<TextBlock>(b).Any(t => t.Text == run.Title));
        var firstInput = shell.Dispatcher.InvokeAsync(() => Walk<RichTextBox>(shell)
            .Count(v => v.Name == "ReplyLayout"), DispatcherPriority.Input);
        open.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        await ui.Layout();
        Check(await firstInput.Task is > 0 and <= 2, "a crowded results page handles input after the first previews");
        var cards = Walk<RichTextBox>(shell).Where(v => v.Name == "ReplyLayout").ToArray();
        Check(cards.Length == 6 && cards.All(v => !v.Document.Blocks.OfType<Table>().Any()),
            "six large replies show bounded previews without instantiating 2400 cells");
        await ui.Press("查看完整表格");
        var view = Walk<RichTextBox>(shell).Single(v => v.Name == "ReadingLayout");
        Check(view.Document.Blocks.OfType<Table>().Single().RowGroups[0].Rows.Count == 100,
            "opening a single preview restores all table rows");
        await ui.Press("复制整份");
        Check(copied == table, "the preview budget does not truncate full copy");
        foreach (var fmt in Enum.GetValues<ReportFormat>())
        {
            string file = Path.Combine(sandbox, "table" + fmt.Suffix());
            await Task.Run(() => ReportFile.Save(file, fmt, copied));
            string result;
            if (fmt == ReportFormat.Word)
            {
                using var zip = ZipFile.OpenRead(file);
                using var doc = zip.GetEntry("word/document.xml")!.Open();
                result = XDocument.Load(doc).Root!.Value;
            }
            else result = File.ReadAllText(file);
            Check(Enumerable.Range(1, 99).All(i => result.Contains($"店{i:D3}") && result.Contains($"{1000+i}")) &&
                (fmt is ReportFormat.Html or ReportFormat.Word || result == table), $"{fmt} retains every original row");
        }
    }
}
