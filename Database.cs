using System.Runtime.InteropServices;

namespace SmfClaw;

public sealed class DatabaseException(int code, string message) : IOException(message)
{
    /// <summary>SQLITE_CORRUPT or SQLITE_NOTADB.</summary>
    public bool Damaged => code is 11 or 26;
}

/// <summary>The few SQLite calls needed here, made to the copy that comes with the system, so no package is required.</summary>
public sealed class Database : IDisposable
{
    private readonly IntPtr _db;

    static Database() => NativeLibrary.SetDllImportResolver(typeof(Database).Assembly, (name, _, _) =>
    {
        if (name != Lib) return IntPtr.Zero;
        string[] files = OperatingSystem.IsWindows() ? [Path.Combine(Environment.SystemDirectory, "winsqlite3.dll")]
            : OperatingSystem.IsMacOS() ? ["/usr/lib/libsqlite3.dylib"] : ["libsqlite3.so.0", "libsqlite3.so"];
        foreach (var file in files)
            if (NativeLibrary.TryLoad(file, out var handle)) return handle;
        return IntPtr.Zero;
    });

    /// <summary>Opens the file, creating it when missing.</summary>
    public Database(string path)
    {
        try
        {
            const int readWrite = 2, create = 4;
            var code = sqlite3_open_v2(path, out _db, readWrite | create, IntPtr.Zero);
            if (code != 0)
            {
                var error = Error(code);
                Dispose();
                throw error;
            }
            sqlite3_busy_timeout(_db, 30_000); // another SmfClaw may be writing
        }
        catch (DllNotFoundException) { throw new IOException("SQLite was not found on this computer; install it (package libsqlite3-0 or sqlite-libs)"); }
    }

    /// <summary>Runs one statement and returns its rows, every value as text. Values may be text or whole numbers.</summary>
    public List<string[]> Run(string sql, params object[] values)
    {
        Check(sqlite3_prepare_v2(_db, sql, -1, out var statement, IntPtr.Zero));
        try
        {
            for (var i = 0; i < values.Length; i++)
                Check(values[i] is string text ? sqlite3_bind_text(statement, i + 1, text, -1, Copy)
                    : sqlite3_bind_int64(statement, i + 1, Convert.ToInt64(values[i])));
            List<string[]> rows = [];
            while (true)
            {
                const int row = 100, done = 101;
                var code = sqlite3_step(statement);
                if (code == done) return rows;
                if (code != row) throw Error(code);
                rows.Add(Enumerable.Range(0, sqlite3_column_count(statement))
                    .Select(c => Marshal.PtrToStringUTF8(sqlite3_column_text(statement, c)) ?? "").ToArray());
            }
        }
        finally { sqlite3_finalize(statement); }
    }

    public void Dispose() => sqlite3_close_v2(_db); // undoes a transaction that was not committed

    private void Check(int code)
    {
        if (code != 0) throw Error(code);
    }

    private DatabaseException Error(int code) => new(code & 0xff, $"{Library.FileName}: {Marshal.PtrToStringUTF8(sqlite3_errmsg(_db))}");

    private const string Lib = "sqlite3";
    private static readonly IntPtr Copy = -1; // SQLITE_TRANSIENT

    [DllImport(Lib)] private static extern int sqlite3_open_v2([MarshalAs(UnmanagedType.LPUTF8Str)] string path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(Lib)] private static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(Lib)] private static extern int sqlite3_busy_timeout(IntPtr db, int milliseconds);
    [DllImport(Lib)] private static extern IntPtr sqlite3_errmsg(IntPtr db);
    [DllImport(Lib)] private static extern int sqlite3_prepare_v2(IntPtr db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int bytes, out IntPtr statement, IntPtr tail);
    [DllImport(Lib)] private static extern int sqlite3_bind_text(IntPtr statement, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int bytes, IntPtr destructor);
    [DllImport(Lib)] private static extern int sqlite3_bind_int64(IntPtr statement, int index, long value);
    [DllImport(Lib)] private static extern int sqlite3_step(IntPtr statement);
    [DllImport(Lib)] private static extern int sqlite3_column_count(IntPtr statement);
    [DllImport(Lib)] private static extern IntPtr sqlite3_column_text(IntPtr statement, int column);
    [DllImport(Lib)] private static extern int sqlite3_finalize(IntPtr statement);
}
