using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed record VerifierSpec(string Program, string Digest, string[] Arguments, int Seconds, bool Standalone)
{
    internal string Binding() => CallFacts.Digest(JsonSerializer.Serialize(this, Store.Compact));
    internal static InvalidOperationException Invalid() => new(T(
        "请选择项目目录外的可信 .exe，检查文件、参数、散列值和时限。", "Choose a trusted .exe outside the project. Check the file, arguments, digest and time limit."));

    internal static VerifierSpec Create(string folder, string program, string[] arguments, int seconds, bool standalone = true)
    {
        var result = new VerifierSpec(Path.GetFullPath(program), new string('0', 64), arguments.ToArray(), seconds, standalone);
        if (!ProjectFiles.LocalRoot(program) || !result.Valid(folder)) throw Invalid();
        using var file = result.Open();
        return result with { Digest = Convert.ToHexString(SHA256.HashData(file)) };
    }
    // Opening a record validates metadata only, never probes its external path.
    internal bool Valid(string folder)
    {
        if (!ProjectFiles.LocalRoot(Program) || !Program.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
            Program.Contains(';') || Digest is not { Length: 64 } || !Digest.All(char.IsAsciiHexDigit) ||
            Arguments is not { Length: <= 64 } || Arguments.Any(a => a == null || a.Length > 2048 ||
                a.Any(char.IsControl) || SensitiveText.Detected(a)) ||
            Arguments.Sum(s => s.Length) > 8000 || Seconds is < 1 or > 1800) return false;
        string root = Path.TrimEndingDirectorySeparator(folder) + "\\";
        return Path.GetFullPath(Program) == Program && !Program.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }
    private FileStream Open()
    {
        ProjectFiles.Root(Path.GetDirectoryName(Program)!);
        if ((File.GetAttributes(Program) & FileAttributes.ReparsePoint) != 0) throw Invalid();
        var file = new FileStream(Program, FileMode.Open, FileAccess.Read, FileShare.Read);
        try
        {
            // Windows components can have a second WinSxS link. This handle
            // is only read, hashed and locked. Project inputs still require one link.
            if (file.Length is < 64 or > 268435456 || !ProjectFiles.Regular(file.SafeFileHandle, Program, installedTool: !Standalone) ||
                file.ReadByte() != 'M' || file.ReadByte() != 'Z') throw Invalid();
            file.Position = 0;
            return file;
        }
        catch { file.Dispose(); throw; }
    }
    internal FileStream Locked()
    {
        var file = Open();
        try
        {
            if (Convert.ToHexString(SHA256.HashData(file)) != Digest) throw Invalid();
            file.Position = 0;
            return file;
        }
        catch { file.Dispose(); throw; }
    }
}

internal enum VerificationState { Passed, Failed, Timeout, Stopped, Unavailable, Changed, Error }
internal sealed record Verification(VerificationState State, string Contract, string Snapshot, string Receipt,
    int? Code, int? Process, long Millis, string OutputHash, string Log, bool Truncated, string Binding)
{
    [JsonIgnore] internal bool Completed => State is VerificationState.Passed or VerificationState.Failed;
    internal string Label() => State switch
    {
        VerificationState.Passed => T("回归通过", "Regression passed"),
        VerificationState.Failed => T("回归未通过", "Regression failed"),
        VerificationState.Timeout => T("验收超时", "Verifier timed out"),
        VerificationState.Stopped => T("已停止验收", "Verifier stopped"),
        VerificationState.Unavailable => T("验收程序或隔离环境不可用", "Verifier or isolation unavailable"),
        VerificationState.Changed => T("验收改动了输入文件", "Verifier changed an input"),
        _ => T("验收程序异常退出", "Unexpected verifier exit")
    };
    private string Key() => CallFacts.Digest(JsonSerializer.Serialize(this with { Binding = "" }, Store.Compact));
    internal Verification Seal() => this with { Binding = Key() };
    internal bool Valid(VerifierSpec tool, ProjectProof local)
    {
        if (!Enum.IsDefined(State) || Contract != tool.Binding() || Snapshot != local.Snapshot || Snapshot.Length != 64 ||
            Receipt != local.Receipt || Millis < 0 || Log is not { Length: <= 8192 } || OutputHash == null || Binding != Key()) return false;
        if (State is VerificationState.Unavailable or VerificationState.Stopped && Process == null)
            return Code == null && OutputHash == "";
        if (Process is not > 0 || OutputHash.Length != 64 || !OutputHash.All(char.IsAsciiHexDigit)) return false;
        return State switch
        {
            VerificationState.Passed => Code == 0,
            VerificationState.Failed => Code == 1,
            VerificationState.Error => Code is not (null or 0 or 1),
            VerificationState.Timeout or VerificationState.Stopped => Code == null,
            _ => State == VerificationState.Changed
        };
    }
}

internal static class ProjectVerifier
{
    // Serialize native test runs so parallel model replies cannot compete
    // for a CPU/memory budget inside the same local regression.
    private static readonly SemaphoreSlim Gate = new(1, 1);
    internal static async Task<Verification> Execute(VerifierSpec spec, SourceFile[] files, ProjectProof input, CancellationToken token)
    {
        var timer = new Stopwatch();
        Verification Finish(VerificationState state, string diagnostic, RestrictedProcess.Result? process = null) =>
            new Verification(state, spec.Binding(), input.Snapshot, input.Receipt, process?.Code, process?.Pid,
                timer.ElapsedMilliseconds, process?.OutputHash ?? "", diagnostic, process?.Truncated ?? false, "").Seal();
        try
        {
            await Gate.WaitAsync(token);
            try
            {
                timer.Start();
                return await Task.Run(() =>
                {
                    token.ThrowIfCancellationRequested();
                    if (ProjectFiles.Key(files) != input.Snapshot || !ProjectFiles.Shape(files)) throw ProjectRun.Invalid();
                    using var source = spec.Locked();
                    using var project = new ProjectCopy(files);
                    using var scratch = new TempArea();
                    using var tools = spec.Standalone ? new TempArea() : null;
                    string path = spec.Program;
                    if (tools != null)
                    {
                        path = Path.Combine(tools.Folder.FullName, "Verifier.exe");
                        using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                        source.CopyTo(target);
                    }
                    using var locked = tools == null ? null : new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (locked != null && Convert.ToHexString(SHA256.HashData(locked)) != spec.Digest) throw VerifierSpec.Invalid();
                    var result = RestrictedProcess.Run(path, spec.Arguments, new DirectoryInfo(project.Folder),
                        tools?.Folder, scratch.Folder, spec.Seconds, token);
                    string log = result.Log.Replace(project.Folder, "[project]", StringComparison.OrdinalIgnoreCase)
                        .Replace(scratch.Folder.FullName, "[temp]", StringComparison.OrdinalIgnoreCase)
                        .Replace(Path.GetDirectoryName(path)!, "[tool]", StringComparison.OrdinalIgnoreCase);
                    if (SensitiveText.Detected(log)) log = T("输出含疑似凭据，已隐藏。", "Possible credentials. Output hidden.");
                    log = new string(log.Where(c => !char.IsControl(c) || c is '\n' or '\r' or '\t').Take(8192).ToArray());
                    if (result.Stopped) return Finish(VerificationState.Stopped, log, result);
                    if (result.Expired) return Finish(VerificationState.Timeout, log, result);
                    try { ProjectFiles.Verify(project.Folder, files); }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
                    { return Finish(VerificationState.Changed, log, result); }
                    return Finish(result.Code switch { 0 => VerificationState.Passed, 1 => VerificationState.Failed,
                        _ => VerificationState.Error }, log, result);
                }, token);
            }
            finally { Gate.Release(); }
        }
        catch (OperationCanceledException) { return Finish(VerificationState.Stopped, ""); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or
            Win32Exception or ExternalException or NotSupportedException or EntryPointNotFoundException or DllNotFoundException or
            System.Security.SecurityException or AggregateException)
        {
            return Finish(VerificationState.Unavailable, e.GetType().Name + " 0x" + e.HResult.ToString("X8"));
        }
    }

    private sealed class TempArea : IDisposable
    {
        internal readonly DirectoryInfo Folder = Directory.CreateTempSubdirectory("TaskChoir-Check-");
        public void Dispose()
        {
            Folder.Refresh();
            if (Folder.Exists && (Folder.Attributes & FileAttributes.ReparsePoint) == 0) Folder.Delete(true);
        }
    }
}
