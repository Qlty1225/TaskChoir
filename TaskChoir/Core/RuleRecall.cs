using System.Text;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed record RecallPreferences(bool Suggest, string Include, string Exclude, bool Check)
{
    internal static readonly RecallPreferences Default = new(true, "", "", false);
    internal static string[] Phrases(string value) =>
        value.Split(['\n', '\r'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

    internal bool Valid(RuleTest test)
    {
        if (Check && test == RuleTest.Review || Include is not { Length: <= 824 } || Exclude is not { Length: <= 824 })
            return false;
        var positive = Phrases(Include);
        var negative = Phrases(Exclude);
        var all = positive.Concat(negative).ToArray();
        return positive.Length <= 8 && negative.Length <= 8 &&
            all.All(x => x.Length is >= 2 and <= 100 && x.Any(char.IsLetterOrDigit) && !x.Any(char.IsControl)) &&
            all.Select(RuleRecall.Normalize).Distinct().Count() == all.Length;
    }
}

internal sealed record RuleMatch(CorrectionRule Rule, string Why, int Score);
internal sealed record PhraseCheck(CorrectionRule Rule, Part Reply, bool Flagged, Finding? Human);

// All retrieval is local. Explicit cues gate matching when present. Without
// cues two separate concepts or several specific terms are required. No model,
// original answer, destination path, pasted attachment or rule literal is used.
internal static class RuleRecall
{
    private static readonly string[][] concepts = [
        ["语言", "语种", "language", "locale", "localization", "i18n"],
        ["选择器", "下拉框", "下拉菜单", "选择框", "selector", "picker", "dropdown", "combo box", "combobox"],
        ["分页", "翻页", "分頁", "pagination", "paging", "paginator"],
        ["页码", "页数", "页号", "page index", "page number", "pageindex", "pagenumber"],
        ["偏移", "起始位置", "下标", "offset", "skip", "starting index"],
        ["页长", "每页", "条数", "page size", "pagesize", "limit per page"],
        ["订单", "下单", "order", "orders", "checkout"],
        ["金额", "总价", "价格", "price", "amount", "total"],
        ["费用", "运费", "邮费", "免邮", "shipping", "fee", "postage", "delivery charge"],
        ["小数", "取整", "四舍五入", "rounding", "precision", "decimals"],
        ["超时", "时限", "timeout", "deadline", "time out"],
        ["中断", "取消", "撤回", "cancel", "cancellation", "interrupt"],
        ["重试", "重发", "再次提交", "retry", "retries", "resend"],
        ["密钥", "口令", "密码", "凭据", "password", "secret", "credential", "api key"],
        ["脱敏", "隐藏", "掩码", "redact", "redaction", "mask"],
        ["导出", "下载", "export", "download"],
        ["记录", "历史", "日志", "log", "logs", "history", "transcript"],
        ["编码", "乱码", "字符集", "encoding", "utf8", "utf 8", "charset"],
        ["引用", "出处", "来源", "citation", "references", "sources"],
        ["日期", "时区", "日期格式", "date", "timezone", "time zone"]
    ];

    private static readonly HashSet<string> common = new(StringComparer.Ordinal)
    {
        "bug", "fix", "please", "and", "for", "the", "this", "that", "must", "with", "from", "current",
        "should", "error", "show", "display", "use", "new", "add", "test", "check", "code", "repair", "task",
        "修复", "修改", "错误", "问题", "正确", "异常", "当前", "出现", "需要", "必须", "不要", "应该", "应当", "使用",
        "要求", "增加", "检查", "结果", "显示", "处理", "支持", "实现", "功能", "代码", "测试", "任务", "更新", "一个"
    };

    // Separate identifier boundaries before case folding. Retain letters
    // outside the Latin alphabet and compare CJK phrases without word breaks.
    internal static string Normalize(string text)
    {
        var b = new StringBuilder(text.Length);
        char prior = ' ';
        foreach (var raw in text)
        {
            char c = raw is >= '\uff01' and <= '\uff5e' ? (char)(raw - 0xfee0) : raw;
            if (!char.IsLetterOrDigit(c))
            {
                if (prior != ' ') b.Append(' ');
                prior = ' ';
                continue;
            }
            if (prior != ' ' && (Han(prior) != Han(c) || char.IsAsciiLetterLower(prior) && char.IsAsciiLetterUpper(c)))
                b.Append(' ');
            b.Append(char.ToLowerInvariant(c));
            prior = c;
        }
        return b.ToString().TrimEnd();
    }

    private static bool Han(char c) => c is >= '\u3400' and <= '\u9fff' or >= '\uf900' and <= '\ufaff';
    private static bool Contains(string text, string phrase)
    {
        if (phrase.Length == 0) return false;
        int start = 0;
        while (start < text.Length)
        {
            int at = text.IndexOf(phrase, start, StringComparison.Ordinal);
            if (at == -1) return false;
            int end = at + phrase.Length;
            if ((at == 0 || Han(phrase[0]) || text[at - 1] == ' ') &&
                (end == text.Length || Han(phrase[^1]) || text[end] == ' ')) return true;
            start = at + 1;
        }
        return false;
    }

    // Never infer relevance from a text attachment or the requirements
    // already copied by the composer. Scope still uses the ordinary topic.
    internal static string Lead(string text)
    {
        text = text.ReplaceLineEndings("\n");
        int length = Math.Min(text.Length, 4096);
        foreach (string marker in new[] { "\n\n[", "\n\n验收要求 · ", "\n\nAcceptance requirement · " })
        {
            int at = text.IndexOf(marker, 0, length, StringComparison.Ordinal);
            if (at >= 0) length = at;
        }
        return Normalize(text[..length]);
    }

    private sealed class Features(string text)
    {
        internal readonly int[] Groups = Enumerable.Range(0, concepts.Length)
            .Where(i => concepts[i].Any(x => Contains(text, x))).ToArray();
        internal readonly HashSet<string> Terms = TermsOf(text);

        private static HashSet<string> TermsOf(string text)
        {
            var terms = new HashSet<string>(StringComparer.Ordinal);
            foreach (string word in text.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (Han(word[0]))
                {
                    for (int i = 1; i < word.Length; i++) terms.Add(word.Substring(i - 1, 2));
                }
                else if (word.Length >= 3 && word.Any(char.IsLetter)) terms.Add(word);
            }
            terms.ExceptWith(common);
            return terms;
        }
    }

    private static bool Matches(string lead, string phrases) =>
        RecallPreferences.Phrases(phrases).Any(phrase => Contains(lead, Normalize(phrase)));

    internal static bool InCueScope(string lead, RecallPreferences preferences) =>
        !Matches(lead, preferences.Exclude) &&
        (string.IsNullOrWhiteSpace(preferences.Include) || Matches(lead, preferences.Include));

    internal static RuleMatch[] Find(IReadOnlyList<CorrectionRule> items, string folder, string brief,
        IReadOnlyCollection<Phase> stages, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        if (items.Count == 0 || string.IsNullOrWhiteSpace(brief)) return [];
        string topic = CorrectionRule.TopicFor(brief);
        var lead = Lead(brief);
        if (lead.Length == 0) return [];
        var query = new Features(lead);
        var matches = new List<RuleMatch>();
        foreach (var item in items)
        {
            token.ThrowIfCancellationRequested();
            var options = item.Recall ?? RecallPreferences.Default;
            if (!item.Enabled || !options.Suggest || !stages.Contains(item.Stage) || !item.InScope(folder, topic) ||
                !InCueScope(lead, options) || brief.Contains(item.Requirement, StringComparison.Ordinal)) continue;
            if (!string.IsNullOrWhiteSpace(options.Include))
            {
                matches.Add(new(item, T("命中自定提示词", "Matched a custom phrase"), 100));
                continue;
            }
            var reference = new Features(Normalize(item.Requirement + " " + item.Reason));
            var groups = query.Groups.Where(reference.Groups.Contains).ToArray();
            int shared = reference.Terms.Count(query.Terms.Contains);
            int min = Math.Min(query.Terms.Count, reference.Terms.Count);
            if (groups.Length < 2 && (shared < 3 || shared * 4 < min)) continue;
            var why = groups.Length >= 2
                ? string.Join(" · ", groups.Take(3).Select(i => T(concepts[i][0], concepts[i].First(s => char.IsAsciiLetter(s[0])))))
                : T($"有 {shared} 个相同关键词或字组", $"{shared} shared terms or character pairs");
            matches.Add(new(item, why, Math.Min(99, groups.Length * 10 + Math.Min(30, shared))));
        }
        return matches.OrderByDescending(o => o.Score).ThenByDescending(o => o.Rule.Created)
            .ThenBy(o => o.Rule.Id, StringComparer.Ordinal).Take(6).ToArray();
    }

    internal static string Apply(string brief, string folder, IReadOnlyList<RuleMatch> offered, string[] chosen)
    {
        if (chosen.Length == 0 || offered.Count > 6 || chosen.Distinct().Count() != chosen.Length ||
            chosen.Any(id => !offered.Any(x => x.Rule.Id == id)))
            throw new InvalidOperationException(T("请先选择要加入的要求。", "Select requirements first."));
        var selected = offered.Where(o => chosen.Contains(o.Rule.Id)).Select(o => o.Rule).ToArray();
        foreach (var rule in selected)
            if (rule.AppendTo(brief, folder) == brief) throw new InvalidOperationException(T("草稿已变。", "Draft changed."));
        // Evaluate every scope against the original brief. Do not let the
        // first addition change which later requirements can be selected.
        var additions = selected.Select(rule => rule.AppendTo(brief, folder)[brief.TrimEnd().Length..]).Distinct();
        var after = brief.TrimEnd() + string.Concat(additions);
        if (after.Length > TextLimits.Brief)
            throw new InvalidOperationException(T("加入后将超过 64,000 字符，草稿未变。", "The brief would exceed 64,000 characters. Draft unchanged."));
        return after;
    }

    // A user can explicitly convert an enabled worker check to a condition
    // on a selected final file. The proposal text itself includes old values.
    internal static FileRule? FileCheck(CorrectionRule rule, string folder, string topic, string lead, SourceFile target)
    {
        if (!target.Editable || rule.Stage != Phase.Work || !rule.Enabled || !rule.InScope(folder, topic) ||
            !InCueScope(lead, rule.Recall ?? RecallPreferences.Default) || rule.Test == RuleTest.Review) return null;
        var result = new FileRule(target.Path, rule.Test == RuleTest.Require ? FileTest.Contains : FileTest.Absent, rule.Literal);
        return result.Valid([target]) ? result : null;
    }

    // Recompute from the current protected book and matching receipts, never
    // persist machine judgements or any hint in portable session metadata.
    internal static bool? CheckEligible(CorrectionRule rule, Session run, Part part, string lead)
    {
        if (run.Project != null || !rule.Enabled || rule.Recall is not { Check: true } preferences ||
            !InCueScope(lead, preferences)) return null;
        return rule.Repeats(part.Answer);
    }

    internal static List<PhraseCheck> Inspect(IReadOnlyList<CorrectionRule> items, Session run, CancellationToken token = default)
    {
        var checks = new List<PhraseCheck>();
        if (run.Temporary || run.Offline || run.Probe || run.Project != null || run.Active || run.InQueue || run.SaveFailed ||
            !items.Any(r => r.Enabled && r.Recall is { Check: true })) return checks;
        string topic = CorrectionRule.TopicFor(run.Text), lead = Lead(run.Text);
        foreach (var part in run.Parts)
        {
            token.ThrowIfCancellationRequested();
            if (!UserFeedback.Rateable(run, part)) continue;
            string receipt = UserFeedback.Receipt(part);
            foreach (var rule in items)
            {
                token.ThrowIfCancellationRequested();
                if (!RuleFindings.MatchesReceipt(rule, run, part, topic, receipt)) continue;
                if (CheckEligible(rule, run, part, lead) is { } flagged)
                    checks.Add(new(rule, part, flagged, RuleFindings.Validated(rule, run, part, topic)));
            }
        }
        return checks;
    }
}
