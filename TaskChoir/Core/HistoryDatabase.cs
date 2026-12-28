using System.IO;
using System.Runtime.InteropServices;
using System.Text;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]

namespace TaskChoir;

internal sealed class HistoryBusyException(int code) : IOException($"History index busy ({code}).")
{
    internal int Code => code;
}

// Small, synchronous adapter for Windows' SQLite library. Statements never
// outlive their connection. All file names and record values are bound data.
internal sealed class HistoryDatabase : IDisposable
{
    private const int Ok = 0, Row = 100, Done = 101;
    private const string Library = "winsqlite3.dll";
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out nint database, int flags, nint vfs);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_close_v2(nint database);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_prepare_v2(nint database, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out nint statement, nint tail);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_int64(nint statement, int field, long value);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_text(nint statement, int field, byte[] value, int bytes, nint destroy);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_bind_blob(nint statement, int field, byte[] value, int bytes, nint destroy);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_step(nint statement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_finalize(nint statement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_reset(nint statement);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern long sqlite3_column_int64(nint statement, int column);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint sqlite3_column_text(nint statement, int column);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern nint sqlite3_column_blob(nint statement, int column);
    [DllImport(Library, CallingConvention = CallingConvention.Cdecl)]
    private static extern int sqlite3_column_bytes(nint statement, int column);

    private nint database;
    internal HistoryDatabase(string path, bool write = false, bool interactive = false)
    {
        try
        {
            // READONLY, or READWRITE | CREATE. No URI interpretation.
            Expect(sqlite3_open_v2(path, out database, write ? 6 : 1, 0));
            Execute("PRAGMA trusted_schema=OFF");
            Execute(interactive ? "PRAGMA busy_timeout=40" : "PRAGMA busy_timeout=1500");
            Execute("PRAGMA cache_size=-2048");
            Execute("PRAGMA mmap_size=0");
            Execute("PRAGMA temp_store=MEMORY");
            if (write) Execute("PRAGMA secure_delete=ON");
        }
        catch { Dispose(); throw; }
    }

    private static IOException Failure(int code) => (code & 255) is 5 or 6
        ? new HistoryBusyException(code) : new IOException($"History index error {code}.");

    private static void Expect(int code)
    {
        if (code != Ok) throw Failure(code);
    }

    internal Statement Prepare(string sql) => new(database, sql);
    internal void Execute(string sql, params object[] values)
    {
        using var statement = Prepare(sql);
        statement.Execute(values);
    }

    internal sealed class Statement : IDisposable
    {
        private nint statement;
        internal Statement(nint database, string sql) => Expect(sqlite3_prepare_v2(database, sql, -1, out statement, 0));
        internal void Bind(params object[] values)
        {
            Expect(sqlite3_reset(statement));
            for (int i = 0; i < values.Length; i++)
            {
                int n = i + 1;
                if (values[i] is string text)
                {
                    var utf8 = Encoding.UTF8.GetBytes(text + "\0");
                    Expect(sqlite3_bind_text(statement, n, utf8, utf8.Length - 1, -1));
                }
                else if (values[i] is byte[] bytes)
                    Expect(sqlite3_bind_blob(statement, n, bytes, bytes.Length, -1));
                else Expect(sqlite3_bind_int64(statement, n, Convert.ToInt64(values[i])));
            }
        }
        internal bool Read() => sqlite3_step(statement) switch
        {
            Row => true, Done => false, var code => throw Failure(code)
        };
        internal void Execute(params object[] values)
        {
            Bind(values);
            while (Read()) { }
        }
        internal long Number(int index) => sqlite3_column_int64(statement, index);
        internal string Text(int index) => Marshal.PtrToStringUTF8(sqlite3_column_text(statement, index)) ?? "";
        internal byte[] Bytes(int index)
        {
            var pointer = sqlite3_column_blob(statement, index);
            var size = sqlite3_column_bytes(statement, index);
            if (pointer == 0 || size is <= 0 or > 8 * 1024 * 1024) throw new InvalidDataException();
            var result = new byte[size];
            Marshal.Copy(pointer, result, 0, size);
            return result;
        }
        public void Dispose()
        {
            if (statement != 0) sqlite3_finalize(statement);
            statement = 0;
        }
    }

    public void Dispose()
    {
        if (database != 0) sqlite3_close_v2(database);
        database = 0;
    }
}
