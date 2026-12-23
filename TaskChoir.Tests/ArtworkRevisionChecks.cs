using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestArtworkRevisions(string? first = null, string? second = null)
    {
        Zh = true;
        const string brief = "将星河 1280、湖畔 1030、青禾 860、云栖 725 的 6 月订单做成门店排行图，标注模拟数据";
        const string change = "改成深色横向条形图，突出第一名，保留各店订单数";
        const string draft = "unrelated-unsent-draft";
        static string Artwork(string? file, string fill)
        {
            if (file == null) return $"<svg viewBox='0 0 1200 740'><rect fill='{fill}' width='1200' height='740'/><text x='20' y='100'>1280</text></svg>";
            if (new FileInfo(file).Length > TextLimits.Answer * 4) throw new InvalidDataException();
            return File.ReadAllText(file).Trim();
        }
        string before = Artwork(first, "#eef5fa"), after = Artwork(second, "#123456");
        var store = new Store(Path.Combine(sandbox, "artwork-revisions"));
        var agents = CoordinatorTeam();
        var chosen = agents[0] with { ForTask = true, Model = "chart-model", Effort = "medium" };
        var original = Conductor.Create(brief, store.Workspace, Flow.Parallel, 2,
            [new Seat(chosen.Id), new Seat(agents[1].Id)], "", [chosen, agents[1]], true, HistoryMode.Encrypted);
        static Fixture Replies(Func<Request, Output> answer) => new((request, _) =>
        {
            request.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = 200 });
            request.Trace.TextReceived();
            return Task.FromResult(answer(request));
        });
        async Task Submit(Session session, Fixture runner)
        {
            var queue = new SessionQueue(store, runner);
            queue.Submit(session, agents, new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(10)));
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(15));
            Check(session.Done && !session.SaveFailed, "image session is complete and stored");
        }
        await Submit(original, Replies(r => new Output(r.Agent.Id == chosen.Id ? before : "other-agent-only")));
        var snapshot = File.ReadAllBytes(Path.Combine(store.History, original.Id + ".json"));
        var edits = Replies(_ => new Output(after));
        var pending = new SessionQueue(store, edits);
        var settings = new Settings { Chinese = true, Agents = agents };
        var shell = new Workbench(store, settings, pending) { SelectArtworkPath = name => Path.Combine(store.Workspace, name) };
        var ui = new DesktopView(() => shell);
        bool Has(string label) => ui.Buttons().Any(b => AutomationProperties.GetName(b) == label);
        TextBox Entry() => Walk<TextBox>(shell).Single(b => b.Name == "ImageChanges");
        TextBox Draft() => Walk<TextBox>(shell).First(b => b.AcceptsReturn && !b.IsReadOnly);
        await ui.Layout();
        Draft().Text = draft;
        await ui.Press(original.Title);
        await ui.Press("修改这张图");
        Check(!Has("预览改图请求") && !Walk<CheckBox>(shell).Any(c => c.Name == "IncludeReference"),
            "an empty edit cannot be submitted and an SVG needs no bitmap attachment");
        Entry().Text = change;
        await ui.Shot("edit-instructions", 1150, 910);
        await ui.Press("预览改图请求");
        Check(Has("确认改图") && ui.Text(chosen.Model) && ui.Text(change) && edits.Calls.IsEmpty,
            "review shows the edit, original model and no call before confirmation");
        await ui.Press("取消");
        Check(Entry().Text == change && edits.Calls.IsEmpty && store.Load().Count == 1,
            "cancel confirmation returns to editable instructions without a submission");
        await ui.Press("预览改图请求");
        Walk<Expander>(shell).Single(e => e.Name == "PromptPreview" && e.IsEnabled).IsExpanded = true;
        await ui.Layout();
        var preview = Walk<TextBox>(shell).Single(t => t.Name == "PromptText" && t.IsEnabled).Text;
        await ui.Press("确认改图");
        await pending.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        await ui.Layout();
        var sent = edits.Calls.Single();
        Check(sent.ImageRequested && sent.Agent.Id == chosen.Id && sent.Agent.Model == chosen.Model &&
            sent.Agent.Effort == chosen.Effort && sent.Frame == null && sent.Prompt.Contains(change) &&
            sent.Prompt.Contains("1280") && !sent.Prompt.Contains("other-agent-only") && !sent.Prompt.Contains(draft) &&
            preview.ReplaceLineEndings() == sent.Prompt.ReplaceLineEndings(), "only the selected artist receives the exact approved edit");
        var updated = store.Load().Single(r => r.Id != original.Id);
        Check(updated.Storage == HistoryMode.Encrypted && updated.Repair?.Previous == before &&
            updated.Parts.Single().Answer == after && updated.Status == "图片可预览" &&
            snapshot.SequenceEqual(File.ReadAllBytes(Path.Combine(store.History, original.Id + ".json"))) &&
            !RequirementVersion.Candidate(updated), "edited image is separate, encrypted and keeps its reference intact");
        await ui.Shot("edit-result", 1280, 990);
        await ui.Press("保存 PNG");
        if (Environment.GetEnvironmentVariable("TASKCHOIR_SNAPSHOTS") is { Length: > 0 } output)
            File.Copy(Path.Combine(store.Workspace, "TaskChoir.png"), Path.Combine(output, "edit-saved.png"), true);
        await ui.Press("协作台");
        Check(Draft().Text == draft, "a revision leaves unrelated unsent work alone");
        shell = new Workbench(store, settings, pending);
        await ui.Layout();
        await ui.Press(updated.Title);
        await ui.Press("对比前后");
        await ui.Shot("edit-compare", 1360, 750);
        byte[] Viewed(string name) => NativeImage.Encode((BitmapSource)Walk<Image>(shell).Single(i => i.Name == name).Source);
        Check(Viewed("PreviousImage").SequenceEqual(NativeImage.Encode(AgentArtwork.Parse(before)!.Draw())) &&
            Viewed("CurrentImage").SequenceEqual(NativeImage.Encode(AgentArtwork.Parse(after)!.Draw())) &&
            edits.Calls.Count == 1, "compare the correct before and after pixels after reopening without another call");
        await ui.Shot("edit-compare-compact", 880, 580);
        foreach (var view in Walk<Image>(shell).Where(i => i.Name is "PreviousImage" or "CurrentImage"))
        {
            var origin = view.TranslatePoint(new System.Windows.Point(), shell);
            Check(origin.X > 0 && origin.Y > 0 && origin.X + view.ActualWidth < shell.ActualWidth &&
                origin.Y + view.ActualHeight < shell.ActualHeight && view.ActualWidth >= 300,
                "compact comparison stays inside the window");
        }
        await ui.Press("关闭");
        shell = new Workbench(store, new Settings { Chinese = false, Agents = agents }, pending);
        await ui.Layout(880, 580);
        await ui.Press(updated.Title);
        await ui.Shot("edit-result-compact-en", 880, 625);
        Check(Has("Compare versions") && Has("Edit image") && Has("Save PNG"), "English image actions remain available");
        Zh = true;
        var follow = ImageRepair.Revise(updated, updated.Parts[0], agents[0], "放大标题", false);
        Check(follow.Repair?.Previous == after && follow.Parts[0].Role == "放大标题",
            "a second edit starts from the latest drawing");
        await Submit(follow, Replies(_ => new Output("图片已保存")));
        var retry = ImageRepair.Create(follow, follow.Parts[0], agents[0]);
        Check(retry.Repair?.Previous == after && retry.Parts[0].Role == "放大标题" &&
            !Conductor.BuildPrompt(retry, retry.Parts[0]).Contains("图片已保存"),
            "when a revision produces only text, repair keeps the original reference and changes");

        var native = Conductor.Create("请做一张图", store.Workspace, Flow.Parallel, 1, [new Seat(chosen.Id)], "", [chosen], true);
        await Submit(native, Replies(_ => new Output("caption") { ImagePng = NativeImage.Encode(AgentArtwork.Parse(before)!.Draw()) }));
        shell = new Workbench(store, settings, pending);
        await ui.Layout();
        await ui.Press(native.Title);
        await ui.Press("修改这张图");
        Entry().Text = change;
        await ui.Press("预览改图请求");
        await ui.Shot("edit-pixels-review", 1160, 950);
        Check(Walk<Image>(shell).Any(i => i.Name == "ReviewedArtwork" && i.Source != null) && ui.Text("参考图"),
            "the prepared native reference is visible before approving");
        await ui.Press("取消");
        Walk<CheckBox>(shell).Single(c => c.Name == "IncludeReference").IsChecked = false;
        await ui.Press("预览改图请求");
        Check(!Walk<Image>(shell).Any(i => i.Name == "ReviewedArtwork") && ui.Text("不发送图片"),
            "opting out of pixels is visible in review");
        await ui.Press("取消");
        await ui.Press("取消");
        Check(edits.Calls.Count == 1, "neither native review sent a request");
    }
}
