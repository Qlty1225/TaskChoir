using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private static string RateText(decimal value) => value.ToString("0.########", CultureInfo.InvariantCulture);

    private static UIElement PriceDetails(ProjectPlan plan)
    {
        var prices = plan.Prices!;
        var details = Col(Txt(T("每百万 tokens 的输入和输出单价。只用于本机估算，不会发给成员。",
            "Input and output rates per million tokens. Local estimates only. Rates stay out of prompts."), 12.5, Muted, false, true));
        foreach (var rate in prices.Rates)
        {
            var member = plan.Team.Single(m => m.Id == rate.Member);
            details.Children.Add(Space(6));
            details.Children.Add(Txt($"{member.Name}   ·   {prices.Currency}   {RateText(rate.Input)} / {RateText(rate.Output)}", 13, Ink, false, true));
        }
        return new Expander { Header = T("核对本次单价", "Review rates"), Content = Box(details, Light, 8, 11, Clear) };
    }

    private void PriceEditor(ProjectDraft work)
    {
        var previous = work.Prices;
        var choice = Pick(ProjectPrices.Currencies, Array.IndexOf(ProjectPrices.Currencies, previous?.Currency ?? (Zh ? "CNY" : "USD")),
            _ => { }, T("币种", "Currency"));
        choice.Name = "RateCurrency";
        var rows = Col(Txt(T("按每百万 tokens 填写本次综合单价。未知请整行留空。费用按回报的输入、输出数量估算，不另算缓存、推理、工具或订阅费用。回报总额优先。",
            "Enter all-in rates per million tokens for this project. Leave unknown rows blank. Estimates use reported input and output counts. No separate cache, reasoning, tool or subscription charge. A reported total takes priority."), 13, Muted, false, true),
            Space(10), Labeled(T("所有估价使用同一币种", "Currency for all estimates"), choice),
            Space(15), Columns([Txt(T("参与成员", "Member"), 12.5, Muted, true), Txt(T("输入单价", "Input rate"), 12.5, Muted, true),
                Txt(T("输出单价", "Output rate"), 12.5, Muted, true)]));
        var fields = new List<(string Id, TextBox Input, TextBox Output)>();
        foreach (var member in work.Members)
        {
            var rate = previous?.Rates.FirstOrDefault(r => r.Member == member.Id);
            var input = Input(rate == null ? "" : RateText(rate.Input), member.Label + T(" 输入单价", " input rate"), 24);
            var output = Input(rate == null ? "" : RateText(rate.Output), member.Label + T(" 输出单价", " output rate"), 24);
            input.Name = "RateInput" + fields.Count;
            output.Name = "RateOutput" + fields.Count;
            fields.Add((member.Id, input, output));
            rows.Children.Add(Space(9));
            rows.Children.Add(Columns([Col(Txt(member.Label, 13, Ink, true, true), Space(4),
                Txt(member.Model.Length == 0 ? member.Transport : member.Model, 12, Muted, false, true)), input, output]));
        }
        rows.Children.Add(Space(12));
        rows.Children.Add(Txt(T("单价随当前项目保存。只用于事后核算，不限制实际扣费。完整报告包含金额，分享前请核对。",
            "Rates stay with this project. They do not cap spending. Review the amounts in full reports before sharing."), 12, Muted, false, true));
        void Back() => ConfigureChecks(work);
        void Save()
        {
            var rates = fields.Where(row => !string.IsNullOrWhiteSpace(row.Input.Text) || !string.IsNullOrWhiteSpace(row.Output.Text))
                .Select(row => new TokenRate(row.Id, TokenRate.Parse(row.Input.Text), TokenRate.Parse(row.Output.Text))).ToArray();
            work.Prices = rates.Length > 0 ? new(ProjectPrices.Currencies[choice.SelectedIndex], rates) : null;
            Back();
        }
        Modal(T("本次单价", "Trial rates"), rows, Buttons(Btn(T("取消", "Cancel"), Back, style: "quiet"),
            Btn(T("使用单价", "Use rates"), () => Safe(Save), style: "main")), 630, Back);
    }

    private void ShowArena(Session run)
    {
        var result = ProjectArena.Read(run);
        var plan = run.Project!;
        var list = Col(Txt(result.Headline(run), 16, Ink, true, true), Space(6), Txt(result.Note, 13, Violet, true, true),
            Space(8), Txt(result.Description(), 12.5, Muted, false, true), Space(12));
        UIElement Caption(string title) => Txt(title, 12, Muted, true, true);
        list.Children.Add(Columns([Caption(T("成员", "Member")), Caption(T("首轮通过项", "Initial checks")),
            Caption(T("返工通过项", "After revision")), Caption(T("累计用量与费用", "Total usage & cost"))], 8));
        foreach (var row in result.Entries)
        {
            var member = row.Member;
            var first = row.First;
            string title = (row.Rank is { } place ? $"#{place}   " : "") + member.Name;
            var actual = first.Latest is { ModelSource: ModelEvidence.Api or ModelEvidence.ClientResult or ModelEvidence.ClientUsage, ReportedModel: { } model }
                ? model : T("未回报模型", "Model unavailable");
            UIElement Detail(Part? part, ProjectUsage? measured)
            {
                if (part == null) return Txt("—", 14, Muted);
                bool success = part.Calls.Count == 1 && ProjectRun.Passed(run, part);
                var cell = Col(Txt(ArenaEntry.Score(plan, part), 14, success ? Mint : Ink, true, true));
                if (measured != null && part.Calls.Count == 1)
                {
                    cell.Children.Add(Space(4));
                    cell.Children.Add(Txt(measured.TimeLabel, 12, Muted, false, true));
                    cell.Children.Add(Txt(measured.CostLabel, 12, Muted, false, true));
                }
                return cell;
            }
            var who = Col(Txt(title, 13.5, row.Rank == 1 ? Violet : Ink, true, true), Space(4),
                Txt(member.Via + " · " + actual, 12, Muted, false, true));
            var usage = Col(Txt(row.Total.CostLabel, 13, Ink, true, true), Space(4),
                Txt($"{row.Total.Calls} " + T("次", row.Total.Calls == 1 ? "call" : "calls") + "   ·   " + row.Total.TimeLabel, 12, Muted, false, true),
                Txt(row.Total.Tokens, 12, Muted, false, true));
            var fields = Columns([who, Detail(first, row.Initial),
                Detail(row.Repair, row.Repair == null ? null : ProjectUsage.Measure(plan, [row.Repair])), usage], 8);
            list.Children.Add(Space(7));
            list.Children.Add(Box(fields, row.Rank == 1 ? Tint : Light, 9, 10, Clear));
        }
        list.Children.Add(Space(13));
        var sum = result.Total;
        list.Children.Add(Txt(T($"合计 {sum.Calls} 次调用    ·    {sum.TimeLabel}    ·    {sum.CostLabel}",
            $"Total {sum.Calls} calls    ·    {sum.TimeLabel}    ·    {sum.CostLabel}"), 13.5, Ink, true, true));
        list.Children.Add(Space(6));
        list.Children.Add(Txt(T("用量按输入 / 输出 tokens 展示，时间为各次调用之和。累计含手动重试。费用按回报总额或本次单价估算，用量不全时不估算。缺失或不能合计时显示 —。",
            "Usage shows input / output tokens. Times add up across calls, including manual retries. Costs use reported totals or local rates with complete counts. Missing or incompatible totals show —."), 12.5, Muted, false, true));
        list.Children.Add(Space(8));
        if (plan.Prices != null) list.Children.Add(PriceDetails(plan));
        var evidence = Col(Txt(T($"统一 {result.Checks} 项检查   ·   每次 {plan.Seconds} 秒   ·   返工上限 {Convert.ToInt32(plan.Repair)} 次",
            $"{result.Checks} checks   ·   {plan.Seconds}s per call   ·   Revision cap {Convert.ToInt32(plan.Repair)}"), 13, Ink, true, true));
        void Evidence(string label, string? hash)
        {
            evidence.Children.Add(Space(7));
            evidence.Children.Add(Txt(label, 12, Muted, true));
            evidence.Children.Add(Txt(hash ?? "—", 12, Ink, false, true));
        }
        Evidence(T("首轮指令 SHA-256", "First prompt SHA-256"), result.Prompt);
        Evidence(T("文件内容和可改范围 SHA-256", "Files and editable scope SHA-256"), result.Snapshot);
        Evidence(T("验收条件与预算 SHA-256", "Checks and budget SHA-256"), result.Contract);
        list.Children.Add(new Expander { Header = T("核对对比依据", "Comparison evidence"), Content = Box(evidence, Light, 9, 12, Clear) });
        Modal(T("竞技场对比", "Compare results"), list,
            Buttons(Btn(T("关闭", "Close"), CancelDialog, style: "quiet")), 755);
    }
}
