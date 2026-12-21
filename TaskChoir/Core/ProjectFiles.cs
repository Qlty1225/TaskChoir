using Microsoft.Win32.SafeHandles;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using static TaskChoir.Words;

namespace TaskChoir;

internal sealed record SourceFile(string Path, string Text, bool Bom, bool Editable, string Digest)
{
    internal byte[] Bytes()
    {
        var raw = ProjectFiles.Utf8.GetBytes(Text);
        return Bom ? [0xEF, 0xBB, 0xBF, .. raw] : raw;
    }
    internal SourceFile WithText(string value)
    {
        var f = this with { Text = value };
        return f with { Digest = ProjectFiles.Hash(f.Bytes()) };
    }
}

// Only explicit, existing local text files enter the contract. Never walk
// the working tree or use a path supplied by a provider as a disk path.
internal static class ProjectFiles
{
    internal const int MaxCount = 32, MaxBytes = 512 * 1024, MaxChars = 120_000;
    internal static readonly UTF8Encoding Utf8 = new(false, true);
    internal static string Hash(byte[] bytes) => Convert.ToHexString(SHA256.HashData(bytes));
    internal static string Key(IEnumerable<SourceFile> files) => CallFacts.Digest(string.Join("\n",
        files.Select(f => $"{f.Path}\t{f.Digest}\t{(f.Editable ? 1 : 0)}")));

    private static readonly HashSet<string> Omit = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", ".hg", ".svn", ".ssh", ".aws", ".azure", ".gnupg", "node_modules", "bin", "obj",
        ".venv", ".secrets", "id_rsa", "id_ed25519", "credentials", "credentials.json", "secrets.json", "nuget.config"
    };
    private static readonly HashSet<string> DeniedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".exe", ".dll", ".com", ".sys", ".pdb", ".lnk", ".url", ".pfx", ".p12", ".key", ".pem", ".kdbx", ".ppk"
    };
    internal static InvalidOperationException Invalid() => new(T(
        "请选择项目内普通 UTF-8 文件。排除密钥、链接、特殊路径和构建目录。最多 32 个文件、12 万字符、512 KiB。",
        "Choose regular UTF-8 files inside the project. Exclude credentials, links, special paths and build folders. Limit 32 files, 120,000 characters and 512 KiB."));
    internal static InvalidOperationException Changed() => new(T(
        "项目文件已变化，当前版本无法写回。请重新选择文件并核对差异。", "Project files changed. Select them again and review the differences before applying."));
    internal static bool Allowed(string? path)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 240 || path.Contains('\\') ||
            DeniedExtensions.Contains(Path.GetExtension(path))) return false;
        foreach (var piece in path.Split('/'))
        {
            if (piece.Length == 0 || piece.Trim() != piece || piece.EndsWith('.') ||
                piece.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || Omit.Contains(piece) ||
                piece.Equals(".env", StringComparison.OrdinalIgnoreCase) || piece.StartsWith(".env.", StringComparison.OrdinalIgnoreCase) ||
                piece.Any(c => c is >= '\u202a' and <= '\u202e' or >= '\u2066' and <= '\u2069')) return false;
            string stem = piece.Split('.')[0].Trim().ToUpperInvariant();
            if (stem is "NUL" or "CON" or "AUX" or "PRN" or "CONIN$" or "CONOUT$" ||
                stem.Length == 4 && (stem.StartsWith("COM") || stem.StartsWith("LPT")) && char.IsDigit(stem[3])) return false;
        }
        return true;
    }
    internal static bool Shape(SourceFile[]? files, bool requireEditable = true)
    {
        if (files is not { Length: > 0 and <= MaxCount } || files.Any(f => f == null || !Allowed(f.Path) ||
                f.Text == null || f.Text.Length > MaxChars || f.Text.Contains('\0') || f.Text.StartsWith('\ufeff')) ||
            files.Sum(f => f.Text.Length) > MaxChars || requireEditable && !files.Any(f => f.Editable) ||
            files.Select(f => f.Path).Distinct(StringComparer.OrdinalIgnoreCase).Count() != files.Length ||
            !files.SequenceEqual(files.OrderBy(f => f.Path, StringComparer.Ordinal))) return false;
        try
        {
            int size = 0;
            foreach (var file in files)
            {
                byte[] raw = file.Bytes();
                if ((size += raw.Length) > MaxBytes || Hash(raw) != file.Digest) return false;
            }
            return true;
        }
        catch (EncoderFallbackException) { return false; }
    }

    internal static bool LocalRoot(string? path) => path is { Length: >= 3 and <= 2048 } &&
        char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' && !path.AsSpan(2).Contains(':') &&
        !path.Contains('\0') && !path.Contains('/') && !path.Any(c => char.IsControl(c) || c is >= '\u202a' and <= '\u202e');
    internal static string Root(string path)
    {
        if (!LocalRoot(path)) throw Invalid();
        string root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (new DriveInfo(root[..3]).DriveType is not (DriveType.Fixed or DriveType.Removable)) throw Invalid();
        CheckFolders(root);
        return root;
    }
    private static void CheckFolders(string directory)
    {
        for (var d = new DirectoryInfo(directory); d != null; d = d.Parent)
            if (!d.Exists || (d.Attributes & FileAttributes.ReparsePoint) != 0) throw Invalid();
    }
    internal static string Resolve(string root, string relative)
    {
        if (!Allowed(relative)) throw Invalid();
        string path = Path.GetFullPath(relative, root);
        if (Path.GetRelativePath(root, path).Replace('\\', '/') != relative) throw Invalid();
        CheckFolders(Path.GetDirectoryName(path)!);
        return path;
    }
    internal static SourceFile[] Capture(string folder, IEnumerable<(string File, bool Editable)> selected)
    {
        string root = Root(folder);
        var files = new List<SourceFile>();
        int length = 0;
        foreach (var item in selected)
        {
            if (files.Count >= MaxCount || !Path.IsPathFullyQualified(item.File)) throw Invalid();
            string relative = Path.GetRelativePath(root, Path.GetFullPath(item.File)).Replace('\\', '/');
            var current = Read(root, relative, item.Editable);
            if ((length += current.Text.Length) > MaxChars) throw Invalid();
            files.Add(current);
        }
        var snapshot = files.OrderBy(f => f.Path, StringComparer.Ordinal).ToArray();
        if (!Shape(snapshot)) throw Invalid();
        return snapshot;
    }
    internal static SourceFile Read(string root, string relative, bool editable)
    {
        string path = Resolve(root, relative);
        if ((File.GetAttributes(path) & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device)) != 0)
            throw Invalid();
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaxBytes || !Regular(stream.SafeFileHandle, path)) throw Invalid();
        var bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        bool bom = bytes.AsSpan().StartsWith(Encoding.UTF8.Preamble);
        string content;
        try { content = Utf8.GetString(bytes.AsSpan(bom ? 3 : 0)); }
        catch (DecoderFallbackException) { throw Invalid(); }
        if (content.Contains('\0') || content.StartsWith('\ufeff') || content.Length > MaxChars) throw Invalid();
        return new(relative, content, bom, editable, Hash(bytes));
    }
    internal static void Verify(string folder, IEnumerable<SourceFile> snapshot)
    {
        string root = Root(folder);
        foreach (var file in snapshot)
            if (Read(root, file.Path, file.Editable) != file) throw Changed();
    }

    // Compare the opened object with the requested path, including parent
    // components. Reject hard-linked files and Windows short-name aliases.
    [StructLayout(LayoutKind.Sequential)]
    private struct HandleInfo
    {
        internal uint Attributes;
        internal System.Runtime.InteropServices.ComTypes.FILETIME Created, Accessed, Written;
        internal uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out HandleInfo info);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, ExactSpelling = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, [Out] char[] path, uint capacity, uint flags);
    internal static bool Regular(SafeFileHandle file, string path, bool installedTool = false)
    {
        var buffer = new char[32768];
        uint count = GetFinalPathNameByHandleW(file, buffer, (uint)buffer.Length, 0);
        return count > 4 && count < buffer.Length && new string(buffer, 0, (int)count).Equals(@"\\?\" + path,
            StringComparison.OrdinalIgnoreCase) && GetFileInformationByHandle(file, out var info) &&
            (info.Links == 1 || installedTool && info.Links > 1);
    }
}

// Working copies limit what TaskChoir stages. A native process keeps its
// normal account permissions, so a working copy alone cannot isolate a program.
internal sealed class ProjectCopy : IDisposable
{
    internal string Folder { get; }
    internal ProjectCopy(SourceFile[] files)
    {
        if (!ProjectFiles.Shape(files)) throw ProjectFiles.Invalid();
        Folder = Directory.CreateTempSubdirectory("TaskChoir-").FullName;
        try
        {
            ProjectFiles.Root(Folder);
            foreach (var file in files)
            {
                string path = Path.GetFullPath(file.Path, Folder);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                using var dst = new FileStream(ProjectFiles.Resolve(Folder, file.Path), FileMode.CreateNew, FileAccess.Write, FileShare.None);
                dst.Write(file.Bytes());
            }
            ProjectFiles.Verify(Folder, files);
        }
        catch { Dispose(); throw; }
    }

    public void Dispose()
    {
        if (!Directory.Exists(Folder)) return;
        if ((File.GetAttributes(Folder) & FileAttributes.ReparsePoint) != 0) throw ProjectFiles.Invalid();
        Directory.Delete(Folder, true);
    }
}
