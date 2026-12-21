using System.Text.RegularExpressions;
using static TaskChoir.Words;

namespace TaskChoir;

internal static class AssignmentPlanner
{
    // Code is persisted by correction rules. It must not depend on order or UI language.
    internal sealed record Scenario(string Code, string Name, string Cues, string[] Skills, string[] Roles);
    internal sealed record Suggestion(Seat Seat, string Reason, int Order);

    internal static List<Scenario> Catalog() => [
        new("bug", T("缺陷修复","Bug fix"),
            "bug fix error exception crash traceback incorrect duplicate regression broken 报错 缺陷 修复 异常 崩溃 错误 重复 回归 故障",
            ["后端 开发 实现 修复 代码 coder implement developer backend patch", "复现 调试 根因 排查 调查 debug investigat reproduce reviewer review 审查", "测试 边界 验证 用例 test regression qa"], [
            T("定位根因，给出最小代码补丁并解释改动。","Identify the root cause and propose a minimal patch."),
            T("构造最小复现，核对修复前后的实际输出。","Reproduce the bug and compare outputs before and after the fix."),
            T("编写边界用例，检查回归风险和遗漏的输入。","Write boundary tests and check for regressions.")]),
        new("decision", T("方案对比","Decision brief"),
            "compare decision option tradeoff choice 方案 选型 对比 比较 取舍 评估 决策",
            ["规划 方案 设计 plan arch propos", "质疑 风险 审查 risk review critic", "验收 评估 对比 比较 evaluat compar analyst"], [
            T("提出可执行的方案，说明最小成本和关键假设。","Propose a practical plan with costs and assumptions."),
            T("寻找反例、失败条件与更便宜的替代办法。","Find counterexamples, failure modes, and cheaper options."),
            T("定义验收标准，并比较收益、代价与不确定性。","Define acceptance criteria and compare benefits, costs, and uncertainty.")]),
        new("review", T("代码评审","Code review"),
            "review refactor maintainability pull_request 评审 审查 重构 性能 可维护性 代码检查",
            ["审查 评审 正确性 review audit critic", "测试 用例 复现 test qa regress", "性能 维护 架构 优化 optim perf arch maintain"], [
            T("独立检查功能正确性与边界条件，引用源文件位置。","Check correctness and boundary cases. Cite file locations."),
            T("检查回归风险和测试缺口，给出最小可复现用例。","Look for regressions and missing tests. Provide minimal test cases."),
            T("评估可维护性和性能，按影响排序给出修改建议。","Assess maintainability and performance. Prioritize changes by impact.")]),
        new("editing", T("文稿审校","Editorial review"),
            "rewrite proofread polish edit article copywriting 润色 改写 审校 校对 文稿 文章 排版 表述",
            ["证据 核对 审查 核实 fact review verif", "结构 逻辑 编辑 架构 structure edit outline", "写作 润色 撰写 文案 表达 writ copy polish"], [
            T("逐条核对证据与表述，列出缺少支持的结论。","Check claims against evidence and flag unsupported conclusions."),
            T("重组结构，使论点、因果和限制更清晰。","Restructure the argument. Make assumptions and limits explicit."),
            T("按目标读者润色示例段落，保留事实和语气。","Edit a sample for the intended reader. Preserve facts and voice.")]),
        new("feature", T("功能开发","Feature development"),
            "implement feature develop build component function interface 新增 功能 实现 开发 接口 组件 模块 搭建",
            ["需求 接口 产品 设计 架构 product arch design analy", "开发 实现 编码 后端 前端 coder dev engineer implement", "测试 验证 兼容 用例 qa test check"], [
            T("梳理需求，设计接口和验收标准。","Define the interface and acceptance criteria."),
            T("基于现有约束，给出可直接审阅的实现代码。","Propose reviewable code that fits the existing constraints."),
            T("补充单元测试、集成测试和兼容性检查。","Add unit tests, integration scenarios and compatibility checks.")]),
        new("research", T("资料研究", "Research"),
            "research sources investigate evidence survey 研究 调研 搜集 资料 文献 综述 来源",
            ["调研 搜索 资料 来源 检索 search research source", "核实 证据 审查 fact review evidence", "分析 综合 归纳 写作 analyst synth writ"], [
            T("整理与问题直接相关的资料，逐项注明来源和日期。","Gather relevant material with sources and dates."),
            T("核对关键说法，列出证据中的矛盾和缺口。","Check key claims and identify conflicting or missing evidence."),
            T("归纳可用证据，按可信度区分结论、推断和未知项。","Synthesize the evidence, separating facts, inferences and unknowns.")]),
        new("general", T("通用任务", "General"), "",
            ["执行 实施 开发 deliver implement dev", "审查 测试 风险 review test critic", "规划 计划 方案 plan design"], [
            T("根据目标给出一份完整、可直接使用的交付稿。","Produce a complete, usable first answer to the brief."),
            T("检查关键假设与遗漏，提出具体的修正和验证办法。","Check assumptions and omissions. Propose corrections and ways to verify them."),
            T("拆解执行顺序，列出依赖、验收条件和备选方案。","Plan the steps, dependencies, acceptance criteria and alternatives.")])
    ];

    // Favor the user's opening request over code samples and attached material.
    internal static Scenario Classify(IReadOnlyList<Scenario> catalog, string brief)
    {
        string lead = brief.Split('\n', 2)[0];
        static string WordsOf(string text) => " " + Regex.Replace(text.ToLowerInvariant(), "[^a-z]+", " ") + " ";
        string firstWords = WordsOf(lead), allWords = WordsOf(brief);
        int best = 0;
        var choice = catalog[^1];
        foreach (var item in catalog)
        {
            int score = 0;
            foreach (var cue in item.Cues.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                bool latin = char.IsAsciiLetter(cue[0]);
                string term = latin ? " " + cue.Replace('_', ' ') + " " : cue;
                if ((latin ? firstWords : lead).Contains(term, StringComparison.Ordinal)) score += 4;
                else if ((latin ? allWords : brief).Contains(term, StringComparison.Ordinal)) score++;
            }
            if (score > best) (best, choice) = (score, item);
        }
        return choice;
    }

    internal static string[] Duties(Scenario item) => [
        .. item.Roles,
        T("识别依赖和兼容性限制，提出可执行的替代路径。", "Identify dependencies, compatibility limits and practical alternatives."),
        T("从使用者视角检查交付内容，补充操作步骤与示例。", "Review the result as a user. Supply steps and examples."),
        T("按任务要求逐项验收，列出尚需验证的结论与风险。", "Check the acceptance criteria and list residual risks and unverified claims.")
    ];

    internal static List<Suggestion> Suggest(Scenario scenario, IReadOnlyList<Agent> members)
    {
        if (members.Count is < 1 or > 6) throw new ArgumentOutOfRangeException(nameof(members));
        if (members.Count == 1)
            return [new(new Seat(members[0].Id, T("独立完成全部任务并说明验证方法。", "Complete the entire brief and explain how to verify the result.")),
                T("单人负责完整交付", "Single member covers the brief"), 0)];

        string[] traits = [.. scenario.Skills, "兼容 依赖 备选 迁移 compat migration depend alternative",
            "说明 文档 体验 用户 doc user writer ux", "验收 质量 风险 交付 acceptance quality risk release"];
        var duties = Duties(scenario);
        int n = members.Count;
        var score = new int[n, 6];
        for (int i = 0; i < n; i++)
        {
            for (int d = 0; d < 6; d++)
            {
                var terms = traits[d].Split(' ', StringSplitOptions.RemoveEmptyEntries);
                bool Matches(string s) => terms.Any(t => s.Contains(t, StringComparison.OrdinalIgnoreCase));
                score[i, d] = (Matches(members[i].Role) ? 10 : 0) + (Matches(members[i].Label) ? 2 : 0);
            }
        }

        // At most six seats. Check all arrangements so a broad match cannot take
        // the only useful duty from a specialist. Reserve the main deliverables.
        int best = -1;
        int[] path = new int[n], chosen = [];
        void Search(int i, int taken, int value)
        {
            if (i == n)
            {
                int required = n == 2 ? 0b001 : 0b111;
                if ((taken & required) == required && value > best)
                {
                    best = value;
                    chosen = (int[])path.Clone();
                }
                return;
            }
            for (int d = 0; d < (n <= 3 ? 3 : 6); d++)
            {
                int bit = 1 << d;
                if ((taken & bit) != 0) continue;
                path[i] = d;
                Search(i + 1, taken | bit, value + score[i, d]);
            }
        }
        Search(0, 0, 0);
        return members.Select((member, i) =>
        {
            int d = chosen[i];
            string why = score[i, d] >= 10 ? T("默认分工匹配", "Default assignment") :
                score[i, d] > 0 ? T("成员名称匹配", "Member name") : T("补齐分工", "Remaining duty");
            return new Suggestion(new Seat(member.Id, duties[d]), why, d);
        }).ToList();
    }
}
