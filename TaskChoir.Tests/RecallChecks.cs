using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestRuleRecall()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "local-recall"));
        string folder = store.Workspace;
        List<Agent> agents = [A("tester") with { Name = "Orchid Studio" }];
        var settings = new Settings { Agents = agents, Chinese = true, DefaultHistoryMode = HistoryMode.Encrypted };
        const string task = "修复选择框错误，让语种跟随当前设置";
        const string alias = "修复顶部菜单";
        const string cue = "顶部菜单";
        const string secret = "PRIVATE NOTE";
        const string needle = "caption=简体中文";
        const string requirement = "语言选择器应显示当前语言。";
        async Task<Session> Reply(string text, string answer, HistoryMode mode = HistoryMode.Encrypted)
        {
            var run = Conductor.Create(text, folder, Flow.Parallel, 1, [new("tester")], "", agents, true, mode);
            await new Conductor(ProjectRunner(_ => answer), TimeSpan.FromSeconds(12)).Execute(run, agents);
            store.Write(run);
            return run;
        }
        var source = await Reply("修复语言选择器显示错误", "caption=English");
        var rule = CorrectionRule.Propose(source, source.Parts[0], secret + " → " + requirement, requirement, RuleTest.Require, needle, true);
        var rules = new RuleBook(store);
        rules.Add(rule);
        var old = new RuleBook(store);
        var signature = CallFacts.Digest(JsonSerializer.Serialize(new { rule.Id, rule.Folder, rule.Topic, rule.Stage,
            rule.Reason, rule.Requirement, rule.Test, rule.Literal, rule.Created, rule.Origin, rule.Reproduced, rule.Enabled }, Store.Compact));
        Check(rule.Signature == signature && old.Items.Single().Recall == null, "the original rule format and saved human signatures are backward compatible");
        RuleMatch[] Find(string brief, CorrectionRule? r = null) => RuleRecall.Find([r ?? rule], folder, brief, [Phase.Work]);
        Check(Find(task).Length == 1 && Find("Fix the locale picker").Single().Why.Contains("语言"),
            "local bilingual concepts link a differently worded brief without using the original response");
        Check(Find("修复日期选择器显示错误").Length == 0 && Find("修复下拉菜单").Length == 0 &&
            Find("修复订单\r\n\r\n[foo.txt]\r\n语言选择器").Length == 0 &&
            Find("翻译语言选择器").Length == 0 && Find(task, rule with { Enabled = false }).Length == 0,
            "single shared concepts, pasted context, wrong topics and paused rules cannot produce reminders");
        Check(Find("Fix the scheduler using order numbers", rule with { Reason = "分页页码", Requirement = "分页应核对偏移" }).Length == 0 &&
            Find("fix the offset in our paginator", rule with { Reason = "分页页码", Requirement = "分页应核对偏移" }).Length == 1 &&
            Find("修复运费金额", rule with { Reason = "订单检查", Requirement = "订单应当免邮" }).Length == 0,
            "unrelated comparisons do not substitute for a second shared concept");
        Check(Find(task, rule with { Stage = Phase.Synthesis }).Length == 0 &&
            RuleRecall.Find([rule], folder + "2", task, [Phase.Work]).Length == 0 &&
            Find(task + "\n" + requirement).Length == 0, "recall respects step, exact project and already copied requirements");
        var trigger = new RecallPreferences(true, cue + "\nLocalePicker\nAPI key", "仅文档\nEnglish", true);
        var configured = rule with { Recall = trigger };
        Check(Find(alias, configured).Single().Why.Contains("自定") && Find("Fix the locale picker", configured).Length == 1 &&
            Find("fix api_key", configured).Length == 1 && Find("fix api keyboard", configured).Length == 0 &&
            Find("fix API key for ENGLISH", configured).Length == 0 && Find(alias + "，仅文档", configured).Length == 0 &&
            Find(task, configured).Length == 0, "user-defined phrases take precedence, normalize identifiers and apply exclusions first");
        Check(Find(alias, configured with { Recall = trigger with { Suggest = false } }).Length == 0 &&
            Find("修复" + new string('的', 4120) + alias, configured).Length == 0, "opt-out and bounded lead stop reminders");
        Check(Find("修复森林温度湿度探头", rule with { Requirement = "森林温度湿度探头需要校正", Reason = secret }).Length == 1,
            "overlap in domain-specific words works outside the synonym list");
        var limited = RuleRecall.Find(Enumerable.Range(1, 25).Select(i => configured with
        { Id = Guid.NewGuid().ToString("N"), Requirement = requirement + i }).ToList(), folder, alias, [Phase.Work]);
        Check(limited.Length == 6 && RuleRecall.Apply(alias, folder, limited, [limited[1].Rule.Id, limited[2].Rule.Id])
            .Contains(limited[1].Rule.Requirement), "at most six suggestions are displayed and the user selects which requirements to copy");
        Reject(() => RuleRecall.Apply(alias, folder, limited, [rule.Id]), "an unoffered suggestion is rejected");
        Reject(() => RuleRecall.Apply(alias + new string('字', TextLimits.Brief - alias.Length), folder, limited, [limited[0].Rule.Id]),
            "over-limit additions never truncate the brief");
        Reject(() => old.Configure(rule, trigger with { Exclude = "locale_picker" }), "normalized trigger conflicts are rejected");
        Reject(() => old.Configure(rule, trigger with { Include = string.Join('\n', Enumerable.Range(10, 9)) }), "nine trigger phrases are rejected");
        Check(!trigger.Valid(RuleTest.Review) && !(trigger with { Include = "!!" }).Valid(rule.Test), "manual rules and empty punctuation cannot enable automatic tests");
        var runner = AnswerFixture();
        var shell = new Workbench(store, settings, runner);
        var ui = new DesktopView(() => shell);
        bool Has(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        TControl Field<TControl>(string name) where TControl : FrameworkElement => Walk<TControl>(shell).Single(c => c.Name == name);
        TextBox Brief() => Walk<TextBox>(shell).First(c => c.AcceptsReturn && !c.IsReadOnly);
        await ui.Layout();
        Brief().Text = task;
        await ui.Until(() => Has("查看建议"));
        await ui.Press("查看建议");
        await ui.Shot("recall-zh", 880, 570);
        Check(!Has("加入选中要求") && ui.Text(requirement) && !ui.Text(secret) && !ui.Text(needle), "the local prompt exposes the requirement and hides the correction and test phrase");
        Field<CheckBox>("SelectRecall").IsChecked = true;
        await ui.Press("加入选中要求");
        Check(Brief().Text == rule.AppendTo(task, folder) && !Brief().Text.Contains(secret) && !Brief().Text.Contains(needle) &&
            runner.Calls.IsEmpty, "confirmed suggestion appends only editable requirements without a call");
        await ui.Press("撤销加入");
        Check(Brief().Text == task, "undo restores the exact original brief");
        Brief().Text = "修复错误";
        await Task.Delay(340);
        await ui.Layout();
        Check(!Has("查看建议"), "a cancelled lookup never appears on a newer draft");
        await ui.Press("偏好设置");
        await ui.Press("管理规则");
        await ui.Press("提示与自检");
        Field<TextBox>("RecallInclude").Text = trigger.Include;
        Field<TextBox>("RecallExclude").Text = trigger.Exclude;
        Field<CheckBox>("RecallCheck").IsChecked = true;
        await ui.Shot("recall-edit-zh", 960, 700);
        await ui.Press("保存设置");
        var current = new RuleBook(store);
        var updated = current.Items.Single();
        Check(updated.Signature == signature && updated.Recall!.Check && updated.Recall.Include.Contains(cue) &&
            !Encoding.UTF8.GetString(File.ReadAllBytes(Path.Combine(store.Root, "corrections-v1.dat"))).Contains(cue), "new local preferences are protected and preserve earlier signatures");
        Reject(() => old.Configure(rule, trigger), "a stale preference edit cannot overwrite the new book");
        var a = await Reply(alias + "甲", needle);
        var b = await Reply(alias + "乙", "caption=English", HistoryMode.Plain);
        var c = await Reply(alias + "丙", "caption=English");
        var excluded = await Reply(alias + "仅文档", "caption=English");
        var temporary = await Reply(alias, "caption=English", HistoryMode.Temporary);
        var plain = Path.Combine(store.History, b.Id + ".json");
        var original = File.ReadAllBytes(plain);
        List<PhraseCheck> Inspect(Session s) => RuleRecall.Inspect(current.Items, s);
        Check(Inspect(a) is [{ Flagged: false, Human: null }] && Inspect(b) is [{ Flagged: true, Human: null }] &&
            Inspect(excluded).Count == 0 && Inspect(source).Count == 0 && Inspect(temporary).Count == 0,
            "text checks respect exclusions, temporary history, original replies and case-sensitive phrases");
        Check(RuleRecall.Inspect([updated with { Enabled = false }], b).Count == 0 && RuleRecall.Inspect([rule], b).Count == 0,
            "no automatic classification without explicit opt-in or while paused");
        List<Agent> pair = [agents.Single(), A("second")];
        var blind = Conductor.Create(alias, folder, Flow.Parallel, 2, [new("tester"), new("second")], "", pair, true, HistoryMode.Encrypted);
        UserFeedback.Prepare(blind);
        await new Conductor(ProjectRunner(r => r.Agent.Id == "tester" ? needle : "bad label"), TimeSpan.FromSeconds(12)).Execute(blind, pair);
        Check(Inspect(blind).Count == 0 && UserFeedback.CanVote(blind),
            "local checks cannot reveal authors or change the evidence during a blind ballot");
        UserFeedback.Reveal(blind);
        Check(Inspect(blind) is [{ Flagged: false }, { Flagged: true }],
            "after reveal, each matching receipt gets an independent text check");
        var review = Conductor.Create(alias, folder, Flow.Review, 2, [new("tester"), new("second")], "", pair, true, HistoryMode.Encrypted);
        await new Conductor(ProjectRunner(_ => needle), TimeSpan.FromSeconds(12)).Execute(review, pair);
        Check(review.Parts.Count == 4 && Inspect(review) is { Count: 2 } work && work.All(x => x.Reply.Phase == Phase.Work),
            "the worker rule never evaluates a peer review");
        var changed = Store.ReadSession(store.History, b.Id);
        changed.Parts[0].Answer += " changed";
        Check(Inspect(changed).Count == 0, "an altered answer cannot carry a local check");
        RuleFindings.Record(updated, c, c.Parts[0], Finding.NotApplicable);
        store.Write(c);
        Recurrence Stats() => new HistoryCatalog(store).RuleHistory(updated)(default);
        Check(Stats() is { Scanned: 3, Flagged: 2, ReviewedFlags: 1, ConfirmedFlags: 0, Reviewed: 0, Unchecked: 3 } &&
            Stats().Rate == "—", "a flag and a human exclusion cannot inflate confirmed recurrence");
        settings.Chinese = false;
        shell = new Workbench(store, settings, runner);
        await ui.Layout();
        await ui.Press(b.Title);
        await ui.Until(() => Has("Inspect checks"));
        await ui.Press("Inspect checks");
        await ui.Shot("recall-result-en", 880, 570);
        Check(ui.Text("Flagged") && ui.Text("Unchecked") && File.ReadAllBytes(plain).SequenceEqual(original) && runner.Calls.IsEmpty,
            "reopening a saved result shows a local warning without silently rewriting plain history or contacting a model");
        await ui.Press("Review rule");
        await ui.Press("Recurred");
        Check(Stats() is { Scanned: 3, Flagged: 2, ReviewedFlags: 2, ConfirmedFlags: 1, Recurred: 1, Reviewed: 1 } &&
            !File.ReadAllText(plain).Contains(secret) && !File.ReadAllText(plain).Contains(needle), "only the reviewed flag contributes to recurrence and no rule details enter history");
        await ui.Press("Settings");
        await ui.Press("Manage rules");
        await ui.Press("Recurrence");
        await ui.Until(() => ui.Text("flagged 2 of 3"));
        Check(ui.Text("Confirmed recurrence 1/1") && ui.Text("2 reviewed and 1 confirmed"), "the recurrence view shows both denominators separately");
        current.Configure(updated, trigger with { Include = "新的条件" });
        var altered = new RuleBook(store).Items.Single();
        Check(new HistoryCatalog(store).RuleHistory(altered)(default) is { Scanned: 0, Recurred: 1, NotApplicable: 1 },
            "changed triggers recompute suggestions without reclassifying a confirmed issue");

        Zh = true;
        settings.Chinese = true;
        var (root, files, _) = ProjectExample(folder);
        const string fileBrief = "修复订单价格及运费";
        var fileRule = CorrectionRule.Propose(source, source.Parts[0], "local reason", "页面请去掉旧运费", RuleTest.Avoid, "含运费", true);
        new RuleBook(store).Add(fileRule);
        Check(RuleRecall.FileCheck(fileRule, root, "bug", fileBrief, files[2]) is { Test: FileTest.Absent, Path: "page.txt" } &&
            RuleRecall.FileCheck(fileRule, root, "bug", fileBrief, files[1]) == null &&
            RuleRecall.FileCheck(fileRule, root + "2", "bug", fileBrief, files[2]) == null &&
            RuleRecall.FileCheck(fileRule with { Stage = Phase.Synthesis }, root, "bug", fileBrief, files[2]) == null,
            "file tests belong to the selected editable path and exact project, task and worker scope");
        var project = ProjectRunner(_ => ProjectPatches());
        shell = new Workbench(store, settings, project);
        await ui.Layout();
        Brief().Text = fileBrief;
        await ui.Press("项目验收");
        await ui.Press("按路径添加");
        Field<TextBox>("ProjectPaths").Text = "page.txt\r\ndata/order.json";
        Field<CheckBox>("AllowEdits").IsChecked = true;
        await ui.Press("读取所选文件");
        await ui.Press("设置验收条件");
        Field<ComboBox>("ProjectTarget").SelectedIndex = 1;
        await ui.Press("从纠错规则添加");
        Check(ui.Text("原版未通过此项") && ui.Text(fileRule.Requirement) && !ui.Text(secret), "a worker rule reproduces the original file issue before any proposal");
        await ui.Press("用于此文件");
        Check(ui.Text("原版通过 0/1 项") && project.Calls.IsEmpty, "file rule conversion is explicit and local");
        await ui.Press("核对发送范围"); await ui.Press("发送并验收");
        await ui.Until(() => Has("检查写回"));
        var result = store.Load().Single(s => s.Project != null);
        Check(result.Done && ProjectRun.Passed(result, result.Parts[0]) && result.Parts[0].Answer.Contains("含运费") &&
            RuleRecall.Inspect(new RuleBook(store).Items, result).Count == 0 && project.Calls.Count == 1 &&
            !project.Calls.Single().Prompt.Contains(fileRule.Requirement) && !project.Calls.Single().Prompt.Contains("local reason") &&
            File.ReadAllText(Path.Combine(root, "page.txt")) == PageText,
            "file checks judge the final candidate even though the raw patch mentions the bad text and no rule details are shared");
    }
}
