using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestCorrectionRules()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "corrections"));
        string file = Path.Combine(store.Root, "corrections-v1.dat");
        string folder = ExampleFolder("DesktopApp");
        const string brief = "修复语言选择器显示错误";
        const string reason = "显示了另一个选项 → 语言选择器应显示当前语言。";
        const string text = "语言选择器应显示当前语言。";
        const string literal = "caption=简体中文";
        List<Agent> agents = [A("tester") with { Name = "Orchid Studio" }];
        var settings = new Settings { Agents = agents, Chinese = true, DefaultHistoryMode = HistoryMode.Encrypted };
        var uiRunner = AnswerFixture();
        var shell = new Workbench(store, settings, uiRunner);
        var ui = new DesktopView(() => shell);
        ComboBox Picker(string id = "SidebarLanguage") =>
            Walk<ComboBox>(shell).Single(p => AutomationProperties.GetAutomationId(p) == id);
        string Caption(string id = "SidebarLanguage") =>
            Walk<TextBlock>(Picker(id)).Single(t => t.Name == "currentLanguage").Text;
        TextBox Field(string id) => Walk<TextBox>(shell).Single(c => c.Name == id);
        async Task<Session> Answer(string reply, string title, string? project = null)
        {
            var job = Conductor.Create(title, project ?? folder, Flow.Parallel, 1, [new("tester")], "", agents, true, HistoryMode.Encrypted);
            var mock = new Fixture((req, _) =>
            {
                req.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = 200 });
                req.Trace.TextReceived();
                return Task.FromResult(new Output(reply));
            });
            await new Conductor(mock, TimeSpan.FromSeconds(10)).Execute(job, agents);
            store.Write(job);
            return job;
        }

        // a2723b8 / Workbench.cs used the destination language for the label.
        static string OldLabel(bool zh) => zh ? "English" : "简体中文";
        static string Display(string selected, string caption) => $"selected={selected}\ncaption={caption}";
        await ui.Layout(880, 570);
        await ui.Press("偏好设置");
        var zhReply = Display("简体中文", Caption());
        var zhSettings = Caption("SettingsLanguage");
        Picker("SettingsLanguage").SelectedItem = "English";
        await ui.Layout(880, 570);
        var enReply = Display("English", Caption());
        var enSettings = Caption("SettingsLanguage");
        Picker().SelectedItem = "简体中文";
        await ui.Layout(880, 570);
        var old = await Answer(Display("简体中文", OldLabel(true)), brief);
        var source = old.Parts.Single();
        var original = File.ReadAllBytes(Path.Combine(store.History, old.Id + ".json"));
        var candidate = CorrectionRule.Propose(old, source, reason, CorrectionRule.Suggest(reason), RuleTest.Require, literal, true);
        Check(candidate is { Reproduced: true, Topic: "bug", Requirement: text } && !candidate.Repeats(zhReply)!.Value &&
            zhSettings == "简体中文" && Caption() == "简体中文", "archived Chinese destination label fails while both current WPF selectors pass");
        var other = candidate with { Literal = "caption=English" };
        Check(other.Repeats(Display("English", OldLabel(false))) == true && other.Repeats(enReply) == false && enSettings == "English",
            "archived English destination label fails while both rendered English controls pass");
        var review = CorrectionRule.Propose(old, source, reason, text, RuleTest.Review, "ignored", false);
        var avoid = CorrectionRule.Propose(old, source, reason, text, RuleTest.Avoid, "caption=English", true);
        Check(review is { Topic: null, Literal: "", Reproduced: null } && review.Repeats(enReply) == null &&
            avoid.Reproduced == true && avoid.Repeats("caption=english") == false &&
            CorrectionRule.Suggest("Old behavior. Instead, keep the selected value") == "keep the selected value",
            "manual rules remain untested and exact-text warnings respect case and the user's own wording");
        Reject(() => CorrectionRule.Propose(old, source, "", text, RuleTest.Review, "", true), "an empty correction cannot be stored");
        Reject(() => CorrectionRule.Propose(old, source, reason, text, RuleTest.Require, "", true), "a literal test requires a phrase");
        Check(candidate.InScope(folder.ToUpperInvariant() + @"\.", "bug") && !candidate.InScope(folder + "2", "bug") &&
            !candidate.InScope(folder, "editing") && review.InScope(folder, "editing") && !review.InScope("relative", "editing"),
            "folder normalization accepts the same project and refuses sibling, relative and mismatched task scopes");
        Reject(() => candidate.AppendTo(brief, folder + "2"), "out-of-scope projects cannot insert a saved rule");
        Reject(() => review.AppendTo(new string('x', TextLimits.Brief), folder), "adding a requirement never truncates a long draft");
        string addition = candidate.AppendTo(brief, folder);
        Check(addition.EndsWith(text) && !addition.Contains(reason) && candidate.AppendTo(addition, folder) == addition,
            "draft insertion adds only the reviewed requirement once");
        var before = new RuleBook(store);
        Check(before.Items.Count == 0 && !File.Exists(file), "preview and empty inspection create no rule book");
        shell = new Workbench(store, settings, uiRunner);
        await ui.Layout();
        await ui.Press(old.Title);
        await ui.Press("纠错规则");
        await ui.Press("新建纠错规则");
        Field("CorrectionInput").Text = reason;
        await ui.Press("提取要求");
        Walk<ComboBox>(shell).Single(c => c.Name == "RuleTest").SelectedIndex = (int)RuleTest.Require;
        Field("RuleLiteral").Text = literal;
        await ui.Shot("correction-editor-zh", 880, 570);
        await ui.Press("预览规则");
        await ui.Shot("rules-zh", 880, 570);
        Check(ui.Text("原答复重现") && ui.Text(text) && !File.Exists(file), "preview discloses original reproduction and scope without writing");
        await ui.Press("返回编辑");
        Check(Field("RuleRequirement").Text == text && Field("RuleLiteral").Text == literal, "returning from review retains the draft rule");
        await ui.Press("预览规则");
        await ui.Press("确认保存规则");
        var book = new RuleBook(store);
        var rule = book.Items.Single();
        Check(rule.Valid && rule.Enabled && rule.Origin == candidate.Origin && rule.Signature.Length == 64 &&
            original.SequenceEqual(File.ReadAllBytes(Path.Combine(store.History, old.Id + ".json"))) &&
            !Encoding.UTF8.GetString(File.ReadAllBytes(file)).Contains("DesktopApp") && uiRunner.Calls.IsEmpty,
            "Windows-protected rules survive restart and leave the original encrypted history byte-identical");
        Reject(() => before.Add(review), "stale rule editor cannot overwrite a newer file");
        Reject(() => book.Add(candidate), "a duplicate scoped rule is rejected");
        Reject(() => book.Add(review with { Topic = "future" }), "unknown task codes cannot broaden a rule to other categories");
        Check(AssignmentPlanner.Catalog().Select(s => s.Code).Distinct().Count() == AssignmentPlanner.Catalog().Count,
            "each assignment category has a distinct persistent code");
        Reject(() => RuleFindings.Record(rule, old, source, Finding.Recurred), "the reproduction itself is excluded from later recurrence");
        await ui.Press("重新编辑");
        await ui.Press("项目验收规则");
        await ui.Press("预览加入草稿");
        await ui.Press("加入草稿");
        Check(Walk<TextBox>(shell).Any(c => c.Text == addition) && uiRunner.Calls.IsEmpty,
            "a confirmed draft copy is editable and sends nothing");
        await Task.Delay(20);
        var passed = await Answer(zhReply, brief + " 复查");
        var relapse = await Answer(source.Answer, brief + " 复发");
        var excluded = await Answer(enReply, brief + " 其他语言");
        var missing = await Answer(zhReply, brief + " 待核对");
        var wrong = await Answer(source.Answer, "文稿润色");
        var elsewhere = await Answer(source.Answer, brief, folder + "2");
        RuleFindings.Record(rule, relapse, relapse.Parts[0], Finding.Recurred);
        RuleFindings.Record(rule, excluded, excluded.Parts[0], Finding.NotApplicable);
        store.Write(relapse); store.Write(excluded);
        Reject(() => RuleFindings.Record(rule, wrong, wrong.Parts[0], Finding.Recurred), "a different task type cannot receive a scoped finding");
        Reject(() => RuleFindings.Record(rule, elsewhere, elsewhere.Parts[0], Finding.Passed), "a different project cannot receive a finding");
        Reject(() => RuleFindings.Record(rule with { Stage = Phase.Review }, passed, passed.Parts[0], Finding.Passed),
            "an unrelated step is not counted");
        missing.Storage = HistoryMode.Temporary;
        Check(!CorrectionRule.MayCreate(missing, missing.Parts[0]) && !RuleFindings.Eligible(rule, missing, missing.Parts[0], "bug"),
            "temporary sessions cannot seed permanent rules or enter recurrence");
        var catalog = new HistoryCatalog(store);
        Recurrence Stats() => catalog.RuleHistory(rule)(default);
        Check(Stats() is { Passed: 0, Recurred: 1, NotApplicable: 1, Unchecked: 2 }, "text matches and missing reviews do not grant credit");
        settings.Chinese = false;
        shell = new Workbench(store, settings, uiRunner);
        await ui.Layout();
        await ui.Press(passed.Title); await ui.Press("Rules"); await ui.Press("Review rule");
        await ui.Shot("rules-review-en", 880, 570);
        await ui.Press("Passed");
        Check(Stats() is { Passed: 1, Recurred: 1, Reviewed: 2, Unchecked: 1, NotApplicable: 1, Skipped: 0 } &&
            Stats().Rate.Contains("1/2") && Stats().Rate.EndsWith("50%"), "only confirmed applicable later answers form the recurrence rate");
        var checkedRun = Store.ReadSession(store.History, passed.Id);
        var part = checkedRun.Parts.Single();
        Check(RuleFindings.Validated(rule, checkedRun, part, "bug") == Finding.Passed &&
            RuleFindings.Validated(rule with { Requirement = text + "!" }, checkedRun, part, "bug") == null &&
            !part.RuleChecks!.Value.GetRawText().Contains(rule.Requirement), "receipt-bound findings contain no correction text and expire on rule changes");
        part.Answer += "!";
        Check(RuleFindings.Validated(rule, checkedRun, part, "bug") == null, "a changed answer cannot retain a verified finding");
        part.Answer = zhReply;
        part.RuleChecks = JsonSerializer.SerializeToElement(new { FutureVersion = 2 });
        Reject(() => RuleFindings.Record(rule, checkedRun, part, null), "unknown finding formats are preserved");
        await ui.Press("Rules"); await ui.Press("Review rule"); await ui.Press("Clear finding");
        Check(Stats() is { Passed: 0, Unchecked: 2 } && new Recurrence().Rate == "—", "withdrawal clears the verdict and zero denominators stay unknown");
        await ui.Press("Settings"); await ui.Press("Manage rules"); await ui.Press("Recurrence");
        await ui.Until(() => ui.Text("Confirmed recurrence 1/1"));
        await ui.Shot("recurrence-en", 880, 570);
        Check(ui.Text("Unchecked 2") && ui.Text("Not applicable 1"), "the English recurrence panel separates unchecked and inapplicable replies");
        await ui.Press("Back to rules"); await ui.Press("Pause");
        var inactive = new RuleBook(store).Items.Single();
        Check(!inactive.Enabled && inactive.Signature == rule.Signature && Stats().Recurred == 1, "pausing preserves earlier decisions");
        Reject(() => inactive.AppendTo(brief, folder), "paused rules cannot change a draft");
        Reject(() => RuleFindings.Record(inactive, passed, passed.Parts[0], Finding.Passed), "paused rules cannot receive findings");
        await ui.Press("Resume"); await ui.Press("Delete"); await ui.Press("Delete rule");
        Check(new RuleBook(store).Items.Count == 0 && uiRunner.Calls.IsEmpty &&
            Store.ReadSession(store.History, relapse.Id).Parts[0].RuleChecks != null,
            "removal withdraws the rule without modifying past findings or calling a provider");
        File.WriteAllBytes(file, [1, 2, 3]);
        Reject(() => _ = new RuleBook(store), "a damaged rule book is rejected");
        Check(File.ReadAllBytes(file).SequenceEqual(new byte[] { 1, 2, 3 }), "failed rule reads keep the original bytes");
        Zh = true;
    }
}
