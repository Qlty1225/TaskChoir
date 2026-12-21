using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestArena()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "arena"));
        var (folder, files, tests) = ProjectExample(store.Workspace);
        List<Agent> members = [A("iris") with { Name = "Iris Works", Model = "iris-21" },
            A("birch") with { Name = "Birch Lab", Model = "birch-7" },
            A("cedar") with { Name = "Cedar Studio", Model = "cedar-5" }];
        var prices = new ProjectPrices("CNY", [new("birch", 12.75m, 33.125m), new("iris", 8m, 18m), new("cedar", 10m, 50m)]);
        const string title = "修复订单价格和页面运费";
        const string partial = """{"edits":[{"path":"page.txt","old":"126","new":"120"}]}""";
        Session Make(bool repair = true, ProjectPrices? rates = null) =>
            ProjectRun.Create(title, folder, files, tests, members, 3, 30, repair, HistoryMode.Encrypted, prices: rates);
        async Task Execute(Session task, Fixture runner)
        {
            var queue = new SessionQueue(store, runner);
            ProjectRun.Authorize(task, task.Parts, true);
            queue.Submit(task, members, task.Project!.Budget);
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        }
        foreach (string raw in new[] { "-1", "1,200", "2e3", "0.000000001", "1000000001", "5.", "", "NaN" })
            Reject(() => TokenRate.Parse(raw), "rates reject malformed or out-of-range prices");
        Check(TokenRate.Parse("0") == 0 && TokenRate.Parse("0.00000001") == 0.00000001m &&
            prices.For([members[0]])!.Rates.Single().Member == "iris" && prices.For([A("other")]) == null,
            "an explicit zero is known and pricing never moves to a replacement member");
        Reject(() => Make(rates: new("CNY", [prices.Rates[0], prices.Rates[0]])), "member fees cannot be duplicated");
        Reject(() => Make(rates: new("EUR", [new("unknown", 3, 4)])), "a price cannot name a different agent");
        Reject(() => Make(rates: prices with { Currency = "?" }), "unknown currency is rejected");
        decimal? Cost(string raw)
        {
            using var doc = JsonDocument.Parse(raw);
            var receipt = CallTrace.Begin(members[0], 1, false);
            receipt.ReportCost(doc.RootElement);
            return receipt.Data.ReportedCostUsd;
        }
        Check(Cost("""{"total_cost_usd":0.00129}""") == 0.00129m && Cost("""{"total_cost_usd":0}""") == 0 &&
            Cost("""{"cost":0.5}""") == null && Cost("""{"total_cost_usd":-1}""") == null &&
            Cost("""{"total_cost_usd":1e-54}""") == null && Cost("""{"total_cost_usd":"7"}""") == null &&
            Cost("""{"total_cost_usd":1,"total_cost_usd":2}""") == null, "only a single explicit numeric USD total is accepted");
        var cliTrace = CallTrace.Begin(members[0] with { Kind = Adapter.Claude }, 1, false);
        ProcessAdapter.ParseCli(Adapter.Claude, """{"result":"done","total_cost_usd":0.021}""", cliTrace);
        Check(cliTrace.Data.ReportedCostUsd == 0.021m && cliTrace.Data.InputTokens == null, "CLI result totals are retained without inventing tokens");

        using var client = new HttpClient(new MockHttp(async message =>
        {
            string packet = await message.Content!.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(packet);
            string model = doc.RootElement.Text("model");
            string prompt = doc.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
            using var data = JsonDocument.Parse(prompt[(prompt.LastIndexOf('\n') + 1)..]);
            bool revised = data.RootElement.GetProperty("previous").ValueKind == JsonValueKind.String;
            string reply = model switch
            {
                "cedar-5" => partial,
                "iris-21" => ProjectPatches(revised),
                _ => ProjectPatches()
            };
            var answer = new { model, model_version = "2026.12-test",
                choices = new[] { new { message = new { content = reply }, finish_reason = "stop" } },
                usage = new { prompt_tokens = 1000, completion_tokens = 500, prompt_tokens_details = new { cached_tokens = 32 } } };
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(answer)) };
        }));
        var wire = new Fixture((request, token) => ApiAdapter.Run(request, token, client));
        var run = Make(rates: prices);
        await Execute(run, wire);
        var result = ProjectArena.Read(run);
        Check(run.Done && result is { Checks: 7, Ordered: true, CompareCost: true } && result.Entries.Length == 3 &&
            result.Entries.Select(e => e.Member.Id).SequenceEqual(["birch", "iris", "cedar"]) &&
            result.Entries.Select(e => e.Earned).SequenceEqual(new int?[] { 7, 6, 4 }) &&
            result.Entries.Select(e => e.Rank).SequenceEqual(new int?[] { 1, 2, 3 }),
            "three independent API payloads produce 7/7, 6/7 and 4/7, ordered by checks first");
        Check(result.Entries[0].Repair == null && result.Entries[1].Repair?.Proof is { Score: 7 } &&
            result.Entries[2].Repair?.Proof is { Score: 4 } && result.Headline(run).Contains("首轮通过 1/3") &&
            result.Headline(run).Contains("返工通过 1/2"), "only failed members revise and first scores survive both successful and failed corrections");
        Check(result.Prompt == CallFacts.Digest(wire.Calls.First().Prompt) && result.Snapshot == ProjectFiles.Key(files) &&
            result.Contract.Length == 64 && wire.Calls.Count == 5 && wire.Calls.Select(r => r.Folder).Distinct().Count() == 5 &&
            wire.Calls.All(r => !r.Prompt.Contains("33.125") && !r.Prompt.Contains("/items/0/amount") && !Directory.Exists(r.Folder)),
            "all prompts, permissions, isolated paths and confidential rates are accounted for");
        Check(result.Total is { Input: 5000, Output: 2500, Calls: 5, Cost: { Amount: 0.1333125m, Currency: "CNY", Reported: false } } &&
            result.Total.Millis == run.Parts.Sum(p => p.Millis) && result.Entries[0].First.Latest!.CachedInputTokens == 32 &&
            result.Entries[0].Initial.Cost is { Amount: 0.0293125m } && result.Entries[1].Total.Cost is { Amount: 0.034m },
            "decimal estimates reconcile all calls without double-counting cached tokens, queue time or local checks");
        string path = Path.Combine(store.History, run.Id + ".json");
        var original = File.ReadAllBytes(path);
        Session Reload() => Store.ReadSession(store.History, run.Id);
        var disk = Reload();
        var restored = ProjectArena.Read(disk);
        Check(restored.Total == result.Total && restored.Ordered && restored.Summary(disk) == result.Summary(run) &&
            Store.Report(disk).Contains("0.1333125") && !Store.Report(disk).Contains("33.125") && !File.ReadAllText(path).Contains("33.125"),
            "the encrypted price plan and metered receipts reopen reproducibly and full reports include amounts but not local rates");
        disk.Project = disk.Project! with { Prices = prices with { Currency = "USD" } };
        Reject(() => ProjectArena.Read(disk), "altering frozen currency invalidates the arena plan");
        disk = Reload();
        disk.Parts[0].Calls[0].Update(c => c with { InputTokens = 0 });
        var tampered = ProjectArena.Read(disk);
        Check(!tampered.Ordered && tampered.Total.Cost == null && tampered.Entries[0].Initial.Millis == null,
            "a changed token count invalidates the meter and prevents fee or rank claims");
        disk = Reload();
        disk.Parts[0].Calls[0].Update(c => c with { Meter = null });
        Check(ProjectArena.Read(disk) is { Ordered: false, Total.Cost: null } && ProjectRun.Valid(disk),
            "unmetered legacy results remain readable but are not ranked");
        disk = Reload();
        disk.Parts[0].Millis += 2;
        Check(!ProjectArena.Read(disk).Ordered, "a mismatched monotonic duration cannot break a tie");
        disk = Reload();
        disk.Parts[0].Calls[0].Update(c => c with { PromptDigest = new string('a', 64) });
        Reject(() => ProjectArena.Read(disk), "changed prompt digest invalidates receipt evidence");
        Check(File.ReadAllBytes(path).SequenceEqual(original), "all reads and synthetic mutations leave the real saved project byte-identical");

        var equal = Make(false, prices);
        var equalRunner = ProjectRunner(_ => ProjectPatches());
        await Execute(equal, equalRunner);
        Check(ProjectArena.Read(equal) is { Ordered: true, CompareCost: false, Total.Cost: null, Total.Input: null } &&
            equal.Parts.All(p => p.InputTokens == 200 && p.Latest!.InputTokens == null),
            "legacy Part token defaults never fill a missing receipt field or price");
        void SetSynthetic(Part step, long ms, int? input = 1000, decimal? usd = null)
        {
            step.Millis = ms;
            var updated = step.Latest! with { InputTokens = input, OutputTokens = 500, ReportedCostUsd = usd };
            step.Calls[^1].Data = updated with { Meter = ProjectMeter.Capture(equal.Project!, step, updated) };
        }
        foreach (var step in equal.Parts) SetSynthetic(step, 125);
        var tie = ProjectArena.Read(equal);
        Check(tie.Ordered && tie.CompareCost && tie.Entries[0].Member.Id == "iris" && tie.Entries[2].Member.Id == "cedar",
            "deterministic equal score and duration use known comparable cost only as the last tie-breaker");
        SetSynthetic(equal.Parts[2], 124);
        Check(ProjectArena.Read(equal).Entries[0].Member.Id == "cedar", "a strictly shorter duration comes before a lower price at the same score");
        SetSynthetic(equal.Parts[2], 125, null);
        var missing = ProjectArena.Read(equal);
        Check(!missing.CompareCost && missing.Entries.All(e => e.Rank == 1) && missing.Total is { Cost: null, Input: null, Output: 1500 },
            "one missing usage count suppresses the entire cost tie-break and only affected totals");
        SetSynthetic(equal.Parts[2], 125, usd: 0m);
        var mixed = ProjectArena.Read(equal);
        Check(!mixed.CompareCost && mixed.Total.Cost == null && mixed.Entries[2].Initial.Cost is { Reported: true, Amount: 0m, Currency: "USD" },
            "reported USD totals supersede estimates, incompatible sources are never summed or used to rank");
        foreach (var step in equal.Parts) SetSynthetic(step, 125, null, 0.0001m);
        Check(ProjectArena.Read(equal) is { CompareCost: true, Total.Cost.Amount: 0.0003m } &&
            !ProjectAmount.Comparable([new(0, "USD", false), new(1, "USD", true)]),
            "explicit compatible totals add exactly without requiring missing token counts");
        var rejected = Make(false);
        await Execute(rejected, ProjectRunner(r => r.Agent.Id == "iris" ? "I finished" : ProjectPatches()));
        var invalid = ProjectArena.Read(rejected);
        Check(invalid.Entries.Count(e => e.Rejected && e.Rank == null && e.Earned == null) == 1 &&
            invalid.Headline(rejected).Contains("2/3"), "a rejected patch is a failed submission with no fabricated case count");
        var originalAgent = members[2];
        members[2] = originalAgent with { Kind = Adapter.CustomMessages, Location = "http://127.0.0.1:1/v1/messages" };
        var crossProtocol = Make(false);
        await Execute(crossProtocol, ProjectRunner(_ => ProjectPatches()));
        Check(crossProtocol.Done && !ProjectArena.Read(crossProtocol).Ordered &&
            ProjectArena.Read(crossProtocol).Note.Contains("协议"), "different API protocols stay in roster order even with equal prompt text");
        members[2] = originalAgent;
        var incomplete = Make(false);
        var outage = ProjectRunner(r => r.Agent.Id == "iris" ? throw new HttpRequestException("offline") : ProjectPatches());
        await Execute(incomplete, outage);
        var firstPass = ProjectArena.Read(incomplete);
        Check(!firstPass.Ordered && firstPass.Headline(incomplete).Contains("首轮缺失 1") &&
            firstPass.Headline(incomplete).Contains("2/2"), "a failed transport has no file score or ranking, and its missing entry stays visible");
        var retry = incomplete.Parts[0];
        ProjectRun.Authorize(incomplete, [retry], false);
        var retryQueue = new SessionQueue(store, equalRunner);
        retryQueue.Submit(incomplete, members, incomplete.Project!.Budget, retry);
        await retryQueue.Completion.WaitAsync(TimeSpan.FromSeconds(10));
        var retried = ProjectArena.Read(incomplete);
        Check(!retried.Ordered && retried.Entries[0] is { Retried: true, Earned: null, Total.Calls: 2 } &&
            retried.Total.Calls == 4 && retried.Entries[0].First.Proof!.Passed,
            "manual retry counts both receipts and cannot convert a failed first call into a ranked win");
        await TestArenaViews(store, members, run, wire);
    }

    private static async Task TestArenaViews(Store store, List<Agent> members, Session run, Fixture wire)
    {
        var settings = new Settings { Chinese = true, Agents = members };
        var shell = new Workbench(store, settings, wire);
        var ui = new DesktopView(() => shell);
        TControl Field<TControl>(string name) where TControl : FrameworkElement => Walk<TControl>(shell).Single(c => c.Name == name);
        bool Has(string name) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == name);
        await ui.Layout();
        Walk<TextBox>(shell).First(c => c.AcceptsReturn && !c.IsReadOnly).Text = "修复订单运费并更新页面";
        await ui.Press("项目验收");
        await ui.Press("按路径添加");
        Field<TextBox>("ProjectPaths").Text = "page.txt\r\ndata/order.json";
        Field<CheckBox>("AllowEdits").IsChecked = true;
        await ui.Press("读取所选文件");
        await ui.Press("设置验收条件");
        Field<ComboBox>("ProjectTarget").SelectedIndex = 1;
        Field<TextBox>("ProjectExpected").Text = "120";
        await ui.Press("添加条件");
        await ui.Press("本次单价");
        Field<TextBox>("RateInput1").Text = "12.75";
        Field<TextBox>("RateOutput1").Text = "33.125";
        await ui.Shot("arena-rates-zh", 880, 570);
        await ui.Press("使用单价");
        Check(ui.Text("已填 1/3 人单价") && wire.Calls.Count == 5, "users can leave two rates unknown without sending any proposal");
        await ui.Press("核对发送范围");
        Check(ui.Text("核对本次单价") && wire.Calls.Count == 5, "rate review occurs before any API call");
        await ui.Press("取消");
        await ui.Press("核对发送范围"); await ui.Press("发送并验收");
        await ui.Until(() => Has("竞技场对比"));
        await ui.Press("竞技场对比");
        Check(ui.Text("估算 CNY 0.0293125") && wire.Calls.Count == 8, "a partially priced project shows the known estimate and leaves the rest missing");
        // A clean archive with the frozen trial lets the same named session
        // be opened without relying on a duplicate sidebar title.
        var uiStore = new Store(Path.Combine(sandbox, "arena-view"));
        uiStore.Write(run);
        shell = new Workbench(uiStore, settings, wire);
        await ui.Layout();
        await ui.Press(run.Title);
        await ui.Press("竞技场对比");
        await ui.Shot("arena-zh", 1050, 820);
        Check(ui.Text("首轮通过 1/3") && ui.Text("#1   Birch Lab") && ui.Text("0.1333125") && ui.Text("6/7"),
            "desktop comparison shows ordered first attempts, revised scores and recomputed totals");
        settings.Chinese = false;
        shell = new Workbench(uiStore, settings, wire);
        await ui.Layout();
        await ui.Press(run.Title); await ui.Press("Compare results");
        await ui.Shot("arena-en", 880, 570);
        Check(ui.Text("First passes 1/3") && ui.Text("Revision passes 1/2") && ui.Text("CNY 0.1333125") && wire.Calls.Count == 8,
            "compact English arena reopens without calls and preserves the original currency");
        Zh = true;
    }
}
