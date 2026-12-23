using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestLayout(string? report = null)
    {
        Zh = true;
        TestReplyDocument();
        TestPaperGrammar();
        await TestRunRecovery();
        await TestIllustratedReply(report);
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "reply formatting"));
        var settings = new Settings { Chinese = true, Agents = Voters() };
        var run = Conductor.Create("对比四家门店 6 月订单量，说明差距并给出建议", store.Workspace, Flow.Parallel, 2,
            [new("alpha"), new("beta")], "alpha", settings.Agents, true, HistoryMode.Encrypted);
        foreach (var part in run.Parts) part.Status = Step.Done;
        run.Parts[0].Answer = "星河和湖畔共完成 2,310 单。";
        run.Parts[1].Answer = "青禾和云栖共完成 1,585 单。";
        const string answer = """
            # 6 月门店订单复盘

            四家门店共完成 **3,895 单**。星河店排名第一，比湖畔店多 **250 单**。

            ## 各店订单排名
            | 排名 | 门店 | 完成订单 | 环比 |
            | :--- | :--- | ---: | ---: |
            | 01 | 星河 | 1,280 | +12% |
            | 02 | 湖畔 | 1,030 | +8% |
            | 03 | 青禾 | 860 | +3% |
            | 04 | 云栖 | 725 | −4% |

            ## 下周行动
            - **云栖店**　核对周末缺货记录，确认销量下降的原因。
            - **星河店**　整理高峰排班，选取一家门店试行。

            > 演示数据。统计仅含已完成订单，已取消的订单不计入。
            """;
        run.Parts[2].Answer = answer;
        store.Write(run);
        var record = Path.Combine(store.History, run.Id + ".json");
        var original = File.ReadAllBytes(record);
        string? copied = null;
        var runner = new Fixture();
        var shell = new Workbench(store, settings, runner) { CopyReplyText = value => copied = value };
        var ui = new DesktopView(() => shell);
        TextBox Field(string name) => Walk<TextBox>(shell).Single(t => t.Name == name);
        ComboBox Style() => Walk<ComboBox>(shell).Single(t => t.Name == "OutputStyle");
        await ui.Layout();
        var task = Walk<TextBox>(shell).First(t => t.AcceptsReturn && !t.IsReadOnly);
        const string appendix = "\r\n\r\n[订单.txt]\r\n三地订单";
        task.Text = "分析订单" + appendix;
        await ui.Press("输出格式");
        Style().SelectedIndex = 1;
        await ui.Shot("layout-format", 1210, 860);
        await ui.Press("应用到任务");
        Check(task.Text.Contains("Markdown 表格") && task.Text.EndsWith(appendix), "format is visible and precedes untouched attachment");
        await ui.Press("输出格式");
        Style().SelectedIndex = 3;
        await ui.Press("应用到任务");
        Check(AgentArtwork.Requested(task.Text) && !task.Text.Contains("Markdown"), "switching to chart replaces previous prompt");
        await ui.Press("输出格式");
        Style().SelectedIndex = 4;
        await ui.Press("应用到任务");
        Check(task.Text == "分析订单" + appendix, "format can be removed without changing content");
        task.Clear();
        await ui.Press(run.Title);
        bool Table(RichTextBox view) => view.Document.Blocks.OfType<Table>().Any();
        Check(Walk<RichTextBox>(shell).Any(v => v.Name == "ReplyLayout" && Table(v)), "result card uses native table");
        await ui.Shot("layout-results", 1240, 980);
        await ui.Press("阅读汇总");
        RichTextBox Rich() => Walk<RichTextBox>(shell).Single(t => t.Name == "ReadingLayout");
        Check(Rich().Visibility == Visibility.Visible && Table(Rich()) && Field("ReadingText").Visibility == Visibility.Collapsed,
            "reading opens formatted table and keeps original");
        await ui.Shot("layout-reader", 1270, 980);
        await ui.Press("查看原文");
        Check(Field("ReadingText").Visibility == Visibility.Visible && Field("ReadingText").Text == answer, "raw view keeps original tokens");
        await ui.Press("排版阅读");
        await ui.Press("复制纯文本");
        Check(copied != null && !copied.Contains("**") && copied.Contains("星河\t1,280"), "pasteable tabular text");
        await ui.Press("复制整份");
        Check(copied == answer, "formatted reading preserves full clipboard source");
        Field("ReplyQuery").Text = "**250 单**"; await ui.Layout();
        Check(Field("ReadingText").SelectedText == "**250 单**" && Rich().Visibility == Visibility.Collapsed, "literal markup search");
        await ui.Press("清除查找");
        await ui.Press("增大字号");
        Check(Rich().FontSize == 16 && Table(Rich()) && Rich().Visibility == Visibility.Visible, "zoom rebuilds active page");
        var first = Rich().Document.Blocks.FirstBlock!;
        Rich().Selection.Select(first.ContentStart, first.ContentEnd);
        await ui.Press("摘录到新草稿");
        Check(Walk<TextBox>(shell).Any(t => t.Text.Contains("6 月门店订单复盘") && !t.Text.Contains("# 6 月")), "formatted selection to draft");
        Check(File.ReadAllBytes(record).SequenceEqual(original) && runner.Calls.IsEmpty, "view operations neither overwrite nor send");
    }
}
