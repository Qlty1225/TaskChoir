using System.Globalization;
using System.Text;
using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir;

// Optional, per-project, all-in rates per million reported input/output
// tokens. Never send rates to the adapter or infer a missing usage count.
internal sealed record TokenRate(string Member, decimal Input, decimal Output)
{
    internal static bool Allowed(decimal amount) => amount is >= 0m and <= 1_000_000_000m && decimal.Round(amount, 8) == amount;

    internal static decimal Parse(string raw)
    {
        string s = raw.Trim();
        if (s.Length is < 1 or > 19 || !s.Any(char.IsAsciiDigit) || s.EndsWith('.') ||
            !decimal.TryParse(s, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal rate) || !Allowed(rate))
            throw new InvalidOperationException(T("请填写输入和输出单价，或整行留空。请用小数点，最多 8 位小数。",
                "Fill both rates or leave both blank. Use a decimal point and up to 8 decimal places."));
        return rate;
    }
}

internal sealed record ProjectPrices(string Currency, TokenRate[] Rates)
{
    internal static readonly string[] Currencies = ["CNY", "USD", "EUR"];
    internal bool Valid(Participant[] team) => Currencies.Contains(Currency, StringComparer.Ordinal) &&
        Rates is { Length: >= 1 and <= 6 } && Rates.All(r => r != null && team.Any(m => m.Id == r.Member) &&
            TokenRate.Allowed(r.Input) && TokenRate.Allowed(r.Output)) &&
        Rates.Select(r => r.Member).Distinct(StringComparer.Ordinal).Count() == Rates.Length;

    internal ProjectPrices? For(Agent[] team)
    {
        var kept = Rates.Where(r => team.Any(a => a.Id == r.Member)).ToArray();
        return kept.Length == 0 ? null : this with { Rates = kept };
    }
}

// Capture the monotonic elapsed time, receipt and observed usage together.
// A missing or stale measurement must not silently become a zero-cost win.
internal sealed record ProjectMeter(long Millis, string Binding)
{
    private static string Hash(ProjectPlan plan, Part step, CallFacts call, long elapsed) =>
        CallFacts.Digest(JsonSerializer.Serialize(new
        {
            plan.Binding, step.Id, step.AgentId, step.Phase, elapsed, Facts = call with { Meter = null }
        }, Store.Compact));

    internal static ProjectMeter Capture(ProjectPlan plan, Part step, CallFacts call) =>
        new(step.Millis, Hash(plan, step, call, step.Millis));

    internal bool Valid(ProjectPlan plan, Part step, CallFacts call) =>
        Millis is >= 0 and <= 604_800_000 && call.Valid && call.End != CallEnd.Running && call.Finished >= call.Started &&
        call.InputTokens is not < 0 && call.OutputTokens is not < 0 &&
        call.ReportedCostUsd is not (< 0m or > 1000000000m) && Binding == Hash(plan, step, call, Millis);
}

internal sealed record ProjectAmount(decimal Amount, string Currency, bool Reported)
{
    internal string Label() => (Reported ? T("回报 ", "Reported ") : T("估算 ", "Est. ")) +
        Currency + " " + Amount.ToString("0.##############", CultureInfo.InvariantCulture);

    internal static ProjectAmount? For(ProjectPrices? prices, string member, CallFacts call)
    {
        if (call.ReportedCostUsd is >= 0m and <= 1000000000m and var total)
            return new(total, "USD", true);
        if (prices?.Rates.SingleOrDefault(r => r.Member == member) is not { } rate ||
            call.InputTokens is not (>= 0 and int input) || call.OutputTokens is not (>= 0 and int output)) return null;
        return new((input * rate.Input + output * rate.Output) / 1_000_000m, prices.Currency, false);
    }

    internal static bool Comparable(IEnumerable<ProjectAmount?> amounts)
    {
        var values = amounts.ToList();
        return values.Count > 0 && values[0] is { } first &&
            values.All(v => v?.Currency == first.Currency && v.Reported == first.Reported);
    }
}

internal sealed record ProjectUsage(int Calls, long? Input, long? Output, long? Millis, ProjectAmount? Cost)
{
    internal static ProjectUsage Measure(ProjectPlan plan, IEnumerable<Part> parts)
    {
        var receipts = parts.SelectMany(p => p.Calls.Select(c => (Step: p, Facts: c.Data))).ToArray();
        int count = receipts.Length;
        if (count == 0 || receipts.Any(r => r.Facts.Meter?.Valid(plan, r.Step, r.Facts) != true) ||
            receipts.Select(r => r.Facts.Id).Distinct().Count() != count) return new(count, null, null, null, null);
        long? Total(Func<CallFacts, int?> read) => receipts.All(r => read(r.Facts).HasValue)
            ? receipts.Sum(r => (long)read(r.Facts)!.Value) : null;
        var costs = receipts.Select(r => ProjectAmount.For(plan.Prices, r.Step.AgentId, r.Facts)).ToArray();
        var sum = ProjectAmount.Comparable(costs) ? costs[0]! with { Amount = costs.Sum(c => c!.Amount) } : null;
        return new(count, Total(f => f.InputTokens), Total(f => f.OutputTokens), receipts.Sum(r => r.Facts.Meter!.Millis), sum);
    }

    internal string TimeLabel => Millis is { } ms ? (ms / 1000m).ToString("0.000", CultureInfo.InvariantCulture) + " s" : "—";
    internal string CostLabel => Cost?.Label() ?? "—";
    internal string Tokens => (Input?.ToString("N0") ?? "—") + " / " + (Output?.ToString("N0") ?? "—");
}

internal sealed record ArenaEntry(Participant Member, Part First, Part? Repair, ProjectUsage Initial, ProjectUsage Total,
    int? Earned, bool Rejected, bool Comparable, bool Retried, int? Rank = null)
{
    internal bool IsPass(Session run) => ProjectRun.Passed(run, First) && !Retried;
    internal Part Last => Repair is { Calls.Count: > 0 } ? Repair : First;

    internal static string Score(ProjectPlan plan, Part step)
    {
        if (step.Calls.Count > 1) return T("已重试", "Retried");
        if (step.Status != Step.Done) return step.Status.Caption();
        if (step.Proof == null) return T("未验收", "Unchecked");
        if (step.Proof.Snapshot.Length == 0) return ProjectProof.Reason(step.Proof.Issue);
        return ProjectRun.Score(plan, step.Proof, step.Verification);
    }
}

internal sealed record ArenaResult(ArenaEntry[] Entries, int Checks, string? Prompt, string Snapshot,
    string Contract, bool Controlled, bool Ordered, bool CompareCost, string Note, ProjectUsage Total)
{
    internal string Headline(Session run)
    {
        int verified = Entries.Count(e => !e.Retried && (e.Earned != null || e.Rejected));
        int passed = Entries.Count(e => e.IsPass(run));
        int revised = Entries.Count(e => e.Repair?.Calls.Count > 0);
        int fixedUp = Entries.Count(e => e.Repair != null && ProjectRun.Passed(run, e.Repair));
        string initial = verified > 0 ? $"{passed}/{verified}" : "—";
        string repair = revised > 0 ? $"{fixedUp}/{revised}" : "—";
        return T($"首轮通过 {initial}   ·   返工通过 {repair}   ·   首轮缺失 {Entries.Length - verified}",
            $"First passes {initial}   ·   Revision passes {repair}   ·   First unavailable {Entries.Length - verified}");
    }

    internal string Description() => (Ordered ? T(
        "首轮按通过项数、调用耗时排序。没有可验收文件的方案单列。每个回归程序整体计 1 项。耗时只计成员调用，不含排队和本机验收。返工和手动重试不提升首轮结果。",
        "First submissions use checks passed, then call time. Rejected edits have no file score. A verifier counts as one check. Time excludes queue and local tests. Revisions and retries never improve first results.") :
        T("按提交名单列出。每个回归程序整体计 1 项。耗时只计成员调用，不含排队和本机验收。",
            "Original roster order. A verifier counts as one check. Time excludes queue and local tests.")) +
        (!Ordered ? "" : CompareCost ? T("同分同耗时再比金额。", " Cost breaks remaining ties.") :
            T("金额缺失、币种或来源不同均不比较费用。", " Incomplete or mixed amounts never break ties."));

    internal string Summary(Session run)
    {
        var b = new StringBuilder(T("本次项目对比", "Project comparison")).AppendLine();
        b.AppendLine(Headline(run)).AppendLine(Note).AppendLine(Description());
        b.AppendLine(T("首轮指令 ", "First prompt ") + (Prompt ?? "—"));
        b.AppendLine(T("文件和权限 ", "Files and scope ") + Snapshot);
        b.AppendLine(T("验收条件 ", "Checks ") + Contract);
        foreach (var row in Entries)
        {
            var p = row.First;
            b.AppendLine((row.Rank is { } i ? $"#{i}  " : "") + row.Member.Name + "   " + row.Member.Via);
            b.AppendLine(T("首轮 ", "First ") + ArenaEntry.Score(run.Project!, p) +
                "   " + (row.Retried ? "—" : row.Initial.TimeLabel + "   " + row.Initial.CostLabel));
            if (row.Repair is { } fix) b.AppendLine(T("返工 ", "Revision ") + ArenaEntry.Score(run.Project!, fix));
            b.AppendLine(T($"合计 {row.Total.Calls} 次调用", row.Total.Calls == 1 ? "Total 1 call" : $"Total {row.Total.Calls} calls") +
                "   " + row.Total.TimeLabel + "   " + row.Total.CostLabel + "   " +
                T("输入 / 输出 tokens ", "Input / output tokens ") + row.Total.Tokens);
        }
        b.AppendLine(T("全部调用 ", "All calls ") + Total.Calls + "   " + Total.TimeLabel + "   " + Total.CostLabel);
        b.Append(T("金额为回报总额或按本次输入、输出单价计算的估算，缺失项为 —。仅表示本次任务结果。",
            "Amounts are reported totals or estimates using this project's input and output rates. Missing values are —. Applies to this trial only."));
        return b.ToString();
    }
}

internal static class ProjectArena
{
    internal static string Contract(ProjectPlan plan) => CallFacts.Digest(JsonSerializer.Serialize(new
    {
        plan.Rules, Verifier = plan.Verifier?.Binding(), plan.Seconds, plan.Repair
    }, Store.Compact));

    internal static bool FixedBudget(ProjectPlan plan, CallFacts call) =>
        call.Waiting is { Mode: WaitMode.Fixed, AddedMinutes: 0, Unlimited: false, Expired: false } wait &&
        wait.IntervalMs == plan.Seconds * 1000L && call.Meter != null;

    internal static ArenaResult Read(Session run)
    {
        if (run.InQueue || run.Active || run.Project?.Led == true || !ProjectRun.Valid(run)) throw ProjectRun.Invalid();
        var plan = run.Project!;
        var first = run.Parts.Take(plan.Team.Length).ToArray();
        string expected = CallFacts.Digest(Conductor.BuildPrompt(run, first[0]));
        bool shared = first.All(p => p.Calls.Count == 1 && p.Latest?.PromptDigest == expected && p.Calls[0].Shared == null);
        var entries = new List<ArenaEntry>();
        foreach (var member in plan.Team)
        {
            var steps = run.Parts.Where(p => p.AgentId == member.Id).ToArray();
            var step = steps[0];
            bool retried = step.Calls.Count > 1;
            var cost = ProjectUsage.Measure(plan, [step]);
            int? score = null;
            bool rejected = false;
            if (!retried && step.Status == Step.Done && !ProjectRun.NeedsCheck(run, step) && step.Proof is { } proof)
            {
                if (proof.Snapshot.Length != 0)
                    score = proof.Score + (step.Verification?.State == VerificationState.Passed ? 1 : 0);
                else rejected = true;
            }
            var call = step.Latest;
            bool memberControlled = (score != null || rejected) && call is { Attempt: 1, IsApi: true, Issue: null, HasReply: true } &&
                call.RouteDigest is { Length: 64 } && cost.Millis != null && FixedBudget(plan, call) &&
                call.Meter!.Millis == step.Millis && call.Submitted >= call.Started && call.Submitted <= call.Finished &&
                call.AnswerDigest == CallFacts.Digest(step.Answer);
            entries.Add(new(member, step, steps.Skip(1).SingleOrDefault(), cost, ProjectUsage.Measure(plan, steps), score, rejected, memberControlled, retried));
        }
        var total = ProjectUsage.Measure(plan, run.Parts);
        bool unique = first.Select(p => p.Latest?.Id).Distinct().Count() == first.Length;
        var protocols = first.Select(p => p.Latest == null ? null : Providers.Get(p.Latest.Adapter)?.Protocol).Distinct().ToArray();
        string? hold = entries.Count < 2 ? T("一位成员，仅显示本次结果。", "One member. Showing results only.") :
            run.SaveFailed ? T("结果尚未保存，不排序。", "Unsaved results. No ranking.") :
            first.Any(p => p.Latest?.IsApi == false) ? T("本机客户端沿用自身权限，无法核实权限相同，仅列结果。", "Local clients retain their own permissions. Results only.") :
            entries.Any(e => e.Retried) ? T("有人手动重试，已排除相应首轮成绩，本场不排序。", "Manual retry. Excluding that first score and withholding ranking.") :
            !shared || !unique || entries.Any(e => !e.Comparable) || plan.Verifier != null && run.Baseline?.Completed != true
                ? T("有调用、时限、计量或验收证据不完整，仅列结果。", "Incomplete receipt, budget, usage record or checks. Results only.") :
            protocols is not [Wire.Chat or Wire.Messages or Wire.Responses or Wire.Azure]
                ? T("接口协议不同或远端工具权限未知，仅列结果。", "Different API protocols or unknown remote tool permissions. Results only.") : null;
        bool controlled = hold == null;
        // A rejected edit has no case score, but it is a known failure for
        // team coverage. Do not drop all-rejected trials from that analysis.
        if (controlled && entries.Count(e => e.Earned.HasValue) < 2)
            hold = T("可评分的文件不足两份，仅列结果。", "Fewer than two scorable submissions. Results only.");
        bool ordered = hold == null;
        bool price = ordered && ProjectAmount.Comparable(entries.Where(e => e.Earned.HasValue).Select(e => e.Initial.Cost));
        if (ordered)
        {
            var sorted = entries.OrderByDescending(e => e.Earned).ThenBy(e => e.Initial.Millis)
                .ThenBy(e => price ? e.Initial.Cost?.Amount : null).ToArray();
            entries.Clear();
            int rank = 0;
            for (int i = 0; i < sorted.Length; i++)
            {
                var next = sorted[i];
                if (next.Earned == null) { entries.Add(next); continue; }
                if (i == 0 || next.Earned != sorted[i - 1].Earned || next.Initial.Millis != sorted[i - 1].Initial.Millis ||
                    price && next.Initial.Cost!.Amount != sorted[i - 1].Initial.Cost!.Amount) rank = i + 1;
                entries.Add(next with { Rank = rank });
            }
        }
        return new(entries.ToArray(), plan.Rules.Length + (plan.Verifier == null ? 0 : 1),
            shared ? expected : null, ProjectFiles.Key(plan.Files), Contract(plan), controlled, ordered, price,
            hold ?? T("首轮指令、文件读写范围、时限和检查相同。只比较这次 API 提交。",
                "Matching first prompt, file scope, time limit and checks. This API trial only."), total);
    }
}
