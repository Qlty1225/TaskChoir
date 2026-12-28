using System.IO;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestArtwork(string? supplied = null)
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "artwork"));
        var team = CoordinatorTeam();
        const string brief = "比较八种行业的数字化协作场景，做成图片排行";
        const string block = """
            <svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 1200 640">
            <rect width="1200" height="640" fill="#111D32"/>
            <text x="65" y="68" font-size="22" fill="#6BE9C6" font-weight="bold">RETAIL   /   Q3     +     销售复盘</text>
            <text x="1130" y="68" text-anchor="end" fill="#CCCCEF" font-size="22">单位 · 件</text>
            <g fill="#FFFFFF" font-size="28">
            <text x="62" y="150" font-size="54" font-weight="700">第三季度门店销量排行</text>
            <text x="65" y="246">01　中心店</text>
            <text x="65" y="332">02　大学城店</text>
            <text x="65" y="418">03　滨江店</text>
            <text x="65" y="504">04　新城店</text>
            <rect x="300" y="218" width="660" height="32" rx="8" fill="#57E2BB"/>
            <rect x="300" y="304" width="527" height="32" rx="8" fill="#A8ACFF"/>
            <rect x="300" y="390" width="481" height="32" rx="8" fill="#9395F4"/>
            <rect x="300" y="476" width="397" height="32" rx="8" fill="#7F81DE"/>
            <g text-anchor="end" font-weight="bold">
            <text x="1130" y="246">1,180</text>
            <text x="1130" y="332">943</text>
            <text x="1130" y="418">860</text>
            <text x="1130" y="504">710</text>
            </g></g>
            <path d="M65 555 H1135" stroke="#3D506C" fill="none"/>
            <text x="65" y="601" fill="#B7C6DA" font-size="21">模拟数据 · 按季度销售件数降序排列</text>
            </svg>
            """;
        if (supplied != null && new FileInfo(supplied).Length > TextLimits.Answer * 4) throw new InvalidDataException();
        string drawing = supplied == null ? block : File.ReadAllText(supplied);
        var expected = AgentArtwork.Parse(drawing)?.Draw() ?? throw new InvalidDataException();
        var run = Director.Create(supplied == null ? "对比各门店季度销量，做个排行榜的图" : brief, store.Workspace, 1,
            [new Seat("lead"), new Seat("prices")], "lead", team, HistoryMode.Encrypted, 0, true);
        int count = 0;
        var f = new Fixture((req, token) => Task.FromResult(new Output((++count) switch
        {
            1 when supplied != null => """{"summary":"梳理行业场景","jobs":[{"slot":1,"task":"检查排序口径与预测边界","after":[]}]}""",
            2 when supplied != null => "按业务流程和应用条件作定性判断，注明估计性质。",
            1 => """{"summary":"收集销量","jobs":[{"slot":1,"task":"核对销量","after":[]}]}""",
            2 => "中心店1180，大学城店943，滨江店860，新城店710",
            3 => NoRevision,
            _ => drawing
        })));
        var queue = new SessionQueue(store, f);
        queue.Submit(run, team, new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(10)));
        await queue.Completion.WaitAsync(TimeSpan.FromSeconds(15));
        Check(run.Done && count == 4 && f.Calls.Last().Prompt.Contains("<svg") &&
            !f.Calls.First().Prompt.Contains("<svg"), "request inline artwork only from the drawing step");
        var restored = Store.ReadSession(store.History, run.Id);
        Check(restored.ImageRequested && restored.Status == "图片可预览", "artwork survives encrypted reopen");
        var local = new Fixture();
        var shell = new Workbench(store, new Settings { Chinese = true, Agents = team }, local)
            { SelectArtworkPath = name => Path.Combine(store.Workspace, name) };
        var ui = new DesktopView(() => shell);
        await ui.Layout();
        await ui.Press(run.Title);
        await ui.Shot(supplied == null ? "agent-artwork" : "industry-task", 1240, 1010);
        Check(Walk<Image>(shell).Any(i => i.Name == "AgentImage" && i.Source is BitmapSource b && b.PixelWidth == expected.PixelWidth),
            "reopened result embeds the agent image");
        await ui.Press("放大");
        await ui.Shot(supplied == null ? "agent-large" : "industry-large", 1210, 1080);
        Check(Walk<TextBlock>(shell).Any(b => b.Text == "图片预览"), "open the enlarged drawing");
        await ui.Press("关闭");
        await ui.Press("保存 PNG");
        await ui.Press("保存 SVG");
        string file = Path.Combine(store.Workspace, "TaskChoir.png");
        using (var input = File.OpenRead(file))
        {
            var img = new PngBitmapDecoder(input, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Check(img.PixelWidth == expected.PixelWidth && img.PixelHeight == expected.PixelHeight, "actual PNG action preserves agent dimensions");
        }
        if (Environment.GetEnvironmentVariable("TASKCHOIR_SNAPSHOTS") is { Length: > 0 } folder)
            File.Copy(file, Path.Combine(folder, supplied == null ? "agent-png.png" : "industry.png"), true);
        Check(local.Calls.IsEmpty && AgentArtwork.Parse(File.ReadAllText(Path.ChangeExtension(file, "svg"))) != null,
            "SVG export reloads without further agent calls");
        var solo = Conductor.Create(brief, store.Workspace, Flow.Parallel, 1, [new Seat("lead")], "", team, true);
        Check(Conductor.ComposePrompt(solo, solo.Parts[0], null).Contains("<svg"), "single-agent image brief asks for artwork");
        solo.Parts[0].Status = Step.Done;
        solo.Parts[0].Answer = "图片已经保存";
        Check(solo.Status == "未收到可用图片" && SessionStatus.From(solo).Included(HistoryFilter.Action), "text claims cannot pass for an image");
        foreach (string bad in new[] { "<script/>", "<image href='file:mock.png'/>", "<rect onclick='run()'/>",
            "<foreignObject/>", "<rect fill='url(#x)'/>", "<path d='M0 NaN'/>", "<circle r='Infinity'/>" })
            Check(AgentArtwork.Parse(block.Replace("</svg>", bad + "</svg>")) == null, "reject unsupported or active SVG");
        Check(AgentArtwork.Parse(block.Replace("</svg>", "")) == null && AgentArtwork.Parse("file.png") == null,
            "ignore partial or file-only replies");
        foreach (string request in new[] { brief, "做个销量排行榜的图", "帮我画一张饼图", "做成一张排行榜图片", "draw a flow diagram", "generate an image" })
            Check(AgentArtwork.Requested(request), "recognize image requests");
        foreach (string request in new[] { "不要生成图片，只给文字", "生成一张表格", "解释 SVG 代码", "核对合同\r\n\r\n[a.txt]\r\n画一张图", "text only, no images" })
            Check(!AgentArtwork.Requested(request), "respect non-visual requests");
        foreach (var task in new[]
        {
            "制作三种海报，无需制作图片或图表，请直接返回物料采购表。",
            "麻烦给我列出海报报价，不用做图。", "不要生成海报，帮我列一张物料清单。",
            "请提炼一个方案。初版海报延期发布。\n输出要求：只列三点。",
            "只整理图书清单，输出 Markdown 表格", "核对合同\n\n[材料.txt]\n做个排行榜的图",
            "Explain the bar chart for the board. Do not create an image."
        })
        {
            var text = Conductor.Create(task, store.Workspace, Flow.Parallel, 1, [new("lead")], "", team, true);
            Check(!text.ImageRequested && !Conductor.BuildPrompt(text, text.Parts[0]).Contains("图片交付要求"),
                "brief notes or explicit opt-outs do not send an unrequested drawing instruction");
        }
        foreach (var task in new[] { "帮图书馆做一个本月借阅量柱状图", "用户意图分类，请画流程图", "给图书做一张销量海报" })
            Check(AgentArtwork.Requested(task), "incidental use of a non-visual noun does not veto an explicit chart");
        var relay = Conductor.Create(brief, store.Workspace, Flow.Relay, 1, [new Seat("lead"), new Seat("prices")], "", team, true);
        Check(!AgentArtwork.ExpectsImage(relay, relay.Parts[0]) && AgentArtwork.ExpectsImage(relay, relay.Parts[1]),
            "only the final relay worker is asked to draw");
        restored.Parts.First(p => p.Phase == Phase.Work).Answer = block;
        restored.Parts.Last().Answer = "见草稿";
        Check(restored.Status == "未收到可用图片", "an earlier drawing does not replace a missing final image");
        TestArtworkParsing();
        await TestNativeArt(drawing);
        TestApiArtwork();
        await TestBlindImages();
        await TestDeskArtwork();
        await TestArtworkRecovery();
        TestArtworkStyle();
        await TestArtworkZoom();
        await TestBitmapRevisions();
    }
}
