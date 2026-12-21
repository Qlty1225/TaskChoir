using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private UIElement ProfilesPage()
    {
        var body = Col(Txt(T("正在读取本地记录…", "Reading local history…"), 14, Muted));
        var token = (historySearch = new CancellationTokenSource()).Token;
        var archive = records;
        var table = archive.Profiles();
        async void Load()
        {
            try
            {
                var report = await Task.Run(() => table(token), token);
                if (token.IsCancellationRequested || view != View.Profiles || records != archive) return;
                body.Children.Clear();
                if (store.HistoryUnavailable)
                    body.Children.Add(Txt(T("记录目录不可用。请在偏好设置中恢复访问。",
                        "History folder unavailable. Restore access in Settings."), 14, Red, false, true));
                else ShowProfiles(body, report);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception)
            {
                if (token.IsCancellationRequested) return;
                body.Children.Clear();
                body.Children.Add(Txt(T("档案暂时无法读取，请检查记录目录后重试。",
                    "Unable to read profiles. Check the history folder and try again."), 14, Red, false, true));
            }
        }
        Load();
        return Col(Spread(Txt(T("成员表现", "Member outcomes"), 22, Ink, true),
                Buttons(Btn(T("刷新", "Refresh"), () => Go(View.Profiles), "\uE72C", "plain", true),
                    Btn(T("返回调用记录", "Back to call log"), () => Go(View.Activity), "\uE72B", "soft", true))),
            Space(6), Txt(T("只分析当前目录内已保存的记录。任务类型由关键词推断。收到答复只代表调用成功，质量由你评价。",
                "Saved sessions in this folder only. Task types are inferred from keywords. Rate the work yourself. A reply confirms delivery only."), 13, Muted, false, true),
            Space(15), body);
    }

    private static string VersionLabel(MemberIdentity id)
    {
        string unknown = T("未回报", "Unreported");
        string model = id.Observed ?? unknown;
        return T("回报模型 ", "Reported model ") + model + T("   ·   版本 ", "   ·   Version ") + (id.Version ?? unknown);
    }

    private static string SourceLabel(MemberIdentity id)
    {
        string missing = T("未提供", "Unavailable");
        var connection = Providers.Get(id.Adapter);
        string client = connection?.IsApi == true ? "TaskChoir " + (id.AppVersion ?? missing) :
            (id.Client ?? connection?.Title ?? id.Adapter.ToString()) + " " + (id.ClientVersion ?? missing);
        return (connection?.Format ?? id.Adapter.ToString()) + "  ·  " + (id.Target ?? missing) + "  ·  " + client +
            T("   ·   请求模型 ", "   ·   Requested ") + (id.Requested ?? missing) + "  ·  " + id.Source.Caption() +
            (id.Effort == null ? "" : T("  ·  请求推理 ", "  ·  Effort requested ") + ModelOptions.Label(id.Effort)) +
            (id.ObservedEffort == null ? "" : T("  ·  回报 ", "  ·  Reported ") + ModelOptions.Label(id.ObservedEffort)) +
            (id.SessionEffort == null ? "" : T("  ·  会话 ", "  ·  Session ") + ModelOptions.Label(id.SessionEffort));
    }

    private void ShowProfiles(StackPanel body, MemberProfiles report)
    {
        var topics = AssignmentPlanner.Catalog();
        var groups = report.Rows.OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(row => row.Key.Area).ThenBy(row => row.Key.Phase).ThenBy(row => row.Key.Member.Observed)
            .ThenBy(row => row.Key.Member.Version).ToArray();
        var names = groups.GroupBy(row => row.Key.Member).ToDictionary(g => g.Key, g => g.First().Name);
        var pairs = report.Comparisons().OrderBy(p => p.Pair.Area).ThenBy(p => names[p.Pair.First]).ToArray();
        string PairName(PairKey key) => names[key.First] + "  /  " + names[key.Second];
        Border Total(string label, int n) => Box(Col(Txt(label, 12, Muted, true, true), Space(3),
            Txt(n.ToString("N0"), 20, Ink, true)), White, 12, 13);
        body.Children.Add(Columns([Total(T("任务", "Sessions"), report.Sessions), Total(T("调用", "Attempts"), report.Calls),
            Total(T("人工评价", "Assessments"), report.Rated), Total(T("明确偏好", "Preferences"), report.Votes)], 8));
        body.Children.Add(Space(9));
        string counts = T($"不分高下 {report.Ties}   ·   均不合适 {report.Neither}   ·   排除任务 {report.Excluded}",
            $"Ties {report.Ties}   ·   None suitable {report.Neither}   ·   Sessions excluded {report.Excluded}");
        int unreadable = report.Unreadable + store.Unreadable;
        if (unreadable > 0 || report.Invalid > 0)
            counts += T($"   ·   无法读取 {unreadable}   ·   无效评价或盲选 {report.Invalid}",
                $"   ·   Unreadable {unreadable}   ·   Invalid reviews {report.Invalid}");
        body.Children.Add(Spread(Txt(counts, 12, Muted, false, true), Btn(T("统计口径", "How to read"), ProfileHelp, style: "link", small: true)));
        if (groups.Length == 0)
        {
            body.Children.Add(Space(14));
            body.Children.Add(Box(Txt(T("还没有可统计的调用。完成一次正常任务后，可在答复下方点「评价答复」。验证调用、离线示例和临时会话不计入。",
                "No eligible calls yet. After a regular session, choose Rate reply under an answer. Test calls, offline examples and temporary sessions are excluded."), 14, Muted, false, true)));
            return;
        }

        int area = 0, phase = 0, offset = 0;
        bool compare = false;
        const int pageSize = 10;
        var rows = Col();
        var modes = Row();
        var filter = Input("", T("查找成员或模型", "Find agent or model"), 120);
        ComboBox phasePicker = null!;
        var areaPicker = Pick(topics.Select(t => t.Name).Prepend(T("全部任务类型", "All task types")), 0,
            i => { area = i; Reset(); }, T("任务类型", "Task type"));
        phasePicker = Pick(Enum.GetValues<Phase>().Select(p => p.Caption()).Prepend(T("全部步骤", "All steps")), 0,
            i => { phase = i; Reset(); }, T("步骤类型", "Step type"));
        areaPicker.Width = 188; phasePicker.Width = 145;
        areaPicker.Name = "ProfileArea"; phasePicker.Name = "ProfilePhase";
        pageQuery = filter;
        filter.Name = "ProfileFilter";
        filter.TextChanged += (_, _) => Reset();
        void Reset() { offset = 0; Render(); }
        void SetMode(bool paired)
        {
            compare = paired;
            phasePicker.Visibility = paired ? Visibility.Collapsed : Visibility.Visible;
            Reset();
        }
        body.Children.Add(Space(11));
        body.Children.Add(Spread(modes, Row(areaPicker, X(7), phasePicker)));
        body.Children.Add(Space(9));
        body.Children.Add(Hint(filter, T("查找成员、模型或版本", "Search by agent, model or version")));
        body.Children.Add(Space(13)); body.Children.Add(rows);

        bool Match(MemberIdentity id) =>
            (names[id] + " " + VersionLabel(id) + " " + SourceLabel(id)).Contains(filter.Text.Trim(), StringComparison.CurrentCultureIgnoreCase);
        void Render()
        {
            rows.Children.Clear();
            modes.Children.Clear();
            modes.Children.Add(Btn(T("分组统计", "By member"), () => SetMode(false), style: compare ? "plain" : "main", small: true));
            modes.Children.Add(X(6));
            modes.Children.Add(Btn(T("固定分配对照", "Fixed baseline"), () => SetMode(true), style: compare ? "main" : "plain", small: true));
            if (!compare)
            {
                var selected = groups.Where(row => (area == 0 || row.Key.Area == area - 1) &&
                    (phase == 0 || (int)row.Key.Phase == phase - 1) && Match(row.Key.Member)).ToArray();
                foreach (var group in selected.Skip(offset).Take(pageSize))
                {
                    rows.Children.Add(MemberCard(group, topics[group.Key.Area].Name));
                    rows.Children.Add(Space(10));
                }
                Pages(selected.Length);
            }
            else
            {
                var selected = pairs.Where(p => (area == 0 || p.Pair.Area == area - 1) && (Match(p.Pair.First) || Match(p.Pair.Second))).ToArray();
                int unique = pairs.Sum(p => p.Unique);
                rows.Children.Add(Txt(T($"同条件双人偏好 {report.Qualified}/{report.Votes}，去重后 {unique} 条。每次预测至少需要 {PairHistory.MinimumPrior} 条更早、不同指令的已知偏好。",
                    $"Matched pairs {report.Qualified}/{report.Votes}, {unique} distinct prompts within groups. Each prediction needs {PairHistory.MinimumPrior} distinct prior prompts with earlier decisions."), 13, Ink, true, true));
                rows.Children.Add(Space(10));
                foreach (var item in selected.Skip(offset).Take(pageSize))
                {
                    var key = item.Pair;
                    string detail = T($"固定首位获选 {item.FirstChosen}/{item.Unique}   ·   重复指令排除 {item.Repeated}",
                        $"First member preferred {item.FirstChosen}/{item.Unique}   ·   Repeats excluded {item.Repeated}");
                    var outcome = item.Tested == 0 ? T("可回测样本不足，不排名。", "Too few eligible votes to compare. No ranking.") :
                        T($"同一批后续偏好中，固定首位命中 {item.FixedMatches}/{item.Tested}，历史多数命中 {item.PriorMatches}/{item.Tested}。",
                          $"On the same later decisions, first member matched {item.FixedMatches}/{item.Tested}. Prior majority matched {item.PriorMatches}/{item.Tested}.");
                    string Context(MemberIdentity id) => names[id] + "   ·   " + VersionLabel(id) + "\n" + SourceLabel(id);
                    rows.Children.Add(Box(Col(Txt(PairName(key) + "    ·    " + topics[key.Area].Name, 15, Ink, true, true), Space(6),
                        Txt(detail + $"   ·   {key.BudgetMs / 1000d:0.##} s   ·   " + T("分组 ", "Group ") + key.Context[..8], 12, Muted, false, true), Space(8),
                        Txt(outcome, 13, Violet, true, true), Space(10), Txt(Context(key.First), 12, Muted, false, true), Space(7),
                        Txt(Context(key.Second), 12, Muted, false, true))));
                    rows.Children.Add(Space(10));
                }
                Pages(selected.Length);
            }
        }
        void Pages(int count)
        {
            if (count == 0)
                rows.Children.Add(Box(Txt(compare ? T("没有符合条件的双人对照。查看统计口径了解纳入条件。",
                    "No eligible pair. See How to read for inclusion criteria.") : T("没有匹配的成员。", "No matching member."), 13, Muted, false, true)));
            if (count <= pageSize) return;
            void StepPage(int by) { offset += by; Render(); currentScroll?.ScrollToTop(); }
            var prev = Btn(T("上一页", "Previous"), () => StepPage(-pageSize), small: true);
            var next = Btn(T("下一页", "Next"), () => StepPage(pageSize), small: true);
            prev.IsEnabled = offset > 0; next.IsEnabled = offset + pageSize < count;
            rows.Children.Add(Spread(Txt($"{offset / pageSize + 1} / {(count + pageSize - 1) / pageSize}", 13, Muted), Buttons(prev, next)));
        }
        Render();
    }

    private static UIElement MemberCard(ProfileRow row, string area)
    {
        var id = row.Key.Member;
        UIElement Measure(string name, int n, int d) => Col(Txt(name, 12, Muted, false, true), Space(4),
            Txt(ProfileRow.Rate(n, d), 13, d == 0 ? Muted : Ink, true, true));
        var title = Spread(Txt(row.Name, 16, Ink, true, true), Pill(area + "   ·   " + row.Key.Phase.Caption()));
        var metrics = Columns([Measure(T("调用成功", "Reply rate"), row.Replies, row.Calls),
            Measure(T("步骤重试", "Retried steps"), row.Retried, row.Initial),
            Measure(T("需修改", "Needs revision"), row.Revision, row.Rated),
            Measure(T("采纳", "Adopted"), row.Adopted, row.Rated)]);
        var detail = T($"可评价 {row.Rateable}   ·   未评价 {row.Unrated}   ·   未采纳 {row.Rejected}   ·   盲选获选 ",
            $"Eligible {row.Rateable}   ·   Unrated {row.Unrated}   ·   Rejected {row.Rejected}   ·   Preferred ") +
            ProfileRow.Rate(row.Preferences, row.Opportunities);
        var card = Col(title, Space(8), Txt(VersionLabel(id), 13, Violet, true, true), Space(4),
            Txt(SourceLabel(id), 12, Muted, false, true), Space(13), Rule(), Space(12), metrics, Space(12),
            Txt(detail, 12, Muted, false, true));
        if (row.ProjectSteps > 0)
        {
            bool first = row.Key.Phase == Phase.Work;
            var grade = first ? T("项目首轮通过", "Project first passes") : T("项目返工通过", "Revision passes");
            var measures = new List<UIElement> { Measure(grade, row.ProjectPassed, row.ProjectGraded) };
            if (first) measures.Add(Measure(T("实际返工", "Reworked"), row.ProjectReworked, row.ProjectGraded));
            measures.Add(Measure(T("已写回", "Applied"), row.ProjectApplied, row.ProjectPassed));
            card.Children.Add(Space(10));
            card.Children.Add(Box(Col(Columns(measures), Space(7),
                Txt(T($"未评分 {row.ProjectSteps - row.ProjectGraded}   ·   已撤销写回 {row.ProjectRestored}",
                    $"Ungraded {row.ProjectSteps - row.ProjectGraded}   ·   Undone {row.ProjectRestored}"), 12, Muted, false, true)),
                Light, 9, 10, Clear));
        }
        return Box(card);
    }

    private void ProfileHelp()
    {
        var help = Col();
        void Add(string heading, string description)
        {
            help.Children.Add(Txt(heading, 14, Ink, true, true)); help.Children.Add(Space(5));
            help.Children.Add(Txt(description, 13, Muted, false, true)); help.Children.Add(Space(14));
        }
        Add(T("统计范围", "Included sessions"),
            T("仅统计当前目录有回执的已保存任务。排除临时会话、验证调用、本地示例、队列中和保存失败的任务。任务类型依照当前关键词推断。按连接、模型、版本、客户端和步骤拆分，缺失项不以请求值填充。",
              "Saved work with receipts in this folder. Excludes temporary, test, demo, running, queued and unsaved work. Current keywords infer task type. Groups separate connections, models, versions, clients and steps. A requested ID never fills missing evidence."));
        Add(T("成功和重试", "Delivery and retries"),
            T("调用成功为有完整答复回执的次数除以调用尝试数。重试为有第二次调用的步骤数除以初次调用的步骤数，归于首个版本。任务交付质量需另行验收。",
              "Reply rate counts complete receipts among all call attempts. Retried steps count steps with another call among initial steps on the first version. Verify correctness separately."));
        Add(T("项目验收", "Project checks"),
            T("执行和返工分别统计。按有首份答复且验收完毕的步骤计，包括格式被拒的提交。没有答复、验收未结束和手动重试另列未评分。实际返工按执行步骤中发起过返工调用的比例计。写回只统计仍标为已应用的通过方案，撤销另列。",
              "First and revised submissions are separate. Graded steps include rejected edits. Missing replies, incomplete checks and manual retries are ungraded. Rework counts initial steps with a revision call. Applied counts passing proposals still marked as applied. Undone writes are separate."));
        Add(T("人工评价", "Explicit assessments"),
            T("采纳和需修改仅以实际评价数为分母，归于最终答复。未评价不计为拒绝。没有分母时显示横线。确认的偏好单独统计，不分高下和均不合适另列。",
              "Adoption and revision use rated final replies only. Unrated is distinct from rejected. A dash means no denominator. Decisive preferences are separate from ties and unsuitable outcomes."));
        Add(T("固定分配对照", "Fixed baseline"),
            T("只纳入同一指令、同一 API 协议、相同固定时限且未延长的双人盲选。两方各执行一次并回报模型和版本。按首位顺序分组，同一指令只取首次。历史多数只用开始前已投出的票，平票取首位。这里比较个人偏好，未控制供应商内部设置和费用，不能推断模型优劣。不会替你改派或发送。",
              "Only two-way, one-call blind votes with matching prompts, API protocol and unchanged fixed deadlines qualify. Both replies must report model and version. Group by ordered pair. Count each prompt once. Earlier votes must predate the next start. Ties keep the first member. Personal preferences do not establish model quality. Provider internals and prices can differ. No calls or assignments change."));
        Modal(T("统计口径", "How to read"), help, Buttons(Btn(T("关闭", "Close"), CancelDialog)), 620);
    }
}
