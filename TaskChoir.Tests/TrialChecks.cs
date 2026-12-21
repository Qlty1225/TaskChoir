using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestAcceptance()
    {
        Zh = false;
        var contract = new PageContract(20);
        Reject(() => new PageContract(1), "invalid page sizes do not enter the exercise");
        Reject(() => PageTrial.Run(contract, 2), "rework cannot exceed the chosen one-round limit");
        Reject(() => contract.Identify(contract.Patch(PageChange.Relative) + "\nConsole.WriteLine(1);"),
            "a response that appends code cannot enter the closed checker");
        var scenarios = new List<PageTrial>();
        for (int size = 2; size <= 22; size++)
        {
            var plan = new PageContract(size);
            foreach (int budget in new[] { 0, 1 })
            {
                var trial = PageTrial.Run(plan, budget);
                if (trial.SourceHash != plan.SourceHash || trial.SuiteHash != plan.SuiteHash ||
                    trial.Attempts[0].Accepted || trial.Attempts[0].Results[1].Actual.Intersect(trial.Attempts[0].Results[0].Expected).Count() != size - 1 ||
                    trial.Attempts[1].Passed != 12 || trial.Attempts[2].Passed != 8 || trial.Passed != (budget == 1) ||
                    trial.Reworks != budget || trial.Attempts.Any(a => a.Results.Length != 12) ||
                    trial.Attempts.Count(r => r.Member == "A") != 1 || trial.Attempts.Count(r => r.Member == "B") != budget + 1 ||
                    trial.Attempts.SelectMany(x => x.Results).Any(result => result.Passed != result.Expected.SequenceEqual(result.Actual)))
                    throw new InvalidDataException($"Pagination exercise failed for size {size} with budget {budget}.");
                scenarios.Add(trial);
            }
        }
        Check(scenarios.Count == 42 && scenarios.Select(r => r.SourceHash).Distinct().Count() == 21 &&
            scenarios.Select(r => r.SuiteHash).Distinct().Count() == 21, "all 21 sizes use a fixed plan across both rework budgets with exact output checks");
        var storage = new Store(Path.Combine(sandbox, "trial-enc"));
        var settings = new Settings { Chinese = true, DefaultHistoryMode = HistoryMode.Encrypted };
        settings.Agents = settings.Agents.Where(a => a.Local).ToList();
        var shell = new Workbench(storage, settings);
        var ui = new DesktopView(() => shell);
        bool WithinViewport(FrameworkElement item)
        {
            var bounds = new Rect(item.TranslatePoint(new Point(), shell), item.RenderSize);
            if (bounds.IsEmpty || bounds.Height < 1 || !new Rect(shell.RenderSize).Contains(bounds)) return false;
            for (var node = System.Windows.Media.VisualTreeHelper.GetParent(item); node != null;
                 node = System.Windows.Media.VisualTreeHelper.GetParent(node))
                if (node is ScrollContentPresenter clip &&
                    !new Rect(clip.TranslatePoint(new Point(), shell), clip.RenderSize).Contains(bounds)) return false;
            return true;
        }
        await ui.Layout();
        await ui.Press("本地示例"); await ui.Press("运行本地示例");
        await ui.Until(() => ui.Text("双人验收"));
        var path = Directory.EnumerateFiles(storage.History, "*.json").Single();
        var before = File.ReadAllBytes(path);
        await ui.Press("双人验收"); await ui.Shot("trial-setup-zh", 880, 570);
        var permission = Walk<CheckBox>(shell).Single(c => c.Name == "ReworkBudget");
        Check(ui.Text("预先确定的 12 项检查") && ui.Text("不写入项目目录") && WithinViewport(permission) && permission.IsChecked == true,
            "setup shows the same locked plan and prior revision permission at minimum size");
        await ui.Press("取消");
        Check(before.SequenceEqual(File.ReadAllBytes(path)) && storage.Load().Single().Acceptance == null,
            "cancelling the comparison leaves the original session byte-identical");
        await ui.Press("双人验收"); await ui.Press("开始验收");
        await ui.Shot("trial-zh", 1230, 840);
        Check(ui.Text("12/12") && ui.Text("8/12") && ui.Text("固定了示例") && ui.Text("预期   11, 12") &&
            ui.Text("实际   21, 22") && Walk<Expander>(shell).Count(e => e.IsExpanded && e.Header?.ToString()?.StartsWith("×") == true) == 4,
            "the evidence screen opens the failed attempt and compares the actual IDs with the independent oracle");
        var submission = Walk<ComboBox>(shell).Single(c => c.Name == "TrialSubmission");
        submission.SelectedIndex = 3; await ui.Shot("trial-revision-zh", 880, 570);
        Check(ui.Text("page * pageSize - pageSize") && ui.Text("全部返回值") && ui.Text("实际返工 1 次"),
            "switching to the revision displays the corrected edit and a fresh passing suite");
        await ui.Press("查看记录");
        Check(ui.Text(contract.SuiteHash) && ui.Text("FAIL  changed-size") && ui.Text("PASS  deep-page"),
            "the report includes full suite hashes and case-level failures and passes");
        await ui.Press("返回"); await ui.Press("关闭");
        var encrypted = storage.Load().Single();
        var trialData = PageTrial.Read(encrypted);
        Check(encrypted.Storage == HistoryMode.Encrypted && trialData is { Passed: true, Reworks: 1 } &&
            !File.ReadAllText(path).Contains(contract.SuiteHash) && ui.Text("两份补丁最终均通过") &&
            new HistoryCatalog(storage).RecordsRead == 0, "protected evidence persists with the source, reseals correctly and refreshes the index");
        Check(Store.Report(encrypted).Contains(contract.SuiteHash) &&
            !Store.Report(encrypted, new HashSet<string>([encrypted.Parts[0].Id])).Contains(contract.SuiteHash),
            "the full report includes evidence, selected answers keep their original export scope");
        var archived = new Store(storage.Root);
        shell = new Workbench(archived, new Settings { Chinese = false, Agents = settings.Agents });
        await ui.Layout(); await ui.Press(encrypted.Title); await ui.Press("View evidence");
        await ui.Shot("trial-en", 880, 570);
        var heading = Walk<TextBlock>(shell).Single(t => t.Text.Contains("Verification evidence"));
        var zoom = ui.Buttons().Single(b => b.Name == "MaximizeWindow");
        Check(heading.TranslatePoint(new Point(), shell).Y > zoom.TranslatePoint(new Point(), shell).Y + zoom.ActualHeight &&
            WithinViewport(Walk<ComboBox>(shell).Single(c => c.Name == "TrialSubmission")), "narrow evidence dialogs clear the window controls and keep submission selection visible");
        Check(ui.Text("Verification evidence") && ui.Text("hard-codes") && ui.Text("Change page size"),
            "reopening a Chinese session in English verifies and localizes the same evidence");
        var raw = JsonNode.Parse(encrypted.Acceptance!.Value.GetRawText())!;
        raw["Trial"]!["Attempts"]![1]!["Results"]![0]!["Actual"]![0] = 999;
        encrypted.Acceptance = JsonSerializer.SerializeToElement(raw);
        Check(PageTrial.Read(encrypted) == null && !Store.Report(encrypted).Contains(contract.SuiteHash),
            "a modified evidence envelope cannot silently claim success");
        var forged = PageTrial.Run(contract, 1);
        forged.Attempts[2].Results[8].Actual[0] = 777;
        encrypted.Acceptance = forged.Seal();
        Check(PageTrial.Read(encrypted) == null, "even a recomputed digest cannot substitute a fabricated case result");
        archived.Write(encrypted);
        shell = new Workbench(archived, new Settings { Chinese = false, Agents = settings.Agents });
        await ui.Layout(); await ui.Press(encrypted.Title);
        Check(ui.Text("Results are unverified") && ui.Text("修复公式通过") &&
            !ui.Buttons().Any(b => AutomationProperties.GetName(b) == "View evidence"),
            "inconsistent evidence is flagged without dropping the original offline answers");
        var ephemeral = new Store(Path.Combine(sandbox, "trial-temp"));
        shell = new Workbench(ephemeral, new Settings { Chinese = false, Agents = settings.Agents, DefaultHistoryMode = HistoryMode.Temporary });
        await ui.Layout(); await ui.Press("Offline demo"); await ui.Press("Run offline");
        await ui.Until(() => ui.Text("Compare fixes"));
        await ui.Press("Compare fixes");
        Walk<CheckBox>(shell).Single(c => c.Name == "ReworkBudget").IsChecked = false;
        await ui.Press("Run checks");
        Check(ui.Text("Reworks used 0") && Walk<ComboBox>(shell).Single(c => c.Name == "TrialSubmission").Items.Count == 3 &&
            !Directory.EnumerateFileSystemEntries(ephemeral.History).Any(), "zero budget means no extra work and temporary evidence never hits disk");
        await ui.Press("Close");
        Check(ui.Text("Some checks still fail") && ui.Text("8/12") && !ui.Text("Both fixes passed"),
            "a completed exercise with an unresolved failure remains visibly unaccepted");
    }
}
