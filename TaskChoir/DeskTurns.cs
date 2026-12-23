using System.IO;
using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class DeskPanel
{
    private DeskProposal? submitted;
    private bool inspecting;
    internal Func<string, string?>? SelectArtworkPath { private get; init; }

    private void Inspect(ScreenFrame frame)
    {
        if (closed || screen.Frame != frame || talk.Busy || review != null || screen.Picking) return;
        if (voice.Listening) voice.Stop();
        screen.Freeze();
        inspecting = true;
        var pixels = new ScrollViewer { VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, Background = Paint(Light) };
        void Display(ScreenFrame image)
        {
            pixels.Content = new ScreenPreview(image, image.Height, box =>
            {
                if (!inspecting || screen.Frame != image) return;
                screen.Hide(box);
                Display(screen.Frame!);
            }) { Width = image.Width, Height = image.Height };
        }
        Display(frame);
        var view = new DockPanel { Margin = new Thickness(12) };
        var controls = Col(Space(9), Spread(Txt($"{frame.Width} × {frame.Height}   ·   100%", 13, Ink, true),
            Btn(T("完成检查", "Done"), Back, style: "main")));
        DockPanel.SetDock(controls, Dock.Bottom);
        view.Children.Add(controls);
        view.Children.Add(pixels);
        page.Child = view;
        Note(T("已冻结。滚动检查各处，拖动可直接遮挡。本次无法撤销遮挡。", "Frozen. Scroll to inspect. Drag to cover details permanently in this frame."));
    }

    private async void SelectArea(bool refresh)
    {
        if (closed || talk.Busy || voice.Listening || review != null || screen.Picking) return;
        masking = false;
        Note(T("检查选区内的隐私内容。可拖动遮挡，再预览发送。", "Check for private details. Drag to cover them before sharing."));
        await screen.Select(refresh);
        if (screen.Frame != null) middle.ScrollToHome();
    }

    private void RedrawImage()
    {
        if (closed) return;
        Status();
        picture.Child = null;
        if (screen.Frame is not { } frame) { masking = false; return; }
        var caption = screen.Live ? T("仅本机实时预览", "Live on device") :
            screen.Pinned ? (screen.Attached ? T("你的标注 · 随图发送", "Your point · attached") : T("你的标注 · 仅本机", "Your point · local")) :
            screen.Point != null ? T("建议位置，需核对", "Suggested location") :
            !screen.Attached ? T("上轮画面 · 不再发送", "Prior image · excluded") :
            screen.Masked ? T("画面已遮挡", "Redacted") : T("本次附图", "Image attached");
        var zoom = IconBtn("\uE8A3", T("查看原图大小", "Inspect pixels"), () => Inspect(frame));
        zoom.IsEnabled = !talk.Busy;
        var title = Spread(Txt(caption + $"   {frame.Width} × {frame.Height}", 12, screen.Live ? Violet : Mint, true), Row(
            zoom,
            IconBtn("\uE711", T("清除画面", "Clear image"), () =>
            {
                screen.Clear();
                Note(T("画面和选区已清除。", "Image and selection cleared."));
            })));
        var preview = new ScreenPreview(frame, Math.Clamp(ActualHeight * .34, 142, 310),
            masking ? box => { screen.Hide(box); Note(T("已遮挡。若要恢复原图，请重新框选。", "Covered. Select a new area to restore.")); } : null,
            screen.Point, !screen.Live && !talk.Busy ? p =>
            {
                if (screen.Frame != frame || talk.Busy || review != null || Chatting || voiceReview) return;
                PinPreview(p);
            } : null);
        var actions = new WrapPanel();
        if (!screen.Masked)
        {
            if (!screen.Live)
            {
                var update = Btn(T("刷新", "Refresh"), () => SelectArea(true), "\uE72C", "quiet", true);
                update.IsEnabled = !talk.Busy && !voice.Listening;
                actions.Children.Add(update);
            }
            var live = Btn(screen.Live ? T("冻结画面", "Freeze") : T("实时预览", "Live preview"), () =>
            {
                masking = false;
                if (screen.Live)
                {
                    screen.Freeze();
                    Note(T("画面已冻结，确认前不会发送。", "Frame frozen. Review before sharing."));
                }
                else
                {
                    Note(T("仅本机刷新同一位置，最多 2 分钟。切换窗口可能改变选区内容。", "Same area, local only, up to 2 min. Switching apps can change the view."));
                    _ = screen.Watch();
                }
            }, screen.Live ? "\uE769" : "\uE768", "soft", true);
            live.IsEnabled = !talk.Busy;
            actions.Children.Add(live);
        }
        if (!screen.Live)
        {
            var redact = Btn(masking ? T("完成遮挡", "Done") : T("遮挡", "Cover"), () =>
            {
                masking = !masking;
                RedrawImage();
                Note(masking ? T("在图上拖动遮挡，可连续多次。", "Drag on the image to cover details. Repeat as needed.") :
                    T("请核对遮挡后的画面。", "Check the final image."));
            }, "\uE72E", masking ? "soft" : "quiet", true);
            redact.IsEnabled = !talk.Busy;
            actions.Children.Add(redact);
            if (!screen.Attached && !talk.Busy)
                actions.Children.Add(Btn(T("再附上", "Attach again"), () => screen.Attach(true), style: "link", small: true));
        }
        var body = Col(title, Space(4), Box(preview, Light, 6, 0, Clear), Space(4), actions);
        if (!talk.Busy && !screen.Live && !masking) AddNavigation(body);
        picture.Child = Col(Box(body, White, 11, 7), Space(8));
    }

    private void Review()
    {
        if (closed || talk.Busy || screen.Picking || review != null || voice.Listening || choice == null) return;
        try
        {
            if (!CheckCurrent()) return;
            screen.Freeze();
            masking = false;
            var selected = choice();
            var plan = DeskProposal.Review(selected, setup.Folder, question.Text,
                screen.Attached ? screen.Frame : null, previous.IsChecked == true ? talk.Last : null, screen.Reference, allowArtwork: true);
            ShowReview(plan);
        }
        catch (Exception e)
        {
            Note(e is InvalidOperationException or DirectoryNotFoundException ? e.Message :
                T("无法预览，请检查成员、模型和输入。", "Check the member, model and input."), true);
        }
    }

    private void ShowReview(DeskProposal plan)
    {
        var agent = plan.Receiver;
        var destination = agent.IsApi ? agent.Host : agent.Location + "\n" + T("工作目录", "Folder") + "  " + plan.Folder;
        var recipient = Box(Col(Txt(agent.Label + "  ·  " + agent.Transport, 15, Ink, true, true), Space(5),
            Txt(Workbench.RequestLabel(agent), 12, Violet, true, true), Space(5), Txt(destination, 12, Muted, false, true)), White, 12, 13);
        var details = Col(Txt(T("确认发给这一位成员", "Review one recipient"), 18, Ink, true, true), Space(8), recipient, Space(10),
            Readable(plan.Question, 14, 72), Space(10));
        if (plan.Frame is { } frame)
        {
            details.Children.Add(Box(new ScreenPreview(frame, Math.Clamp(ActualHeight * .4, 170, 390), point: plan.Focus), Light, 9, 4, Clear));
            details.Children.Add(Space(7));
            details.Children.Add(Txt(T($"仅此帧  ·  {frame.Width} × {frame.Height}  ·  已停止刷新。请核对敏感内容。",
                $"One still image  ·  {frame.Width} × {frame.Height}  ·  Frozen. Check private details."), 12, Red, true, true));
            details.Children.Add(Space(9));
        }
        string notice = T("仅此一次，可能计费。TaskChoir 不写任务记录。服务或客户端可能留存内容。",
            "One call, possible charges. No TaskChoir history. The provider or client may retain data.");
        if (!agent.IsApi) notice += T(" 本机客户端保留其自身权限。", " Local clients retain their own permissions.");
        if (plan.Frame != null)
        {
            if (agent.Kind == Adapter.Codex)
                notice += T(" Codex 需使用临时 PNG，文件句柄关闭时自动删除。", " Codex reads a temporary PNG deleted when its handles close.");
            notice += agent.IsAcp ? T(" ACP 需声明支持图片。", " ACP must advertise image support.") :
                T(" 请确认模型能识图。", " Check that the model accepts images.");
        }
        details.Children.Add(Txt(notice, 12.5, Muted, false, true));
        details.Children.Add(Space(9));
        details.Children.Add(Txt(plan.IncludeLast ? T("完整指令 · 含上轮问答文字", "Full prompt · includes last exchange") :
            T("完整指令 · 不带上轮问答", "Full prompt · current question only"), 13, Ink, true, true));
        details.Children.Add(Space(7));
        var prompt = Readable(plan.Prompt, 13, 195);
        prompt.Name = "DeskApprovedPrompt";
        details.Children.Add(Box(prompt, White, 10, 11));
        var panel = new DockPanel { Margin = new Thickness(14) };
        var send = Btn(plan.Frame == null ? T("确认发送文字", "Send text") : T("确认发送图文", "Send with image"),
            () => _ = Send(plan), style: "main");
        var buttons = Spread(Btn(T("返回编辑", "Edit"), Back, "\uE72B", "quiet"), send);
        buttons.Margin = new Thickness(0, 10, 0, 0);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        panel.Children.Add(Scroll(details));
        review = plan;
        page.Child = panel;
        Note(plan.Frame == null ? T("只发送以上文字。", "Text only.") :
            T("发送上图和完整指令，不发送声音。", "Sends the image and prompt. No audio."));
        Status();
    }

    private void Back()
    {
        inspecting = false;
        voiceReview = false;
        review = null;
        page.Child = main;
        RedrawImage();
        Note(T("已返回，未发送。", "Back to editing. Nothing sent."));
    }

    private void RestoreQuestion()
    {
        if (submitted != null && question.Text.Length == 0)
        {
            question.Text = submitted.Question;
            question.CaretIndex = question.Text.Length;
        }
        submitted = null;
    }

    private async Task Send(DeskProposal plan)
    {
        if (closed || talk.Busy || !ReferenceEquals(review, plan) || !CheckCurrent()) return;
        Back();
        submitted = plan;
        try
        {
            question.Clear();
            screen.Sent(plan.Frame);
            var job = talk.Send(plan);
            Status();
            RedrawImage();
            monitor.Start();
            AnswersWaiting(plan);
            Note(T("可随时打断。也可以先输入下一句。", "Interrupt anytime or start typing the next question."));
            var reply = await job;
            if (closed || reply == null || !ReferenceEquals(submitted, plan)) return;
            submitted = null;
            screen.PointAt(plan.Frame, reply.Point);
            ContextOption(true);
            RenderReply();
            if (reply.Artwork != null)
                Note(T("图片仅留在本轮对话中，需要保留请先保存 PNG。", "Save the PNG before the next reply to keep this image."));
            else if (plan.ImageRequested)
                Note(T("本次只收到文字。请要求成员直接返回完整图片。", "Text only. Ask the agent to return a complete image."), true);
            else Note(T("已完成。请先核对建议，再自行操作。", "Done. Check the guidance before acting."));
            ReplyReady(reply);
        }
        catch (Exception ex)
        {
            if (closed || !ReferenceEquals(submitted, plan)) return;
            RestoreQuestion();
            if (chat != null) EndConversation();
            RenderReply();
            if (ex is InvalidOperationException or InvalidDataException && !SensitiveText.Detected(ex.Message))
                Note(Short(ex.Message, 180) + T(" 未自动重发。", " No automatic retry."), true);
            else
                Note(T("未取得完整答复，请检查连接和模型能力。没有自动重发。", "No complete reply. Check connection and model support. No automatic retry."), true);
        }
        finally
        {
            if (!talk.Busy && !closed)
            {
                monitor.Stop();
                RedrawImage();
                Status();
            }
        }
        void AnswersWaiting(DeskProposal pending)
        {
            replies.Child = Box(Col(Txt(pending.Receiver.Label + T(" 正在处理", " is working"), 13, Violet, true),
                Space(6), Txt(Short(pending.Question, 180), 13, Muted, false, true)), White, 12, 13);
        }
    }

    private void RenderReply()
    {
        if (talk.Last is not { } last) { replies.Child = null; return; }
        var play = Btn(Speaking ? T("停止朗读", "Stop audio") : T("朗读", "Read aloud"), () =>
        {
            if (Speaking) FinishPlayback(true); else Play(last);
        }, Speaking ? "\uE71A" : "\uE767", Speaking ? "danger" : "soft", true);
        var clear = IconBtn("\uE74D", T("清除问答", "Clear exchange"), () =>
            {
                if (talk.Busy) return;
                EndConversation();
                StopPlayback();
                talk.Clear();
                ContextOption(false);
                replies.Child = null;
                screen.Clear();
                Status();
                Note(T("问答与画面已清除。", "Exchange and image cleared."));
            });
        var header = Spread(Txt(last.Receiver.Label + (last.Model.Length == 0 ? "" : "  ·  " + last.Model), 13, Violet, true), Row(play, clear));
        var response = Readable(last.Text, 14, 310);
        response.Name = "DeskAnswer";
        var transfer = Btn(T("将答复带到协作台", "Move reply to workspace"), () => Transfer(last.Text), "\uE8A7", "link", true);
        transfer.IsEnabled = !Speaking && chat == null;
        var body = Col(Txt(Short(last.Question, 160), 12.5, Muted, false, true), Space(6), Rule(), Space(5),
            header, Space(5), ReplyPresentation.Card(response), Space(7));
        if (last.Artwork is { } image)
        {
            play.Visibility = Visibility.Collapsed;
            body.Children.Add(new Image { Source = image, Name = "AgentImage", MaxHeight = 360 });
            body.Children.Add(Space(7));
            body.Children.Add(Btn(T("保存 PNG", "Save PNG"), () =>
            {
                try
                {
                    var picker = new Microsoft.Win32.SaveFileDialog { FileName = "TaskChoir.png", DefaultExt = ".png",
                        Filter = "PNG|*.png", OverwritePrompt = true, DereferenceLinks = false };
                    if (Directory.Exists(last.Folder)) picker.InitialDirectory = last.Folder;
                    string? file = SelectArtworkPath != null ? SelectArtworkPath(picker.FileName) :
                        picker.ShowDialog(Window.GetWindow(this)) == true ? picker.FileName : null;
                    if (file == null) return;
                    NativeImage.Save(file, image);
                    Note(T("图片已保存。", "Image saved."));
                }
                catch (Exception) { Note(T("保存失败。请检查文件名和文件夹写入权限。", "Could not save. Check the filename and folder permissions."), true); }
            }, style: "main", small: true));
        }
        else body.Children.Add(transfer);
        var card = Box(body, White, 12, 13);
        replies.Child = card;
        Dispatcher.BeginInvoke(() =>
        {
            if (!closed && replies.Child == card) card.BringIntoView(new Rect(0, 0, 1, 132));
        });
    }
}
