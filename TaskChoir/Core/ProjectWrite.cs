using Microsoft.Win32.SafeHandles;
using System.IO;
using System.Runtime.InteropServices;
using static TaskChoir.Words;

namespace TaskChoir;

internal enum ChangeStage { Writing, Applied, Restoring, Restored }
internal sealed record ProjectChange(string PartId, string Snapshot, ChangeStage Stage, DateTimeOffset At);
internal sealed record ChangePreview(string Folder, string PartId, bool Restore, SourceFile[] Before, SourceFile[] After,
    ProjectChange? Previous)
{
    internal IEnumerable<int> Modified => Enumerable.Range(0, Before.Length).Where(i => Before[i] != After[i]);
    internal bool Same(ChangePreview other) => Folder == other.Folder && PartId == other.PartId && Restore == other.Restore &&
        Previous == other.Previous && Before.SequenceEqual(other.Before) && After.SequenceEqual(other.After);
}

internal static class ProjectWrite
{
    internal static bool Valid(Session run)
    {
        if (run.Change is not { } change) return true;
        return run.Project != null && !run.Temporary && Enum.IsDefined(change.Stage) && change.At != default &&
            run.Parts.Any(p => p.Id == change.PartId && ProjectRun.Passed(run, p) && p.Proof!.Snapshot == change.Snapshot);
    }

    internal static ChangePreview Preview(Store store, Session run, Part part, bool restore)
    {
        ProjectRun.CheckCurrent(store, run);
        if (run.Storage != HistoryMode.Encrypted || !run.Parts.Contains(part) || !Valid(run) ||
            !ProjectRun.Passed(run, part) || part.Proof is not { Passed: true } result || !ProjectRun.Audit(run, part)) throw ProjectRun.Invalid();
        var originals = run.Project!.Files;
        var candidate = ProjectJudge.Patch(originals, part.Answer);
        if (candidate.Issue != ProjectIssue.None || ProjectFiles.Key(candidate.Files) != result.Snapshot) throw ProjectRun.Invalid();
        string root = ProjectFiles.Root(run.Folder);
        if (!restore)
        {
            ProjectVersions.Guard(store, run);
            if (run.Project.Verifier != null)
            {
                using var handle = run.Project.Verifier.Locked();
            }
            if (run.Change is { Stage: not ChangeStage.Restored }) throw ProjectRun.Invalid();
            ProjectFiles.Verify(root, originals);
            return new(root, part.Id, false, originals.ToArray(), candidate.Files, run.Change);
        }
        if (run.Change is not { Stage: not ChangeStage.Restored } state || state.PartId != part.Id) throw ProjectRun.Invalid();
        // During crash recovery some writes may already have completed.
        // Restore only the exact reviewed bytes and leave all other paths alone.
        var before = new List<SourceFile>();
        var after = new List<SourceFile>();
        for (int i = 0; i < originals.Length; i++)
        {
            if (originals[i] == candidate.Files[i]) continue;
            var current = ProjectFiles.Read(root, originals[i].Path, true);
            if (current != originals[i] && current != candidate.Files[i]) throw ProjectFiles.Changed();
            before.Add(current);
            after.Add(originals[i]);
        }
        return new(root, part.Id, true, before.ToArray(), after.ToArray(), state);
    }

    // The encrypted session includes the originals and proposed replacements.
    // Persist the intent before touching the project. A crash can be repaired
    // explicitly on reopen without trusting leftover files or issuing a call.
    internal static void Commit(Store store, Session run, ChangePreview reviewed)
    {
        var part = run.Parts.SingleOrDefault(p => p.Id == reviewed.PartId) ?? throw ProjectRun.Invalid();
        var plan = Preview(store, run, part, reviewed.Restore);
        if (!plan.Same(reviewed)) throw ProjectFiles.Changed();
        var change = new ProjectChange(part.Id, part.Proof!.Snapshot,
            plan.Restore ? ChangeStage.Restoring : ChangeStage.Writing, DateTimeOffset.UtcNow);
        using var held = new DirectoryLocks(plan);
        ProjectFiles.Verify(plan.Folder, plan.Before);
        run.Change = change;
        try { store.Write(run); }
        catch { run.Change = plan.Previous; throw; }
        try
        {
            Apply(plan);
            run.Change = change with { Stage = plan.Restore ? ChangeStage.Restored : ChangeStage.Applied, At = DateTimeOffset.UtcNow };
            store.Write(run);
        }
        catch
        {
            run.Change = change;
            throw new InvalidOperationException(T("写回未完成，已保留加密原件。请核对磁盘后使用「检查恢复」。",
                "Write incomplete. Encrypted originals are retained. Inspect the files and review recovery."));
        }
    }

    private static void Apply(ChangePreview plan)
    {
        var completed = new Stack<(int Index, string Destination, string Backup)>();
        try
        {
            foreach (int i in plan.Modified)
            {
                var prior = plan.Before[i];
                var replacement = plan.After[i];
                string target = ProjectFiles.Resolve(plan.Folder, prior.Path);
                string temp = Path.Combine(Path.GetDirectoryName(target)!, ".taskchoir-" + Guid.NewGuid().ToString("N") + ".tmp");
                string backup = temp + ".bak";
                bool created = false;
                try
                {
                    using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        created = true;
                        file.Write(replacement.Bytes());
                        file.Flush(true);
                    }
                    if (ProjectFiles.Read(plan.Folder, prior.Path, true) != prior) throw ProjectFiles.Changed();
                    File.Replace(temp, target, backup);
                    created = false;
                    completed.Push((i, target, backup));
                    if (ProjectFiles.Hash(File.ReadAllBytes(backup)) != prior.Digest ||
                        ProjectFiles.Read(plan.Folder, prior.Path, true) != replacement) throw ProjectFiles.Changed();
                }
                finally { if (created) File.Delete(temp); }
            }
            ProjectFiles.Verify(plan.Folder, plan.After);
        }
        catch
        {
            // Never overwrite a concurrent edit while rolling back. In case
            // of conflicts retain the backup and leave the journal open.
            foreach (var (index, target, backup) in completed)
            {
                try
                {
                    if (ProjectFiles.Read(plan.Folder, plan.After[index].Path, true) == plan.After[index] &&
                        File.Exists(backup) && (File.GetAttributes(backup) & FileAttributes.ReparsePoint) == 0)
                        File.Replace(backup, target, null);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException) { }
            }
            throw;
        }
        foreach (var (_, _, backup) in completed) File.Delete(backup);
    }

    // Keep the path components stable while replacing siblings. A directory
    // cannot be renamed into a junction while its delete sharing is denied.
    private sealed class DirectoryLocks : IDisposable
    {
        private readonly List<SafeFileHandle> handles = [];
        [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
        private static extern SafeFileHandle CreateFileW(string path, uint access, uint sharing, IntPtr security,
            uint mode, uint flags, IntPtr template);

        internal DirectoryLocks(ChangePreview plan)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            try
            {
                foreach (var f in plan.Before)
                {
                    var dir = new FileInfo(ProjectFiles.Resolve(plan.Folder, f.Path)).Directory;
                    while (dir != null && dir.Parent != null && names.Add(dir.FullName)) dir = dir.Parent;
                }
                foreach (string folder in names.OrderBy(p => p.Length))
                {
                    var handle = CreateFileW(folder, 0, 3, IntPtr.Zero, 3, 0x02200000, IntPtr.Zero);
                    handles.Add(handle);
                    if (handle.IsInvalid || (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                        throw ProjectFiles.Changed();
                }
            }
            catch { Dispose(); throw; }
        }
        public void Dispose()
        {
            foreach (var handle in handles) handle.Dispose();
            handles.Clear();
        }
    }
}
