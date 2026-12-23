using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestArtworkRecovery()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "artwork-recovery"));
        var agents = CoordinatorTeam();
        var chosen = agents[0] with { ForTask = true, Model = "chart-model", Effort = "medium" };
        List<Agent> team = [chosen, agents[1]];
        const string goal = "对比两家门店的销量，做个排行榜的图";
        const string upstream = "worker-only-material";
        const string caption = "North 318, South 246";
        const string draft = "draft-unrelated-to-artwork";
        const string draw = "只补这张图";
        const string confirm = "确认补图";
        var source = Director.Create(goal, store.Workspace, 1, [new Seat("lead"), new Seat("prices")],
            "lead", team, HistoryMode.Encrypted, 0, true);
        int calls = 0;
        var original = new Fixture((request, _) =>
        {
            request.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = 200 });
            request.Trace.TextReceived();
            return Task.FromResult(new Output(++calls switch
            {
                1 => """{"summary":"核对销量","jobs":[{"slot":1,"task":"核对两家门店销量","after":[]}]}""",
                2 => upstream,
                3 => NoRevision,
                _ => caption + " · 图片见 ranking.png"
            }));
        });
        var queue = new SessionQueue(store, original);
        queue.Submit(source, team, new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(10)));
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        Check(source.Done && source.Status == "未收到可用图片" && calls == 4 &&
            original.Calls.Last().Prompt.Contains(upstream), "a path-only synthesis leaves an image request unresolved");
        string parent = Path.Combine(store.History, source.Id + ".json");
        var saved = File.ReadAllBytes(parent);
        bool Unchanged() => saved.SequenceEqual(File.ReadAllBytes(parent));

        const string svg = """
            <svg viewBox="0 0 1200 600">
              <rect width="1200" height="600" fill="#114477"/>
              <text x="55" y="160" font-size="44" fill="#ffffff">North 318, South 246</text>
            </svg>
            """;
        var repair = new Fixture((_, _) => Task.FromResult(new Output(svg)));
        var shell = new Workbench(store, new Settings { Chinese = true, Agents = [agents[1]] }, repair);
        var ui = new DesktopView(() => shell);
        bool Has(string label) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == label);
        TextBox Draft() => Walk<TextBox>(shell).First(b => b.AcceptsReturn && !b.IsReadOnly);
        await ui.Layout();
        await ui.Press(source.Title);
        if (Has(draw)) await ui.Press(draw);
        Check(!Has(confirm) && repair.Calls.IsEmpty && store.Load().Count == 1 && Unchanged(),
            "an unavailable coordinator cannot be silently replaced by the worker");

        var settings = new Settings { Chinese = true, Agents = agents, DefaultHistoryMode = HistoryMode.Plain };
        var pending = new SessionQueue(store, repair);
        shell = new Workbench(store, settings, pending);
        await ui.Layout();
        Draft().Text = draft;
        await ui.Press(source.Title);
        await ui.Shot("repair-missing", 1140, 880);
        Check(ui.Text("图片交付 0 / 1"), "completed replies are counted separately from visible images");
        await ui.Press(draw);
        await ui.Shot("repair-confirm", 1140, 880);
        Check(Has(confirm) && ui.Text(chosen.Model) && repair.Calls.IsEmpty && store.Load().Count == 1,
            "reviewing a repair names the original model and creates no job");
        await ui.Press("取消");
        Check(Has(draw) && repair.Calls.IsEmpty && store.Load().Count == 1 && Unchanged(),
            "cancelling an image repair leaves the original untouched and sends nothing");
        await ui.Press(draw);
        Walk<Expander>(shell).Single(e => e.Name == "PromptPreview" && e.IsEnabled).IsExpanded = true;
        await ui.Layout();
        var preview = Walk<TextBox>(shell).Single(t => t.Name == "PromptText" && t.IsEnabled).Text;
        Check(preview.Contains(caption) && !preview.Contains(upstream) && !preview.Contains(draft) && repair.Calls.IsEmpty,
            "repair preview carries only the final caption, excluding other answers and unrelated drafts");
        await ui.Press(confirm);
        await pending.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        await ui.Layout();
        var sent = repair.Calls.Single();
        Check(sent.ImageRequested && sent.Agent.Id == chosen.Id && sent.Agent.Model == chosen.Model &&
            sent.Agent.Effort == chosen.Effort && sent.Folder == source.Folder &&
            sent.Prompt.ReplaceLineEndings() == preview.ReplaceLineEndings() && sent.Trace?.Data.KeepNative == false,
            "one confirmation sends the preview once to the same agent, model, effort and working folder");
        var repaired = store.Load().Single(r => r.Id != source.Id);
        Check(repaired.Storage == HistoryMode.Encrypted && repaired.Parts.Count == 1 &&
            repaired.Status == "图片可预览" && repaired.Parts[0].Answer == svg && Unchanged() &&
            Walk<Image>(shell).Any(i => i.Name == "AgentImage" && i.Source is BitmapSource { PixelWidth: 1200 }),
            "the image appears in its own encrypted result and the original record stays byte-identical");
        await ui.Press("协作台");
        Check(Draft().Text == draft && repair.Calls.Count == 1 && agents[0].Model != chosen.Model,
            "image recovery preserves unsent work and the agent's default model");

        var parallel = Conductor.Create(goal, store.Workspace, Flow.Parallel, 2, [new("lead"), new("prices")],
            "", team, true, HistoryMode.Temporary);
        var responses = new Fixture((r, _) => Task.FromResult(new Output(r.Agent.Id == "lead" ? caption : svg)));
        await new Conductor(responses, TimeSpan.FromSeconds(10)).Execute(parallel, team);
        Check(parallel.Status == "部分图片待补" && SessionStatus.From(parallel).Included(HistoryFilter.Action),
            "a single delivered image cannot hide a missing parallel result");
        var single = ImageRepair.Create(parallel, parallel.Parts[0], agents[0]);
        Check(single.Temporary && single.Parts.Count == 1 && !single.KeepClientHistory &&
            single.Repair?.Previous == caption && single.ImageRequested, "temporary image repair has one recipient and no new retention");
        Reject(() => ImageRepair.Create(parallel, parallel.Parts[1], agents[1]), "cannot resubmit a successful image as missing");
        var changed = chosen with { Location = chosen.Location.Replace("/v1/", "/v2/") };
        Reject(() => ImageRepair.Create(parallel, parallel.Parts[0], changed), "cannot move the prior reply to a new endpoint");
        Reject(() => ImageRepair.CheckRoute(single, [changed]), "an endpoint change invalidates a reviewed repair");
        parallel.Parts[0].Answer = "changed";
        Reject(() => ImageRepair.Create(parallel, parallel.Parts[0], chosen), "cannot reuse a reply that no longer matches its receipt");
    }
}
