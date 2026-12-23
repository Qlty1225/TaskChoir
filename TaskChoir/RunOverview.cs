using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private readonly Dictionary<Part, FrameworkElement> stepCards = [];
    private Action? refreshSteps;
    private Action? refreshStepTimes;
    private TextBox? dialogQuery;

    private static string StepColor(Step status) => status switch
    {
        Step.Done => "#35AD93", Step.Running => Violet, Step.Waiting => "#D79731",
        Step.Failed => "#DF6480", Step.Cancelled or Step.Skipped => "#B8BDCA", _ => "#E4E6F0"
    };

    private static string BriefProgress(Session run)
    {
        if (run.ImageRequested && run.Done && run.Project == null)
        {
            var (ready, expected) = AgentArtwork.CountImages(run);
            return T($"已收到 {run.Count} 份答复   ·   图片交付 {ready} / {expected}",
                $"{run.Count} {(run.Count == 1 ? "reply" : "replies")} received   ·   Images delivered {ready} / {expected}");
        }
        int live = run.Parts.Count(p => p.Status == Step.Running || p.Checking);
        int waiting = run.Parts.Count(p => p.Status == Step.Waiting);
        int stopped = run.Parts.Count(p => p.Status is Step.Failed or Step.Cancelled or Step.Skipped);
        var labels = new List<string> { T($"{run.Count} / {run.Parts.Count} 已完成", $"{run.Count} / {run.Parts.Count} completed") };
        if (live > 0) labels.Add(T($"{live} 进行中", $"{live} active"));
        if (waiting > 0) labels.Add(T($"{waiting} 待转交", $"{waiting} on hold"));
        if (stopped > 0) labels.Add(T($"{stopped} 未完成", $"{stopped} incomplete"));
        return string.Join("   ·   ", labels);
    }

    private void GoToStep(Session run, Part part)
    {
        CloseDialog();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (view != View.Run || selected != run || !stepCards.TryGetValue(part, out var card) || currentScroll == null) return;
            currentScroll.UpdateLayout();
            double top = card.TranslatePoint(new Point(), currentScroll).Y + currentScroll.VerticalOffset;
            card.Focus();
            currentScroll.ScrollToVerticalOffset(Math.Max(0, top - 44));
        }));
    }

    private void ShowSteps(Session run)
    {
        if (UserFeedback.BallotFor(run)?.State == Preference.Pending || run.Probe) return;
        var rows = Col();
        var times = new Dictionary<Part, TextBlock>();
        void Render()
        {
            times.Clear();
            rows.Children.Clear();
            rows.Children.Add(Txt(BriefProgress(run), 13.5, Ink, true, true));
            rows.Children.Add(Space(8));
            rows.Children.Add(Txt(T("按任务步骤列出。选择一行可定位到对应的详情。", "Select a step to jump to its details."), 12.5, Muted, false, true));
            for (int i = 0; i < run.Parts.Count; i++)
            {
                var p = run.Parts[i];
                var title = Txt($"{i + 1}.  " + p.Name + "   ·   " + p.Phase.Caption(), 14, Ink, true);
                var note = p.Status == Step.Running && p.Latest != null ? CallOutcome(p.Latest) :
                    p.Checking ? T("正在验收", "Verifying") : p.Status == Step.Waiting ? T("尚未发送", "Awaiting dispatch") :
                    p.Status == Step.Failed ? Short(p.Error, 100) : p.Status == Step.Done
                        ? T($"{p.Answer.Length:N0} 字符", $"{p.Answer.Length:N0} characters") : p.Status.Caption();
                var dot = new Border { Width = 9, Height = 9, CornerRadius = new CornerRadius(5), Background = Paint(StepColor(p.Status)) };
                var label = Spread(Row(dot, X(11)), Col(title, Space(3), Txt(note, 12.5, Muted, false, true)), true);
                var duration = Txt(p.Duration, 12, Muted);
                if (p.Status == Step.Running) times[p] = duration;
                var status = Row(X(8), duration, X(10), StatusBadge(new SessionStatus(p.Status)), X(12), Symbol("\uE76C", 12, Muted));
                var button = Click(Spread(label, status), () => GoToStep(run, p), p.Status == Step.Running ? Tint : White, BorderColor, 14, 11);
                AutomationProperties.SetName(button, title.Text + "   ·   " + p.Status.Caption());
                AutomationProperties.SetAutomationId(button, "Jump." + p.Id);
                rows.Children.Add(Space(8));
                rows.Children.Add(button);
            }
        }
        Render();
        Modal(T("步骤导航", "Session steps"), rows, width: 657);
        refreshSteps = Render;
        refreshStepTimes = () => { foreach (var (part, label) in times) label.Text = part.Duration; };
    }

    private FrameworkElement Overview(Session run)
    {
        var actions = new WrapPanel();
        void Add(Button button)
        {
            button.Margin = new Thickness(0, 6, 7, 0);
            actions.Children.Add(button);
        }
        var segments = run.Parts.Select((p, i) => (UIElement)new Border
        {
            Height = 6, CornerRadius = new CornerRadius(3), Background = Paint(StepColor(p.Status)),
            ToolTip = $"{i + 1}.  " + p.Name + "  ·  " + p.Phase.Caption() + "  ·  " + p.Status.Caption()
        }).ToList();
        var status = Txt(BriefProgress(run), 13, Muted, true, true);
        var info = Col(Spread(status, Btn(T("步骤导航", "Session steps"), () => ShowSteps(run), "\uE8FD", "link", true)),
            Space(6), Columns(segments, 5));
        var current = run.Parts.Where(p => p.Status == Step.Running || p.Checking).ToArray();
        if (current.Length > 0)
        {
            info.Children.Add(Space(11));
            var names = string.Join("    ·    ", current.Select(p => p.Name + " / " + p.Phase.Caption()));
            info.Children.Add(Txt(names, 13, Violet, true, true));
        }
        var reader = AnswerReader.Open(run);
        if (reader != null)
        {
            var first = reader.Items[0];
            bool summary = first.Part.Phase == Phase.Synthesis && run.Project == null;
            string label = summary ? T("阅读汇总", "Read summary") : run.Project != null ? T("阅读原始答复", "Read raw replies") : T("阅读答复", "Read replies");
            var read = Btn(label, () => OpenReader(run), "\uE8A7", "main", true);
            AutomationProperties.SetAutomationId(read, "ReadAnswers");
            Add(read);
            var find = Btn(T("查找答复", "Find in replies"), () => OpenReader(run, search: true), "\uE721", "soft", true);
            find.ToolTip = "Ctrl+F";
            Add(find);
            if (summary || run.Flow == Flow.Relay && run.Done && run.Project == null || reader.Items.Length == 1 && run.Parts.Count == 1 && run.Project == null)
                Add(Btn(summary ? T("复制汇总", "Copy summary") : T("复制答复", "Copy reply"), () => Copy(first.Text), "\uE8C8", "plain", true));
            info.Children.Add(Space(5));
            info.Children.Add(actions);
            if (summary)
            {
                info.Children.Add(Space(9));
                bool image = first.Part.ImagePng != null || AgentArtwork.Parse(first.Text) != null;
                var preview = Txt(image ? T("下方可查看、放大或保存图片。", "View, enlarge or save the image below.") :
                    Short(ReplyPresentation.Plain(first.Text[..Math.Min(first.Text.Length, 720)]), 130), 13.5, Ink, false, true);
                preview.ToolTip = first.Title;
                info.Children.Add(preview);
            }
        }
        var card = Box(info, White, 12, 0);
        card.Padding = new Thickness(15, 8, 15, 13);
        return card;
    }
}
