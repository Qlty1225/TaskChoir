using System.Text.Json;
using System.Text.Json.Serialization;

namespace TaskChoir;

// The exercise uses a closed set of one-line edits. No arbitrary source,
// paths, command lines, or test expectations are accepted from participants.
internal enum PageChange { Original, Relative, FixedSize, Difference }

internal sealed record PageCase(string Id, int Count, int Page, int Size, int Start = 1, int Stride = 1)
{
    internal int[] Input() => Enumerable.Range(0, Count).Select(i => Start + i * Stride).ToArray();
    internal int[] Expected() => Input().Chunk(Size).ElementAtOrDefault(Page - 1) ?? [];
}

internal sealed record PageOutcome(string Id, int[] Expected, int[] Actual)
{
    [JsonIgnore] public bool Passed => Expected.SequenceEqual(Actual);
}

internal sealed class PageContract
{
    internal const int Version = 1;
    internal int Size { get; }
    internal string Source { get; }
    internal string SourceHash { get; }
    internal string SuiteHash { get; }
    internal IReadOnlyList<PageCase> Cases { get; }
    internal PageContract(int size)
    {
        if (size is < 2 or > 22) throw new ArgumentOutOfRangeException(nameof(size));
        Size = size;
        Source = ProgramFor(PageChange.Original);
        SourceHash = CallFacts.Digest(Source);
        int smaller = size == 2 ? 3 : 2;
        int other = size == 10 ? 7 : 10;
        Cases = Array.AsReadOnly<PageCase>([
            new("first", 45, 1, size),
            new("second", 45, 2, size),
            new("last", 45, (45 + size - 1) / size, size),
            new("beyond", 45, (45 + size - 1) / size + 1, size),
            new("empty", 0, 1, size),
            new("single", 1, 1, size),
            new("full-last", size * 3, 3, size),
            new("one-left", size * 2 + 1, 3, size),
            new("changed-size", 45, 2, other),
            new("small-pages", 23, 4, smaller),
            new("gapped-ids", 55, 3, other, 104, 7),
            new("deep-page", 128, 8, other)
        ]);
        SuiteHash = CallFacts.Digest(JsonSerializer.Serialize(new
        {
            Version, Cases, Expected = Cases.Select(c => c.Expected())
        }, Store.Compact));
    }

    internal string Patch(PageChange change) => change switch
    {
        PageChange.Original => "var rows = tasks.Skip(page - 1).Take(pageSize);",
        PageChange.Relative => "var rows = tasks.Skip((page - 1) * pageSize).Take(pageSize);",
        PageChange.FixedSize => $"var rows = tasks.Skip((page - 1) * {Size}).Take(pageSize);",
        PageChange.Difference => "var rows = tasks.Skip(page * pageSize - pageSize).Take(pageSize);",
        _ => throw new ArgumentOutOfRangeException(nameof(change))
    };

    internal PageChange Identify(string patch)
    {
        foreach (var change in Enum.GetValues<PageChange>()) if (patch == Patch(change)) return change;
        throw new System.IO.InvalidDataException("Unrecognized edit. The fixed exercise accepts only its built-in one-line patches.");
    }

    internal string ProgramFor(PageChange change) =>
        "using System.Linq;\npublic static class Pagination\n{\n" +
        $"    // Example page size: {Size}\n    public static int[] Rows(int[] tasks, int page, int pageSize)\n    {{\n" +
        "        " + Patch(change) + "\n        return rows.ToArray();\n    }\n}\n";

    // Built into the desktop app. The optional integration test independently
    // compiles each canonical C# edit and compares every returned ID with this.
    internal PageOutcome[] Evaluate(PageChange change) => Cases.Select(c =>
    {
        int skip = change switch
        {
            PageChange.Original => c.Page - 1,
            PageChange.Relative => (c.Page - 1) * c.Size,
            PageChange.FixedSize => (c.Page - 1) * Size,
            PageChange.Difference => c.Page * c.Size - c.Size,
            _ => throw new ArgumentOutOfRangeException(nameof(change))
        };
        return new PageOutcome(c.Id, c.Expected(), c.Input().Skip(skip).Take(c.Size).ToArray());
    }).ToArray();
}
