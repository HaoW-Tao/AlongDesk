using System.Runtime.InteropServices;

namespace AlongDesk;

internal static partial class RecordingArtifacts
{
    // Use the OS SQLite library directly. Each prepared insert is reused for the entire timeline.
    private sealed class Index : IDisposable
    {
        private const string Library = "winsqlite3.dll";
        private readonly nint _db;
        [DllImport(Library)] private static extern int sqlite3_open([MarshalAs(UnmanagedType.LPUTF8Str)] string file, out nint db);
        [DllImport(Library)] private static extern int sqlite3_close(nint db);
        [DllImport(Library)] private static extern nint sqlite3_errmsg(nint db);
        [DllImport(Library)] private static extern int sqlite3_exec(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, nint callback, nint arg, nint error);
        [DllImport(Library)] private static extern int sqlite3_prepare_v2(nint db, [MarshalAs(UnmanagedType.LPUTF8Str)] string sql, int length, out nint statement, nint tail);
        [DllImport(Library)] private static extern int sqlite3_finalize(nint statement);
        [DllImport(Library)] private static extern int sqlite3_bind_int64(nint statement, int index, long value);
        [DllImport(Library)] private static extern int sqlite3_bind_null(nint statement, int index);
        [DllImport(Library)] private static extern int sqlite3_bind_text(nint statement, int index, [MarshalAs(UnmanagedType.LPUTF8Str)] string value, int length, nint destructor);
        [DllImport(Library)] private static extern int sqlite3_step(nint statement);
        [DllImport(Library)] private static extern int sqlite3_reset(nint statement);
        [DllImport(Library)] private static extern long sqlite3_column_int64(nint statement, int index);

        public Index(string file)
        {
            int result = sqlite3_open(file, out _db);
            try { Check(result); }
            catch { Dispose(); throw; }
        }

        public void Dispose() => sqlite3_close(_db);
        private void Check(int result, int expected = 0)
        {
            if (result != expected)
                throw new InvalidDataException($"SQLite {result}: {Marshal.PtrToStringUTF8(sqlite3_errmsg(_db))}");
        }

        public void Begin() => Check(sqlite3_exec(_db, """
            BEGIN;
            CREATE TABLE frames(frame_id INTEGER PRIMARY KEY, pts_ns INTEGER, capture_ns INTEGER,
                repeat INTEGER, event_start INTEGER, event_end INTEGER, dx INTEGER, dy INTEGER, label TEXT);
            CREATE TABLE events(id INTEGER PRIMARY KEY, frame_id INTEGER, t_ns INTEGER, source TEXT, action TEXT,
                key TEXT, button TEXT, pressed INTEGER, x INTEGER, y INTEGER, dx INTEGER, dy INTEGER, delta INTEGER, raw TEXT);
            """, 0, 0, 0));

        public void Commit(long frames, long events)
        {
            Check(sqlite3_exec(_db, "CREATE INDEX event_frame ON events(frame_id,id); COMMIT;", 0, 0, 0));
            using var counts = new Statement(this, "SELECT (SELECT count(*) FROM frames), (SELECT count(*) FROM events INDEXED BY event_frame)");
            counts.Verify(frames, events);
        }

        public sealed class Statement : IDisposable
        {
            private readonly Index _index;
            private readonly nint _statement;
            public Statement(Index index, string sql)
            {
                _index = index;
                index.Check(sqlite3_prepare_v2(index._db, sql, -1, out _statement, 0));
            }

            public void Insert(params object?[] values)
            {
                for (int i = 0; i < values.Length; i++)
                {
                    _index.Check(values[i] switch
                    {
                        null => sqlite3_bind_null(_statement, i + 1),
                        string text => sqlite3_bind_text(_statement, i + 1, text, -1, -1), // SQLITE_TRANSIENT
                        var number => sqlite3_bind_int64(_statement, i + 1, Convert.ToInt64(number))
                    });
                }
                _index.Check(sqlite3_step(_statement), 101); // SQLITE_DONE
                _index.Check(sqlite3_reset(_statement));
            }

            public void Verify(long frames, long events)
            {
                _index.Check(sqlite3_step(_statement), 100); // SQLITE_ROW
                if (sqlite3_column_int64(_statement, 0) != frames || sqlite3_column_int64(_statement, 1) != events)
                    throw new InvalidDataException("Recording index count mismatch.");
            }

            public void Dispose() => sqlite3_finalize(_statement);
        }
    }
}
