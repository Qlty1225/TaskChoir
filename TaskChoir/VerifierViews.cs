using Microsoft.Win32;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private void ChooseVerifier(ProjectDraft work)
    {
        var previous = work.Verifier;
        var path = Input(previous?.Program ?? "", T("程序绝对路径", "Absolute executable path"), 2048);
        path.Name = "VerifierPath";
        var args = Input(string.Join("\r\n", previous?.Arguments ?? []), T("固定参数", "Fixed arguments"), 8000, true);
        args.Height = 92; args.Name = "VerifierArguments";
        int[] limits = [5, 15, 30, 60, 120, 300, 600, 1800];
        var budget = Pick(limits.Select(n => n + T(" 秒", " s")), Array.IndexOf(limits, previous?.Seconds ?? 60),
            _ => { }, T("每次验收时限", "Per-test limit"));
        var launch = Pick([T("独立 EXE，复制运行", "Copy a standalone EXE"), T("已安装程序，原路径运行", "Use installed executable")],
            previous?.Standalone == false ? 1 : 0, _ => { }, T("程序位置", "Program type"));
        launch.Name = "VerifierKind";
        void Back()
        {
            if (previous?.Binding() != work.Verifier?.Binding()) work.Decision = null;
            ConfigureChecks(work);
        }
        void Browse()
        {
            var dialog = new OpenFileDialog { Title = T("选择可信验收程序", "Choose a trusted verifier"),
                Filter = T("Windows 应用程序", "Windows applications") + "|*.exe", CheckFileExists = true };
            if (dialog.ShowDialog(Window.GetWindow(this)) == true) path.Text = dialog.FileName;
        }
        void Save()
        {
            var values = args.Text.Split(["\r\n", "\n", "\r"], StringSplitOptions.RemoveEmptyEntries);
            var chosen = VerifierSpec.Create(work.Folder, path.Text.Trim().Trim('"'), values, limits[budget.SelectedIndex], launch.SelectedIndex == 0);
            work.Verifier = chosen;
            Back();
        }
        var body = Col(Txt(T("仅选择你信任、位于项目目录外的本机程序。工作目录为所选文件的独立副本。程序可编译和执行候选代码。",
            "Choose a trusted local program outside the project. It runs in a fresh copy of the selected files and may compile and execute proposals."), 13, Ink, false, true),
            Space(12), Spread(Hint(path, T("完整的 .exe 路径", "Full path to an .exe")), Btn(T("浏览", "Browse"), () => Safe(Browse), style: "plain")),
            Space(10), Columns([Labeled(T("程序位置", "Program type"), launch), Labeled(T("每次验收时限", "Per-test limit"), budget)]),
            Space(10), Labeled(T("固定参数，每行一个。不需要外层引号，不支持命令拼接。", "Fixed arguments, one per line. Omit outer quotes. No shell expansion."), args),
            Space(10), Box(Col(Txt(T("退出码 0 表示通过，1 表示测试失败，其他退出码表示程序异常。每次都核对程序和文件哈希。",
                    "Exit 0 passes, 1 reports failed tests, other codes indicate tool errors. Program and input hashes are checked."), 12.5, Ink, false, true), Space(6),
                Txt(T("在无额外能力的 Windows AppContainer 中运行。工具需支持离线、无交互执行。已安装工具必须允许受限进程读取。隔离不可用时停止。",
                    "Runs in Windows AppContainer with no added capabilities. Use an offline, noninteractive tool. Installed tools must be readable by the restricted process. Unavailable isolation stops the check."), 12.5, Muted, false, true)),
                Light, 10, 12, Clear));
        var actions = Buttons();
        if (previous != null && work.Origin?.Revision.ToolDigest == null)
            actions.Children.Add(Btn(T("移除程序", "Remove"), () => { work.Verifier = null; Back(); }, style: "quiet"));
        actions.Children.Add(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"));
        actions.Children.Add(Btn(T("核对并选用", "Check and select"), () => Safe(Save), style: "main"));
        Modal(T("独立回归程序", "Independent verifier"), body, actions, 670, Back);
    }

    private static StackPanel ToolSummary(VerifierSpec tool)
    {
        string location = tool.Standalone ? T("复制独立程序", "Copy standalone executable") : T("已安装程序", "Installed program");
        var panel = Col(Txt($"{location}   ·   AppContainer   ·   {tool.Seconds} s", 13, Ink, true, true),
            Space(6), Txt(tool.Program, 12, Ink, false, true), Space(4), Txt("SHA-256   " + tool.Digest, 12, Muted, false, true));
        if (tool.Arguments.Length > 0)
        {
            panel.Children.Add(Space(7));
            panel.Children.Add(Txt(T("固定参数", "Fixed arguments"), 12, Muted, true));
            panel.Children.Add(Readable(string.Join("\n", tool.Arguments), 12, 90));
        }
        return panel;
    }

    private static StackPanel VerificationDetails(Verification result)
    {
        string details = result.Label() + $"   ·   {result.Millis} ms";
        if (result.Process is { } pid) details += $"   ·   PID {pid}";
        if (result.Code is { } code) details += T("   ·   退出码 ", "   ·   Exit ") + code;
        var panel = Col(Txt(details, 13, result.State == VerificationState.Passed ? Mint : Red, true, true));
        if (result.Log.Length > 0)
        {
            panel.Children.Add(Space(6));
            panel.Children.Add(PagedText(result.Log, 12, 205));
            panel.Children.Add(Space(7));
        }
        if (result.Truncated) panel.Children.Add(Txt(T("仅显示最初 8 KiB。", "First 8 KiB only."), 12, Muted));
        if (result.OutputHash.Length > 0)
            panel.Children.Add(Txt(T("完整输出 SHA-256   ", "Full output SHA-256   ") + result.OutputHash, 11.5, Muted, false, true));
        return panel;
    }

    private void Recheck(Session run, Part part)
    {
        ProjectRun.CheckCurrent(store, run);
        var body = Col(Txt(T("只对这份原答复重新执行未完成的验收。不会调用成员或写回项目。", "Rerun incomplete checks on the existing proposal. No agent call or project write."),
            14, Ink, false, true));
        if (run.Project!.Verifier != null)
        {
            body.Children.Add(Space(12));
            body.Children.Add(ToolSummary(run.Project.Verifier));
            body.Children.Add(Space(10));
            body.Children.Add(Txt(T("此程序可能执行候选代码，请确认仍信任它。", "This program may execute proposed code. Confirm you still trust it."), 13, Red, true, true));
        }
        Confirm(T("本机复验", "Recheck"), body, T("确认复验", "Run checks"), () => queue.Recheck(run, part));
    }
}
