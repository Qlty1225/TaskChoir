using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using static TaskChoir.Words;

namespace TaskChoir;

// The local rule book belongs to settings, not to a portable team file or
// a chosen history folder. Opening an empty book creates no file.
internal sealed class RuleBook
{
    private sealed record Payload(int Version, CorrectionRule[] Items);
    private static readonly byte[] Entropy = "TaskChoir.Corrections.v1"u8.ToArray();
    private const int MaxBytes = 4 * 1024 * 1024;
    private readonly string path;
    private readonly string? source;
    internal IReadOnlyList<CorrectionRule> Items { get; }
    internal static bool Exists(Store store) => File.Exists(Path.Combine(store.Root, "corrections-v1.dat"));

    private static string? Digest(byte[]? data) => data == null ? null : Convert.ToHexStringLower(SHA256.HashData(data));

    private static byte[]? ReadBytes(string path)
    {
        var info = new FileInfo(path);
        if (info.LinkTarget != null || Directory.Exists(path)) throw new InvalidDataException();
        if (!info.Exists) return null;
        if (info.Length is <= 0 or > MaxBytes) throw new InvalidDataException();
        return File.ReadAllBytes(path);
    }

    internal RuleBook(Store store)
    {
        path = Path.Combine(store.Root, "corrections-v1.dat");
        try
        {
            var bytes = ReadBytes(path);
            source = Digest(bytes);
            if (bytes == null) { Items = []; return; }
            byte[] data = ProtectedData.Unprotect(bytes, Entropy, DataProtectionScope.CurrentUser);
            try
            {
                if (JsonSerializer.Deserialize<Payload>(data, Store.Compact) is not { Version: 1, Items: { } items } ||
                    items.Any(item => item?.Valid != true) || items.Select(item => item.Id).Distinct().Count() != items.Length)
                    throw new InvalidDataException();
                Items = items;
            }
            finally { CryptographicOperations.ZeroMemory(data); }
        }
        catch (Exception e) when (Store.UnreadableRecord(e))
        {
            throw new InvalidOperationException(T("无法读取本机纠错规则，原文件已保留。请检查 Windows 账户和文件权限。",
                "Cannot read local rules. The file was preserved. Check the Windows account and file permissions."), e);
        }
    }

    internal void CheckUnchanged()
    {
        if (source != Digest(ReadBytes(path)))
            throw new InvalidOperationException(T("规则已更改，请重新打开。", "Rules changed. Open them again."));
    }

    private void Save(CorrectionRule[] items)
    {
        if (items.Any(item => !item.Valid) || items.Select(item => item.Id).Distinct().Count() != items.Length)
            throw new InvalidOperationException(T("请检查规则内容。", "Check the rule details."));
        string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        byte[] data = JsonSerializer.SerializeToUtf8Bytes(new Payload(1, items), Store.Compact);
        try
        {
            byte[] protectedBytes = ProtectedData.Protect(data, Entropy, DataProtectionScope.CurrentUser);
            if (protectedBytes.Length > MaxBytes)
                throw new InvalidOperationException(T("规则文件超过 4 MiB，请先整理已有规则。",
                    "The rule book exceeds 4 MiB. Review the saved rules first."));
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                stream.Write(protectedBytes);
                stream.Flush(flushToDisk: true);
            }
            CheckUnchanged();
            File.Move(temp, path, overwrite: source != null);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(data);
            if (File.Exists(temp)) File.Delete(temp);
        }
    }

    internal void Add(CorrectionRule rule)
    {
        if (Items.Any(item => item.Test == rule.Test && item.Literal == rule.Literal &&
            item.Requirement == rule.Requirement && item.Stage == rule.Stage && item.Topic == rule.Topic &&
            string.Equals(item.Folder, rule.Folder, StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException(T("已有同范围的相同规则，请在偏好设置中管理。",
                "The same rule already exists in this scope. Manage it in Settings."));
        Save([rule, .. Items]);
    }

    internal void Configure(CorrectionRule rule, RecallPreferences preferences)
    {
        if (!Items.Contains(rule) || !preferences.Valid(rule.Test))
            throw new InvalidOperationException(T("每栏最多 8 行，每行 2 至 100 字符。请勿重复或同时列入排除词。",
                "Use up to 8 lines per list, 2–100 characters each. Avoid repeated or conflicting phrases."));
        Save(Items.Select(item => item.Id == rule.Id ? item with { Recall = preferences } : item).ToArray());
    }

    internal void Toggle(CorrectionRule rule) => Save(Items.Select(item => item.Id == rule.Id
        ? item with { Enabled = !item.Enabled } : item).ToArray());
    internal void Delete(CorrectionRule rule) => Save(Items.Where(item => item.Id != rule.Id).ToArray());
}
