using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Threading;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private void ChooseProvider()
    {
        var search = Input("", T("搜索接入方式", "Search connections"), 120);
        AutomationProperties.SetAutomationId(search, "ProviderSearch");
        var categories = Enum.GetValues<ProviderGroup>();
        var grid = Col();
        var count = Txt("", 12, Muted);
        var viewport = Scroll(grid);
        viewport.Height = 368;
        ProviderGroup? filter = null;
        var menu = Pick(categories.Select(Providers.GroupName).Prepend(T("全部类型", "All types")), 0,
            i => { filter = i == 0 ? null : categories[i - 1]; Refresh(); }, T("接入分类", "Connection category"));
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
                grid.Children.Add(Box(Txt(T("未找到匹配项。可清空搜索，或选择「自定义接口」。",
                    "No matches. Clear the search or choose Custom APIs."), 13, Muted, false, true)));
            viewport.ScrollToTop();
        }
        search.TextChanged += (_, _) => Refresh();
        Refresh();
        Modal(T("选择接入方式", "Choose a connection"), fields, Buttons(Btn(T("取消", "Cancel"), CancelDialog, style: "quiet")), 730);
        Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() => { if (search.IsVisible) search.Focus(); }));
    }
}
