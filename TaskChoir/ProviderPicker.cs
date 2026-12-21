using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using Microsoft.Win32;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    internal Func<string?>? SelectProgram { private get; init; }

    private Button AddProgram()
    {
        var button = Btn(T("浏览本机程序", "Browse local app"), () => Safe(BrowseProgram), "\uE8B7", "soft");
        button.Name = "AddLocalApp";
        button.ToolTip = T("选择已安装的编程工具或其他支持 ACP 的 EXE。选中文件不会运行程序。",
            "Choose a coding tool or another ACP executable. Selecting a file does not run it.");
        return button;
    }

    private void BrowseProgram()
    {
        if (queue.Busy) { Notify(T("请在队列清空后编辑连接。", "Edit connections after the queue is clear.")); return; }
        string? path;
        if (SelectProgram != null) path = SelectProgram();
        else
        {
            string accepted = string.Join(';', Providers.All.Where(p => p.HasLauncher).Select(p => p.Address + ".cmd"));
            var dialog = new OpenFileDialog
            {
                Title = T("选择已安装的编程客户端或其他 ACP 程序", "Select a coding client or another ACP executable"),
                Filter = T("本机客户端", "Local clients") + "|*.exe;" + accepted + "|EXE|*.exe"
            };
            path = dialog.ShowDialog(Window.GetWindow(this)) == true ? dialog.FileName : null;
        }
        if (path == null) return;
        EditAgent(null, Providers.ForProgram(path).Kind, path);
    }

    private void ChooseProvider()
    {
        var search = Input("", T("搜索接入方式", "Search connections"), 120);
        AutomationProperties.SetAutomationId(search, "ProviderSearch");
        var categories = Enum.GetValues<ProviderGroup>();
        var grid = Col();
        var count = Txt("", 12, Muted);
        var viewport = Scroll(grid);
        ProviderGroup? filter = null;
        var menu = Pick(categories.Select(Providers.GroupName).Prepend(T("全部类型", "All types")), 0,
            _ => { }, T("接入分类", "Connection category"));
        menu.SelectionChanged += (_, _) =>
        {
            filter = menu.SelectedIndex <= 0 ? null : categories[menu.SelectedIndex - 1];
            Refresh();
        };
        menu.Width = 146;
        AutomationProperties.SetAutomationId(menu, "ProviderGroup");
        var fields = Col(Spread(Hint(search, T("搜索名称或服务商，如 Claude、千问、Llama", "Find Claude, Qwen, Llama or another provider")), Row(X(12), menu)),
            Space(11), count, Space(9), viewport);
        Button Card(Provider p)
        {
            string note = p.Group switch
            {
                ProviderGroup.Clients when p.HasLauncher => p.Address + " " + p.Option,
                ProviderGroup.Local => "127.0.0.1  ·  " + new Uri(p.Address).Port,
                _ => Providers.GroupName(p.Group)
            };
            var badge = Avatar(new Agent { Kind = p.Kind, Name = p.Title }, 35);
            var name = Col(Txt(p.Title, 13.5, Ink, true), Space(1), Txt(note, 11.5, Muted));
            string format = p.Format == "Chat Completions" ? "Chat" : p.Format;
            var right = Row(X(7), Pill(format, Light, Muted));
            var item = Click(Spread(Spread(Row(badge, X(10)), name, true), right),
                () => EditAgent(null, p.Kind), White, BorderColor, 12, 10);
            item.ToolTip = p.Title + " · " + p.Format + (p.Address.Length == 0 ? "" : "\n" + (p.IsApi ? p.Address : p.Address + " " + p.Option));
            AutomationProperties.SetName(item, p.Title);
            AutomationProperties.SetAutomationId(item, "Provider." + p.Kind);
            return item;
        }
        void Refresh()
        {
            grid.Children.Clear();
            var matches = Providers.Search(search.Text, filter).ToList();
            count.Text = T($"{matches.Count} 种接入方式  ·  选择后配置，不会发送请求", $"{matches.Count} connections  ·  Select to configure. No requests are sent.");
            for (int i = 0; i < matches.Count; i += 2)
            {
                var first = Card(matches[i]);
                UIElement second = i + 1 < matches.Count ? Card(matches[i + 1]) : X(0);
                grid.Children.Add(Columns([first, second], 10));
                grid.Children.Add(Space(9));
            }
            if (matches.Count == 0)
            {
                void Group(ProviderGroup category)
                {
                    search.Clear();
                    menu.SelectedIndex = Array.IndexOf(categories, category) + 1;
                }
                grid.Children.Add(Box(Col(Txt(T("没有找到该名称", "No matching name"), 14, Ink, true), Space(8),
                    Txt(T("装好的程序可点下方「浏览本机程序」。其他 EXE 需支持 ACP。模型文件请先用本地模型服务加载。",
                        "Use Browse local app below for installed clients. Other executables need ACP. Load model files in a local service first."), 13, Muted, false, true),
                    Space(12), Row(Btn(T("其他 ACP 客户端", "Other ACP server"), () => EditAgent(null, Adapter.Acp), style: "link", small: true),
                        Btn(T("本地模型服务", "Local servers"), () => Group(ProviderGroup.Local), style: "link", small: true),
                        Btn(T("自定义接口", "Custom APIs"), () => Group(ProviderGroup.Custom), style: "link", small: true)))));
            }
            viewport.ScrollToTop();
        }
        search.TextChanged += (_, _) => Refresh();
        Refresh();
        var local = Spread(Row(AddProgram(), X(10)), Txt(T("已安装的 CLI 或支持 ACP 的 EXE", "Installed CLI tools or ACP executables"), 12, Muted, false, true), true);
        Modal(T("选择接入方式", "Choose a connection"), fields, Spread(local, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet"))), 730,
            focus: search, fit: () => viewport.Height = Math.Clamp(ActualHeight - 336, 154, 390));
    }
}
