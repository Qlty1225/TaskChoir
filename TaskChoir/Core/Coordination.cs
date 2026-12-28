using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using static TaskChoir.Words;

namespace TaskChoir;

// Positions in Team are the only addresses a coordinating model may use.
// A dispatch lists indices into the earlier session parts, not model-supplied IDs.
internal sealed record Participant(string Id, string Name, string Via, string Brief, string Route)
{
    // Included in the plan binding only after the user opts in. Omitting the
    // property keeps the serialized team and binding of older tasks intact.
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public CandidateInfo? Candidate { get; init; }

    internal static string Fingerprint(Agent member)
    {
        var route = CallFacts.Digest(JsonSerializer.Serialize(new
        {
            member.Id, member.Kind, member.Name, member.Model,
            Endpoint = member.IsApi ? member.Host : member.Location, Options = member.IsApi ? "" : member.Arguments
        }, Store.Compact));
        return member.Effort == "" ? route : CallFacts.Digest(route + "/" + member.Effort);
    }
}
internal sealed record CandidateInfo(string Channel, string Model, string Effort)
{
    internal static CandidateInfo From(Agent member)
    {
        ModelOptions.Check(member);
        var info = new CandidateInfo(member.Transport, member.Model, member.Effort);
        if (!info.Valid(member.Transport))
            throw new InvalidOperationException(T("候选模型信息中含本机路径或无效内容，请检查模型 ID。",
                "Check the candidate model ID for a local path or invalid content."));
        return info;
    }

    internal bool Valid(string transport) =>
        Channel == transport && Channel is "API" or "CLI" or "ACP" && Model is { Length: <= 160 } &&
        !Path.IsPathRooted(Model) && !Model.Contains('\\') && !Model.Contains("://", StringComparison.Ordinal) &&
        !Model.Any(char.IsControl) && !SensitiveText.Detected(Model) && (Effort == "" || ModelOptions.Known(Effort));
}
internal sealed record Coordination(int Version, Participant[] Team, int ReworkBudget, string Binding)
{
    [JsonIgnore] internal int Maximum => 3 + Team.Length - 1 + ReworkBudget;
}
internal sealed record Dispatch(int Slot, int[] Inputs, bool Edited = false);
internal sealed record JobSpec(int Slot, string Task, int[] After);

internal static partial class Director
{
    private static string Hash<TItem>(TItem item) => CallFacts.Digest(JsonSerializer.Serialize(item, Store.Compact));
    // The prompt format is part of the evidence for every completed step.
    // Keep the original binding for v1 histories, including unfinished plans.
    private static string Binding(Session run, Coordination config) => config.Version == 1
        ? Hash(new { run.Id, run.Text, run.Created, run.Folder, run.Limit, run.Chinese, run.Storage, config.Team, config.ReworkBudget })
        : Hash(new { config.Version, run.Id, run.Text, run.Created, run.Folder, run.Limit, run.Chinese, run.Storage, config.Team, config.ReworkBudget });

    internal static Session Create(string text, string folder, int limit, IReadOnlyList<Seat> seats, string coordinator,
        IReadOnlyList<Agent> roster, HistoryMode storage, int rework, bool automatic, bool shareModels = false)
    {
        if (seats.Count is < 2 or > 6 || seats.All(s => s.AgentId != coordinator) || rework < 0 || rework >= seats.Count)
            throw new InvalidOperationException(T("请选择一位主控、1 至 5 位执行成员和有效的返工上限。",
                "Choose a coordinator, one to five workers and a valid revision limit."));
        var members = seats.OrderByDescending(s => s.AgentId == coordinator).ToList();
        // Reuse normal connection validation and immutable brief boundaries.
        var shell = Conductor.Create(text, folder, Flow.Parallel, Math.Min(limit, seats.Count - 1), members, "",
            roster, true, storage, confirmHandoffs: true);
        if (shell.Offline) throw Invalid();
        var team = members.Select(s =>
        {
            var member = roster.Single(a => a.Id == s.AgentId);
            return new Participant(s.AgentId, member.Label, member.Transport, s.Instruction.Trim(), Participant.Fingerprint(member))
            {
                Candidate = shareModels && s.AgentId != coordinator ? CandidateInfo.From(member) : null
            };
        }).ToArray();
        var config = new Coordination(3, team, rework, "");
        var run = new Session
        {
            Id = shell.Id, Created = shell.Created, Text = shell.Text, Folder = shell.Folder, Limit = shell.Limit,
            Flow = Flow.Parallel, ConfirmHandoffs = true, Storage = storage, Chinese = shell.Chinese,
            Choices = shell.Choices,
            ImageRequested = shell.ImageRequested,
            Coordinator = config with { Binding = Binding(shell, config) }, AutoDispatch = automatic
        };
        run.Parts.Add(Make(config.Team, 0, Phase.Planning, team[0].Brief, []));
        return run;
    }

    private static Part Make(Participant[] team, int slot, Phase phase, string role, int[] inputs, bool edited = false) => new()
    {
        AgentId = team[slot].Id, Name = team[slot].Name, Phase = phase, Role = role, Via = team[slot].Via,
        Dispatch = new(slot, inputs, edited), Status = phase == Phase.Planning ? Step.Queued : Step.Waiting
    };

    private static InvalidOperationException Invalid() => new(T(
        "无法核对主控计划、成员或依赖。请重新打开任务，核对原来的连接。", "Cannot verify the plan, team or dependencies. Reopen the session and check the original connections."));

    // Validate a bounded DAG and phase order even when reopening a plain file.
    // A record never grants automatic execution rights.
    internal static bool Valid(Session run)
    {
        if (run.Coordinator is not { Version: 1 or 2 or 3, Team: { Length: >= 2 and <= 6 } team } c ||
            c.ReworkBudget < 0 || c.ReworkBudget >= team.Length || run.Parts.Count < 1 || run.Parts.Count > c.Maximum ||
            run.Flow != Flow.Parallel || !run.ConfirmHandoffs || run.Limit < 1 || run.Limit >= team.Length ||
            run.Offline || run.Probe || run.Comparison != null || run.Revision != null || run.Acceptance != null ||
            team.Any(m => m == null || string.IsNullOrWhiteSpace(m.Id) || m.Name == null || m.Via == null ||
                m.Brief is not { Length: <= 2000 } || m.Route is not { Length: 64 }) ||
            team[0].Candidate != null || team.Any(m => m.Candidate != null && !m.Candidate.Valid(m.Via)) ||
            team.Select(m => m.Id).Distinct().Count() != team.Length || Binding(run, c) != c.Binding ||
            run.Parts.Select(p => p.Id).Distinct().Count() != run.Parts.Count) return false;
        var workers = new Dictionary<int, int>();
        var fixedSlots = new HashSet<int>();
        bool reviewed = false;
        for (int i = 0; i < run.Parts.Count; i++)
        {
            var p = run.Parts[i];
            if (p.Dispatch is not { Inputs: { } inputs } d || d.Slot < 0 || d.Slot >= team.Length || inputs.Length > i ||
                inputs.Any(n => n < 0 || n >= i) || inputs.Distinct().Count() != inputs.Length ||
                p.AgentId != team[d.Slot].Id || p.Name != team[d.Slot].Name || p.Via != team[d.Slot].Via ||
                p.Role.Length > 2000 || !Guid.TryParseExact(p.Id, "N", out _) ||
                p.Status == Step.Waiting && p.Calls.Count > 0 ||
                p.Status != Step.Waiting && inputs.Any(j => run.Parts[j].Status != Step.Done)) return false;
            if (i == 0)
            {
                if (p.Phase != Phase.Planning || d.Slot != 0 || inputs.Length != 0 || p.Role != team[0].Brief ||
                    p.Status == Step.Waiting || run.Parts.Count > 1 && p.Status != Step.Done) return false;
                continue;
            }
            switch (p.Phase)
            {
                case Phase.Work:
                    if (reviewed || d.Slot == 0 || string.IsNullOrWhiteSpace(p.Role) ||
                        inputs.Any(j => run.Parts[j].Phase != Phase.Work) || !workers.TryAdd(d.Slot, i)) return false;
                    break;
                case Phase.Review:
                    if (reviewed || d.Slot != 0 || workers.Count == 0 || !inputs.SequenceEqual(workers.Values) ||
                        inputs.Any(j => run.Parts[j].Status != Step.Done) ||
                        i < run.Parts.Count - 1 && p.Status != Step.Done) return false;
                    reviewed = true;
                    break;
                case Phase.Refinement:
                    if (!reviewed || !workers.TryGetValue(d.Slot, out int j) || !fixedSlots.Add(d.Slot) ||
                        fixedSlots.Count > c.ReworkBudget || !inputs.SequenceEqual([j]) || string.IsNullOrWhiteSpace(p.Role)) return false;
                    break;
                case Phase.Synthesis:
                    if (!reviewed || d.Slot != 0 || i != run.Parts.Count - 1 || !inputs.SequenceEqual(Enumerable.Range(1, i - 1)) ||
                        inputs.Any(j => run.Parts[j].Status != Step.Done)) return false;
                    break;
                default: return false;
            }
        }
        return true;
    }

    internal static void Match(Participant member, IReadOnlyList<Agent> agents)
    {
        var agent = agents.FirstOrDefault(a => a.Id == member.Id);
        if (agent == null || agent.Local || !agent.Ready || Participant.Fingerprint(agent) != member.Route)
            throw new InvalidOperationException(T($"「{member.Name}」连接已更改或不可用，未发送。请恢复原连接或新建任务。",
                $"Connection for {member.Name} changed or is unavailable. Restore it or create a new task."));
    }

    internal static void CheckCurrent(Store store, Session run)
    {
        if (!Valid(run) || run.SaveFailed || run.Active || run.InQueue) throw Invalid();
        if (!run.Temporary)
        {
            Session disk;
            try { disk = Store.ReadSession(store.History, run.Id); }
            catch (Exception e) when (Store.UnreadableRecord(e)) { throw Invalid(); }
            if (disk.Coordinator?.Binding != run.Coordinator!.Binding || Hash(disk.Parts) != Hash(run.Parts)) throw Invalid();
        }
        if (run.Parts.Any(p => p.Status == Step.Done && !RequirementVersion.Evidence(run, p) && !RequirementVersion.Recovered(run, p)))
            throw Invalid();
    }

    internal static void Guard(Store store, Session run, IReadOnlyList<Agent> roster, Part? retry, IReadOnlyList<Part>? approved)
    {
        if (!Valid(run)) throw Invalid();
        var team = run.Coordinator!.Team;
        if (retry == null && approved == null)
        {
            if (run.Parts.Count != 1 || run.Parts[0].Status != Step.Queued || run.Parts[0].Calls.Count != 0) throw Invalid();
            foreach (var m in team) Match(m, roster);
        }
        else
        {
            CheckCurrent(store, run);
            if (run.AutoDispatch || retry != null && approved != null) throw Invalid();
            var steps = approved ?? [retry!];
            foreach (var p in steps)
            {
                if (!run.Parts.Contains(p)) throw Invalid();
                Match(team[p.Dispatch!.Slot], roster);
            }
        }
    }

    internal static List<Part> Inputs(Session run, Part p)
    {
        if (p.Dispatch is not { Inputs: { } inputs } || inputs.Any(i => i < 0 || i >= run.Parts.IndexOf(p))) throw Invalid();
        return inputs.Select(i => run.Parts[i]).ToList();
    }

    internal static string Summary(Session run)
    {
        var c = run.Coordinator!;
        string first = T($"主控 {c.Team[0].Name}  ·  执行 {run.Parts.Count(p => p.Phase == Phase.Work)} 步  ·  返工 {run.Parts.Count(p => p.Phase == Phase.Refinement)}/{c.ReworkBudget}",
            $"Coordinator {c.Team[0].Name}  ·  Work {run.Parts.Count(p => p.Phase == Phase.Work)}  ·  Revisions {run.Parts.Count(p => p.Phase == Phase.Refinement)}/{c.ReworkBudget}");
        return first + "\n" + string.Join("\n", run.Parts.Select((p, i) =>
            $"#{i+1}  {p.Name}  ·  {p.Phase.Caption()}  ·  " + T("依赖 ", "Inputs ") + RequirementVersion.Inputs(p.Dispatch!.Inputs) +
            (p.Dispatch.Edited ? T("  ·  用户指定", "  ·  Assigned manually") : "")));
    }
}
