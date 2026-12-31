using System.Runtime.InteropServices;
using System.Text.Json;

namespace CloudDrivePlayer.Core;

public sealed class LibraryStore
{
    private const int Ok = 0;
    private const int Row = 100;
    private const int Done = 101;
    private const int OpenReadWrite = 0x00000002;
    private const int OpenCreate = 0x00000004;
    private const int OpenFullMutex = 0x00010000;
    private static readonly IntPtr Transient = new(-1);
    private static readonly JsonSerializerOptions JsonOptions = new();
    private readonly string path;
    private readonly SemaphoreSlim gate = new(1, 1);

    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_open16", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int Open(string filename, out IntPtr database);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_close_v2")]
    private static extern int Close(IntPtr database);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_busy_timeout")]
    private static extern int BusyTimeout(IntPtr database, int milliseconds);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_prepare16_v2", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int Prepare(IntPtr database, [MarshalAs(UnmanagedType.LPWStr)] string sql, int bytes, out IntPtr statement, IntPtr tail);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_bind_text16")]
    private static extern int BindText(IntPtr statement, int index, [MarshalAs(UnmanagedType.LPWStr)] string value, int bytes, IntPtr destructor);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_step")]
    private static extern int Step(IntPtr statement);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_reset")]
    private static extern int Reset(IntPtr statement);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_clear_bindings")]
    private static extern int ClearBindings(IntPtr statement);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_finalize")]
    private static extern int FinalizeStatement(IntPtr statement);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_text16")]
    private static extern IntPtr ColumnText(IntPtr statement, int index);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_column_int")]
    private static extern int ColumnInt(IntPtr statement, int index);
    [DllImport("winsqlite3.dll", CallingConvention = CallingConvention.Cdecl, EntryPoint = "sqlite3_errmsg16")]
    private static extern IntPtr ErrorMessage(IntPtr database);

    public LibraryStore(string path) => this.path = path;

    public async Task<IReadOnlyList<Track>> LoadAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(path)) return Array.Empty<Track>();
            using var database = OpenDatabase();
            using var statement = PrepareStatement(database.Handle, "SELECT track_json FROM tracks ORDER BY title COLLATE NOCASE;");
            var tracks = new List<Track>();
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var result = Step(statement.Handle);
                if (result == Done) break;
                Ensure(result, database.Handle);
                var json = Marshal.PtrToStringUni(ColumnText(statement.Handle, 0)) ?? throw new InvalidDataException("曲库记录为空。");
                tracks.Add(JsonSerializer.Deserialize<Track>(json, JsonOptions) ?? throw new InvalidDataException("曲库记录无法解析。"));
            }
            return tracks;
        }
        finally { gate.Release(); }
    }

    public async Task SaveAsync(IEnumerable<Track> tracks, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
            using var database = OpenDatabase();
            Execute(database.Handle, "BEGIN IMMEDIATE;");
            try
            {
                Execute(database.Handle, "DELETE FROM tracks;");
                using var statement = PrepareStatement(database.Handle, "INSERT INTO tracks(track_id, title, artist, album, track_json) VALUES(?1, ?2, ?3, ?4, ?5);");
                foreach (var track in tracks)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    Bind(statement.Handle, 1, track.Id, database.Handle);
                    Bind(statement.Handle, 2, track.Title, database.Handle);
                    Bind(statement.Handle, 3, track.Artist, database.Handle);
                    Bind(statement.Handle, 4, track.Album, database.Handle);
                    Bind(statement.Handle, 5, JsonSerializer.Serialize(track, JsonOptions), database.Handle);
                    Ensure(Step(statement.Handle), database.Handle);
                    Ensure(Reset(statement.Handle), database.Handle);
                    Ensure(ClearBindings(statement.Handle), database.Handle);
                }
                Execute(database.Handle, "COMMIT;");
            }
            catch
            {
                try { Execute(database.Handle, "ROLLBACK;"); } catch { }
                throw;
            }
        }
        finally { gate.Release(); }
    }

    public async Task CheckpointAsync(CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(path)) return;
            using var database = OpenDatabase();
            using var checkpoint = PrepareStatement(database.Handle, "PRAGMA wal_checkpoint(TRUNCATE);");
            var result = Step(checkpoint.Handle);
            Ensure(result, database.Handle);
            if (result != Row || ColumnInt(checkpoint.Handle, 0) != 0) throw new IOException("SQLite WAL checkpoint was busy; catalog migration was not started.");
        }
        finally { gate.Release(); }
    }

    private DatabaseHandle OpenDatabase()
    {
        var result = Open(path, out var database);
        if (result != Ok) throw CreateException(database, "无法打开 SQLite 曲库");
        var handle = new DatabaseHandle(database);
        BusyTimeout(database, 5000);
        Execute(database, "PRAGMA journal_mode=WAL;");
        Execute(database, "PRAGMA synchronous=FULL;");
        Execute(database, "CREATE TABLE IF NOT EXISTS tracks(track_id TEXT PRIMARY KEY, title TEXT NOT NULL, artist TEXT NOT NULL, album TEXT NOT NULL, track_json TEXT NOT NULL);");
        return handle;
    }

    private static StatementHandle PrepareStatement(IntPtr database, string sql)
    {
        Ensure(Prepare(database, sql, -1, out var statement, IntPtr.Zero), database);
        return new StatementHandle(statement);
    }

    private static void Bind(IntPtr statement, int index, string value, IntPtr database) => Ensure(BindText(statement, index, value, -1, Transient), database);

    private static void Execute(IntPtr database, string sql)
    {
        using var statement = PrepareStatement(database, sql);
        while (true)
        {
            var result = Step(statement.Handle);
            if (result == Done) return;
            if (result != Row) Ensure(result, database);
        }
    }

    private static void Ensure(int result, IntPtr database)
    {
        if (result is not (Ok or Row or Done)) throw CreateException(database, "SQLite 操作失败");
    }

    private static InvalidDataException CreateException(IntPtr database, string message)
    {
        var detail = database == IntPtr.Zero ? "winsqlite3.dll 不可用。" : Marshal.PtrToStringUni(ErrorMessage(database));
        return new InvalidDataException(message + "：" + detail);
    }

    private sealed class DatabaseHandle(IntPtr handle) : IDisposable
    {
        public IntPtr Handle { get; } = handle;
        public void Dispose() { if (Handle != IntPtr.Zero) Close(Handle); }
    }

    private sealed class StatementHandle(IntPtr handle) : IDisposable
    {
        public IntPtr Handle { get; } = handle;
        public void Dispose() { if (Handle != IntPtr.Zero) FinalizeStatement(Handle); }
    }
}
