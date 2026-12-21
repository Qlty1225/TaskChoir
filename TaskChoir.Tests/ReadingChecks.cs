using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static Session ReadableExample(IReadOnlyList<Agent> agents, bool longText = true)
    {
        var run = Conductor.Create("核对订单与配送费用", ExampleFolder("Orders"), Flow.Parallel, 2,
            [new("alpha"), new("beta")], "alpha", agents, true, HistoryMode.Encrypted);
        var prefix = string.Concat(Enumerable.Repeat(new string('A', 97) + "\r\n", 122));
        run.Parts[0].Answer = (longText ? prefix[..(TextLimits.Page - 3)] : "") + "ORD-42  价格清单\r\n商品合计 129.00 元。\r\n😀 数量 3 件。";
        run.Parts[1].Answer = "按金额满百免邮。快递费用为 0.00 元。\nord-42  已经达到包邮门槛。";
        run.Parts[2].Answer = "应付总额为 129.00 元，已包含运费。\r\n\r\n" +
            "1. 商品小计 43 × 3 = 129.00 元。\r\n2. 金额满百免邮，运费为 0 元。\r\n\r\n订单号 ORD-42，建议核对账单和收货地址。";
        foreach (var part in run.Parts) { part.Status = Step.Done; part.Millis = 1833; }
        return run;
    }

    private static async Task TestReading()
    {
        var previous = Zh;
        try
        {
            Zh = true;
            TestAnswerSearch();
            await TestReaderViews();
            await TestReaderBlindness();
            await TestReorder();
        }
        finally { Zh = previous; }
    }

    private static void TestAnswerSearch()
    {
        var run = ReadableExample(Voters());
        var reader = AnswerReader.Open(run)!;
        Check(reader.Items.Length == 3 && reader.Items[0].Part.Phase == Phase.Synthesis && reader.Items[1].Part == run.Parts[0],
            "synthesis comes first and independent replies keep their order");
        var matches = reader.Search("oRd-42");
        Check(matches.Count == 3 && matches.At(1) == (1, TextLimits.Page - 3) &&
            matches.At(-1).Section == 2 && matches.At(3) == matches.At(0), "literal case-insensitive answer search wraps both ways");
        var frame = reader.Items[1].Window(matches.At(1).Offset, matches.Length);
        Check(frame.Index == 0 && frame.Length == TextLimits.Page + 3 && run.Parts[0].Answer.Substring(frame.Start, frame.Length).EndsWith("ORD-42"),
            "cross-segment matches can be fully highlighted without inserting a separator");
        Check(reader.Search("ord-42", 2).Count == 1 && reader.Search(".*").Count == 0 &&
            reader.Search("😀").Count == 1 && reader.Search("\ud83d").Count == 0 && reader.Search("").Count == 0,
            "current-reply scope, literal metacharacters, emoji and empty queries");
        run.Parts[0].Answer = "changed after opening";
        Check(reader.Search("ORD-42").Count == 3 && reader.Items[1].Text.EndsWith("3 件。"), "a reader holds stable text while the queue can advance");
        run.Parts[2].Status = Step.Failed;
        run.Parts[1].Status = Step.Waiting;
        Check(AnswerReader.Open(run)?.Items.Single().Part == run.Parts[0], "incomplete answers are excluded");
        run.Parts[0].Answer = "";
        Check(AnswerReader.Open(run) == null && AnswerReader.Open(Conductor.ConnectionCheck(Voters(), sandbox, HistoryMode.Plain, 2)) == null,
            "no empty reader or probe result is offered");
        var agents = Enumerable.Range(1, 6).Select(i => A("size" + i)).ToList();
        var large = Conductor.Create("stress", sandbox, Flow.Review, 6, agents.Select(a => new Seat(a.Id)).ToList(),
            "size1", agents, true);
        foreach (var p in large.Parts) { p.Answer = new string('a', TextLimits.Answer); p.Status = Step.Done; }
        var elapsed = Stopwatch.StartNew();
        var all = AnswerReader.Open(large)!.Search("a");
        elapsed.Stop();
        Check(all.Count == 13 * TextLimits.Answer && all.At(-1) == (12, TextLimits.Answer - 1) &&
            all.AtOrAfter(6, 1333) == 6 * TextLimits.Answer + 1333, "all 2,340,000 matches are navigable without rendering a giant answer");
        Console.WriteLine($"Search: {all.Count} matches / {elapsed.Elapsed.TotalMilliseconds:0.0} ms, one offline synthetic sample.");
    }

    private static async Task TestReaderViews()
    {
        var store = new Store(Path.Combine(sandbox, "reader ui"));
        var settings = new Settings { Chinese = true, WorkingFolder = ExampleFolder("Orders"), Agents = Voters() };
        var run = ReadableExample(settings.Agents);
        store.Write(run);
        var path = Path.Combine(store.History, run.Id + ".json");
        var original = File.ReadAllBytes(path);
        string? copied = null;
        var file = Path.Combine(store.Workspace, "单份答复.md");
        var fake = new Fixture();
        var shell = new Workbench(store, settings, fake)
        {
            SelectReplyPath = _ => file,
            CopyReplyText = value => copied = value
        };
        var ui = new DesktopView(() => shell);
        TextBox Body() => Walk<TextBox>(shell).Single(t => t.Name == "ReadingText");
        TextBox Query() => Walk<TextBox>(shell).Single(t => t.Name == "ReplyQuery");
        ComboBox Source() => Walk<ComboBox>(shell).Single(t => t.Name == "ReadingSource");
        TextBox Preview() => Walk<TextBox>(shell).Single(t => t.Name == "SingleReplyPreview");
        await ui.Layout();
        await ui.Press(run.Title);
        Check(ui.Text("阅读汇总") && ui.Text("3 / 3 已完成") && ui.Text("查找答复"), "completed work offers a direct summary and cross-member search");
        await ui.Shot("result-overview-zh", 1280, 818);
        await ui.Press("复制汇总");
        Check(copied == run.Parts[2].Answer, "summary copy uses only the synthesis body via a private test sink");
        await ui.Press("阅读汇总");
        Check(Source().Items.Count == 3 && Body().Text == run.Parts[2].Answer && Body().IsReadOnly, "focused reading opens on the synthesis with selectable plain text");
        Query().Text = "ord-42"; await ui.Layout();
        Check(ui.Text("1 / 3") && Body().SelectedText == "ORD-42", "typing selects the first occurrence across all replies");
        await ui.Shot("reader-zh", 1280, 810);
        await ui.Press("下一处匹配");
        Check(Source().SelectedIndex == 1 && Body().SelectedText == "ORD-42" && Body().Text.Length == 12003, "WPF highlights the entire cross-boundary match");
        await ui.Press("复制整份");
        Check(copied == run.Parts[0].Answer && copied.Length > Body().Text.Length, "copy reply includes every segment exactly once");
        await ui.Press("下一段");
        Check(ui.Text("第 2/2 段") && Body().Text.Contains("😀") && Body().SelectionLength == 0, "segment navigation preserves unicode and clears the old selection");
        await ui.Press("下一处匹配");
        Check(Source().SelectedIndex == 2 && Body().SelectedText == "ord-42", "next occurrence follows the current position after manual paging");
        var only = Walk<CheckBox>(shell).Single(t => AutomationProperties.GetAutomationId(t) == "SingleReply");
        only.IsChecked = true;
        only.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
        await ui.Layout();
        Check(ui.Text("1 / 1") && Body().SelectedText == "ord-42", "reply-only filtering does not jump to another member");
        Query().Text = "not-present"; await ui.Layout();
        Check(ui.Text("无匹配") && Body().SelectionLength == 0 && !ui.Buttons().Any(b => AutomationProperties.GetName(b) == "下一处匹配"),
            "no-match state disables navigation without hiding content");
        Query().Text = "快递"; await ui.Layout();
        await ui.Press("增大字号"); await ui.Press("增大字号");
        Check(Body().FontSize == 17 && Body().SelectedText == "快递", "readability controls retain search selection");
        await ui.Shot("reader-small-zh", 880, 570);
        Check(Walk<TextBlock>(shell).Single(t => t.Name == "MatchContext").Inlines.OfType<System.Windows.Documents.Run>().Any(r =>
            r.Text == "快递" && r.Background != null), "search explicitly highlights context even when the keyboard focus stays in the query");
        await ui.Press("导出这份答复");
        Check(Preview().Text == run.Parts[1].Answer && !Preview().Text.Contains(run.Title) &&
            !Preview().Text.Contains(run.Parts[0].Name), "single-answer export excludes the brief, metadata and other members");
        Preview().Text = "api_key=example-only-data"; await ui.Layout();
        Check(ui.Text("疑似包含凭据"), "sensitive export preview displays a warning");
        await ui.Press("返回阅读");
        Check(Query().Text == "快递" && Source().SelectedIndex == 2 && Body().SelectedText == "快递" && !File.Exists(file),
            "returning from export preserves the source, query and selection without writing a file");
        await ui.Press("导出这份答复");
        Preview().Text = "确认免邮。"; await ui.Press("另存为");
        await ui.Until(() => Walk<TextBox>(shell).Any(t => t.Name == "ReadingText"));
        Check(File.ReadAllBytes(file).SequenceEqual(Encoding.UTF8.GetBytes("确认免邮。")) && Body().Text == run.Parts[1].Answer &&
            original.SequenceEqual(File.ReadAllBytes(path)), "clean UTF-8 output includes only edited text and leaves the encrypted history unchanged");
        await ui.Press("定位步骤");
        await ui.Press("步骤导航");
        await ui.Shot("steps-zh", 1070, 720);
        var button = ui.Buttons().Single(b => AutomationProperties.GetAutomationId(b) == "Jump." + run.Parts[0].Id);
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent)); await ui.Layout();
        Check(ui.Buttons().Any(b => AutomationProperties.GetName(b) == "步骤导航") &&
            Walk<ScrollViewer>(shell).Any(s => s.VerticalOffset > 10), "the step navigator returns to the targeted answer card");
        await ui.Press("查找答复"); Query().Text = "收货地址"; await ui.Layout();
        await ui.Press("摘录到新草稿");
        var text = Walk<TextBox>(shell).Single(t => AutomationProperties.GetName(t) == "共同任务").Text;
        Check(text.Contains("收货地址") && !text.Contains("商品小计") && !text.Contains("快递费用") &&
            fake.Calls.IsEmpty && original.SequenceEqual(File.ReadAllBytes(path)), "selected excerpt alone is placed into a new unsent draft");
        settings.Chinese = false;
        shell = new Workbench(store, settings, fake); await ui.Layout();
        await ui.Press(run.Title); await ui.Press("Find in replies");
        Query().Text = "ord"; await ui.Shot("reader-small-en", 880, 570);
        var scope = Walk<CheckBox>(shell).Single(t => AutomationProperties.GetAutomationId(t) == "SingleReply");
        Check(scope.TranslatePoint(new Point(scope.ActualWidth, 0), shell).X <= shell.ActualWidth - 48, "compact reply filter stays within the dialog");
        await ui.Press("Clear search");
        Check(Body().SelectionLength == 0 && Query().Text == "", "clear search removes highlighted text and keeps the reader open");
    }

    private static async Task TestReaderBlindness()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "blind reader"));
        var agents = Voters();
        var run = Conductor.Create("双盲检查", store.Workspace, Flow.Parallel, 2, [new("alpha"), new("beta")], "", agents, true, HistoryMode.Encrypted);
        UserFeedback.Prepare(run);
        await new Conductor(AnswerFixture(), TimeSpan.FromMinutes(1)).Execute(run, agents);
        store.Write(run);
        var shell = new Workbench(store, new Settings { Chinese = true, Agents = agents }, new Fixture());
        var ui = new DesktopView(() => shell);
        await ui.Layout(); await ui.Press(run.Title);
        Check(AnswerReader.Open(run) == null && !ui.Text("步骤导航") && !ui.Text("查找答复") && !ui.Text("Orchid Studio") && !ui.Text("Birch Lab"),
            "pending blind review does not reveal names through reader, overview or navigation");
        UserFeedback.Reveal(run);
        Check(AnswerReader.Open(run)?.Items.Length == 2, "an explicit reveal re-enables the ordinary reader");
    }

    private static async Task TestReorder()
    {
        var store = new Store(Path.Combine(sandbox, "reorder"));
        var agent = A("seller") with { Name = "Orchid Studio" };
        var prefs = new Settings { Chinese = true, Agents = [agent], WorkingFolder = ExampleFolder("Orders") };
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var runner = new Fixture(async (req, token) =>
        {
            if (req.Original == "核对货物")
            {
                started.TrySetResult();
                await release.Task.WaitAsync(token);
            }
            return new Output("done " + req.Original);
        });
        var queue = new SessionQueue(store, runner);
        var shell = new Workbench(store, prefs, queue);
        var ui = new DesktopView(() => shell);
        Session Submit(string text, string model)
        {
            var a = agent with { Model = model, ForTask = true };
            var run = Conductor.Create(text, prefs.WorkingFolder, Flow.Parallel, 1, [new(agent.Id)], "", [a], true, HistoryMode.Encrypted);
            queue.Submit(run, [agent], WaitPolicy.From(prefs));
            return run;
        }
        try
        {
            var working = Submit("核对货物", "m1");
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5)); await ui.Layout();
            Check(ui.Text("运行 1  ·  排队 0") && ui.Text("1 进行中"), "one active task is visible even with an empty waiting list");
            await ui.Shot("progress-zh", 1240, 792);
            var second = Submit("生成发货清单", "m2");
            var third = Submit("整理报价单", "m3");
            var fourth = Submit("出具采购说明", "m4");
            await ui.Layout();
            Check(!queue.Move(working, 1) && !queue.Move(second, -1) && !queue.Move(fourth, 1) && !queue.Move(third, 3),
                "only adjacent waiting sessions may move and the active job is immutable");
            await ui.Press("成员与连接");
            Check(ui.Text("回到运行任务") && ui.Text("运行 1  ·  排队 3"), "the live indicator and return action follow navigation");
            await ui.Press("回到运行任务"); await ui.Press("查看队列");
            await ui.Press("推后一位");
            Check(queue.Pending.SequenceEqual([third, second, fourth]) && queue.Active == working && runner.Calls.Count == 1,
                "reordering a waiting session never interrupts or resubmits the active job");
            await ui.Shot("reorder-zh", 1176, 848);
            await ui.Shot("reorder-small-zh", 880, 570);
            Check(queue.Withdraw(second) && !queue.Move(second, 1) && queue.Pending.SequenceEqual([third, fourth]),
                "a stale selection cannot resurrect a withdrawn task");
            await ui.Press("关闭");
            release.TrySetResult(); await queue.Completion.WaitAsync(TimeSpan.FromSeconds(8));
            await ui.Layout();
            Check(runner.Calls.Select(r => r.Original).SequenceEqual(["核对货物", "整理报价单", "出具采购说明"]) &&
                runner.Calls.Select(r => r.Agent.Model).SequenceEqual(["m1", "m3", "m4"]) && !queue.Busy &&
                store.Load().Count == 4, "the revised order executes exactly once with each original frozen model");
        }
        finally
        {
            release.TrySetResult();
            queue.StopAll();
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        }
    }
}
