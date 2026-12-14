using Microsoft.Data.Sqlite;

namespace AgentsToTabs.Core.Storage;

/// <summary>
/// Small transactional local database (SQLite, WAL) with a single serialized write path.
/// Entities are JSON documents keyed by kind and id, partitioned by account. High-volume
/// records (changes, blobs, revisions, events, usage) have their own tables.
/// </summary>
public sealed class Db : IDisposable
{
    public const int SchemaVersion = 3;
    private readonly SqliteConnection _conn;
    private readonly Lock _gate = new();
    public string FilePath { get; }
    public bool ReadOnlyRecovery { get; private set; }

    public Db(string path)
    {
        FilePath = path;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        _conn = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = path,
            Mode = SqliteOpenMode.ReadWriteCreate,
            Cache = SqliteCacheMode.Private,
            Pooling = false,
        }.ToString());
        _conn.Open();
        Exec("PRAGMA journal_mode=WAL; PRAGMA synchronous=FULL; PRAGMA foreign_keys=ON; PRAGMA busy_timeout=5000;");
        if (!IntegrityOk())
        {
            ReadOnlyRecovery = true;
            return;
        }
        Migrate();
    }

    public bool IntegrityOk()
    {
        try { return (string?)Scalar("PRAGMA quick_check;") == "ok"; }
        catch { return false; }
    }

    private void Migrate()
    {
        var v = Convert.ToInt32(Scalar("PRAGMA user_version;"));
        if (v > SchemaVersion)
            throw new InvalidOperationException($"Database schema {v} is newer than this app ({SchemaVersion}). Refusing to downgrade.");
        if (v == SchemaVersion) return;
        // Bounded local backup before migrating an existing database.
        if (v > 0) Backup($"pre-migrate-{v}");
        InTransaction(() =>
        {
            if (v < 1)
            {
                Exec("""
                    CREATE TABLE docs(kind TEXT NOT NULL, id TEXT NOT NULL, account_id TEXT, json TEXT NOT NULL,
                        updated INTEGER NOT NULL, PRIMARY KEY(kind, id));
                    CREATE INDEX docs_account ON docs(kind, account_id);
                    CREATE TABLE changes(id INTEGER PRIMARY KEY AUTOINCREMENT, project_id TEXT NOT NULL, account_id TEXT NOT NULL,
                        owner_gen INTEGER NOT NULL, at INTEGER NOT NULL, path TEXT NOT NULL, old_path TEXT, old_hash TEXT, new_hash TEXT,
                        size INTEGER, kind TEXT NOT NULL, attribution TEXT NOT NULL, mission_id TEXT, run_id TEXT, prompt_id TEXT,
                        evidence TEXT, added INTEGER, removed INTEGER, reviewed INTEGER DEFAULT 0, note TEXT, expires INTEGER NOT NULL);
                    CREATE INDEX changes_project ON changes(project_id, id);
                    CREATE INDEX changes_mission ON changes(mission_id, id);
                    CREATE INDEX changes_expires ON changes(expires);
                    CREATE TABLE blobs(account_id TEXT NOT NULL, hash TEXT NOT NULL, size INTEGER NOT NULL, stored INTEGER NOT NULL,
                        created INTEGER NOT NULL, expires INTEGER NOT NULL, protected INTEGER DEFAULT 0, PRIMARY KEY(account_id, hash));
                    CREATE TABLE draft_revs(id INTEGER PRIMARY KEY AUTOINCREMENT, draft_id TEXT NOT NULL, account_id TEXT NOT NULL,
                        rev INTEGER NOT NULL, text TEXT NOT NULL, at INTEGER NOT NULL, deliberate INTEGER NOT NULL, expires INTEGER NOT NULL);
                    CREATE INDEX draft_revs_draft ON draft_revs(draft_id, rev);
                    CREATE TABLE usage_obs(id INTEGER PRIMARY KEY AUTOINCREMENT, account_id TEXT NOT NULL, at INTEGER NOT NULL, json TEXT NOT NULL);
                    CREATE INDEX usage_account ON usage_obs(account_id, at);
                    CREATE TABLE events(id INTEGER PRIMARY KEY AUTOINCREMENT, at INTEGER NOT NULL, account_id TEXT, mission_id TEXT,
                        run_id TEXT, kind TEXT NOT NULL, json TEXT NOT NULL, expires INTEGER NOT NULL);
                    CREATE INDEX events_mission ON events(mission_id, id);
                    """);
            }
            if (v < 2)
            {
                Exec("""
                    CREATE TABLE journal(id TEXT PRIMARY KEY, kind TEXT NOT NULL, state TEXT NOT NULL, json TEXT NOT NULL, updated INTEGER NOT NULL);
                    """);
            }
            if (v < 3)
            {
                Exec("""
                    CREATE TABLE manifests(project_id TEXT NOT NULL, rel_path TEXT NOT NULL, hash TEXT, size INTEGER, mtime INTEGER,
                        PRIMARY KEY(project_id, rel_path));
                    """);
            }
            Exec($"PRAGMA user_version={SchemaVersion};");
        });
    }

    public string Backup(string label)
    {
        var dir = Path.Combine(Path.GetDirectoryName(FilePath)!, "backups");
        Directory.CreateDirectory(dir);
        var target = Path.Combine(dir, $"{DateTime.UtcNow:yyyyMMddHHmmss}-{label}.db");
        lock (_gate)
        {
            using var dest = new SqliteConnection($"Data Source={target};Pooling=False");
            dest.Open();
            _conn.BackupDatabase(dest);
        }
        // Keep at most five backups.
        foreach (var old in new DirectoryInfo(dir).GetFiles("*.db").OrderByDescending(f => f.Name).Skip(5))
            old.Delete();
        return target;
    }

    public void InTransaction(Action body)
    {
        lock (_gate)
        {
            using var tx = _conn.BeginTransaction();
            _tx = tx;
            try
            {
                body();
                tx.Commit();
            }
            catch
            {
                tx.Rollback();
                throw;
            }
            finally
            {
                _tx = null;
            }
        }
    }

    private SqliteTransaction? _tx;

    private SqliteCommand Cmd(string sql, params (string, object?)[] args)
    {
        var c = _conn.CreateCommand();
        c.CommandText = sql;
        c.Transaction = _tx;
        foreach (var (n, val) in args) c.Parameters.AddWithValue(n, val ?? DBNull.Value);
        return c;
    }

    public int Exec(string sql, params (string, object?)[] args)
    {
        EnsureWritable(sql);
        lock (_gate)
        {
            using var c = Cmd(sql, args);
            return c.ExecuteNonQuery();
        }
    }

    public object? Scalar(string sql, params (string, object?)[] args)
    {
        lock (_gate)
        {
            using var c = Cmd(sql, args);
            return c.ExecuteScalar();
        }
    }

    public List<T> Query<T>(string sql, Func<SqliteDataReader, T> map, params (string, object?)[] args)
    {
        lock (_gate)
        {
            using var c = Cmd(sql, args);
            using var r = c.ExecuteReader();
            var list = new List<T>();
            while (r.Read()) list.Add(map(r));
            return list;
        }
    }

    private void EnsureWritable(string sql)
    {
        if (ReadOnlyRecovery && !sql.TrimStart().StartsWith("PRAGMA", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Database is in read-only recovery mode.");
    }

    // ---- Document store ----

    public void Put<T>(string kind, string id, string? accountId, T doc) =>
        Exec("INSERT INTO docs(kind,id,account_id,json,updated) VALUES($k,$i,$a,$j,$u) " +
             "ON CONFLICT(kind,id) DO UPDATE SET account_id=$a, json=$j, updated=$u",
            ("$k", kind), ("$i", id), ("$a", accountId), ("$j", Json.Serialize(doc)), ("$u", DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));

    public T? Get<T>(string kind, string id) where T : class
    {
        var json = (string?)Scalar("SELECT json FROM docs WHERE kind=$k AND id=$i", ("$k", kind), ("$i", id));
        return json is null ? null : Json.Deserialize<T>(json);
    }

    public List<T> All<T>(string kind, string? accountId = null) =>
        accountId is null
            ? Query("SELECT json FROM docs WHERE kind=$k", r => Json.Deserialize<T>(r.GetString(0))!, ("$k", kind))
            : Query("SELECT json FROM docs WHERE kind=$k AND account_id=$a", r => Json.Deserialize<T>(r.GetString(0))!, ("$k", kind), ("$a", accountId));

    public void Delete(string kind, string id) =>
        Exec("DELETE FROM docs WHERE kind=$k AND id=$i", ("$k", kind), ("$i", id));

    public long FileBytes()
    {
        long total = 0;
        foreach (var suffix in new[] { "", "-wal", "-shm" })
        {
            var f = new FileInfo(FilePath + suffix);
            if (f.Exists) total += f.Length;
        }
        return total;
    }

    public void Checkpoint() => Exec("PRAGMA wal_checkpoint(TRUNCATE);");

    public void Dispose()
    {
        lock (_gate) _conn.Dispose();
    }
}
