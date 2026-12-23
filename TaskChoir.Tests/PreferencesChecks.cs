using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestPreferences()
    {
        var store = new Store(Path.Combine(sandbox, "settings-ux"));
        var config = Path.Combine(store.Root, "settings.json");
        File.WriteAllText(config, """{"Chinese":true}""");
        var prefs = store.ReadSettings();
        Check(!prefs.DisableNativeDefault && !prefs.HideRecentTitles && !prefs.PauseByDefault && prefs.ReadingSize == 15,
            "older settings keep their native-history, title, text size and sharing behavior");
        File.WriteAllText(config, """{"Chinese":true,"ReadingSize":10000}""");
        prefs = store.ReadSettings();
        Check(prefs.ReadingSize == 15, "unusable font sizes in settings recover to a legible value");
        var local = new Agent { Id = "local-client", Name = "CLI fixture", Kind = Adapter.Codex,
            Location = Path.Combine(AppContext.BaseDirectory, "TaskChoir.Tests.exe") };
        prefs.Agents = [A("controller"), local];
        prefs.Teams = [new("Example team", Flow.Parallel, [new Seat("controller"), new Seat(local.Id)])];
        var workspace = Directory.CreateDirectory(Path.Combine(sandbox,"Current draft, 中文 & space")).FullName;
        store.SaveWorkingFolder(prefs, workspace);
        var prior = SimulatedHistory(store, 50, 80);
        store.Write(prior);
        var personal = new HistoryMarks(store);
        const string title = "本地标题示例";
        personal.Save(personal.For(prior.Id), title, true);
        var fake = new Fixture();
        var opened = new List<ProcessStartInfo>();
        var copied = new List<string>();
        Workbench New() => new(store, prefs, fake) { OpenFolderWindow = opened.Add, CopyReplyText = copied.Add };
        var shell = New();
        var ui = new DesktopView(() => shell);
        T Named<T>(string name) where T : FrameworkElement => Walk<T>(shell).Single(x => x.Name == name);
        TextBox Brief() => Walk<TextBox>(shell).Single(f => AutomationProperties.GetName(f) == "共同任务");
        async Task PressId(string id)
        {
            ui.Buttons().Single(b => AutomationProperties.GetAutomationId(b) == id).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await ui.Layout();
        }
        async Task Toggle(string name)
        {
            var c = Named<CheckBox>(name);
            c.IsChecked = c.IsChecked != true;
            c.RaiseEvent(new RoutedEventArgs(CheckBox.ClickEvent));
            await ui.Layout();
        }
        async Task KeyPress(Key key, ModifierKeys modifier = ModifierKeys.Control)
        {
            if (!shell.HandleShortcut(key, modifier)) throw new InvalidOperationException("Missing shortcut " + key);
            await ui.Layout();
        }
        await ui.Layout();
        Check(ui.Text(title) && !ui.Text(prior.Title), "the ordinary sidebar displays a saved personal label");
        Brief().Text = "testing UI only";
        await KeyPress(Key.OemComma);
        await ui.Shot("settings-small-environment", 880, 570);
        Check(ui.Text("目录与记录") && ui.Text("本机故障摘要") && ui.Text("答复阅读字号") &&
              ui.Text(store.History) && ui.Text(workspace) && opened.Count == 0 && copied.Count == 0,
            "settings show separate paths without opening a folder or touching the clipboard");
        await PressId("Copy.DefaultWorkingFolder"); await PressId("Copy.HistoryLocation");
        await PressId("Open.DefaultWorkingFolder"); await PressId("Open.HistoryLocation");
        Check(copied.SequenceEqual([workspace, store.History]) && opened.Count == 2 &&
            opened.All(c => c.FileName == Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe") &&
                !c.UseShellExecute && c.ArgumentList.Count == 1) &&
            opened.Select(c => c.ArgumentList.Single()).SequenceEqual(copied),
            "folder buttons only prepare Explorer with one validated literal argument and copy the intended path");
        bool Denied(string path)
        {
            try { Workbench.FolderCommand(path); return false; }
            catch (InvalidOperationException) { return true; }
        }
        Check(new[] { @"\\server\folder", @"\\?\" + Path.GetPathRoot(sandbox), "file:///test", ".", "relative", local.Location,
            Path.Combine(sandbox, "invalid\"argument"), workspace + ":stream", workspace + "\n", Path.Combine(sandbox,"missing") }.All(Denied),
            "folder launches reject non-local paths, command strings, URLs, files and absent locations");
        await ui.Press("显示");
        var settingsScroll = Walk<ScrollViewer>(shell).Single(s => s.Content is Border && Walk<ComboBox>(s).Any(c => c.Name == "SettingsLanguage"));
        Check(settingsScroll.VerticalOffset > 300, "the display shortcut moves to language and appearance settings");
        using (File.Open(config, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            await Toggle("HideRecentTitles");
            Check(!prefs.HideRecentTitles && !Named<CheckBox>("HideRecentTitles").IsChecked!.Value &&
                !store.ReadSettings().HideRecentTitles && ui.Text("无法保存偏好设置"),
                "locked settings revert both checkbox and saved value");
            Named<ComboBox>("SettingsLanguage").SelectedIndex = 1;
            await ui.Layout();
            Check(prefs.Chinese && Named<ComboBox>("SidebarLanguage").SelectedIndex == 0 &&
                Named<ComboBox>("SettingsLanguage").SelectedIndex == 0,
                "both language pickers roll back on failure instead of displaying an unsaved value");
        }
        await Toggle("HideRecentTitles");
        await Toggle("DefaultPause"); await Toggle("DefaultNoNative");
        Named<ComboBox>("DefaultReadingSize").SelectedIndex = 7;
        await ui.Layout();
        var persisted = store.ReadSettings();
        Check(persisted.ReadingSize == 19 && persisted.HideRecentTitles && persisted.DisableNativeDefault && persisted.PauseByDefault &&
            Named<Border>("StatusMessage").Visibility == Visibility.Collapsed,
            "reader size and three independent preferences survive an actual settings read");
        await ui.Press("显示"); await ui.Shot("display-settings-zh");
        var recent = ui.Buttons().Single(b => AutomationProperties.GetAutomationId(b) == "Recent." + prior.Id);
        Check(!ui.Text(title) && !ui.Text(prior.Title) && !AutomationProperties.GetName(recent).Contains(title) &&
              !recent.ToolTip.ToString()!.Contains(title), "privacy removes titles and labels from recent text, tooltips and automation names");
        await KeyPress(Key.K);
        Check(!ui.Text(title) && !ui.Text(prior.Title) && !shell.HandleShortcut(Key.Enter, ModifierKeys.Control),
            "quick find respects hidden titles and blocks sending from a modal");
        await KeyPress(Key.Escape, ModifierKeys.None); await KeyPress(Key.F1, ModifierKeys.None);
        Check(ui.Text("显示快捷键") && ui.Text("Alt + ←") && ui.Text("Ctrl + ,"), "F1 displays the navigable keyboard reference");
        await KeyPress(Key.Escape, ModifierKeys.None); await KeyPress(Key.H);
        Check(ui.Text(title), "history remains intentionally available while recent titles are hidden");
        await KeyPress(Key.F);
        await PressId("Session." + prior.Id);
        Check(ui.Text("模型接口 · 不使用本地目录") &&
            !Walk<TextBox>(shell).Any(x => AutomationProperties.GetAutomationId(x) == "SessionFolder"),
            "a pure API record never suggests that a local directory was used");
        await KeyPress(Key.F);
        Check(Named<TextBox>("ReadingText").FontSize == 19, "opening the reader applies the saved text size");
        await KeyPress(Key.Escape, ModifierKeys.None); await KeyPress(Key.Left, ModifierKeys.Alt);
        Check(ui.Text("全部协作") && !shell.HandleShortcut(Key.Left, ModifierKeys.Alt), "Alt+Left returns only to a prior history list");
        await ui.Press("协作台");
        Check(Brief().Text == "testing UI only", "settings navigation keeps the unsent brief intact");
        await ui.Press("手动分工"); await ui.Press("交叉复核");
        Check(Named<CheckBox>("ConfirmHandoffs").IsChecked == false, "a new sharing preference leaves an open draft alone");
        Brief().Clear(); await KeyPress(Key.N); await ui.Press("手动分工"); await ui.Press("交叉复核");
        Check(Named<CheckBox>("ConfirmHandoffs").IsChecked == true, "a new manual draft adopts the requested sharing default");
        Brief().Text = "settings-only-brief";
        await ui.Press("开始协作");
        Check(Named<CheckBox>("KeepNativeHistory").IsChecked == false && Named<CheckBox>("KeepNativeHistory").IsEnabled,
            "plain sessions permit an explicit native-history opt-in under the new preference");
        await ui.Press("取消"); await ui.Press("主控协作"); await ui.Press("开始协作");
        Check(ui.Buttons().Any(b => AutomationProperties.GetName(b) == "仅发送规划") && fake.Calls.IsEmpty,
            "the default hold applies equally to coordinator draft approvals");
        Check(ui.Text("后续本机成员的工作目录") && Walk<TextBlock>(shell).Any(t => t.Text == workspace && t.IsEnabled),
            "an API planning step also discloses the working folder for later local collaborators");
        await ui.Press("更改目录");
        var custom = Directory.CreateDirectory(Path.Combine(sandbox, "different-local-project")).FullName;
        Walk<TextBox>(shell).Single(b => AutomationProperties.GetAutomationId(b) == "WorkingFolderPath").Text = custom;
        await ui.Press("应用目录"); await ui.Press("偏好设置");
        Check(ui.Text("当前草稿另有目录") && ui.Text(custom) && ui.Text(workspace), "settings explain why a particular draft uses a different path");
        await ui.Press("草稿改用默认目录"); await ui.Press("协作台");
        Check(Brief().Text == "settings-only-brief" &&
            Walk<TextBlock>(shell).Single(b => AutomationProperties.GetAutomationId(b) == "DraftWorkingFolder").Text == workspace &&
            store.WorkingFolder(store.ReadSettings()) == workspace && fake.Calls.IsEmpty,
            "one action restores the default on the current draft without changing text, authorizing or sending");
        var managed = Director.Create("only planning", workspace, 1, [new Seat("controller"), new Seat(local.Id)], "controller",
            prefs.Agents, HistoryMode.Encrypted, 0, false);
        Check(managed.Parts.All(p => p.Via == "API") && Workbench.FolderSummary(managed) == "本次工作目录",
            "queue summaries consider future local participants before assignments exist");
        prefs = persisted;
        prefs.Chinese = false;
        shell = New();
        await ui.Layout(); await KeyPress(Key.OemComma);
        await ui.Shot("settings-compact-en", 880, 570);
        await ui.Press("Display"); await ui.Shot("display-compact-en", 880, 570);
        Check(ui.Text("Hide recent session titles") && ui.Text("Default working folder") && ui.Text("Time limit per call") &&
            Named<ComboBox>("DefaultReadingSize").SelectedItem!.ToString() == "19",
            "the compact English view restores all settings and exposes its folder, timing and display sections");
        await ui.Press("Connections"); await KeyPress(Key.F);
        await ui.Press("Call log"); await KeyPress(Key.F);
        await ui.Press("Teams"); await KeyPress(Key.F);
        Check(fake.Calls.IsEmpty && store.Load().Count == 1 && opened.Count == 2, "page searches send nothing and never open a client");
    }
}
