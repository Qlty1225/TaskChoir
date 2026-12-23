using System.IO;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestBlindImages()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "blind-images"));
        var agents = Voters();
        var run = Conductor.Create("做一张图", store.Workspace, Flow.Parallel, 2, [new("alpha"), new("beta")],
            "", agents, true, HistoryMode.Encrypted);
        UserFeedback.Prepare(run);
        const string svg = """
            <svg viewBox="0 0 1200 600">
              <rect width="1200" height="600" fill="#f0f0f0"/>
              <circle cx="400" cy="300" r="240" fill="#217b67"/>
            </svg>
            """;
        var png = NativeImage.Encode(AgentArtwork.Parse(svg.Replace("1200", "1400"))!.Draw());
        var fixture = new Fixture((request, _) =>
        {
            request.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = 200 });
            request.Trace.TextReceived();
            var caption = request.Agent.Name + " · " + Path.Combine(request.Folder, "private-output.png");
            return Task.FromResult(request.Agent.Id == "alpha"
                ? new Output(caption) { ImagePng = png } : new Output(caption + "\n" + svg));
        });
        await new Conductor(fixture, TimeSpan.FromSeconds(10)).Execute(run, agents);
        store.Write(run);
        var reopened = Store.ReadSession(store.History, run.Id);
        var order = UserFeedback.BallotFor(reopened)!.Order;
        var shell = new Workbench(store, new Settings { Chinese = true, Agents = agents }, fixture);
        var ui = new DesktopView(() => shell);
        await ui.Layout();
        await ui.Press(run.Title);
        bool Anonymous() => agents.All(a => !ui.Text(a.Name) && !ui.Text(a.Model)) &&
            !ui.Text(store.Workspace) && !ui.Text("private-output.png") && !ui.Text("<svg") &&
            !ui.Text("保存 PNG") && !ui.Text("保存 SVG");
        Check(UserFeedback.CanVote(reopened) && Anonymous() && ui.Text("图片本身可能带有署名") &&
            Walk<Image>(shell).Count(i => i.Name == "BlindImage") == 2,
            "blind review shows both images without captions, markup, identities or export controls");
        for (int i = 0; i < order.Length; i++)
        {
            char letter = (char)('A' + i);
            int width = reopened.Parts.Single(p => p.Id == order[i]).AgentId == "alpha" ? 1400 : 1200;
            var card = Walk<Image>(shell).Single(c => c.Name == "BlindImage" && AutomationProperties.GetName(c) == $"答复 {letter}");
            await ui.Press($"放大图片 {letter}");
            var preview = Walk<Image>(shell).Single(c => c.Name == "BlindImagePreview");
            Check(card.Source is BitmapSource image && image.PixelWidth == width && preview.Source == card.Source &&
                AutomationProperties.GetName(preview) == $"答复 {letter}" && Anonymous(),
                "anonymous full-size preview matches its assigned card " + letter);
            await ui.Press("关闭");
        }
        await ui.Press("偏好 A");
        await ui.Press("确认并揭晓");
        Check(UserFeedback.BallotFor(Store.ReadSession(store.History, run.Id))?.Chosen == order[0] &&
            fixture.Calls.Count == 2, "preview and vote preserve image order without another call");

        var parent = Store.ReadSession(store.History, run.Id);
        var edits = RequirementVersion.Edits(parent);
        edits[1] = edits[1] with { Rerun = true };
        var version = RequirementVersion.Fork(parent, parent.Text, edits, agents);
        Check(version.ImageRequested && version.Parts[0].ImagePng?.SequenceEqual(png) == true &&
            version.Parts[1].ImagePng == null && AgentArtwork.ExpectsImage(version, version.Parts[1]) &&
            RequirementVersion.Read(version) is { Reused: 1 } plan && RequirementVersion.Parent(store, version, plan).Id == parent.Id,
            "reuse includes image pixels while a rerun keeps the drawing requirement");
        version.Parts[0].ImagePng![^1] ^= 1;
        Check(RequirementVersion.Read(version) == null && parent.Parts[0].ImagePng!.SequenceEqual(png),
            "version validation detects image changes with an unchanged caption");
        parent.Parts[0].ImagePng![^1] ^= 1;
        store.Write(parent);
        var damaged = Store.ReadSession(store.History, parent.Id);
        Check(damaged.Parts[0].ImagePng == null && damaged.Parts[0].Answer == parent.Parts[0].Answer,
            "ignore altered image bytes without losing readable replies");
    }
}
