using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed record PageSubmission(string Member, int Round, string Patch, string ProgramHash, long Microseconds, PageOutcome[] Results)
{
    [JsonIgnore] internal int Passed => Results.Count(item => item.Passed);
    [JsonIgnore] internal bool Accepted => Results.All(item => item.Passed);
}

internal sealed record PageTrial(int Version, DateTimeOffset Started, int Size, int Budget,
    string SourceHash, string SuiteHash, PageSubmission[] Attempts)
{
    private sealed record Envelope(PageTrial Trial, string Digest);
    [JsonIgnore] internal int Reworks => Attempts.Count(item => item.Round > 1);
    [JsonIgnore] internal bool Passed => Attempts.Where(a => a.Round > 0).GroupBy(a => a.Member).All(group => group.Last().Accepted);

    internal static PageTrial Run(PageContract contract, int budget)
    {
        if (budget is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(budget));
        var started = DateTimeOffset.UtcNow;
        PageSubmission Check(string member, int round, string patch, long micros)
        {
            var edit = contract.Identify(patch);
            return new(member, round, patch, CallFacts.Digest(contract.ProgramFor(edit)), micros, contract.Evaluate(edit));
        }
        var baseline = Check("original", 0, contract.Patch(PageChange.Original), 0);
        // Both strategies get only the same immutable source and their own
        // failed case IDs. Neither can control the judge or report a pass.
        PageSubmission Submit(string name, PageSubmission? previous)
        {
            var failed = previous?.Results.Where(test => !test.Passed).Select(test => test.Id).ToArray() ?? [];
            var copy = new PageContract(contract.Size);
            if (copy.SourceHash != contract.SourceHash || copy.SuiteHash != contract.SuiteHash)
                throw new InvalidOperationException("Source changed before submission.");
            long before = Stopwatch.GetTimestamp();
            var proposal = Propose(copy, name, failed);
            var elapsed = Stopwatch.GetElapsedTime(before).Ticks / 10;
            return Check(name, previous == null ? 1 : 2, proposal, elapsed);
        }
        var initial = new PageSubmission[2];
        Parallel.Invoke(() => initial[0] = Submit("A", null), () => initial[1] = Submit("B", null));
        List<PageSubmission> attempts = [baseline, .. initial];
        if (budget == 1)
            foreach (var rejected in initial.Where(item => !item.Accepted))
                attempts.Add(Submit(rejected.Member, rejected));
        return new(PageContract.Version, started, contract.Size, budget, contract.SourceHash, contract.SuiteHash, [.. attempts]);
    }

    internal static string Propose(PageContract input, string member, IReadOnlyList<string> failures)
    {
        if (!input.Source.Contains(input.Patch(PageChange.Original), StringComparison.Ordinal))
            throw new InvalidOperationException("Unknown sample.");
        return member switch
        {
            "A" => input.Patch(PageChange.Relative),
            "B" when failures.Contains("changed-size") => input.Patch(PageChange.Difference),
            "B" => input.Patch(PageChange.FixedSize),
            _ => throw new ArgumentException("Unknown strategy.")
        };
    }

    internal JsonElement Seal() => JsonSerializer.SerializeToElement(new Envelope(this,
        CallFacts.Digest(JsonSerializer.Serialize(this, Store.Compact))), Store.Compact);

    // Verify the envelope and reproduce each claim. A checksum is only a
    // consistency check on local evidence. It is not third-party attestation.
    internal static PageTrial? Read(Session session)
    {
        if (!session.Offline || !session.Done || session.Acceptance is not { ValueKind: JsonValueKind.Object } raw) return null;
        int size = PaginationDemo.PageSize(session.Text);
        if (size == 0) return null;
        try
        {
            var envelope = raw.Deserialize<Envelope>(Store.Compact);
            if (envelope?.Trial is not { } trial || trial.Version != PageContract.Version || trial.Started == default ||
                trial.Budget is < 0 or > 1 || trial.Size != size || trial.Attempts?.Length != 3 + trial.Budget ||
                CallFacts.Digest(JsonSerializer.Serialize(trial, Store.Compact)) != envelope.Digest) return null;
            var contract = new PageContract(size);
            if (contract.SourceHash != trial.SourceHash || contract.SuiteHash != trial.SuiteHash) return null;
            (string Member, int Round, PageChange Edit)[] order =
                [("original", 0, PageChange.Original), ("A", 1, PageChange.Relative), ("B", 1, PageChange.FixedSize), ("B", 2, PageChange.Difference)];
            for (int i = 0; i < trial.Attempts.Length; i++)
            {
                var item = trial.Attempts[i];
                var expected = order[i];
                if (item == null || item.Member != expected.Member || item.Round != expected.Round ||
                    item.Patch != contract.Patch(expected.Edit) || item.Microseconds < 0 ||
                    item.ProgramHash != CallFacts.Digest(contract.ProgramFor(expected.Edit)) ||
                    item.Results?.Length != contract.Cases.Count) return null;
                var tests = contract.Evaluate(expected.Edit);
                for (int j = 0; j < tests.Length; j++)
                {
                    var row = item.Results[j];
                    if (row == null || row.Id != tests[j].Id || row.Expected == null || row.Actual == null ||
                        !tests[j].Expected.SequenceEqual(row.Expected) || !tests[j].Actual.SequenceEqual(row.Actual)) return null;
                }
            }
            return trial;
        }
        catch (JsonException) { return null; }
    }

    internal static string Label(PageSubmission item) => item.Round switch
    {
        0 => T("原始程序", "Original"),
        1 => T($"成员 {item.Member} 首轮", $"Member {item.Member} · First"),
        _ => T($"成员 {item.Member} 返工", $"Member {item.Member} · Rework")
    };

    internal string Report()
    {
        var text = new StringBuilder();
        text.AppendLine(T("内置双人验收 · 两种本地模拟策略 · 未调用外部模型", "Two built-in strategies · Offline exercise · No provider calls"));
        text.AppendLine(T($"每人可返工 {Budget} 次，实际返工 {Reworks} 次。", $"Reworks allowed per strategy {Budget}, used {Reworks}."));
        text.AppendLine("Source SHA-256  " + SourceHash);
        text.AppendLine("Suite SHA-256   " + SuiteHash);
        foreach (var item in Attempts)
        {
            text.AppendLine().AppendLine($"{Label(item)}   {item.Passed}/{item.Results.Length}");
            text.AppendLine(item.Patch).AppendLine("SHA-256  " + item.ProgramHash);
            foreach (var row in item.Results)
            {
                text.AppendLine((row.Passed ? "PASS  " : "FAIL  ") + row.Id);
                if (row.Passed) continue;
                text.AppendLine(T("预期  ", "Expected  ") + string.Join(", ", row.Expected));
                text.AppendLine(T("实际  ", "Actual    ") + string.Join(", ", row.Actual));
            }
        }
        return text.ToString();
    }
}
