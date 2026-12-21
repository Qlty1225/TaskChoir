using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace TaskChoir;

// Keep only diagnostic counts. No job IDs, titles, free-form messages, client
// options, provider identifiers or file paths are accepted by the log format.
internal sealed record FailureSummary(DateTimeOffset Time, int Failed, int TimedOut, int ClientExits);

internal sealed class FailureJournal(Store store, int maximumBytes = 256 * 1024)
{
    private const int Slots = 3;
    private static readonly byte[] Header = "TaskChoir.Failures.v1\n"u8.ToArray();
    internal string FileAt(int slot) => HistoryIndex.CachePath(store.History, "failures-v1", $".{slot}.log");

    internal void Record(Session run)
    {
        if (run.Temporary || run.SaveFailed || run.Offline || store.HistoryUnavailable ||
            !Path.IsPathFullyQualified(store.History)) return;
        var failures = run.Parts.Where(p => p.Status == Step.Failed).ToList();
        if (failures.Count == 0) return;
        try
        {
            var summary = new FailureSummary(DateTimeOffset.UtcNow, failures.Count,
                failures.Count(p => p.Latest?.Issue == CallIssue.Timeout),
                failures.Count(p => p.Latest?.Issue == CallIssue.ClientExit));
            var bytes = ProtectedData.Protect(JsonSerializer.SerializeToUtf8Bytes(summary), Header, DataProtectionScope.CurrentUser);
            var line = Encoding.ASCII.GetBytes(Convert.ToBase64String(bytes) + "\n");
            if (Header.Length + line.Length > maximumBytes) return;
            // Recycle a slot only when the newest one cannot hold another
            // complete line. Never rename, unlink or rotate history JSON.
            var files = Enumerable.Range(0, Slots).Select(i => new FileInfo(FileAt(i))).ToArray();
            var current = files.Where(f => f.Exists).MaxBy(f => f.LastWriteTimeUtc);
            if (current == null || current.Length + line.Length > maximumBytes)
                current = files.FirstOrDefault(f => !f.Exists) ?? files.MinBy(f => f.LastWriteTimeUtc)!;
            HistoryIndex.CheckPath(current.FullName, write: true);
            using var stream = new FileStream(current.FullName, current.Exists ? FileMode.Open : FileMode.CreateNew,
                FileAccess.ReadWrite, FileShare.Read);
            if (current.Exists)
            {
                Span<byte> marker = stackalloc byte[Header.Length];
                stream.ReadExactly(marker);
                if (!marker.SequenceEqual(Header)) return;
                if (stream.Length + line.Length > maximumBytes) stream.SetLength(Header.Length);
                stream.Position = stream.Length;
            }
            else stream.Write(Header);
            stream.Write(line);
        }
        catch (Exception ex) when (Store.UnreadableRecord(ex)) { /* Optional diagnostics must never delay a retry or prevent completion. */ }
    }

    internal List<FailureSummary> Recent(int limit = 12)
    {
        var result = new List<FailureSummary>();
        if (store.HistoryUnavailable || !Path.IsPathFullyQualified(store.History)) return result;
        for (int i = 0; i < Slots; i++)
        {
            try
            {
                var info = new FileInfo(FileAt(i));
                if (!info.Exists || info.Length > maximumBytes) continue;
                HistoryIndex.CheckPath(info.FullName, write: false);
                var bytes = File.ReadAllBytes(info.FullName);
                if (!bytes.AsSpan().StartsWith(Header)) continue;
                foreach (var line in Encoding.ASCII.GetString(bytes, Header.Length, bytes.Length - Header.Length)
                    .Split('\n', StringSplitOptions.RemoveEmptyEntries).TakeLast(limit))
                {
                    try
                    {
                        var entry = ProtectedData.Unprotect(Convert.FromBase64String(line), Header, DataProtectionScope.CurrentUser);
                        if (JsonSerializer.Deserialize<FailureSummary>(entry) is { } item) result.Add(item);
                    }
                    catch (Exception ex) when (Store.UnreadableRecord(ex)) { /* Skip a torn line. */ }
                }
            }
            catch (Exception ex) when (Store.UnreadableRecord(ex)) { }
        }
        return result.OrderByDescending(r => r.Time).Take(limit).ToList();
    }
}
