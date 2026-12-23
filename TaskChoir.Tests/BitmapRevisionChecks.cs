using System.IO;
using static TaskChoir.Words;

namespace TaskChoir.Tests;

internal static partial class Checks
{
    private static async Task TestBitmapRevisions()
    {
        Zh = true;
        var store = new Store(Path.Combine(sandbox, "bitmap-revisions"));
        var current = A("artist");
        var chosen = current with { ForTask = true, Model = "chart-model", Effort = "medium" };
        const string brief = "把四家门店的销量做成排行榜图";
        const string caption = "North 318, South 246, East 226, West 208";
        const string change = "深色背景，突出第一名";
        var original = SolidFrame(96, 54, 220);
        var light = original.Encode();
        var dark = SolidFrame(96, 54, 32).Encode();
        Session StartImage(HistoryMode mode) => Conductor.Create(brief, store.Workspace, Flow.Parallel, 1,
            [new Seat(current.Id)], "", [chosen], true, mode);
        async Task<Request> Deliver(Session run, byte[] png)
        {
            var runner = new Fixture((request, _) =>
            {
                request.Trace!.Update(f => f with { Submitted = DateTimeOffset.UtcNow, HttpStatus = 200 });
                request.Trace.TextReceived();
                return Task.FromResult(new Output(caption) { ImagePng = png });
            });
            var queue = new SessionQueue(store, runner);
            queue.Submit(run, [current], new WaitPolicy(WaitMode.Fixed, TimeSpan.FromSeconds(10)));
            await queue.Completion.WaitAsync(TimeSpan.FromSeconds(15));
            Check(run.Done && !run.SaveFailed && runner.Calls.Count == 1, "a single image request completes in its original storage mode");
            return runner.Calls.Single();
        }

        var first = StartImage(HistoryMode.Encrypted);
        await Deliver(first, light);
        var source = Store.ReadSession(store.History, first.Id);
        var part = source.Parts.Single();
        string firstFile = Path.Combine(store.History, first.Id + ".json");
        var snapshot = File.ReadAllBytes(firstFile);
        Reject(() => ImageRepair.Revise(source, part, current, "  ", true), "a bitmap revision needs an explicit change");
        Reject(() => ImageRepair.Revise(source, part, current, new string('x', 2001), false),
            "a redraw rejects overlong instructions instead of truncating them");
        var changed = ImageRepair.Revise(source, part, current, change, true);
        changed.Repair!.ReferencePng![^1] ^= 1;
        Reject(() => ImageRepair.CheckRoute(changed, [chosen]), "reject a modified reference before dispatch");
        Check(part.ImagePng!.SequenceEqual(light), "the prepared reference does not alias the original bitmap");
        foreach (bool include in new[] { true, false })
        {
            var revision = ImageRepair.Revise(source, part, current, change, include);
            var reference = revision.Repair?.ReferencePng;
            Check(revision.Id != source.Id && revision.Storage == HistoryMode.Encrypted &&
                revision.Repair?.SourceId == source.Id && revision.Repair.SourcePart == part.Id &&
                (include ? reference != null && NativeImage.Open(reference) is { } pixels &&
                    original.Matches(ScreenFrame.From(pixels)) : reference == null),
                "the review contains exactly the selected bitmap context, include image = " + include);
            string preview = Conductor.BuildPrompt(revision, revision.Parts.Single());
            var sent = await Deliver(revision, dark);
            Check(sent.ImageRequested && sent.Agent.Id == chosen.Id && sent.Agent.Model == chosen.Model &&
                sent.Agent.Effort == chosen.Effort && sent.Folder == source.Folder && sent.Trace?.Data.KeepNative == false &&
                (include ? sent.Frame != null && original.Matches(sent.Frame) : sent.Frame == null),
                "the artist receives the selected frame and original model settings, include image = " + include);
            Check(sent.Prompt == preview && sent.Prompt.Contains(brief) && sent.Prompt.Contains(caption) &&
                sent.Prompt.Contains(change) && !sent.Prompt.Contains("iVBOR") && !sent.Prompt.Contains("data:image/"),
                "the reviewed text includes the goal, caption and edit without encoded pixels");
            var reopened = Store.ReadSession(store.History, revision.Id);
            Check(reopened.Storage == HistoryMode.Encrypted && reopened.Parts.Single().ImagePng?.SequenceEqual(dark) == true &&
                reopened.Status == "图片可预览" && (include ? reopened.Repair?.InputFrame() is { } frame &&
                    original.Matches(frame) : reopened.Repair?.ReferencePng == null) && File.ReadAllBytes(firstFile).SequenceEqual(snapshot),
                "reopen the revised PNG without overwriting the encrypted original");
        }

        var retrySource = ImageRepair.Revise(source, part, current, change, true);
        await new Conductor(new Fixture((_, _) => Task.FromResult(new Output("see output.png"))), TimeSpan.FromSeconds(10))
            .Execute(retrySource, [chosen]);
        var retry = ImageRepair.Create(retrySource, retrySource.Parts.Single(), current);
        Check(retry.Repair?.InputFrame() is { } again && original.Matches(again) && retry.Parts.Single().Role == change &&
            retry.Repair.ReferencePng != retrySource.Repair!.ReferencePng,
            "re-request a missing edit with its own copy of the approved reference and the user changes");

        var transparent = StartImage(HistoryMode.Temporary);
        var rgba = new byte[] { 0, 0, 0, 0, 0, 0, 255, 255 };
        var drawing = System.Windows.Media.Imaging.BitmapSource.Create(2, 1, 96, 96, System.Windows.Media.PixelFormats.Pbgra32, null, rgba, 8);
        await Deliver(transparent, NativeImage.Encode(drawing));
        var flat = ImageRepair.Revise(transparent, transparent.Parts.Single(), current, change, true);
        var rgb = new byte[6];
        flat.Repair!.InputFrame()!.Picture.CopyPixels(rgb, 6, 0);
        Check(rgb.SequenceEqual(new byte[] { 255, 255, 255, 0, 0, 255 }),
            "the reference uses white for transparent pixels and preserves opaque colors");

        part.ImagePng = dark;
        Reject(() => ImageRepair.Revise(source, part, current, change, true),
            "a different valid PNG with the same caption cannot replace the receipted original");
        var temporary = StartImage(HistoryMode.Temporary);
        await Deliver(temporary, light);
        var ephemeral = ImageRepair.Revise(temporary, temporary.Parts.Single(), current, change, true);
        var request = await Deliver(ephemeral, dark);
        Check(ephemeral.Temporary && request.Frame != null && original.Matches(request.Frame) &&
            request.Trace?.Data.KeepNative == false && !File.Exists(Path.Combine(store.History, temporary.Id + ".json")) &&
            !File.Exists(Path.Combine(store.History, ephemeral.Id + ".json")),
            "a temporary revision carries the approved frame and writes neither task to history");
    }
}
