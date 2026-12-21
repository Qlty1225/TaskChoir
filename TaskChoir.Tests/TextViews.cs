using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestLongDesktop(List<Agent> agents, Session run)
    {
        var store = new Store(Path.Combine(sandbox, "long-ui"));
        var first = run.Parts[0];
        first.Answer = "hidden-before".PadRight(TextLimits.Page, 'a') +
            "chosen-segment".PadRight(TextLimits.Page, 'b') + "hidden-after" + new string('c', 47_999) + "last-visible-line";
        first.Status = Step.Done;
        run.Parts[1].Status = Step.Waiting;
        store.Write(run);
        var settings = new Settings { Chinese = false, Agents = agents };
        var fixture = new Fixture((request, _) =>
        {
            request.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow });
            request.Trace!.TextReceived();
            return Task.FromResult(new Output("reviewed selected material"));
        });
        var shell = new Workbench(store, settings, fixture);
        var ui = new DesktopView(() => shell);
        ComboBox Choice(string name) => Walk<ComboBox>(shell).Single(c => c.Name == name && c.IsEnabled);
        CheckBox Toggle(string name) => Walk<CheckBox>(shell).Single(c => c.Name == name && c.IsEnabled);
        async Task Click(CheckBox option)
        {
            option.IsChecked = option.IsChecked != true;
            option.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await ui.Layout(880, 570);
        }
        async Task Second()
        {
            Choice("SliceFrom").SelectedIndex = 1;
            Choice("SliceTo").SelectedIndex = 1;
            await ui.Layout(880, 570);
        }
        await ui.Layout(); await ui.Press(run.Title);
        Check(ui.Text("Long reply or combined prompt") && ui.Text("hidden-before") && !ui.Text("last-visible-line"),
            "the session initially displays just the first segment and explains why it is on hold");
        var pager = Choice("TextSegment");
        pager.SelectedIndex = pager.Items.Count - 1;
        await ui.Layout(880, 570);
        Check(ui.Text("last-visible-line") && !ui.Text("hidden-before"), "the last segment remains accessible at minimum width");
        await Click(Walk<CheckBox>(shell).Single(c => c.Content?.ToString() == "Use next"));
        await ui.Press("Next round");
        Check(ui.Text("Select material for the draft") && !ui.Buttons().Any(b => AutomationProperties.GetName(b) == "Create draft"),
            "a draft over 64,000 characters requires an explicit reduction");
        await Second(); await Click(Toggle("IncludeOriginal")); await ui.Press("Create draft");
        var draft = Walk<TextBox>(shell).First(field => field.AcceptsReturn && !field.IsReadOnly).Text;
        Check(draft.Contains("chosen-segment") && !draft.Contains(run.Text) && !draft.Contains("hidden-before") &&
            !draft.Contains("hidden-after") && fixture.Calls.IsEmpty, "creating a shorter draft carries exactly the requested content without sending");
        Words.Zh = true;
        shell = new Workbench(store, new Settings { Chinese = true, Agents = agents }, fixture);
        await ui.Layout(880, 570); await ui.Press(run.Title); await ui.Press("检查并转交");
        await Second();
        await ui.Shot("share-range-zh", 880, 570);
        var preview = Walk<Expander>(shell).Single(x => x.Header?.ToString()?.Contains("12,001 至 24,000") == true);
        preview.IsExpanded = true;
        await ui.Layout(880, 570);
        Check(ui.Text("chosen-segment") && !ui.Text("hidden-after") && ui.Text("最长单次指令"),
            "the Chinese preview at minimum size shows the selected segment and formatted prompt budget");
        await ui.Press("核对发送范围"); await ui.Press("取消");
        Check(fixture.Calls.IsEmpty, "Chinese review can be cancelled before transport");
        Words.Zh = false;
        shell = new Workbench(store, settings, fixture);
        await ui.Layout(); await ui.Press(run.Title); await ui.Press("Review handoff");
        await Click(Toggle("IncludeAnswer"));
        Check(ui.Text("Select at least one reply") && !ui.Buttons().Any(b => AutomationProperties.GetName(b) == "Review recipients"),
            "empty scopes cannot be sent");
        await Click(Toggle("IncludeAnswer")); await Second();
        await ui.Shot("share-range-en", 880, 570);
        await ui.Press("Review recipients");
        Check(ui.Text("Selected replies 1") && ui.Text("12,001–24,000") && fixture.Calls.IsEmpty,
            "the exact range appears in a separate recipient and cost confirmation");
        await ui.Press("Cancel");
        Check(store.Load().Single().Parts[^1].Status == Step.Waiting && fixture.Calls.IsEmpty, "cancelling the final review leaves an unsent handoff");
        await ui.Press("Review this step"); await Second();
        await ui.Press("Review recipients"); await ui.Press("Share now");
        await ui.Until(() => ui.Text("reviewed selected material"));
        var received = fixture.Calls.Single().Prompt;
        var saved = store.Load().Single();
        Check(received.Contains("chosen-segment") && !received.Contains("hidden-before") && !received.Contains("hidden-after") &&
            saved.Done && saved.Parts[0].Answer == first.Answer && saved.Parts[^1].Calls.Single().Shared?.Single() is { Start: 12000, Length: 12000 },
            "the client receives only the confirmed segment and history retains the complete source");
        await ui.Press("View receipt"); await ui.Press("Messages");
        Check(ui.Text("chosen-segment") && ui.Text("Shared range") && !ui.Text("could not be reconstructed") && ui.Text("reviewed selected material"),
            "the receipt rebuilds the exact excerpt prompt after completion");
    }
}
