using System.Collections.Frozen;
using System.IO;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed record HistoryMark(string Id, string Alias, bool Starred)
{
    internal bool Empty => Alias.Length == 0 && !Starred;
    internal bool Valid => Guid.TryParseExact(Id, "N", out _) &&
        Alias is { Length: <= 80 } && !Alias.Any(char.IsControl) && Alias == Alias.Trim();
}

// Labels belong to this Windows account and history folder. Never add them to
// a Session, exported answer, prompt, team, receipt or disposable SQLite cache.
internal sealed class HistoryMarks
{
    internal string FilePath { get; }
    private readonly PrivateList<HistoryMark> file;
    private readonly string folder;
    internal IReadOnlyDictionary<string, HistoryMark> Snapshot { get; private set; }
    internal bool Unavailable { get; private set; }

    internal HistoryMarks(Store store)
    {
        folder = store.History;
        FilePath = Path.Combine(folder, "TaskChoir.organizer");
        file = new(FilePath, "TaskChoir.Organizer.v1"u8.ToArray(), 8 * 1024 * 1024, Unreadable);
        Snapshot = FrozenDictionary<string, HistoryMark>.Empty;
        Reload();
    }

    private static InvalidDataException Unreadable() => new(T(
        "无法载入收藏与别名。请检查记录目录和 Windows 账户，原文件已保留。",
        "Could not load favorites or labels. Check the history folder and Windows account. The file is unchanged."));

    private Dictionary<string, HistoryMark> Read()
    {
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder)) throw Unreadable();
        var data = new Dictionary<string, HistoryMark>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in file.Read())
            if (m == null || !m.Valid || m.Empty || !data.TryAdd(m.Id, m)) throw Unreadable();
        return data;
    }

    internal void Reload()
    {
        try
        {
            Snapshot = Read().ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
            Unavailable = false;
        }
        catch (InvalidDataException)
        {
            Snapshot = FrozenDictionary<string, HistoryMark>.Empty;
            Unavailable = true;
        }
    }

    internal HistoryMark For(string id) => Snapshot.GetValueOrDefault(id) ?? new(id, "", false);
    internal string Title(string id, string original) => Snapshot.GetValueOrDefault(id)?.Alias is { Length: > 0 } alias ? alias : original;

    internal void Save(HistoryMark previous, string alias, bool starred)
    {
        var next = previous with { Alias = alias.Trim(), Starred = starred };
        if (!next.Valid) throw new InvalidDataException(T("别名最多 80 个字符，请使用单行文字。", "Use up to 80 characters on one line."));
        if (!File.Exists(Path.Combine(folder, next.Id + ".json")))
            throw new InvalidOperationException(T("任务记录尚未保存，或已被移除。", "Save this session first, or check if it was removed."));
        Change(previous.Id, previous, next);
    }

    internal void Remove(string id)
    {
        if (!Guid.TryParseExact(id, "N", out _)) throw Unreadable();
        Change(id, null, null);
    }

    private void Change(string id, HistoryMark? expected, HistoryMark? next)
    {
        file.Update("TaskChoir.Organizer.v1", T("收藏正在更新，请稍后重试。", "Favorites are busy. Try again shortly."), () =>
        {
            var entries = Read();
            var present = entries.GetValueOrDefault(id);
            if (expected != null && (present ?? new(id, "", false)) != expected)
            {
                Snapshot = entries.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
                throw new InvalidOperationException(T("这条标记已在其他窗口更改，请重新打开后再编辑。",
                    "This label changed in another window. Reopen it before editing."));
            }
            if (next?.Empty == true) next = null;
            if (present != next)
            {
                if (next != null) entries[id] = next;
                else entries.Remove(id);
                file.Write(entries.Values.ToList(), T("收藏与别名空间不足。", "Favorites and labels are full."));
            }
            Snapshot = entries.ToFrozenDictionary(StringComparer.OrdinalIgnoreCase);
            Unavailable = false;
        });
    }
}

internal enum HistoryKind { All, Tasks, Probes, Examples, Encrypted, Today, Week, Failed }

internal sealed record HistoryScope(HistoryKind Kind, bool Favorites, IReadOnlyDictionary<string, HistoryMark> Marks,
    bool TitlesOnly = false)
{
    private readonly DateTime today = DateTime.Today;
    internal bool Includes(string id) => !Favorites || Marks.GetValueOrDefault(id)?.Starred == true;
    internal bool Includes(HistoryEntry row) => Kind switch
    {
        HistoryKind.Tasks => !row.Probe && !row.Offline,
        HistoryKind.Probes => row.Probe,
        HistoryKind.Examples => row.Offline,
        HistoryKind.Encrypted => row.Storage == HistoryMode.Encrypted,
        HistoryKind.Today => row.Created.LocalDateTime.Date == today,
        HistoryKind.Week => row.Created.LocalDateTime.Date >= today.AddDays(-6) && row.Created.LocalDateTime.Date <= today,
        HistoryKind.Failed => row.Status is Step.Failed or Step.Cancelled ||
            row.Status == null && row.Summary.Outcome == SessionOutcome.General,
        _ => true
    };
}
