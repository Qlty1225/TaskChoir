using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed class RecordTooLargeException() : InvalidOperationException(Explanation)
{
    internal static string Explanation => Words.T("记录超过 24 MiB，原文件未改动。请导出所需结果。",
        "The record exceeds 24 MiB. The previous file is intact. Export the results you need.");
}

internal sealed class Store
{
    public static readonly JsonSerializerOptions Compact = new()
    {
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        Converters = { new JsonStringEnumConverter() }
    };
    public static string DefaultRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TaskChoir");
    public string Root { get; }
    public string Workspace => Path.Combine(Root, "Workspace");
    // Keep the neutral workspace for connection probes and built-in examples.
    // A missing user drive must not turn a saved path into a different project.
    internal string WorkingFolder(Settings settings) =>
        string.IsNullOrWhiteSpace(settings.WorkingFolder) ? Workspace : settings.WorkingFolder;

    internal static string RequireFolder(string path)
    {
        if (string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) || !Directory.Exists(path))
            throw new DirectoryNotFoundException(T("工作目录不可用。请连接原磁盘或重新选择工作目录。", "Working folder unavailable. Reconnect the drive or select another folder."));
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    internal void SaveWorkingFolder(Settings settings, string path)
    {
        var selected = RequireFolder(path);
        string previous = settings.WorkingFolder;
        settings.WorkingFolder = string.Equals(selected, Workspace, StringComparison.OrdinalIgnoreCase) ? "" : selected;
        try { Write(settings); }
        catch { settings.WorkingFolder = previous; throw; }
    }
    public string DefaultHistory => Path.Combine(Root, "History");
    public string History { get; private set; }
    public bool HistoryUnavailable { get; private set; }
    public bool UsingDefaultHistory => string.Equals(History, DefaultHistory, StringComparison.OrdinalIgnoreCase);
    private string Preferences => Path.Combine(Root, "settings.json");
    public int Unreadable { get; private set; }
    internal void SetHistoryStatus(bool unavailable, int unreadable)
    {
        HistoryUnavailable = unavailable;
        Unreadable = unreadable;
    }
    public Store(string location)
    {
        Root = Path.GetFullPath(location);
        History = DefaultHistory;
        Directory.CreateDirectory(Workspace);
        Directory.CreateDirectory(History);
    }
    public Settings ReadSettings()
    {
        if (!File.Exists(Preferences)) return new Settings();
        var s = JsonSerializer.Deserialize<Settings>(File.ReadAllBytes(Preferences), Compact);
        if (s == null || s.Agents is null || s.Teams is null || !Enum.IsDefined(s.DefaultHistoryMode) ||
            s.Agents.Select(a => a.Id).Distinct().Count() != s.Agents.Count)
            throw new InvalidDataException("Invalid settings.json");
        s.Starred ??= [];
        s.TimeoutMinutes = Math.Clamp(s.TimeoutMinutes, 1, 1440);
        if (s.ReadingSize is < 12 or > 23) s.ReadingSize = 15;
        if (!Enum.IsDefined(s.WaitMode)) s.WaitMode = WaitMode.Notify;
        History = string.IsNullOrWhiteSpace(s.HistoryFolder) ? DefaultHistory : s.HistoryFolder;
        return s;
    }
    private static void AtomicWrite<T>(string file, T value, bool overwrite = true)
    {
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            byte[] data = JsonSerializer.SerializeToUtf8Bytes(value, Compact);
            if (value is not Settings && data.Length > TextLimits.RecordBytes) throw new RecordTooLargeException();
            File.WriteAllBytes(temp, data);
            File.Move(temp, file, overwrite);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public void Write(Settings settings) => AtomicWrite(Preferences, settings);
    private static string Record(string folder, string id) => Path.Combine(folder, Guid.ParseExact(id, "N").ToString("N") + ".json");
    private static byte[] Entropy(string id) => Encoding.UTF8.GetBytes("TaskChoir.Session.v1/" + id.ToLowerInvariant());
    private static void SaveRecord(string file, Session run, bool overwrite = true)
    {
        if (run.Storage == HistoryMode.Plain) { AtomicWrite(file, run, overwrite); return; }
        if (run.Storage != HistoryMode.Encrypted) throw new InvalidDataException("Invalid history mode");
        // Encrypt before creating the atomic temporary file. Never fall back to plaintext.
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(run, Compact);
        try
        {
            byte[] encrypted = ProtectedData.Protect(bytes, Entropy(run.Id), DataProtectionScope.CurrentUser);
            AtomicWrite(file, new { ProtectedV1 = encrypted }, overwrite);
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    private static Session? ReadRecord(string file)
    {
        using var document = JsonDocument.Parse(File.ReadAllBytes(file));
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new InvalidDataException();
        if (!root.TryGetProperty("ProtectedV1", out var payload)) return root.Deserialize<Session>(Compact);
        if (payload.ValueKind != JsonValueKind.String || !payload.TryGetBytesFromBase64(out var encrypted) || encrypted.Length == 0)
            throw new InvalidDataException();
        var id = Path.GetFileNameWithoutExtension(file);
        byte[] bytes = ProtectedData.Unprotect(encrypted, Entropy(id), DataProtectionScope.CurrentUser);
        try
        {
            var run = JsonSerializer.Deserialize<Session>(bytes, Compact);
            if (run != null) run.Storage = HistoryMode.Encrypted;
            return run;
        }
        finally { CryptographicOperations.ZeroMemory(bytes); }
    }
    public void Write(Session run, bool overwrite = true)
    {
        if (run.Temporary) return;
        try
        {
            if (HistoryUnavailable || !Path.IsPathFullyQualified(History)) throw new DirectoryNotFoundException();
            SaveRecord(Record(History, run.Id), run, overwrite);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            throw new InvalidOperationException(T("无法保存任务记录。请在偏好设置中检查或更换记录目录。",
                "Cannot save history. Check or change the history folder in Settings."), e);
        }
    }
    public void Delete(Session run)
    {
        if (run.Active) throw new InvalidOperationException(T("先停止任务。", "Stop this run first."));
        if (run.Temporary) return;
        File.Delete(Record(History, run.Id));
    }
    public List<Session> Load()
    {
        try
        {
            if (!Path.IsPathFullyQualified(History)) throw new DirectoryNotFoundException();
            var result = ReadHistory(History, out int unreadable);
            Unreadable = unreadable;
            HistoryUnavailable = false;
            return result;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // An unplugged drive must not prevent startup or silently redirect private records.
            HistoryUnavailable = true;
            Unreadable = 0;
            return [];
        }
    }
    internal static bool UnreadableRecord(Exception e) => e is JsonException or FormatException or InvalidDataException or
        IOException or UnauthorizedAccessException or ArgumentException or CryptographicException or NotSupportedException;

    internal static Session ReadSession(string folder, string id)
    {
        var file = Record(folder, id);
        var info = new FileInfo(file);
        // Attributes and Length share one metadata read. Only a reparse
        // point can be a file link, so avoid opening every normal record twice.
        if ((info.Attributes & FileAttributes.ReparsePoint) != 0 && info.LinkTarget != null ||
            info.Length > TextLimits.RecordBytes) throw new InvalidDataException();
        var r = ReadRecord(file);
        if (r == null || r.Parts == null || r.Parts.Count is < 1 or > 13 || string.IsNullOrWhiteSpace(r.Text) ||
            r.Folder == null || r.Limit is < 1 or > 6 || !Enum.IsDefined(r.Flow) ||
            r.Parts.Any(p => p == null || string.IsNullOrEmpty(p.Id) || string.IsNullOrEmpty(p.AgentId) ||
                p.Name == null || p.Answer == null || p.Error == null || p.Role == null || p.Model == null || p.Via == null ||
                p.Calls == null || p.Calls.Any(c => c?.Data?.Valid != true) || p.Challenge == null ||
                p.Unfinished is { } draft && (draft.Text is not { Length: > 0 and <= TextLimits.Fragment } ||
                    !p.Calls.Any(c => c.Data.Id == draft.CallId && c.Data.End != CallEnd.Completed)) ||
                !Enum.IsDefined(p.Status) || !Enum.IsDefined(p.Phase)) ||
            r.Probe && (r.Offline || r.Flow != Flow.Parallel || r.Parts.Count > 6 ||
                r.Parts.Any(p => p.Phase != Phase.Work || !System.Text.RegularExpressions.Regex.IsMatch(p.Challenge, @"\ATC-[A-F0-9]{12}\z")) ||
                r.Parts.Select(p => p.Challenge).Distinct().Count() != r.Parts.Count ||
                r.Parts.Select(p => p.AgentId).Distinct().Count() != r.Parts.Count) ||
            r.Parts.Select(p => p.Id).Distinct().Count() != r.Parts.Count ||
            !string.Equals(Record(folder, r.Id), file, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
        // A damaged image must not hide the rest of a readable session.
        int remaining = Part.ImageBudget;
        foreach (var step in r.Parts)
        {
            if (step.ImagePng is not { } data) continue;
            if (step.Status != Step.Done || !AgentArtwork.ExpectsImage(r, step) ||
                data.Length > remaining || !NativeImage.IsPng(data) ||
                step.Latest is { } call && call.AnswerDigest != CallFacts.ReplyDigest(step)) step.ImagePng = null;
            else remaining -= data.Length;
        }
        if (!ModelChoice.Valid(r) || !ImageRepair.Valid(r) || !ProjectWrite.Valid(r)) throw new InvalidDataException();
        if (r.Project != null ? !ProjectRun.Valid(r) : r.Baseline != null || r.Routing != null || r.Parts.Any(p => p.Proof != null || p.Verification != null || p.Judgement != null) ||
            (r.Coordinator != null ? !Director.Valid(r) :
             r.Parts.Any(p => p.Dispatch != null || p.Phase is Phase.Planning or Phase.Refinement))) throw new InvalidDataException();
        foreach (var step in r.Parts)
        {
            if (step.Adopted is { } accepted &&
                (step.Status != Step.Done || r.Storage != HistoryMode.Plain || r.Probe || r.Offline ||
                 step.Latest is not { Adapter: Adapter.Codex, KeepNative: true, End: CallEnd.Failed or CallEnd.Interrupted or CallEnd.Cancelled } original ||
                 original.Id != accepted.CallId || original.TurnId != null && original.TurnId != accepted.TurnId ||
                 string.IsNullOrWhiteSpace(accepted.TurnId) || accepted.AcceptedAt == default ||
                 string.IsNullOrWhiteSpace(step.Answer) || CallFacts.Digest(step.Answer) != accepted.Digest))
                throw new InvalidDataException();
            if (step.Checkpoint is { } point)
            {
                if (step.Status != Step.Running || step.Latest is not { End: CallEnd.Running } current ||
                    point.CallId != current.Id || point.Waiting?.Valid != true ||
                    point.Fragment is { } piece && (piece.CallId != current.Id || piece.Text is not { Length: > 0 and <= TextLimits.Fragment }))
                    throw new InvalidDataException();
                step.Calls[^1].Data = current with { Waiting = point.Waiting };
                if (point.Fragment != null) step.Unfinished = point.Fragment;
                step.Checkpoint = null;
            }
            foreach (var c in step.Calls.Where(c => c.Data.End == CallEnd.Running))
                c.Data = c.Data with { End = CallEnd.Interrupted, Issue = CallIssue.Restarted };
            if (step.SubmissionUncertain && step.Status == Step.Queued ||
                !r.CheckpointBeforeSend && (step.Status == Step.Queued || step.Status == Step.Cancelled && step.QueuedAtExit))
            {
                step.Status = Step.Cancelled;
                step.QueuedAtExit = false;
                step.SubmissionUncertain = true;
                step.Error = T("旧记录缺少发送前检查点，提交状态待核查。请先核对客户端和上游记录，避免重复发送。",
                    "Submission uncertain. This older record lacks a pre-send checkpoint. Check client and provider history before retrying.");
                continue;
            }
            if (!step.Active) continue;
            step.QueuedAtExit = step.Status == Step.Queued && step.Calls.Count == 0;
            step.Error = step.QueuedAtExit
                ? T("退出时仍在排队，未提交请求。可重新编辑后确认发送。", "Queued at exit. No request was submitted. Edit and confirm to send.")
                : T("上次运行中断，未自动重新发送。请核查外部会话。", "Interrupted on exit. Not resent. Check external sessions.");
            step.Status = Step.Cancelled;
        }
        return r;
    }

    private static List<Session> ReadHistory(string folder, out int unreadable)
    {
        List<Session> sessions = [];
        unreadable = 0;
        foreach (string file in Directory.EnumerateFiles(folder, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)) continue;
            try
            {
                sessions.Add(ReadSession(folder, Path.GetFileNameWithoutExtension(file)));
            }
            catch (Exception e) when (UnreadableRecord(e)) { unreadable++; }
        }
        return sessions.OrderByDescending(s => s.Created).ToList();
    }
    public List<Session> ChangeHistoryFolder(Settings settings, string folder, IReadOnlyList<Session> current, bool copy)
    {
        if (current.Any(s => s.Active))
            throw new InvalidOperationException(T("请在任务结束后切换目录。", "Wait for the current session to finish."));
        SwitchFolder(settings, folder, current, copy);
        return Load();
    }
    internal void SwitchFolder(Settings settings, string folder, IEnumerable<Session> current, bool copy)
    {
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
            throw new DirectoryNotFoundException(T("请选择可用的记录目录。", "Select an available history folder."));
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string previous = settings.HistoryFolder;
        try
        {
            var probe = Path.Combine(target, ".taskchoir-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            // Prove listing access before persisting the new path.
            _ = Directory.EnumerateFiles(target, "*.json").FirstOrDefault();
            if (copy && !string.Equals(target, History, StringComparison.OrdinalIgnoreCase))
            {
                // Check all collisions before copying. Only retain IDs between
                // passes, even when both directories have very large histories.
                var additions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var session in current.Where(s => !s.Temporary))
                {
                    string path = Record(target, session.Id);
                    if (File.Exists(path))
                    {
                        try
                        {
                            var saved = ReadSession(target, session.Id);
                            if (session.Storage == saved.Storage && JsonSerializer.Serialize(saved, Compact) ==
                                JsonSerializer.Serialize(session, Compact)) continue;
                        }
                        catch (Exception e) when (UnreadableRecord(e)) { /* Treat unreadable files as collisions. */ }
                    }
                    if (File.Exists(path) || Directory.Exists(path))
                        throw new InvalidOperationException(T("目标目录存在同名但内容不同的记录。未覆盖文件，请更换目录或取消复制。",
                            "A different record has the same name. Choose another folder or switch without copying."));
                    additions.Add(session.Id);
                }
                foreach (var session in current.Where(s => !s.Temporary && additions.Contains(s.Id)))
                    SaveRecord(Record(target, session.Id), session, overwrite: false);
            }
            settings.HistoryFolder = string.Equals(target, DefaultHistory, StringComparison.OrdinalIgnoreCase) ? "" : target;
            Write(settings);
            History = target;
            HistoryUnavailable = false;
            Unreadable = 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or CryptographicException)
        {
            settings.HistoryFolder = previous;
            throw new InvalidOperationException(T("未切换记录目录。请检查读写权限和剩余空间。已复制的文件可能留在目标目录。",
                "History folder unchanged. Check access and free space. Any completed copies may remain in the destination."), e);
        }
    }
    public static string Seal(string plain) => Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), null, DataProtectionScope.CurrentUser));
    public static string Key(Agent a)
    {
        if (a.SealedKey.Length == 0) return a.Setting.Length == 0 ? "" : Environment.GetEnvironmentVariable(a.Setting)?.Trim() ?? "";
        try { return Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(a.SealedKey), null, DataProtectionScope.CurrentUser)); }
        catch (Exception e) when (e is CryptographicException or FormatException)
        {
            throw new InvalidOperationException(T("此密钥不属于当前 Windows 用户，请重新输入。", "Re-enter the key for this Windows account."));
        }
    }
    public static string Report(Session run, IReadOnlySet<string>? answers = null)
    {
        var ballot = UserFeedback.BallotFor(run);
        if (ballot?.State == Preference.Pending)
            throw new InvalidOperationException(T("请先结束盲选。", "Finish blind review before exporting."));
        string Fence(string text)
        {
            int longest = 2, streak = 0;
            foreach (char c in text)
            {
                streak = c == (char)96 ? streak + 1 : 0;
                longest = Math.Max(streak, longest);
            }
            string fence = new((char)96, longest + 1);
            return fence + "text\n" + text + "\n" + fence;
        }
        var b = new StringBuilder();
        if (answers != null)
        {
            int order = 0;
            foreach (var p in run.Parts.Where(p => p.Status == Step.Done && answers.Contains(p.Id)))
            {
                b.AppendLine($"## {++order}. {p.Phase.Caption()}").AppendLine();
                b.AppendLine(Fence(p.Answer)).AppendLine();
            }
            return b.ToString();
        }
        b.AppendLine("# TaskChoir · " + run.Workflow).AppendLine();
        b.AppendLine($"{run.Created:yyyy-MM-dd HH:mm zzz} · {run.Status} · {run.Count}/{run.Parts.Count}").AppendLine();
        b.AppendLine("## " + T("任务", "Brief")).AppendLine().AppendLine(Fence(run.Text));
        if (ballot != null) b.AppendLine().AppendLine(Fence(UserFeedback.Summary(run, ballot)));
        if (run.Coordinator != null) b.AppendLine().AppendLine(Fence(Director.Summary(run)));
        if (run.Project != null) b.AppendLine().AppendLine(Fence(ProjectRun.Summary(run)));
        if (run.Project is { Led: false } && !run.Active && !run.InQueue)
            b.AppendLine().AppendLine(Fence(ProjectArena.Read(run).Summary(run)));
        if (run.Project?.Decision != null) b.AppendLine().AppendLine(Fence(run.Project.Decision.Summary()));
        if (run.Project?.Revision != null) b.AppendLine().AppendLine(Fence(ProjectVersions.Summary(run)));
        var version = RequirementVersion.Read(run);
        if (run.Revision != null)
            b.AppendLine().AppendLine("## " + T("需求版本", "Requirement version")).AppendLine().AppendLine(Fence(RequirementVersion.Report(run)));
        foreach (var p in run.Parts)
        {
            b.AppendLine().AppendLine("## " + p.Phase.Caption() + " · " + p.Status.Caption()).AppendLine();
            string source = p.Latest is { } f
                ? f.ReportedModel == null ? T("未回报模型", "No reported model") :
                    f.ModelSource.Caption() + " " + f.ReportedModel + (f.ModelVersion == null ? "" : " · " + T("模型版本 ", "Model version ") + f.ModelVersion)
                : p.Model == "" ? "" : T("旧记录，模型来源未知 ", "Legacy, unknown model source ") + p.Model;
            if (p.Latest is { } settings)
            {
                if (settings.RequestedModel != null) source += T(" · 请求模型 ", " · Requested model ") + settings.RequestedModel;
                if (settings.RequestedEffort != null) source += T(" · 请求推理强度 ", " · Requested effort ") + settings.RequestedEffort;
                if (settings.SessionEffort != null) source += T(" · 会话推理强度 ", " · Session effort ") + settings.SessionEffort;
                if (settings.ReportedEffort != null) source += T(" · 回报推理强度 ", " · Reported effort ") + settings.ReportedEffort;
            }
            if (p.Adopted != null) source += T(" · 手动采纳的 Codex 原生完成事件", " · Manually accepted Codex completion");
            if (UserFeedback.Rating(run, p) is { } rating)
                source += T(" · 用户评价 ", " · User assessment ") + rating.Value.Caption();
            bool copied = version?.Steps.Any(s => s.Part == p.Id && s.Cause == ChangeCause.Reuse) == true;
            b.AppendLine(Fence(string.Join(" · ", new[] { p.Name, p.Via, source,
                copied ? T("沿用原答复，未调用", "Reused, no new call") : p.Duration }.Where(x => x.Length > 0)) +
                "\n" + p.Role + "\n\n" + (p.Status == Step.Done ? p.Answer : p.Error)));
        }
        if (PageTrial.Read(run) is { } trial)
            b.AppendLine().AppendLine("## " + T("分页验收证据", "Pagination evidence")).AppendLine().AppendLine(Fence(trial.Report()));
        return b.ToString();
    }
}
