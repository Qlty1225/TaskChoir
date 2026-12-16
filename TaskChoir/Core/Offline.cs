using System.Text.RegularExpressions;
using static TaskChoir.Words;

namespace TaskChoir;

internal static class Offline
{
    public static string Sample => T(
        "周五产品发布会 · 筹备纪要\n\n周三前，林晓负责确认 3 个演示场景。\n移动端有 2 个阻塞问题，离线同步尚未通过验收。\n周四 16:00 前，陈宁负责核对报名名单，共 128 人。\n如果演示网络不稳定，切换到本地录屏。\n周五上午，请夏禾发送直播链接和会后问卷。",
        "Friday launch · Planning notes\n\nMia owns the 3 demos due Wednesday.\nMobile has 2 blockers. Offline sync is not ready.\nLeo to confirm 128 registrations by Thursday 16:00.\nIf Wi-Fi fails, use the recorded walkthrough.\nSam to send the stream link and survey on Friday.");
    private const RegexOptions Flags = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking;
    private static readonly Regex ActionLines = new(@"负责|请|待办|跟进|需要|截止|完成|安排|提交|确认|发送|交付|\b(owner|owns|todo|due|must|to (send|review|check|confirm|finish|prepare|ship)|deadline|action)\b|^\s*[-*]\s*\[ \]", Flags);
    private static readonly Regex RiskLines = new(@"风险|如果|阻塞|尚未|依赖|未完成|延期|延迟|受阻|超时|失败|不稳定|缺少|异常|\b(block(ed|ers?)?|risk[s]?|delay(ed)?|if|not ready|unresolved|fail(s|ed)?|missing|overdue)\b", Flags);
    private static readonly Regex Numbers = new(@"[+\-]?[0-9]+([:.,][0-9]+)*[％%]?", Flags);

    public static Output Analyze(Request request, CancellationToken token)
    {
        string W(string zh, string en) => request.Chinese ? zh : en;
        var lines = request.Original.Replace("\r", "").Split('\n');
        var entries = new List<string>();
        int hits = 0;
        bool metrics = request.Agent.Kind == Adapter.Metrics;
        for (int i = 0; i < lines.Length; i++)
        {
            token.ThrowIfCancellationRequested();
            string line = lines[i].Trim();
            if (line.Length == 0) continue;
            if (metrics)
            {
                var matches = Numbers.Matches(line);
                hits += matches.Count;
                if (matches.Count == 0) continue;
                if (entries.Count < 80)
                    entries.Add(string.Join("   ·   ", matches.Select(m => m.Value).Take(12).Select(m => Short(m, 32))) + "\n" + $"L{i + 1}   {Short(line, 260)}");
            }
            else
            {
                var pattern = request.Agent.Kind == Adapter.Actions ? ActionLines : RiskLines;
                if (!pattern.IsMatch(line)) continue;
                hits++;
                if (entries.Count < 80) entries.Add($"L{i + 1}   {Short(line, 320)}");
            }
        }
        string title = metrics ? W($"找到 {hits} 个数字片段", $"{hits} numeric fragments") :
            request.Agent.Kind == Adapter.Actions ? W($"找到 {hits} 条可能的行动项", $"{hits} possible actions") : W($"找到 {hits} 条风险提示", $"{hits} potential risks");
        string note = W("规则匹配，保留原文行号。", "Rule matches with source line numbers.");
        if (entries.Count == 80) note += W("最多展示 80 行。", "Up to 80 lines shown.");
        return new Output(title + "\n" + note + "\n\n" + string.Join("\n\n", entries));
    }
}
