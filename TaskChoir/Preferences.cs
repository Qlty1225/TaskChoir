using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private UIElement Preferences()
    {
        var timeout = WaitPicker(WaitPolicy.From(prefs), "Default", choice => Safe(() =>
        {
            var previous = (prefs.WaitMode, prefs.TimeoutMinutes);
            prefs.WaitMode = choice.Mode;
            prefs.TimeoutMinutes = (int)choice.Interval.TotalMinutes;
            try { SavePrefs(); }
            catch { (prefs.WaitMode, prefs.TimeoutMinutes) = previous; Draw(true); throw; }
        }));
        var folders = Col(WorkingLocation(), Space(14), Rule(), Space(14), HistoryLocation());
        var defaults = Col(timeout, Space(6),
            Txt(T("新任务默认使用此设置，发送前可单独调整。", "Defaults for new calls. Adjust before sending."), 12, Muted, false, true),
            Space(14), Rule(), Space(14),
            ToggleSetting("DefaultPause", T("新任务默认逐步确认", "Review each handoff by default"),
                T("开启后，主控先发规划，手动分工在转交前暂停。已有草稿保留原选择。", "New coordinator tasks start with planning only. Manual tasks pause before sharing. Existing drafts keep their choices."),
                () => prefs.PauseByDefault, v => prefs.PauseByDefault = v),
            Space(12), Rule(), Space(12),
            ToggleSetting("DefaultNoNative", T("默认不勾选保存客户端原生会话", "Leave native client history unchecked by default"),
                T("仅限新建的明文 Codex / Claude Code 任务。加密或临时会话始终关闭此选项。",
                    "For new plain-text Codex and Claude Code tasks. This option stays off for encrypted and temporary sessions."),
                () => prefs.DisableNativeDefault, v => prefs.DisableNativeDefault = v));
        var sizes = Enumerable.Range(12, 12).ToArray();
        var size = Pick(sizes.Select(n => n.ToString()), prefs.ReadingSize - 12, i => Safe(() =>
        {
            int prior = prefs.ReadingSize;
            prefs.ReadingSize = sizes[i];
            try { SavePrefs(); }
            catch { prefs.ReadingSize = prior; Draw(true); throw; }
            readingSize = sizes[i];
            Draw(true);
        }), T("答复阅读字号", "Reader text size"));
        size.Name = "DefaultReadingSize";
        size.Width = 110;
        var appearance = Col(Spread(Txt(T("界面语言", "Language"), 14, Ink, true), LanguagePicker()),
            Space(13), Rule(), Space(13),
            Spread(Txt(T("答复阅读字号", "Reader text size"), 14, Ink, true), size), Space(8),
            Box(Txt(T("阅读预览 · 这段文字显示答复窗口的字号。", "Preview · Your replies will use this text size."), prefs.ReadingSize, Ink, false, true), Light, 8, 11, Clear),
            Space(14), Rule(), Space(14),
            ToggleSetting("HideRecentTitles", T("隐藏最近任务标题", "Hide recent session titles"),
                T("隐藏侧栏、快速查找和完成提示中的任务标题。打开任务记录仍能查看原文。",
                    "Hide titles in the sidebar, Quick find and completion notices. History still shows them."),
                () => prefs.HideRecentTitles, v => prefs.HideRecentTitles = v, true));
        var safety = Col(
            Spread(Txt(T("本机纠错规则", "Local corrections"), 14, Ink, true),
                Btn(T("管理规则", "Manage rules"), () => Safe(() => RuleMenu()), style: "soft", small: true)),
            Space(6), Txt(T("规则由当前 Windows 账户加密，按工作目录匹配，不随任务记录迁移。发送前需勾选。",
                "Protected for this Windows account. Rules match the working folder and stay here when history moves. Select them before sending."), 13, Muted, false, true),
            Space(14), Rule(), Space(14),
            Spread(Txt(T("连接与密钥", "Connections and keys"), 14, Ink, true),
                Btn(T("管理连接", "Manage connections"), () => Go(View.Agents), style: "soft", small: true)),
            Space(6), Txt(T("连接配置和团队预设保存在本机。API 密钥使用 Windows 用户数据保护加密，不随记录目录迁移。",
                "Connections and team presets stay on this PC. Saved keys use Windows user protection and stay here when history moves."), 13, Muted, false, true),
            Space(14), Rule(), Space(14),
            Spread(Txt(T("外部工具", "External providers"), 14, Ink, true),
                Btn(T("本机故障摘要", "Local diagnostics"), ShowDiagnostics, style: "soft", small: true)),
            Space(7), Txt(T("验证连接、读取模型列表和真实协作都可能联系所选客户端或 API。转交可能包含其他成员的答复。工作目录无法限制客户端已有的读写权限。",
                "Connection checks, model discovery and live tasks can contact selected clients or APIs. Handoffs can include other answers. Working folders do not restrict a client’s existing permissions."), 13, Muted, false, true));
        var jumps = Row();
        var settings = Col(jumps);
        void Section(string label, string title, UIElement content)
        {
            var heading = Txt(title, 16, Ink, true);
            void Jump()
            {
                if (currentScroll?.Content is not UIElement root || !IsAncestorOf(heading)) return;
                var target = heading.TranslatePoint(new Point(0, 0), root).Y - 14;
                currentScroll.ScrollToVerticalOffset(Math.Max(0, target));
            }
            if (jumps.Children.Count > 0) jumps.Children.Add(X(6));
            var link = Btn(label, Jump, style: "soft", small: true);
            AutomationProperties.SetHelpText(link, title);
            jumps.Children.Add(link);
            var top = IconBtn("\uE74A", T("回到顶部", "Back to top"), () => currentScroll?.ScrollToTop());
            settings.Children.Add(Space(12));
            settings.Children.Add(Spread(heading, top));
            settings.Children.Add(Space(6));
            settings.Children.Add(Box(content));
        }
        Section(T("目录", "Folders"), T("目录与记录", "Folders and history"), folders);
        Section(T("运行", "Runs"), T("等待与转交", "Waiting and sharing"), defaults);
        Section(T("显示", "Display"), T("语言与显示", "Language and display"), appearance);
        Section(T("隐私", "Privacy"), T("数据和权限", "Data and permissions"), safety);
        Section(T("快捷键", "Shortcuts"), T("键盘操作", "Keyboard controls"), ShortcutList());
        settings.Children.Add(Space(22));
        settings.Children.Add(Row(Logo(33), X(12), Col(Txt("TaskChoir", 16, Ink, true),
            Txt(T("Windows 桌面版", "Windows desktop") + "  ·  " + App.ProductVersion, 12, Muted))));
        return settings;
    }

    private UIElement ToggleSetting(string id, string name, string help, Func<bool> get, Action<bool> set, bool redraw = false)
    {
        var toggle = new CheckBox { IsChecked = get(), Content = name, Name = id, VerticalContentAlignment = VerticalAlignment.Center };
        AutomationProperties.SetAutomationId(toggle, id);
        AutomationProperties.SetHelpText(toggle, help);
        toggle.Click += (_, _) => Safe(() =>
        {
            bool previous = get();
            set(toggle.IsChecked == true);
            try { SavePrefs(); }
            catch { set(previous); toggle.IsChecked = previous; throw; }
            if (redraw) Draw(true);
        });
        return Col(toggle, Space(6), Txt(help, 12.5, Muted, false, true));
    }

    private static UIElement ShortcutList()
    {
        var list = Col();
        void Entry(string name, string keys)
        {
            if (list.Children.Count > 0) list.Children.Add(Space(9));
            list.Children.Add(Spread(Txt(name, 13, Ink, false, true), Pill(keys)));
        }
        Entry(T("快速查找", "Quick find"), "Ctrl + K");
        Entry(T("桌面助手", "Desktop assistant"), "Ctrl + J");
        Entry(T("在助手中框选屏幕", "Select screen area in assistant"), "Ctrl + Shift + S");
        Entry(T("助手打开时全局打断（若可用）", "Global interrupt while open (if available)"), "Ctrl + Alt + .");
        Entry(T("应用内打断并关闭助手", "Interrupt and close assistant in app"), "Esc × 2");
        Entry(T("新建任务", "New task"), "Ctrl + N");
        Entry(T("保存草稿", "Save draft"), "Ctrl + S");
        Entry(T("语音输入或切换听写", "Voice input or toggle dictation"), "Ctrl + M");
        Entry(T("打断当前任务并暂停队列", "Interrupt calls and hold the queue"), "Ctrl + .");
        Entry(T("预览并确认发送", "Review before sending"), "Ctrl + Enter");
        Entry(T("交给主控并核对范围", "Review delegation"), "Ctrl + Shift + Enter");
        Entry(T("任务记录", "History"), "Ctrl + H");
        Entry(T("从详情返回任务记录", "Back to the history list"), "Alt + ←");
        Entry(T("调用记录", "Call log"), "Ctrl + L");
        Entry(T("在当前页面或答复中查找", "Find on this page or in replies"), "Ctrl + F");
        Entry(T("偏好设置", "Settings"), "Ctrl + ,");
        Entry(T("显示快捷键", "Show shortcuts"), "F1");
        Entry(T("关闭当前对话框", "Close the current dialog"), "Esc");
        return list;
    }

    private void ShowShortcuts() => Modal(T("快捷键", "Shortcuts"), ShortcutList(), width: 510);
}
