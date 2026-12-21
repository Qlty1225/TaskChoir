using System.Globalization;
using System.IO;
using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir;

// A closed offline fixture. Its private queue accepts only the built-in runner.
// No application store, draft, user agent, command, path or secret is an input.
internal sealed class FileExercise
{
    internal enum Fault { StalePage, DroppedPage }
    internal int Subtotal { get; }
    internal int Fee => Subtotal >= 100 ? 0 : 6;
    internal int Total => Subtotal + Fee;
    internal Fault Problem { get; }
    internal string Brief { get; }
    internal SourceFile[] Files { get; }
    internal FileRule[] Rules { get; }
    private readonly bool chinese;
    private readonly string policy;
    private const string Order = "order.json", Page = "page.txt", Terms = "policy.txt";
    private string W(string zh, string en) => chinese ? zh : en;
    private string Price(int value) => W($"应付 {value} 元", $"Total {value} CNY");
    private string Shipping(int value) => W($"运费 {value} 元", $"Shipping {value} CNY");
    private string Invoice(int fee) => JsonSerializer.Serialize(new { subtotal = Subtotal, fee, total = Subtotal + fee }, Store.Compact);
    private string Display(int fee) => Price(Total) + "\r\n" + Shipping(fee);

    internal FileExercise(int subtotal, Fault problem)
    {
        if (subtotal is not (99 or 100 or 120) || !Enum.IsDefined(problem)) throw new ArgumentOutOfRangeException();
        Subtotal = subtotal;
        Problem = problem;
        chinese = Zh;
        policy = W("商品满 100 元免邮，未满收 6 元。", "Free shipping on orders of 100 CNY or more, otherwise 6 CNY.");
        Brief = W($"商品小计 {Subtotal} 元。原运费固定 8 元。请按新规则同步修改订单与页面。",
            $"Subtotal {Subtotal} CNY. Shipping was 8 CNY. Update the order and page together.") + " " + policy;
        Files = [Input(Order, Invoice(8), true), Input(Page, Price(Subtotal + 8) + "\r\n" + Shipping(8), true),
            Input(Terms, policy, false)];
        Rules = [
            new(Order, FileTest.Json, ""),
            new(Order, FileTest.JsonValue, Subtotal.ToString(CultureInfo.InvariantCulture), "/subtotal"),
            new(Order, FileTest.JsonValue, Fee.ToString(CultureInfo.InvariantCulture), "/fee"),
            new(Order, FileTest.JsonValue, Total.ToString(CultureInfo.InvariantCulture), "/total"),
            new(Page, FileTest.Contains, Price(Total)),
            new(Page, FileTest.Contains, Shipping(Fee)),
            new(Terms, FileTest.Exact, policy)
        ];
        static SourceFile Input(string name, string text, bool edit) => new SourceFile(name, "", false, edit, "").WithText(text);
    }

    private sealed record Edit(string path, string old, string @new);
    private sealed record Proposal(Edit[] edits);

    private string Reply(Request request)
    {
        string prompt = request.Prompt;
        if (request.Original != Brief || !prompt.Contains(policy, StringComparison.Ordinal)) throw ProjectRun.Invalid();
        using var doc = JsonDocument.Parse(prompt[(prompt.LastIndexOf('\n') + 1)..]);
        var data = doc.RootElement;
        if (data.TryGetProperty("candidates", out _))
        {
            if (request.Agent.Id != "demo-lead") throw ProjectRun.Invalid();
            return JsonSerializer.Serialize(new { jobs = new[] {
                new { slot = 1, files = new[] { Order }, task = W("核算订单总额和运费。", "Update the order and shipping fee.") },
                new { slot = 2, files = new[] { Page }, task = W("同步页面金额和运费。", "Update the displayed total and shipping.") }
            } }, Store.Compact);
        }
        string Patch(params Edit[] edits) => JsonSerializer.Serialize(new { edits }, Store.Compact);
        // The worker rule is separate from the acceptance conditions above.
        int fee = Subtotal < 100 ? 6 : 0;
        var order = new Edit(Order, Files[0].Text, Invoice(fee));
        var page = new Edit(Page, Files[1].Text, Display(fee));
        if (request.Agent.Id == "demo-lead" && data.TryGetProperty("contributions", out var contributions))
        {
            // Reuse the actual latest edits forwarded by the scheduler.
            var incoming = contributions.EnumerateArray().SelectMany(c => JsonSerializer.Deserialize<Proposal>(
                c.GetProperty("proposal").GetString()!, Store.Compact)!.edits).ToArray();
            if (incoming.Length != 2 || incoming[0].path != Order || incoming[1].path != Page) throw ProjectRun.Invalid();
            return Problem == Fault.DroppedPage ? Patch(incoming[0]) : Patch(incoming);
        }
        bool revised = data.GetProperty("previous").ValueKind == JsonValueKind.String;
        return request.Agent.Id switch
        {
            "demo-order" => Patch(order),
            "demo-page" => Patch(Problem == Fault.StalePage && !revised ? page with { @new = Display(8) } : page),
            "demo-lead" when revised => Patch(order, page),
            _ => throw ProjectRun.Invalid()
        };

    }

    private sealed class BuiltIn(FileExercise exercise) : IRunner
    {
        public Task<Output> Run(Request request, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            request.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow });
            string answer = exercise.Reply(request);
            request.Trace.TextReceived();
            return Task.FromResult(new Output(answer));
        }
    }

    internal async Task<Session> Run(bool repair, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var copy = new ProjectCopy(Files);
        var store = new Store(Path.Combine(copy.Folder, "demo"));
        // The placeholders provide a compatible request shape only. The private
        // runner has no transport, and the session never joins the live queue.
        static Agent Fixture(string id, string name) => new() { Id = id, Name = name, Model = "offline-simulation",
            Kind = Adapter.Compatible, Location = "https://simulation.invalid/v1/chat/completions" };
        Agent[] actors = [Fixture("demo-order", W("订单成员", "Order worker")), Fixture("demo-page", W("页面成员", "Page worker")),
            Fixture("demo-lead", W("主控", "Lead"))];
        var run = ProjectRun.Create(Brief, copy.Folder, Files, Rules, actors, 2, 60, repair, HistoryMode.Temporary,
            lead: "demo-lead", automatic: true);
        var queue = new SessionQueue(store, new BuiltIn(this));
        ProjectRun.Authorize(run, run.Parts, true);
        using var stop = token.Register(queue.StopAll, useSynchronizationContext: true);
        token.ThrowIfCancellationRequested();
        queue.Submit(run, actors, run.Project!.Budget);
        await queue.Completion;
        token.ThrowIfCancellationRequested();
        ProjectFiles.Verify(copy.Folder, Files);
        if (!run.Temporary || !ProjectRun.Valid(run) || run.Parts.Any(p => p.Status != Step.Done || ProjectRun.NeedsCheck(run, p)) ||
            run.Parts[^1].Proof == null || ProjectLeader.Worker(run, run.Parts[^1]) ||
            Directory.EnumerateFiles(store.Root, "*", SearchOption.AllDirectories).Any()) throw ProjectRun.Invalid();
        return run;
    }
}
