using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    internal Action<ProcessStartInfo>? OpenFolderWindow { private get; init; }

    internal static ProcessStartInfo FolderCommand(string path)
    {
        // Records can come from another machine. A path in one is never a
        // command, URL or executable. Only launch the system's own Explorer.
        static InvalidOperationException Invalid() => new(T(
            "只能打开本机已有的文件夹。请连接原磁盘或复制路径自行检查。",
            "Only existing local folders can be opened. Reconnect the drive or copy the path to check it."));
        if (!Path.IsPathFullyQualified(path) || path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' ||
            path.IndexOfAny(['"', '*', '?', '|', '<', '>']) >= 0 || path.AsSpan(2).Contains(':') || path.Any(char.IsControl)) throw Invalid();
        string target = Path.GetFullPath(path);
        var drive = new DriveInfo(target[..3]);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.Ram or DriveType.CDRom) ||
            !Directory.Exists(target)) throw Invalid();
        return new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
        {
            UseShellExecute = false,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.Windows),
            ArgumentList = { target }
        };
    }

    private void RevealFolder(string path) => Safe(() =>
    {
        var command = FolderCommand(path);
        if (OpenFolderWindow != null) OpenFolderWindow(command);
        else Process.Start(command)?.Dispose();
    });

    private UIElement FolderLine(string path, string id, string name)
    {
        var field = Readable(path, 13, 62);
        AutomationProperties.SetName(field, name);
        AutomationProperties.SetAutomationId(field, id);
        field.VerticalAlignment = VerticalAlignment.Center;
        field.ToolTip = path;
        var copy = IconBtn("\uE8C8", T("复制路径", "Copy path"), () => Copy(path));
        var open = IconBtn("\uE8B7", T("打开文件夹", "Open folder"), () => RevealFolder(path), "soft");
        AutomationProperties.SetHelpText(copy, name);
        AutomationProperties.SetHelpText(open, name);
        AutomationProperties.SetAutomationId(copy, "Copy." + id);
        AutomationProperties.SetAutomationId(open, "Open." + id);
        var block = Box(Spread(field, Row(X(6), copy, X(3), open)), White, 9, 6);
        block.Padding = new Thickness(10, 5, 6, 5);
        return block;
    }

    private static bool UsesClient(Session r) => r.Parts.Any(p => p.Via is "CLI" or "ACP") ||
        r.Coordinator?.Team.Any(a => a.Via is "CLI" or "ACP") == true ||
        r.Project?.Team.Any(a => a.Via is "CLI" or "ACP") == true;

    internal static string FolderSummary(Session r)
    {
        if (r.Offline) return T("本地示例", "Offline example");
        if (r.Project != null) return T("项目验收 · 各成员使用独立副本", "Project check · Separate working copies");
        if (UsesClient(r)) return r.Probe ? T("验证工作目录", "Test working folder") : T("本次工作目录", "Task working folder");
        if (r.Parts.All(p => p.Via == "API") && r.Coordinator?.Team.All(a => a.Via == "API") != false)
            return T("模型接口 · 不使用本地目录", "API only · No local working folder");
        return T("未记录客户端目录类型", "Client folder type unavailable");
    }

    private static bool ShowFolder(Session r) => !r.Offline && (r.Project != null || UsesClient(r)) && r.Folder.Length > 0;

    private UIElement TaskLocation(Session r)
    {
        var label = Txt(FolderSummary(r), 12.5, Muted, true, true);
        if (!ShowFolder(r)) return label;
        if (r.Project != null) label.Text += T("   ·   源目录", "   ·   Source folder");
        var field = FolderLine(r.Folder, "SessionFolder", label.Text);
        return Col(label, Space(6), field);
    }
}
