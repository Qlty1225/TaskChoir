using System.Text.Json;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private void EditFeedback(Session run, Action update)
    {
        if (selected != run || view != View.Run)
            throw new InvalidOperationException(T("请重新打开这条记录。", "Open this session again."));
        if (!run.Temporary && !run.Active && !run.SaveFailed && !run.InQueue)
        {
            var current = records.Open(run.Id);
            if (current.Storage != run.Storage ||
                JsonSerializer.Serialize(current, Store.Compact) != JsonSerializer.Serialize(run, Store.Compact))
                throw new InvalidOperationException(T("记录已更改，请重新打开后再评价。", "The record changed. Reopen it before rating."));
        }
        update();
        CloseDialog();
        if (active == run) queue.Checkpoint(force: true);
        else if (queue.Save(run)) records.Refresh(run);
        Draw(true);
    }

    private void BlindResults(StackPanel page, Session run, Ballot ballot)
    {
        bool voting = UserFeedback.CanVote(run);
        bool working = run.Active || run.InQueue;
        string warning = T("图片本身可能带有署名。", "An image may contain its creator’s signature.");
        string explanation = working
            ? T("全部完成后按随机顺序显示答复。你可以单独停止成员或延长等待。", "Replies appear in random order when everyone finishes. You can stop or extend individual calls.")
            : voting && run.ImageRequested
                ? T("图片按随机顺序展示。", "Images appear in random order. ") + warning +
                    T("选择后揭晓成员和答复原文。", " Voting reveals the authors and their original replies.")
            : voting
                ? T("按随机顺序展示原文。答复可能自报身份。偏好和采纳分开记录，选择后显示署名。",
                    "The original replies appear in random order. Text may identify an author. A preference reveals names and is separate from adoption.")
                : T("部分答复或回执不完整，本轮不能计票。退出盲选后可以检查原因或重试。",
                    "A reply or receipt is incomplete. Leave blind review to inspect or retry. No vote can be recorded.");
        var leave = Btn(T("退出盲选", "Leave blind review"), () =>
            Confirm(T("直接查看署名？", "Reveal the authors?"),
                Txt(T("本轮将不计票，揭晓后不能重新盲选。不会停止运行或发起新的调用。",
                    "No preference will be recorded. You cannot vote after revealing names. Calls will neither stop nor restart."), 14, Muted, false, true),
                T("直接揭晓", "Reveal names"), () => EditFeedback(run, () => UserFeedback.Reveal(run))), style: "plain", small: true);
        var heading = T($"盲选答复   ·   {run.Count} / {run.Parts.Count}", $"Blind review   ·   {run.Count} / {run.Parts.Count}");
        page.Children.Add(Box(Col(Spread(Txt(heading, 16, Violet, true), leave), Space(6),
            Txt(explanation, 13, Ink, false, true)), Tint, 12, 14, Clear));
        if (run.Parts[0].Role.Length > 0)
        {
            page.Children.Add(Space(10));
            page.Children.Add(Txt(T("共同分工   ", "Shared assignment   ") + run.Parts[0].Role, 13, Muted, false, true));
        }
        void Vote(Preference choice, string label, string? id = null)
        {
            Confirm(T("确认盲选结果", "Confirm preference"),
                Col(Txt(label, 16, Ink, true, true), Space(9),
                    Txt(T("确认后显示成员和回执。可撤销记录，揭晓后不能重新投票。不会发送任何内容。",
                        "Confirm to reveal authors and receipts. You may remove a vote later. Revealed replies cannot be judged blindly again. Nothing is sent."), 13, Muted, false, true)),
                T("确认并揭晓", "Confirm and reveal"), () => EditFeedback(run, () => UserFeedback.Choose(run, choice, id)));
        }

        List<UIElement> cards = [];
        for (int i = 0; i < ballot.Order.Length; i++)
        {
            var part = run.Parts.Single(p => p.Id == ballot.Order[i]);
            char letter = (char)('A' + i);
            string label = T($"答复 {letter}", $"Reply {letter}");
            var image = voting && run.ImageRequested ? AgentArtwork.Preview(part) : null;
            var action = voting && (!run.ImageRequested || image != null)
                ? (UIElement)Btn(T($"偏好 {letter}", $"Prefer {letter}"), () => Vote(Preference.Chosen, label, part.Id), style: "soft", small: true)
                : Pill(voting ? T("缺少图片", "Image missing") : part.Status.Caption());
            var card = Col(Spread(Txt(label, 15, Ink, true), action));
            if (voting && run.ImageRequested)
            {
                // Captions, SVG markup and file paths may identify the author before the vote.
                card.Children.Add(Space(12));
                if (image != null)
                {
                    Image Picture(bool full)
                    {
                        var picture = new Image { Source = image, MaxHeight = full ? 1600 : 330,
                            Name = full ? "BlindImagePreview" : "BlindImage" };
                        AutomationProperties.SetName(picture, label);
                        return picture;
                    }
                    card.Children.Add(Picture(false));
                    card.Children.Add(Space(8));
                    card.Children.Add(Btn(T($"放大图片 {letter}", $"Enlarge image {letter}"),
                        () => Modal(label, Picture(true), Spread(Txt(warning, 12, Muted, false, true),
                            Btn(T("关闭", "Close"), CancelDialog)), 950), "\uE8A7", "link", true));
                }
                else card.Children.Add(Txt(T("未收到可预览的图片。揭晓后可查看原文。",
                    "No image to preview. Reveal the authors to read the original reply."), 14, Muted, false, true));
            }
            else if (voting)
            {
                card.Children.Add(Space(12));
                card.Children.Add(PagedText(part.Answer, 14, 330, format: true));
                card.Children.Add(Space(8));
                card.Children.Add(Btn(T("展开答复", "Expand"), () => Modal(label, PagedText(part.Answer, 14, 450, format: true),
                    Buttons(Btn(T("关闭", "Close"), CancelDialog)), 710), "\uE8A7", "link", true));
            }
            if (part.Status == Step.Running)
            {
                card.Children.Add(Space(9));
                card.Children.Add(WaitCard(part, masked: true));
                card.Children.Add(Btn(T("停止此项", "Stop step"), () => engine?.Stop(part.Id), style: "danger", small: true));
            }
            cards.Add(Box(card));
        }
        for (int i = 0; i < cards.Count; i += 2)
        {
            page.Children.Add(Space(12));
            page.Children.Add(i + 1 == cards.Count ? cards[i] : Columns([cards[i], cards[i + 1]]));
        }
        if (!voting) return;
        string tie = Preference.Tie.Caption(), none = Preference.Neither.Caption();
        page.Children.Add(Space(12));
        page.Children.Add(Spread(Txt(T("也可不选出偏好", "No clear winner?"), 13, Muted),
            Buttons(Btn(tie, () => Vote(Preference.Tie, tie), small: true),
                Btn(none, () => Vote(Preference.Neither, none), small: true))));
    }

    private UIElement PreferenceSummary(Session run, Ballot? ballot)
    {
        if (ballot == null) return Box(Txt(T("无法核对盲选记录，已从统计中排除。原始答复仍可查看。",
            "Unverifiable preference excluded. The original replies are still available."), 13, Red, false, true));
        var summary = Txt(UserFeedback.Summary(run, ballot), 14, Violet, true, true);
        if (ballot.State == Preference.Revealed) return Box(summary, Tint, 10, 12, Clear);
        var clear = Btn(T("撤销盲选结果", "Remove preference"), () => Confirm(T("撤销盲选结果？", "Remove this preference?"),
            Txt(T("只从统计中移除此票，保留答复、回执和逐项评价。不能再次盲选。", "Remove this vote from statistics and keep the replies, receipts and assessments. Blind review stays closed."), 14, Muted, false, true),
            T("确认撤销", "Remove vote"), () => EditFeedback(run, () => UserFeedback.Reveal(run))), style: "plain", small: true);
        string map = string.Join("     ", ballot.Order.Select((id, i) => $"{(char)('A' + i)}   {run.Parts.Single(p => p.Id == id).Name}"));
        return Box(Col(Spread(summary, clear), Space(5), Txt(map, 12, Muted, false, true)), Tint, 10, 12, Clear);
    }

    private UIElement RatingLine(Session run, Part part)
    {
        var decision = UserFeedback.Rating(run, part);
        string current = decision?.Value.Caption() ?? (part.Evaluation == null
            ? T("未评价", "Unrated") : T("旧评价不匹配", "Stale assessment"));
        var edit = Btn(T("评价答复", "Rate reply"), () =>
        {
            void Save(Decision? value) => Safe(() => EditFeedback(run, () => UserFeedback.Rate(run, part, value)));
            var choices = Col(Txt(part.Name + "   ·   " + part.Phase.Caption(), 15, Ink, true, true), Space(7),
                Txt(run.Temporary ? T("临时评价仅在本次打开期间保留。", "Temporary assessments stay in this window only.")
                    : T("手动评价随任务保存并计入本地能力档案。不会自动返工或调用成员，随时可以撤销。",
                        "Assessments are saved with the session and included in the local profile. They never trigger a call. You can clear them later."), 13, Muted, false, true),
                Space(14), PagedText(part.Answer, 13, 170), Space(15));
            choices.Children.Add(Columns(Enum.GetValues<Decision>().Select(value => (UIElement)
                Btn(value.Caption(), () => Save(value), style: decision?.Value == value ? "soft" : "plain", small: true)).ToList(), 8));
            if (part.Evaluation != null)
            {
                choices.Children.Add(Space(8));
                choices.Children.Add(Btn(T("撤销评价", "Clear assessment"), () => Save(null), style: "link", small: true));
            }
            Modal(T("评价答复", "Rate reply"), choices, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet")), 560);
        }, style: "link", small: true);
        UIElement actions = CorrectionRule.MayCreate(run, part)
            ? Row(Btn(T("纠错规则", "Rules"), () => Safe(() => RuleMenu(run, part)), style: "link", small: true), edit)
            : edit;
        return Spread(Txt(current, 12.5, decision?.Value == Decision.Adopted ? Mint : Muted, true, true), actions);
    }
}
