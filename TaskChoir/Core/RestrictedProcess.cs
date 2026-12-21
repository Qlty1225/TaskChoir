using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;

namespace TaskChoir;

// A user-selected verifier is launched only in a fresh AppContainer with
// no capabilities and an inherited, kill-on-close job. An unavailable
// isolation primitive is a failed check. There is no normal-process fallback.
internal static class RestrictedProcess
{
    internal sealed record Result(int? Code, int Pid, bool Expired, bool Stopped, string OutputHash, string Log, bool Truncated);

    internal static string Quote(string value)
    {
        var result = new StringBuilder("\"");
        int slash = 0;
        foreach (char c in value)
        {
            if (c == '\\') { slash++; continue; }
            result.Append('\\', c == '"' ? 2 * slash + 1 : slash).Append(c);
            slash = 0;
        }
        return result.Append('\\', 2 * slash).Append('"').ToString();
    }

    private sealed class Container : IDisposable
    {
        internal readonly IntPtr Sid;
        private readonly string name = "TaskChoir.Check." + Guid.NewGuid().ToString("N");
        internal void PrepareTemp(DirectoryInfo scratch)
        {
            // Windows rewrites TEMP inside an AppContainer using LOCALAPPDATA.
            // The redirected profile tree lives entirely under this run's scratch.
            scratch.CreateSubdirectory(Path.Combine("Packages", name.ToLowerInvariant(), "AC", "Temp"));
        }
        internal Container()
        {
            int error = CreateAppContainerProfile(name, name, name, IntPtr.Zero, 0, out Sid);
            if (error < 0) Marshal.ThrowExceptionForHR(error);
            if (Sid == IntPtr.Zero) throw new Win32Exception();
        }
        // Add access exclusively to fresh temporary directories. Never alter
        // permissions on original projects, verifiers or installed tools.
        internal void Allow(DirectoryInfo dir, FileSystemRights rights)
        {
            if ((dir.Attributes & FileAttributes.ReparsePoint) != 0) throw ProjectFiles.Invalid();
            var access = dir.GetAccessControl(AccessControlSections.Access);
            access.AddAccessRule(new FileSystemAccessRule(new SecurityIdentifier(Sid), rights,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            dir.SetAccessControl(access);
        }
        public void Dispose()
        {
            FreeSid(Sid);
            int error = DeleteAppContainerProfile(name);
            if (error < 0) Marshal.ThrowExceptionForHR(error);
        }
    }

    private sealed class Attributes : IDisposable
    {
        internal readonly IntPtr Table;
        private readonly List<IntPtr> values = [];
        internal Attributes(IntPtr sid, IntPtr job, IntPtr read, IntPtr write)
        {
            nuint bytes = 0;
            InitializeProcThreadAttributeList(IntPtr.Zero, 3, 0, ref bytes);
            if (bytes == 0) throw new Win32Exception();
            Table = Marshal.AllocHGlobal(checked((int)bytes));
            if (!InitializeProcThreadAttributeList(Table, 3, 0, ref bytes))
            {
                int err = Marshal.GetLastWin32Error();
                Marshal.FreeHGlobal(Table);
                throw new Win32Exception(err);
            }
            try
            {
                Add(0x20009, new Capabilities { Sid = sid });
                Add(0x2000D, job);
                Add(0x20002, new Handles { Read = read, Write = write });
            }
            catch { Dispose(); throw; }
        }
        private void Add<T>(int name, T value) where T : struct
        {
            int size = Marshal.SizeOf<T>();
            IntPtr buffer = Marshal.AllocHGlobal(size);
            values.Add(buffer);
            Marshal.StructureToPtr(value, buffer, false);
            if (!UpdateProcThreadAttribute(Table, 0, name, buffer, (nuint)size, IntPtr.Zero, IntPtr.Zero))
                throw new Win32Exception();
        }
        public void Dispose()
        {
            DeleteProcThreadAttributeList(Table);
            Marshal.FreeHGlobal(Table);
            foreach (var pointer in values) Marshal.FreeHGlobal(pointer);
        }
    }

    private sealed class OutputBuffer
    {
        private const int Limit = 8192;
        private readonly MemoryStream prefix = new(Limit);
        internal string Digest = "";
        internal bool Truncated;
        internal string Log => Encoding.UTF8.GetString(prefix.GetBuffer(), 0, (int)prefix.Length);
        internal void Drain(Stream stream)
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            var data = new byte[8192];
            int read;
            while ((read = stream.Read(data, 0, data.Length)) > 0)
            {
                hash.AppendData(data, 0, read);
                int keep = Math.Min(read, Limit - (int)prefix.Length);
                prefix.Write(data, 0, keep);
                if (keep != read) Truncated = true;
            }
            Digest = Convert.ToHexString(hash.GetHashAndReset());
        }
    }

    private static string EnvironmentBlock(string tool, string scratch)
    {
        string system = Environment.SystemDirectory;
        string windows = Path.GetDirectoryName(system)!;
        var vars = new SortedDictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["SystemRoot"] = windows, ["WINDIR"] = windows, ["SystemDrive"] = Path.GetPathRoot(windows)![..2],
            ["PATH"] = string.Join(';', system, windows, Path.GetDirectoryName(tool)),
            ["TEMP"] = scratch, ["TMP"] = scratch, ["HOME"] = scratch, ["USERPROFILE"] = scratch,
            ["APPDATA"] = scratch, ["LOCALAPPDATA"] = scratch, ["DOTNET_CLI_HOME"] = scratch,
            ["DOTNET_CLI_TELEMETRY_OPTOUT"] = "1", ["DOTNET_GENERATE_ASPNET_CERTIFICATE"] = "false",
            ["DOTNET_NOLOGO"] = "1", ["DOTNET_SKIP_FIRST_TIME_EXPERIENCE"] = "1", ["DOTNET_CLI_UI_LANGUAGE"] = "en-US",
            ["NUGET_PACKAGES"] = Path.Combine(scratch, "packages"), ["MSBUILDDISABLENODEREUSE"] = "1",
            ["DOTNET_CLI_DO_NOT_USE_MSBUILD_SERVER"] = "1", ["DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE"] = "1"
        };
        return string.Join('\0', vars.Select(pair => pair.Key + "=" + pair.Value)) + "\0\0";
    }

    internal static Result Run(string program, string[] arguments, DirectoryInfo work, DirectoryInfo? toolDir,
        DirectoryInfo scratch, int seconds, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        using var container = new Container();
        container.Allow(work, FileSystemRights.Modify | FileSystemRights.Synchronize);
        container.Allow(scratch, FileSystemRights.Modify | FileSystemRights.Synchronize);
        container.PrepareTemp(scratch);
        if (toolDir != null) container.Allow(toolDir, FileSystemRights.ReadAndExecute);
        using var job = CreateJobObjectW(IntPtr.Zero, null);
        if (job.IsInvalid) throw new Win32Exception();
        var limits = new ExtendedLimits
        {
            Basic = new() { Flags = 0x2000 | 0x400 | 0x200 | 8, Active = 32 },
            JobMemory = (nuint)(2u * 1024 * 1024 * 1024)
        };
        if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf<ExtendedLimits>())) throw new Win32Exception();
        using var output = new AnonymousPipeServerStream(PipeDirection.In, HandleInheritability.Inheritable);
        using var input = new AnonymousPipeServerStream(PipeDirection.Out, HandleInheritability.Inheritable);
        var read = input.ClientSafePipeHandle.DangerousGetHandle();
        var write = output.ClientSafePipeHandle.DangerousGetHandle();
        using var attr = new Attributes(container.Sid, job.DangerousGetHandle(), read, write);
        var start = new Startup
        {
            Size = Marshal.SizeOf<Startup>(), Flags = 0x100, In = read, Out = write, Error = write, Attributes = attr.Table
        };
        var command = new StringBuilder(string.Join(' ', arguments.Prepend(program).Select(Quote)));
        var block = Marshal.StringToHGlobalUni(EnvironmentBlock(program, scratch.FullName));
        ProcessInfo process;
        try
        {
            cancellation.ThrowIfCancellationRequested();
            if (!CreateProcessW(program, command, IntPtr.Zero, IntPtr.Zero, true, 0x08000000 | 0x00080000 | 0x00000400,
                block, work.FullName, ref start, out process)) throw new Win32Exception();
        }
        finally { Marshal.FreeHGlobal(block); }
        using var child = new SafeProcessHandle(process.Process, true);
        using var thread = new SafeFileHandle(process.Thread, true);
        input.DisposeLocalCopyOfClientHandle();
        output.DisposeLocalCopyOfClientHandle();
        input.Dispose();
        var clock = Stopwatch.StartNew();
        var capture = new OutputBuffer();
        var drain = Task.Run(() => capture.Drain(output));
        int? exit = null;
        bool stopped = false, expired = false;
        try
        {
            while (true)
            {
                uint state = WaitForSingleObject(child, 50);
                if (state == 0)
                {
                    if (!GetExitCodeProcess(child, out int code)) throw new Win32Exception();
                    exit = code;
                    break;
                }
                if (state != 258) throw new Win32Exception();
                if (cancellation.IsCancellationRequested) { stopped = true; break; }
                if (clock.Elapsed.TotalSeconds >= seconds) { expired = true; break; }
            }
        }
        finally
        {
            // A child that outlives the verifier must not mutate the candidate
            // during hash comparison, or keep the output pipe open forever.
            TerminateJobObject(job, 1);
            if (WaitForSingleObject(child, 5000) != 0 || !drain.Wait(5000)) throw new IOException("Verifier did not exit.");
        }
        return new(exit, process.ProcessId, expired, stopped, capture.Digest, capture.Log, capture.Truncated);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Handles { internal IntPtr Read, Write; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Capabilities { internal IntPtr Sid, Items; internal int Count, Reserved; }
    [StructLayout(LayoutKind.Sequential)]
    private struct Startup
    {
        internal int Size;
        internal IntPtr Reserved, Desktop, Title;
        internal int X, Y, XSize, YSize, XCount, YCount, Fill, Flags;
        internal ushort Show, Reserved2;
        internal IntPtr Data, In, Out, Error, Attributes;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProcessInfo { internal IntPtr Process, Thread; internal int ProcessId, ThreadId; }
    [StructLayout(LayoutKind.Sequential)]
    private struct BasicLimits
    {
        internal long ProcessTime, JobTime;
        internal uint Flags;
        internal nuint Min, Max;
        internal uint Active;
        internal nuint Affinity;
        internal uint Priority, Scheduling;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ExtendedLimits
    {
        internal BasicLimits Basic;
        internal ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes;
        internal nuint ProcessMemory, JobMemory, ProcessPeak, JobPeak;
    }
    [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int CreateAppContainerProfile(string name, string displayName, string description, IntPtr caps, uint count, out IntPtr sid);
    [DllImport("userenv.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int DeleteAppContainerProfile(string name);
    [DllImport("advapi32.dll")]
    private static extern IntPtr FreeSid(IntPtr sid);
    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateJobObjectW(IntPtr attributes, string? name);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetInformationJobObject(SafeFileHandle job, int type, ref ExtendedLimits data, uint size);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateJobObject(SafeFileHandle job, int code);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref nuint bytes);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, int flags, nint name, IntPtr value, nuint size, IntPtr previous, IntPtr returned);
    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);
    [DllImport("kernel32.dll", EntryPoint = "CreateProcessW", SetLastError = true, ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string file, StringBuilder command, IntPtr processAttributes, IntPtr threadAttributes,
        bool inheritHandles, uint flags, IntPtr environment, string directory, ref Startup startup, out ProcessInfo info);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);
    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetExitCodeProcess(SafeProcessHandle handle, out int code);
}
