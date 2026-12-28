using System.IO;
using static TaskChoir.Words;

namespace TaskChoir;

// Keep the editable inputs, never a runnable session, grant, credential or connection.
internal sealed record DraftMember(string Id, Adapter Kind, string Label, string Instruction, ModelChoice? Choice);
internal sealed record DraftContent(string Text, string Folder, DraftMember[] Team, DraftMember? Lead,
    Flow Mode, bool? Coordinate, string Controller, bool ShareRoles, int Limit, HistoryMode Storage, bool ConfirmHandoffs,
    bool NeedsController = false)
{
    internal bool Same(DraftContent other) =>
        this with { Team = other.Team } == other && Team.SequenceEqual(other.Team);

    internal bool Valid()
    {
        static bool Member(DraftMember m) => m != null && m.Id is { Length: > 0 and <= 200 } &&
            Providers.Get(m.Kind) != null && m.Label is { Length: <= 256 } && m.Instruction is { Length: <= 2000 } &&
            (m.Choice == null || m.Choice.Id == m.Id && m.Choice.Kind == m.Kind &&
                ModelOptions.Valid(m.Kind, m.Choice.Model, m.Choice.Effort));
        return Text is { Length: <= TextLimits.Brief } && Folder is { Length: > 0 and <= 32767 } &&
            Path.IsPathFullyQualified(Folder) && !Folder.Any(char.IsControl) &&
            Team is { Length: <= 6 } && Team.All(Member) && Team.Select(m => m.Id).Distinct().Count() == Team.Length &&
            (Lead == null || Member(Lead) && Team.All(m => m.Id != Lead.Id || m == Lead)) &&
            Enum.IsDefined(Mode) && Controller != null && (Controller.Length == 0 || Team.Any(m => m.Id == Controller)) &&
            Limit is >= 1 and <= 6 && Storage is HistoryMode.Plain or HistoryMode.Encrypted;
    }
}

internal sealed record SavedDraft(Guid Id, Guid Version, DateTimeOffset Updated, string Title, DraftContent Content);

internal sealed class DraftBook
{
    internal const int Capacity = 24;
    private const int ByteLimit = 16 * 1024 * 1024;
    private static readonly byte[] Purpose = "TaskChoir.DraftBook.v1"u8.ToArray();
    internal string FilePath { get; }
    private readonly PrivateList<SavedDraft> file;

    internal DraftBook(Store store)
    {
        if (!Path.IsPathFullyQualified(store.History) || !Directory.Exists(store.History))
            throw new DirectoryNotFoundException(T("记录目录不可用，草稿没有更改。", "History folder unavailable. Drafts are unchanged."));
        FilePath = Path.Combine(store.History, "TaskChoir.drafts");
        file = new(FilePath, Purpose, ByteLimit, Unreadable);
    }

    private static InvalidDataException Unreadable() => new(T(
        "无法读取草稿箱，原文件已保留。请检查记录目录和 Windows 账户。",
        "Could not open drafts. The original file was kept. Check the history folder and Windows account."));

    internal List<SavedDraft> List()
    {
        var items = file.Read();
        if (items.Count > Capacity || items.Any(d => d == null || d.Id == Guid.Empty ||
            d.Version == Guid.Empty || d.Title is not { Length: > 0 and <= 80 } || d.Content?.Valid() != true) ||
            items.Select(d => d.Id).Distinct().Count() != items.Count) throw Unreadable();
        return items;
    }

    internal SavedDraft Save(string title, DraftContent content, SavedDraft? previous = null)
    {
        title = title.Trim();
        if (title.Length is 0 or > 80 || title.Any(char.IsControl))
            throw new InvalidDataException(T("请输入 1 到 80 个字符的草稿名称。", "Use 1 to 80 characters for the draft name."));
        if (!content.Valid())
            throw new InvalidDataException(T("无法保存，请检查草稿内容和记录方式。", "Check the draft inputs and history mode."));
        var item = new SavedDraft(previous?.Id ?? Guid.NewGuid(), Guid.NewGuid(), DateTimeOffset.UtcNow, title, content);
        Change(previous, item);
        return item;
    }

    internal void Delete(SavedDraft item) => Change(item, null);

    private void Change(SavedDraft? old, SavedDraft? next)
    {
        file.Update("TaskChoir.DraftBook.v1", T("草稿箱正在更新，本次更改尚未保存。请稍后重试。", "Drafts are busy. Changes were not saved. Try again shortly."), () =>
        {
            var items = List();
            if (old != null && items.RemoveAll(d => d.Id == old.Id && d.Version == old.Version) != 1)
                throw new InvalidOperationException(T("草稿已在其他窗口更改。请另存一份或重新打开。", "Draft changed elsewhere. Save a copy or reopen it."));
            if (next != null) items.Insert(0, next);
            if (items.Count > Capacity)
                throw new InvalidOperationException(T("草稿箱已满，请先删除不需要的草稿。", "Drafts are full. Delete an unused draft first."));
            file.Write(items, T("草稿箱空间不足。", "Draft storage is full."));
        });
    }
}
