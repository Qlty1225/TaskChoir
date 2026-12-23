using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Ui;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed partial class Workbench
{
    private CancellationTokenSource? modelRead;
    private void StopReadingModels() => modelRead?.Cancel();

    private (UIElement Field, Action Reset) DirectoryPicker(Agent original, TextBox input,
        Action<ListedModel[]> bind, Func<Agent> target)
    {
        if (!ModelDirectory.Supported(original.Kind)) return (X(0), () => { });
        var panel = Col();
        int revision = 0;
        bool reviewing = false;
        string label = original.IsApi ? T("读取接口型号", "List API models") : T("读取客户端型号", "List client models");
        var read = Btn(label, () => { }, "\uE72C", "link", true);
        read.Click += (_, _) => Safe(Review);
        read.Name = "ReadModels";
        read.HorizontalAlignment = HorizontalAlignment.Left;
        void Show(UIElement item)
        {
            panel.Children.Clear();
            panel.Children.Add(Space(6));
            panel.Children.Add(item);
            if (item is FrameworkElement element && element != read)
                element.Loaded += (_, _) => element.BringIntoView();
        }
        void Clear()
        {
            revision++;
            reviewing = false;
            StopReadingModels();
            Show(read);
        }
        void Reset()
        {
            Clear();
            bind([]);
        }

        void Review()
        {
            var agent = target();
            if (agent.IsAcp && !ModelOptions.Valid(agent.Kind, agent.Model, ""))
                throw new InvalidOperationException(T("请检查模型 ID，或清空后读取客户端型号。", "Check or clear the model ID before listing client models."));
            var endpoint = ModelDirectory.Endpoint(agent);
            string folder = agent.IsApi ? "" : Store.RequireFolder(view == View.Compose && !sample ? draft.Folder : store.WorkingFolder(prefs));
            string address = agent.IsApi ? "GET  " + endpoint : endpoint + "\n" + T("工作目录  ", "Working folder  ") + folder;
            string detail = agent.IsApi
                ? T("只向上面的地址查询型号。已配置的密钥会用于这次查询。", "Only query the URL above. Configured credentials will be used.")
                : agent.IsAcp
                ? T("将启动该客户端并新建空会话。客户端可能联网、读取目录配置或保存会话。", "Start the client and open an empty session. It may connect, read project settings or retain the session.") +
                    (agent.Model.Length == 0 ? "" : T("\n若列表中有该型号，将在空会话切换并核对档位  ", "\nCheck available levels in this session for  ") + agent.Model)
                : T("将启动 Codex app-server 读取型号。客户端可能读取目录配置或联网。", "Start Codex app-server to list models. It may read project settings or go online.");
            var yes = Btn(T("确认读取", "Read models"), () => _ = Read(agent, folder), style: "main", small: true);
            yes.Name = "ConfirmReadModels";
            reviewing = true;
            Show(Box(Col(Txt(address, 12.5, Ink, true, true), Space(6), Txt(detail, 12, Muted, false, true),
                Space(6), Txt(T("工作台不会发送任务、分工或附件。", "No brief, roles or attachments will be sent."), 12, Violet, true, true),
                Space(8), Buttons(Btn(T("返回", "Back"), Clear, style: "quiet", small: true), yes)), Light, 10, 12, Ui.Clear));
        }
        async Task Read(Agent agent, string folder)
        {
            if (!reviewing) return;
            reviewing = false;
            StopReadingModels();
            using var cts = new CancellationTokenSource();
            modelRead = cts;
            var scope = layer.Child;
            int version = ++revision;
            Show(Spread(Txt(T("正在读取型号…", "Reading models…"), 12.5, Violet),
                Btn(T("停止读取", "Stop reading"), Clear, style: "quiet", small: true)));
            try
            {
                var result = await Task.Run(() => ModelDirectory.Read(agent, folder, cts.Token), cts.Token);
                if (cts.IsCancellationRequested || modelRead != cts || version != revision || scope != layer.Child) return;
                Results(result);
            }
            catch (OperationCanceledException) when (cts.IsCancellationRequested) { }
            catch (Exception error)
            {
                if (modelRead != cts || version != revision || scope != layer.Child || cts.IsCancellationRequested) return;
                var message = error is InvalidDataException or InvalidOperationException && error.Source == typeof(Workbench).Assembly.GetName().Name
                    ? error.Message : T("读取失败，请检查连接或直接填写模型 ID。", "Could not read models. Check the connection or enter a model ID.");
                Show(Spread(Txt(message, 12, Red, false, true), Btn(T("返回", "Back"), Clear, style: "quiet", small: true)));
            }
            finally
            {
                if (modelRead == cts)
                {
                    modelRead = null;
                    if (version == revision && scope == layer.Child && cts.IsCancellationRequested) Show(read);
                }
            }
        }
        void Results(ListedModel[] models)
        {
            var search = Input("", T("筛选型号", "Filter models"), 160);
            search.Name = "FilterModels";
            var found = Txt("", 12, Muted, false, true);
            var rows = Col();
            var area = Scroll(rows);
            area.MaxHeight = 164;
            void Filter()
            {
                rows.Children.Clear();
                string text = search.Text.Trim();
                var matches = models.Where(m => m.Id.Contains(text, StringComparison.OrdinalIgnoreCase) ||
                    m.Title.Contains(text, StringComparison.OrdinalIgnoreCase)).ToArray();
                found.Text = T($"匹配 {matches.Length} / {models.Length} 个型号。选择后仍需应用。", $"{matches.Length} of {models.Length} models. Apply your choice to use it.") +
                    (matches.Length > 32 ? T(" 仅显示前 32 项，请继续筛选。", " Showing the first 32. Narrow the filter for more.") : "");
                foreach (var option in matches.Take(32))
                {
                    string hint = option.Levels switch
                    {
                        null when original.IsAcp => T("选定后可再次读取此型号的档位", "Select and read again to check its levels"),
                        null => "", { Length: 0 } => T("跟随默认", "Use default"), _ => string.Join(" · ", option.Levels)
                    };
                    var name = Col(Txt(option.Title, 13, Ink, true));
                    if (original.Kind == Adapter.DeepSeekHarness && HarnessSource(option.Id) is { Length: > 0 } source)
                        name.Children.Add(Txt(source, 12, Violet, true, true));
                    if (option.Title != option.Id) name.Children.Add(Txt(option.Id, 12, Muted, false, true));
                    if (hint.Length > 0) name.Children.Add(Txt(hint, 11.5, Muted, false, true));
                    var choose = Click(Spread(name, Symbol("\uE76C", 12, Violet)), () =>
                    {
                        input.Text = option.Id;
                        bind(models);
                        Clear();
                        input.BringIntoView();
                    }, White, Ui.Clear, 10, 7);
                    choose.ToolTip = option.Id;
                    AutomationProperties.SetName(choose, T("使用型号 ", "Use model ") + option.Id);
                    rows.Children.Add(choose);
                }
                area.ScrollToTop();
            }
            search.TextChanged += (_, _) => Filter();
            Filter();
            Show(Box(Col(Spread(Hint(search, T("按名称或 ID 筛选", "Filter by name or ID")),
                    Btn(T("收起", "Dismiss"), Clear, style: "quiet", small: true)), Space(6), found, Space(6), area),
                Light, 10, 10, Ui.Clear));
        }
        input.TextChanged += (_, _) => { if (reviewing && original.IsAcp) Clear(); };
        Show(read);
        return (panel, Reset);
    }
}
