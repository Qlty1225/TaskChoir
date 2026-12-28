namespace TaskChoir;

internal sealed record AnswerSection(Part Part, string Text, (int Start, int Length)[] Pages)
{
    private bool[]? literal;
    internal bool Literal(int page) => (literal ??= PaperLayout.LiteralPages(Text, Pages))[page];
    internal string Title => Part.Name + "   ·   " + Part.Phase.Caption();

    internal (int Index, int Start, int Length) Window(int offset, int matchLength)
    {
        int page = Array.FindLastIndex(Pages, p => p.Start <= offset);
        var (start, count) = Pages[page];
        // An occurrence that straddles the next segment is visible in one selection.
        int end = Math.Max(start + count, offset + matchLength);
        while (end < Text.Length && !TextLimits.Boundary(Text, end)) end++;
        return (page, start, end - start);
    }
}

internal sealed record AnswerReader(AnswerSection[] Items)
{
    internal static AnswerReader? Open(Session run)
    {
        if (run.Probe || run.InQueue || run.Comparison != null && UserFeedback.BallotFor(run) is not { State: not Preference.Pending }) return null;
        var sections = run.Parts.Where(p => p.Status == Step.Done && !string.IsNullOrWhiteSpace(p.Answer))
            .OrderBy(p => p.Phase == Phase.Synthesis ? 0 :
                run.Flow == Flow.Relay && run.Coordinator == null && run.Project == null && p == run.Parts[^1] ? 1 :
                p.Phase is Phase.Work or Phase.Refinement ? 2 : 3)
            .Select(p => new AnswerSection(p, p.Answer, TextLimits.Pages(p.Answer).ToArray())).ToArray();
        return sections.Length == 0 ? null : new(sections);
    }

    internal AnswerMatches Search(string query, int? only = null)
    {
        var hits = new List<int>[Items.Length];
        int count = 0;
        for (int i = 0; i < Items.Length; i++)
        {
            hits[i] = [];
            if (string.IsNullOrEmpty(query) || only.HasValue && only != i) continue;
            string value = Items[i].Text;
            for (int pos = 0; pos < value.Length;)
            {
                int start = value.IndexOf(query, pos, StringComparison.OrdinalIgnoreCase);
                if (start < 0) break;
                int end = start + query.Length;
                if (TextLimits.Boundary(value, start) && TextLimits.Boundary(value, end))
                {
                    hits[i].Add(start);
                    count++;
                }
                pos = end;
            }
        }
        return new(hits, count, query.Length);
    }
}

internal sealed record AnswerMatches(List<int>[] Positions, int Count, int Length)
{
    internal (int Section, int Offset) At(int index)
    {
        if (Count == 0) throw new ArgumentOutOfRangeException(nameof(index));
        index = (index % Count + Count) % Count;
        for (int i = 0; i < Positions.Length; i++)
        {
            if (index < Positions[i].Count) return (i, Positions[i][index]);
            index -= Positions[i].Count;
        }
        throw new ArgumentOutOfRangeException(nameof(index));
    }

    internal int AtOrAfter(int section, int offset)
    {
        int index = Positions[section].BinarySearch(offset);
        int before = 0;
        for (int i = 0; i < section; i++) before += Positions[i].Count;
        return before + (index >= 0 ? index : ~index);
    }
}
