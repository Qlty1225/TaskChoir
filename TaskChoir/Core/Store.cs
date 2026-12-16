using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using static TaskChoir.Words;

namespace TaskChoir;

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
    public string DefaultHistory => Path.Combine(Root, "History");
    public string History { get; private set; }
    public bool HistoryUnavailable { get; private set; }
    public bool UsingDefaultHistory => string.Equals(History, DefaultHistory, StringComparison.OrdinalIgnoreCase);
    private string Preferences => Path.Combine(Root, "settings.json");
    public int Unreadable { get; private set; }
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
        if (s == null || s.Agents is null || s.Teams is null || s.Agents.Select(a => a.Id).Distinct().Count() != s.Agents.Count)
            throw new InvalidDataException("Invalid settings.json");
        s.TimeoutMinutes = Math.Clamp(s.TimeoutMinutes, 1, 60);
        History = string.IsNullOrWhiteSpace(s.HistoryFolder) ? DefaultHistory : s.HistoryFolder;
        return s;
    }
    private static void AtomicWrite<T>(string file, T value, bool overwrite = true)
    {
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value, Compact));
            File.Move(temp, file, overwrite);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public void Write(Settings settings) => AtomicWrite(Preferences, settings);
    private static string Record(string folder, string id) => Path.Combine(folder, Guid.ParseExact(id, "N").ToString("N") + ".json");
    public void Write(Session run)
    {
        try
        {
            if (HistoryUnavailable || !Path.IsPathFullyQualified(History)) throw new DirectoryNotFoundException();
            AtomicWrite(Record(History, run.Id), run);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new InvalidOperationException(T("无法保存任务记录。请在偏好设置中检查或更换记录目录。",
                "Cannot save history. Check or change the history folder in Settings."), e);
        }
    }
    public void Delete(Session run)
    {
        if (run.Active) throw new InvalidOperationException(T("先停止任务。", "Stop this run first."));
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
    private static List<Session> ReadHistory(string folder, out int unreadable)
    {
        List<Session> sessions = [];
        unreadable = 0;
        foreach (string file in Directory.EnumerateFiles(folder, "*.json"))
        {
            if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file), "N", out _)) continue;
            try
            {
                var info = new FileInfo(file);
                if (info.LinkTarget != null || info.Length > 8 * 1024 * 1024) throw new InvalidDataException();
                var r = JsonSerializer.Deserialize<Session>(File.ReadAllBytes(file), Compact);
                if (r == null || r.Parts == null || r.Parts.Count is < 1 or > 13 || string.IsNullOrWhiteSpace(r.Text) ||
                    r.Folder == null || r.Limit is < 1 or > 6 || !Enum.IsDefined(r.Flow) ||
                    r.Parts.Any(p => p == null || string.IsNullOrEmpty(p.Id) || string.IsNullOrEmpty(p.AgentId) ||
                        p.Name == null || p.Answer == null || p.Error == null || p.Role == null || p.Model == null || p.Via == null ||
                        !Enum.IsDefined(p.Status) || !Enum.IsDefined(p.Phase)) ||
                    r.Parts.Select(p => p.Id).Distinct().Count() != r.Parts.Count ||
                    !string.Equals(Record(folder, r.Id), file, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                if (r.Active)
                {
                    foreach (var step in r.Parts.Where(x => x.Active))
                    {
                        step.Status = Step.Cancelled;
                        step.Error = T("上次运行中断，未自动重新发送。请核查外部会话。", "Interrupted on exit. Not resent. Check external sessions.");
                    }
                }
                sessions.Add(r);
            }
            catch (Exception e) when (e is JsonException or FormatException or InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException) { unreadable++; }
        }
        return sessions.OrderByDescending(s => s.Created).ToList();
    }
    public List<Session> ChangeHistoryFolder(Settings settings, string folder, IReadOnlyList<Session> current, bool copy)
    {
        if (current.Any(s => s.Active))
            throw new InvalidOperationException(T("请在任务结束后切换目录。", "Wait for the current session to finish."));
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
            throw new DirectoryNotFoundException(T("请选择可用的记录目录。", "Select an available history folder."));
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string previous = settings.HistoryFolder;
        try
        {
            var probe = Path.Combine(target, ".taskchoir-" + Guid.NewGuid().ToString("N") + ".tmp");
            using (new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
            var loaded = ReadHistory(target, out int unreadable);
            if (copy && !string.Equals(target, History, StringComparison.OrdinalIgnoreCase))
            {
                // Check all collisions before copying. Never overwrite a record in another folder.
                var additions = new List<Session>();
                var existing = loaded.ToDictionary(s => s.Id, StringComparer.OrdinalIgnoreCase);
                foreach (var session in current)
                {
                    string path = Record(target, session.Id);
                    if (existing.TryGetValue(session.Id, out var saved) &&
                        JsonSerializer.Serialize(saved, Compact) == JsonSerializer.Serialize(session, Compact)) continue;
                    if (File.Exists(path) || Directory.Exists(path))
                        throw new InvalidOperationException(T("目标目录存在同名但内容不同的记录。未覆盖文件，请更换目录或取消复制。",
                            "A different record has the same name. Choose another folder or switch without copying."));
                    additions.Add(session);
                }
                foreach (var session in additions) AtomicWrite(Record(target, session.Id), session, overwrite: false);
                loaded.AddRange(additions);
            }
            settings.HistoryFolder = string.Equals(target, DefaultHistory, StringComparison.OrdinalIgnoreCase) ? "" : target;
            Write(settings);
            History = target;
            HistoryUnavailable = false;
            Unreadable = unreadable;
            return loaded.OrderByDescending(s => s.Created).ToList();
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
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
    public static string Report(Session run)
    {
        string Fence(string text)
        {
            string fence = new string((char)96, 3);
            while (text.Contains(fence, StringComparison.Ordinal)) fence += (char)96;
            return fence + "text\n" + text + "\n" + fence;
        }
        var b = new StringBuilder();
        b.AppendLine("# TaskChoir · " + run.Flow.Caption()).AppendLine();
        b.AppendLine($"{run.Created:yyyy-MM-dd HH:mm zzz} · {run.Status} · {run.Count}/{run.Parts.Count}").AppendLine();
        b.AppendLine("## " + T("任务", "Brief")).AppendLine().AppendLine(Fence(run.Text));
        foreach (var p in run.Parts)
        {
            b.AppendLine().AppendLine("## " + p.Phase.Caption() + " · " + p.Status.Caption()).AppendLine();
            b.AppendLine(Fence(string.Join(" · ", new[] { p.Name, p.Via, p.Model, p.Duration }.Where(x => x.Length > 0)) +
                "\n" + p.Role + "\n\n" + (p.Status == Step.Done ? p.Answer : p.Error)));
        }
        return b.ToString();
    }
}
