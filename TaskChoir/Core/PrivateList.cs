using System.IO;
using System.Security.Cryptography;
using System.Text.Json;

namespace TaskChoir;

internal sealed class PrivateListBusyException(string message) : InvalidOperationException(message);

// Share the same atomic, account-protected storage between drafts and personal
// history labels. A distinct purpose for each file prevents cross-file reads.
internal sealed class PrivateList<T>(string filePath, byte[] purpose, int byteLimit, Func<InvalidDataException> unreadable)
{
    internal List<T> Read()
    {
        try
        {
            if ((File.GetAttributes(filePath) & (FileAttributes.ReparsePoint | FileAttributes.Directory)) != 0) throw unreadable();
            using var stream = File.Open(filePath, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
            if (stream.Length <= 0 || stream.Length > byteLimit) throw unreadable();
            byte[] cipher = new byte[stream.Length];
            stream.ReadExactly(cipher);
            byte[] bytes = ProtectedData.Unprotect(cipher, purpose, DataProtectionScope.CurrentUser);
            try { return JsonSerializer.Deserialize<List<T>>(bytes, Store.Compact) ?? throw unreadable(); }
            finally { CryptographicOperations.ZeroMemory(bytes); }
        }
        catch (FileNotFoundException) { return []; }
        catch (Exception e) when (e is CryptographicException or JsonException or IOException or UnauthorizedAccessException)
        { throw unreadable(); }
    }

    internal void Write(List<T> items, string full)
    {
        byte[] plain = JsonSerializer.SerializeToUtf8Bytes(items, Store.Compact);
        byte[] cipher;
        try { cipher = ProtectedData.Protect(plain, purpose, DataProtectionScope.CurrentUser); }
        finally { CryptographicOperations.ZeroMemory(plain); }
        if (cipher.Length > byteLimit) throw new InvalidDataException(full);
        var temp = filePath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            using (var file = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                file.Write(cipher);
                file.Flush(true);
            }
            File.Move(temp, filePath, true);
        }
        finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    internal void Update(string name, string busy, Action change)
    {
        // Replacement changes the file identity, so key the lock by the
        // normalized destination, including a junction used as history root.
        string target = Path.GetFullPath(filePath);
        var parent = new DirectoryInfo(Path.GetDirectoryName(target)!);
        if ((parent.Attributes & FileAttributes.ReparsePoint) != 0 && parent.Exists &&
            parent.ResolveLinkTarget(true) is { } resolved)
            target = Path.Combine(resolved.FullName, Path.GetFileName(target));
        string scope = CallFacts.Digest(target.ToUpperInvariant());
        using var gate = new Mutex(false, @"Local\" + name + "." + scope);
        try
        {
            if (!gate.WaitOne(0)) throw new PrivateListBusyException(busy);
        }
        catch (AbandonedMutexException) { }
        try { change(); }
        finally { gate.ReleaseMutex(); }
    }
}
