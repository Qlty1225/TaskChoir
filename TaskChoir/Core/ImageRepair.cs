using System.IO;
using System.Security.Cryptography;
using System.Text.Json.Serialization;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using static TaskChoir.Words;

namespace TaskChoir;

internal enum ArtworkAction { Retry, EditSvg, EditPixels, Redraw }

// A repair or edit is a separate, single-recipient task. Keep the original answer
// distinct from the user's goal and from any other agent's contributions.
internal sealed record ImageRepair(string SourceId, string SourcePart, string Previous, string Route)
{
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ArtworkAction Action { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public byte[]? ReferencePng { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? ReferenceDigest { get; init; }
    internal bool Editing => Action != ArtworkAction.Retry;

    private bool ValidReference() => Action == ArtworkAction.EditPixels
        ? ReferencePng != null && NativeImage.IsPng(ReferencePng) &&
            ReferenceDigest == Convert.ToHexStringLower(SHA256.HashData(ReferencePng))
        : ReferencePng == null && ReferenceDigest == null;

    internal static bool Valid(Session run) => run.Repair is not { } fix ||
        run is { ImageRequested: true, Offline: false, Probe: false, Flow: Flow.Parallel, Limit: 1,
            Coordinator: null, Project: null, Revision: null, Comparison: null, Parts.Count: 1 } &&
        run.Parts[0].Phase == Phase.Work && Guid.TryParseExact(fix.SourceId, "N", out _) && fix.SourceId != run.Id &&
        Guid.TryParseExact(fix.SourcePart, "N", out _) && fix.Previous is { Length: > 0 and <= TextLimits.Answer } &&
        fix.Route is { Length: 64 } && fix.Route.All(char.IsAsciiHexDigit) &&
        Enum.IsDefined(fix.Action) && (!fix.Editing || run.Parts[0].Role.Trim().Length is > 0 and <= 2000) &&
        fix.ValidReference() && (fix.ReferencePng == null || !run.KeepClientHistory);

    internal static void CheckRoute(Session run, IReadOnlyList<Agent> roster)
    {
        if (run.Repair is not { } repair) return;
        if (!Valid(run) || roster.FirstOrDefault(a => a.Id == run.Parts[0].AgentId) is not { Ready: true, Local: false } agent ||
            Participant.Fingerprint(agent) != repair.Route) throw Changed();
        if (repair.ReferencePng != null && !ScreenFrame.Supported(agent)) throw ScreenFrame.Unsupported();
    }

    private static InvalidOperationException Changed() => new(T(
        "原出图成员或连接已改变，请先恢复连接，或点「编辑出图请求」重新选择成员。",
        "The drawing agent or connection changed. Restore it or edit the image request to choose a new agent."));

    private static Agent OriginalArtist(Session source, Part target, Agent? current)
    {
        if (source.InQueue || !source.Done || !source.Parts.Contains(target) || !AgentArtwork.ExpectsImage(source, target) ||
            target.Status != Step.Done ||
            source.Comparison != null && UserFeedback.BallotFor(source) is not { State: not Preference.Pending } ||
            current == null || !current.Ready || current.Local || current.Id != target.AgentId || current.Label != target.Name ||
            target.Latest is not { End: CallEnd.Completed } call || call.Adapter != current.Kind ||
            call.AnswerDigest != CallFacts.ReplyDigest(target) || call.RouteDigest != CallTrace.Route(current) ||
            !current.IsApi && call.Target != CallTrace.Value(System.IO.Path.GetFileName(current.Location)))
            throw Changed();

        var member = source.ModelFor(current);
        // Original per-task settings win over defaults changed since submission.
        if (!member.ForTask)
            member = member with { Model = call.RequestedModel ?? "", Effort = call.RequestedEffort ?? "", ForTask = true };
        if (!member.Ready || call.HasModelRequest && call.RequestedModel == null ||
            call.RequestedModel != CallTrace.Value(member.Model) || call.RequestedEffort != CallTrace.Value(member.Effort))
            throw Changed();
        string route = Participant.Fingerprint(member);
        if (source.Coordinator != null)
            Director.Match(source.Coordinator.Team[0], [member]);
        if (source.Repair is { } last && route != last.Route || call.ImageRoute != null && route != call.ImageRoute)
            throw Changed();

        return member;
    }

    internal static Session Create(Session source, Part target, Agent? current)
    {
        var member = OriginalArtist(source, target, current);
        if (target.ImagePng != null || AgentArtwork.Parse(target.Answer) != null) throw Changed();
        if (source.Repair is { Editing: true } edit)
        {
            // A path-only answer to an edit must not displace the artwork or the edit instructions.
            var repeat = edit with { SourceId = source.Id, SourcePart = target.Id, ReferencePng = edit.ReferencePng?.ToArray() };
            return Conductor.Create(source.Text, source.Folder, Flow.Parallel, 1, [new Seat(member.Id, target.Role)], "",
                [member], true, source.Storage, repair: repeat);
        }
        var fix = new ImageRepair(source.Id, target.Id, target.Answer, Participant.Fingerprint(member));
        string role = T("仅补交图片。根据原任务与自己的上次答复制图，只使用已提供的内容。不要打开路径或链接。缺少数据时明确说明。",
            "Supply the missing image using only the brief and your prior answer. Do not open paths or links. Identify any missing data.");
        var run = Conductor.Create(source.Text, source.Folder, Flow.Parallel, 1, [new Seat(member.Id, role)], "",
            [member], true, source.Storage, repair: fix);
        run.KeepClientHistory = source.KeepClientHistory && source.Storage == HistoryMode.Plain;
        return run;
    }

    // Send only what the user can preview. Never read a file or capture the
    // desktop. Flatten transparent pixels onto the same white as the card.
    private static byte[] PrepareReference(BitmapSource bitmap)
    {
        int w = bitmap.PixelWidth, h = bitmap.PixelHeight;
        var pixels = new byte[w * h * 4];
        bitmap.CopyPixels(pixels, w * 4, 0); // NativeImage.Open returns Pbgra32.
        for (int i = 0; i < pixels.Length; i += 4)
        {
            int white = 255 - pixels[i + 3];
            for (int j = i; j < i + 3; j++) pixels[j] = (byte)Math.Min(255, pixels[j] + white);
            pixels[i + 3] = 255;
        }
        var clean = BitmapSource.Create(w, h, 96, 96, PixelFormats.Bgr32, null, pixels, w * 4);
        var frame = ScreenFrame.From(clean);
        try { return frame.Encode(); }
        catch (InvalidDataException)
        {
            // Worst case 1100 x 1100 RGB with incompressible pixels fits 4 MB.
            double factor = 1100d / Math.Max(w, h);
            return ScreenFrame.From(new TransformedBitmap(clean, new ScaleTransform(factor, factor))).Encode();
        }
    }

    internal ScreenFrame? InputFrame()
    {
        if (Action != ArtworkAction.EditPixels) return null;
        if (!ValidReference() || NativeImage.Open(ReferencePng!) is not { } bitmap ||
            Math.Max(bitmap.PixelWidth, bitmap.PixelHeight) > ScreenFrame.MaxEdge)
            throw new InvalidDataException(T("参考图已损坏，请从原任务重新选择。", "Open the original result to select the reference again."));
        return ScreenFrame.From(bitmap);
    }

    internal static Session Revise(Session source, Part target, Agent? current, string change, bool includePixels)
    {
        var member = OriginalArtist(source, target, current);
        if (target.Latest?.ImageRoute == null && source.Coordinator == null && source.Repair == null && !member.IsApi)
            throw new InvalidOperationException(T("旧记录缺少完整的客户端路径和参数，无法核对原连接。请从协作台重新发起。",
                "This old record cannot verify the full client path and arguments. Start a new request in the workspace."));
        change = change.Trim();
        if (change.Length is 0 or > 2000)
            throw new InvalidOperationException(T("请输入 1 至 2,000 字的修改要求。", "Enter 1–2,000 characters of changes."));
        byte[]? reference = null;
        ArtworkAction action;
        string previous = target.Answer;
        if (target.ImagePng is { } data)
        {
            var bitmap = NativeImage.Open(data) ?? throw Changed();
            if (includePixels && !ScreenFrame.Supported(member)) throw ScreenFrame.Unsupported();
            if (includePixels) reference = PrepareReference(bitmap);
            action = includePixels ? ArtworkAction.EditPixels : ArtworkAction.Redraw;
            previous = AgentArtwork.Caption(previous);
            if (previous.Length == 0) previous = T("上次图片无配文。", "No caption was supplied.");
        }
        else
        {
            if (AgentArtwork.Parse(previous)?.TryDraw() == null) throw Changed();
            action = ArtworkAction.EditSvg;
        }
        var edit = new ImageRepair(source.Id, target.Id, previous, Participant.Fingerprint(member))
        {
            Action = action, ReferencePng = reference,
            ReferenceDigest = reference == null ? null : Convert.ToHexStringLower(SHA256.HashData(reference))
        };
        return Conductor.Create(source.Text, source.Folder, Flow.Parallel, 1, [new Seat(member.Id, change)], "",
            [member], true, source.Storage, repair: edit);
    }
}
