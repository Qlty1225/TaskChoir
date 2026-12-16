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
    private string History => Path.Combine(Root, "History");
    private string Preferences => Path.Combine(Root, "settings.json");
    public int Unreadable { get; private set; }
    public Store(string location)
    {
        Root = Path.GetFullPath(location);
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
        return s;
    }
    private static void AtomicWrite<T>(string file, T value)
    {
        string temp = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllBytes(temp, JsonSerializer.SerializeToUtf8Bytes(value, Compact));
            File.Move(temp, file, overwrite: true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }
    public void Write(Settings settings) => AtomicWrite(Preferences, settings);
    private string Record(string id) => Path.Combine(History, Guid.ParseExact(id, "N").ToString("N") + ".json");
    public void Write(Session run) => AtomicWrite(Record(run.Id), run);
    public void Delete(Session run)
    {
        if (run.Active) throw new InvalidOperationException(T("先停止任务。", "Stop this run first."));
        File.Delete(Record(run.Id));
    }
    public List<Session> Load()
    {
        List<Session> sessions = [];
        Unreadable = 0;
        foreach (string file in Directory.EnumerateFiles(History, "*.json"))
        {
            try
            {
                var r = JsonSerializer.Deserialize<Session>(File.ReadAllBytes(file), Compact);
                if (r == null || r.Parts == null || r.Parts.Count == 0 || string.IsNullOrWhiteSpace(r.Text) ||
                    !string.Equals(Record(r.Id), file, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException();
                if (r.Active)
                {
                    foreach (var step in r.Parts.Where(x => x.Active))
                    {
                        step.Status = Step.Cancelled;
                        step.Error = T("上次运行中断，未自动重新发送。请核查外部会话。", "Interrupted on exit. Not resent. Check external sessions.");
                    }
                    Write(r);
                }
                sessions.Add(r);
            }
            catch (Exception e) when (e is JsonException or FormatException or InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException) { Unreadable++; }
        }
        return sessions.OrderByDescending(s => s.Created).ToList();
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
