using Microsoft.Data.Sqlite;

namespace QQDataOptimizer.Services;

/// <summary>哈希缓存数据库（SQLite）。与 Python 版 hash_cache 表结构一致。</summary>
public sealed class HashCacheDb : IDisposable
{
    private readonly SqliteConnection _conn;
    public string DbPath { get; }

    public HashCacheDb(string dbPath, bool rebuild = false)
    {
        DbPath = dbPath;
        _conn = new SqliteConnection($"Data Source={dbPath};Default Timeout=5;");
        _conn.Open();
        using (var pragma = _conn.CreateCommand())
        {
            pragma.CommandText = "PRAGMA journal_mode=WAL; PRAGMA synchronous=NORMAL;";
            pragma.ExecuteNonQuery();
        }
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            CREATE TABLE IF NOT EXISTS hash_cache (
                path TEXT PRIMARY KEY,
                size INTEGER,
                mtime REAL,
                md5 TEXT,
                scanned_at REAL
            );
            """;
        cmd.ExecuteNonQuery();
        using (var ops = _conn.CreateCommand())
        {
            ops.CommandText = """
                CREATE TABLE IF NOT EXISTS ops_log (
                    ts REAL, action TEXT, mode TEXT, detail TEXT
                );
                """;
            ops.ExecuteNonQuery();
        }
        using (var ds = _conn.CreateCommand())
        {
            ds.CommandText = """
                CREATE TABLE IF NOT EXISTS data_sources (
                    scope TEXT PRIMARY KEY,
                    root TEXT,
                    scanned_at REAL,
                    files INTEGER,
                    size INTEGER
                );
                """;
            ds.ExecuteNonQuery();
        }
        if (rebuild)
        {
            using var del = _conn.CreateCommand();
            del.CommandText = "DELETE FROM hash_cache";
            del.ExecuteNonQuery();
        }
    }

    public record CachedHash(long Size, double Mtime, string Md5);

    public Dictionary<string, CachedHash> LoadAll()
    {
        var result = new Dictionary<string, CachedHash>(StringComparer.OrdinalIgnoreCase);
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT path, size, mtime, md5 FROM hash_cache";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result[reader.GetString(0)] = new CachedHash(
                reader.GetInt64(1), reader.GetDouble(2), reader.GetString(3));
        }
        return result;
    }

    public void UpdateBatch(IEnumerable<(string Path, long Size, double Mtime, string Md5)> rows)
    {
        using var tx = _conn.BeginTransaction();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            INSERT OR REPLACE INTO hash_cache (path, size, mtime, md5, scanned_at)
            VALUES ($p, $s, $m, $h, $t)
            """;
        var p = cmd.Parameters.Add("$p", SqliteType.Text);
        var s = cmd.Parameters.Add("$s", SqliteType.Integer);
        var m = cmd.Parameters.Add("$m", SqliteType.Real);
        var h = cmd.Parameters.Add("$h", SqliteType.Text);
        var t = cmd.Parameters.Add("$t", SqliteType.Real);
        var now = DateTime.UtcNow.Subtract(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds;
        foreach (var (path, size, mtime, md5) in rows)
        {
            p.Value = path;
            s.Value = size;
            m.Value = mtime;
            h.Value = md5;
            t.Value = now;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    public void UpdateMtime(string path, long size, double mtime)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "UPDATE hash_cache SET size=$s, mtime=$m WHERE path=$p";
        cmd.Parameters.AddWithValue("$p", path);
        cmd.Parameters.AddWithValue("$s", size);
        cmd.Parameters.AddWithValue("$m", mtime);
        cmd.ExecuteNonQuery();
    }

    /// <summary>批量更新缓存 mtime（单事务，硬链接执行后大量更新时避免逐条自动提交）。</summary>
    public void UpdateMtimeBatch(IEnumerable<(string Path, long Size, double Mtime)> rows)
    {
        using var tx = _conn.BeginTransaction();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "UPDATE hash_cache SET size=$s, mtime=$m WHERE path=$p";
        var p = cmd.Parameters.Add("$p", SqliteType.Text);
        var s = cmd.Parameters.Add("$s", SqliteType.Integer);
        var m = cmd.Parameters.Add("$m", SqliteType.Real);
        foreach (var (path, size, mtime) in rows)
        {
            p.Value = path;
            s.Value = size;
            m.Value = mtime;
            cmd.ExecuteNonQuery();
        }
        tx.Commit();
    }

    /// <summary>记录操作历史（与 Python 版 ops_log 表结构一致）。</summary>
    public void LogOps(string action, string mode, string detail)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "INSERT INTO ops_log (ts, action, mode, detail) VALUES ($t, $a, $m, $d)";
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.Subtract(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds);
        cmd.Parameters.AddWithValue("$a", action);
        cmd.Parameters.AddWithValue("$m", mode);
        cmd.Parameters.AddWithValue("$d", detail);
        cmd.ExecuteNonQuery();
    }

    public record OpsEntry(DateTime Time, string Action, string Mode, string Detail);

    public record DataSourceRow(string Scope, string Root, DateTime ScannedAt, long Files, long Size);

    /// <summary>写入/更新数据源扫描状态（scanned_at=now）。</summary>
    public void UpsertDataSource(string scope, string root, long files, long size)
    {
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = """
            INSERT INTO data_sources (scope, root, scanned_at, files, size)
            VALUES ($s, $r, $t, $f, $z)
            ON CONFLICT(scope) DO UPDATE SET
                root=$r, scanned_at=$t, files=$f, size=$z
            """;
        cmd.Parameters.AddWithValue("$s", scope);
        cmd.Parameters.AddWithValue("$r", root);
        cmd.Parameters.AddWithValue("$t", DateTime.UtcNow.Subtract(new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc)).TotalSeconds);
        cmd.Parameters.AddWithValue("$f", files);
        cmd.Parameters.AddWithValue("$z", size);
        cmd.ExecuteNonQuery();
    }

    /// <summary>读取全部数据源状态。</summary>
    public Dictionary<string, DataSourceRow> LoadDataSources()
    {
        var result = new Dictionary<string, DataSourceRow>(StringComparer.OrdinalIgnoreCase);
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT scope, root, scanned_at, files, size FROM data_sources";
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            result[reader.GetString(0)] = new DataSourceRow(
                reader.GetString(0), reader.GetString(1),
                new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(reader.GetDouble(2)).ToLocalTime(),
                reader.GetInt64(3), reader.GetInt64(4));
        }
        return result;
    }

    /// <summary>修剪孤儿缓存：删除路径不在 existing 集合中的 hash_cache 记录。返回删除条数。</summary>
    public int PruneMissing(IReadOnlyCollection<string> existing)
    {
        var set = existing as HashSet<string>
            ?? new HashSet<string>(existing, StringComparer.OrdinalIgnoreCase);

        var toDelete = new List<string>();
        using (var cmd = _conn.CreateCommand())
        {
            cmd.CommandText = "SELECT path FROM hash_cache";
            using var reader = cmd.ExecuteReader();
            while (reader.Read())
            {
                var p = reader.GetString(0);
                if (!set.Contains(p))
                    toDelete.Add(p);
            }
        }
        if (toDelete.Count == 0)
            return 0;

        // 分批 DELETE ... IN（每批 1000，避免参数过多）
        for (var i = 0; i < toDelete.Count; i += 1000)
        {
            var batch = toDelete.Skip(i).Take(1000).ToList();
            using var del = _conn.CreateCommand();
            var placeholders = string.Join(",", batch.Select((_, j) => $"$p{j}"));
            del.CommandText = $"DELETE FROM hash_cache WHERE path IN ({placeholders})";
            for (var j = 0; j < batch.Count; j++)
                del.Parameters.AddWithValue($"$p{j}", batch[j]);
            del.ExecuteNonQuery();
        }
        return toDelete.Count;
    }

    /// <summary>哈希缓存与操作历史条数统计。</summary>
    public (int HashCount, int OpsCount) GetStats()
    {
        var hash = 0;
        var ops = 0;
        using (var cmd = _conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM hash_cache";
            hash = Convert.ToInt32(cmd.ExecuteScalar());
        }
        using (var cmd = _conn.CreateCommand())
        {
            cmd.CommandText = "SELECT COUNT(*) FROM ops_log";
            ops = Convert.ToInt32(cmd.ExecuteScalar());
        }
        return (hash, ops);
    }

    /// <summary>读取最近的操作历史（按时间倒序）。</summary>
    public List<OpsEntry> LoadOps(int limit = 50)
    {
        var result = new List<OpsEntry>();
        using var cmd = _conn.CreateCommand();
        cmd.CommandText = "SELECT ts, action, mode, detail FROM ops_log ORDER BY ts DESC LIMIT $l";
        cmd.Parameters.AddWithValue("$l", limit);
        using var reader = cmd.ExecuteReader();
        while (reader.Read())
        {
            var ts = reader.GetDouble(0);
            var dt = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(ts).ToLocalTime();
            result.Add(new OpsEntry(dt, reader.GetString(1), reader.GetString(2), reader.GetString(3)));
        }
        return result;
    }

    public void Dispose() => _conn.Dispose();
}
