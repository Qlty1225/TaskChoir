using System.Text.RegularExpressions;
using static TaskChoir.Words;

namespace TaskChoir;

// A small, repeatable exercise. Only the page size is a parameter.
// User-provided source code is never compiled or executed.
internal static class PaginationDemo
{
    public static string Brief(bool chinese, int size = 20) => chinese
        ? $"开发任务 · 修复 C# 分页查询\n任务 ID 从 1 到 45，按升序排列，页码从 1 开始。\nint pageSize = {size};\nvar rows = tasks.Skip(page - 1).Take(pageSize);\n第 2 页出现了第 1 页的记录。\n请复现问题，给出最小补丁并验证分页边界。"
        : $"Development task · Fix C# pagination\nTask IDs run from 1 to 45 in order. Pages start at 1.\nint pageSize = {size};\nvar rows = tasks.Skip(page - 1).Take(pageSize);\nPage 2 repeats records from page 1.\nReproduce the issue, propose a minimal patch and test the boundaries.";

    public static int PageSize(string text)
    {
        if (text.Length > 512) return 0;
        string input = text.Trim().Replace("\r", "");
        var match = Regex.Match(input, @"int pageSize = ([0-9]{1,2});", RegexOptions.CultureInvariant);
        if (!match.Success || !int.TryParse(match.Groups[1].Value, out int size) || size is < 2 or > 22) return 0;
        return input == Brief(true, size) || input == Brief(false, size) ? size : 0;
    }
    public static string Label(Adapter kind) => kind switch
    {
        Adapter.Actions => T("代码修复", "Patch"),
        Adapter.Risks => T("问题复现", "Reproduction"),
        _ => T("回归测试", "Regression tests")
    };
    public static string Role(Adapter kind) => kind switch
    {
        Adapter.Actions => T("计算正确的跳过条数，给出最小补丁", "Calculate the offset and propose a minimal patch"),
        Adapter.Risks => T("在测试数据中对照前两页，找出重复的 ID", "Compare the first two pages and locate duplicate IDs"),
        _ => T("用修复公式验证首页、第二页、末页和空列表", "Check the first, second and last pages, plus empty input")
    };
    public static Output Analyze(Adapter kind, int size, bool chinese)
    {
        string W(string zh, string en) => chinese ? zh : en;
        var tasks = Enumerable.Range(1, 45).ToArray();
        int[] Original(int page) => tasks.Skip(page - 1).Take(size).ToArray();
        int[] Fixed(int[] items, int page) => items.Skip((page - 1) * size).Take(size).ToArray();
        string Range(int[] ids) => ids.Length switch
        {
            0 => W("空列表", "Empty"),
            1 => $"ID {ids[0]}",
            _ => $"ID {ids[0]}–{ids[^1]}"
        };
        if (kind == Adapter.Actions)
        {
            const string patch = "var rows = tasks.Skip((page - 1) * pageSize).Take(pageSize);";
            return new Output(W($"第 2 页应跳过 {size} 条记录。\n\n", $"Page 2 must skip {size} records.\n\n") + patch +
                W($"\n\n修复后的第 2 页\n{Range(Fixed(tasks, 2))}", $"\n\nPage 2 after the fix\n{Range(Fixed(tasks, 2))}"));
        }
        if (kind == Adapter.Risks)
        {
            var first = Original(1);
            var second = Original(2);
            var duplicates = first.Intersect(second).ToArray();
            return new Output(W($"复现成功，重复 {duplicates.Length} 条记录。\n\n第 1 页   {Range(first)}\n第 2 页   {Range(second)}\n重复项   {Range(duplicates)}\n\nSkip 收到的是页码差值，只跳过了 1 条记录。",
                $"Reproduced {duplicates.Length} duplicate records.\n\nPage 1   {Range(first)}\nPage 2   {Range(second)}\nOverlap   {Range(duplicates)}\n\nSkip skips only one record on page 2."));
        }
        var pages = tasks.Chunk(size).ToArray();
        (string label, int[] actual, int[] expected)[] cases = [
            (W("首页", "First page"), Fixed(tasks, 1), pages[0]),
            (W("第二页", "Second page"), Fixed(tasks, 2), pages[1]),
            (W($"末页（第 {pages.Length} 页）", $"Last page ({pages.Length})"), Fixed(tasks, pages.Length), pages[^1]),
            (W("空输入", "Empty input"), Fixed([], 1), [])
        ];
        int passed = cases.Count(c => c.actual.SequenceEqual(c.expected));
        string details = string.Join("\n\n", cases.Select(c =>
            (c.actual.SequenceEqual(c.expected) ? "✓ " : "× ") + c.label + "   " + Range(c.actual)));
        return new Output(W($"修复公式通过 {passed}/{cases.Length} 个用例。", $"Fixed formula passed {passed}/{cases.Length} checks.") + "\n\n" + details);
    }
}
