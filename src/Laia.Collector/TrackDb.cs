using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace Laia.Collector;

/// <summary>
/// The tracks database (one SQLite file): which adsb.lol days have been collected, and for each airport and day its
/// tracks (gzipped, see TrackStore) and how many landings faced which way. Looked up by airport and day.
/// </summary>
public sealed class TrackDb
{
    private readonly string _path;
    private readonly string _cs;
    private readonly object _write = new();

    public sealed record AirportDay(string Day, int Tracks, Dictionary<int, int> Landings);
    public sealed record Row(string Icao, int Tracks, Dictionary<int, int> Landings, byte[] Data);

    public TrackDb(string path)
    {
        _path = path;
        _cs = new SqliteConnectionStringBuilder { DataSource = path, Pooling = true }.ToString();
        using var c = Open();
        Exec(c, "PRAGMA auto_vacuum=INCREMENTAL;");   // only takes effect on a new file: space freed by old days is given back
        Exec(c, "PRAGMA journal_mode=WAL;");
        Exec(c, """
            CREATE TABLE IF NOT EXISTS days(day TEXT PRIMARY KEY, done_utc TEXT NOT NULL, aircraft INTEGER NOT NULL, seconds REAL NOT NULL);
            CREATE TABLE IF NOT EXISTS airport_days(icao TEXT NOT NULL, day TEXT NOT NULL, tracks INTEGER NOT NULL, landings TEXT NOT NULL, bytes INTEGER NOT NULL, PRIMARY KEY(icao, day));
            CREATE INDEX IF NOT EXISTS airport_days_day ON airport_days(day);
            CREATE TABLE IF NOT EXISTS tracks(icao TEXT NOT NULL, day TEXT NOT NULL, data BLOB NOT NULL, PRIMARY KEY(icao, day));
            CREATE INDEX IF NOT EXISTS tracks_day ON tracks(day);
            CREATE TABLE IF NOT EXISTS legs(day TEXT PRIMARY KEY, flights INTEGER NOT NULL, data BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS paths(day TEXT PRIMARY KEY, flights INTEGER NOT NULL, data BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS pairs(id INTEGER PRIMARY KEY, built_utc TEXT NOT NULL, routes INTEGER NOT NULL, days TEXT NOT NULL, data BLOB NOT NULL);
            CREATE TABLE IF NOT EXISTS geom_days(day TEXT PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS deps(day TEXT NOT NULL, icao TEXT NOT NULL, n INTEGER NOT NULL, data BLOB NOT NULL, PRIMARY KEY(day, icao));
            CREATE TABLE IF NOT EXISTS dep_days(day TEXT PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS longs(day TEXT NOT NULL, icao TEXT NOT NULL, n INTEGER NOT NULL, data BLOB NOT NULL, PRIMARY KEY(day, icao));
            CREATE TABLE IF NOT EXISTS long_days(day TEXT PRIMARY KEY);
            """);
    }

    private SqliteConnection Open() { var c = new SqliteConnection(_cs); c.Open(); return c; }
    private static void Exec(SqliteConnection c, string sql) { using var cmd = c.CreateCommand(); cmd.CommandText = sql; cmd.ExecuteNonQuery(); }

    /// <summary>Saves a day's departures to 100 nm (with where they went) for each airport, replacing the day's.</summary>
    public void SaveDeparturesDay(string day, List<Row> rows)
    {
        lock (_write)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            using (var del = c.CreateCommand()) { del.Transaction = tx; del.CommandText = "DELETE FROM deps WHERE day = $d"; del.Parameters.AddWithValue("$d", day); del.ExecuteNonQuery(); }
            foreach (var r in rows)
            {
                using var ins = c.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO deps(day, icao, n, data) VALUES($d, $i, $n, $x)";
                ins.Parameters.AddWithValue("$d", day); ins.Parameters.AddWithValue("$i", r.Icao); ins.Parameters.AddWithValue("$n", r.Tracks); ins.Parameters.AddWithValue("$x", r.Data);
                ins.ExecuteNonQuery();
            }
            using (var dd = c.CreateCommand()) { dd.Transaction = tx; dd.CommandText = "INSERT OR REPLACE INTO dep_days(day) VALUES($d)"; dd.Parameters.AddWithValue("$d", day); dd.ExecuteNonQuery(); }
            tx.Commit();
        }
    }

    /// <summary>Saves a day's arrivals' last 200 nm and departures' first 200 nm for each airport, replacing the day's.</summary>
    public void SaveLongDay(string day, List<Row> rows)
    {
        lock (_write)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            using (var del = c.CreateCommand()) { del.Transaction = tx; del.CommandText = "DELETE FROM longs WHERE day = $d"; del.Parameters.AddWithValue("$d", day); del.ExecuteNonQuery(); }
            foreach (var r in rows)
            {
                using var ins = c.CreateCommand();
                ins.Transaction = tx;
                ins.CommandText = "INSERT INTO longs(day, icao, n, data) VALUES($d, $i, $n, $x)";
                ins.Parameters.AddWithValue("$d", day); ins.Parameters.AddWithValue("$i", r.Icao); ins.Parameters.AddWithValue("$n", r.Tracks); ins.Parameters.AddWithValue("$x", r.Data);
                ins.ExecuteNonQuery();
            }
            using (var dd = c.CreateCommand()) { dd.Transaction = tx; dd.CommandText = "INSERT OR REPLACE INTO long_days(day) VALUES($d)"; dd.Parameters.AddWithValue("$d", day); dd.ExecuteNonQuery(); }
            tx.Commit();
        }
    }

    /// <summary>One day's long tracks for an airport (gzipped JSON), or null.</summary>
    public byte[]? Long(string icao, string day)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT data FROM longs WHERE icao = $i AND day = $d";
        cmd.Parameters.AddWithValue("$i", icao); cmd.Parameters.AddWithValue("$d", day);
        return cmd.ExecuteScalar() as byte[];
    }

    /// <summary>The days whose long tracks are kept.</summary>
    public HashSet<string> LongDays()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT day FROM long_days";
        using var r = cmd.ExecuteReader();
        var res = new HashSet<string>();
        while (r.Read()) res.Add(r.GetString(0));
        return res;
    }

    /// <summary>Keeps the newest <paramref name="keep"/> days of long tracks.</summary>
    public void PruneLong(int keep)
    {
        lock (_write)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM longs WHERE day NOT IN (SELECT day FROM long_days ORDER BY day DESC LIMIT $k); DELETE FROM long_days WHERE day NOT IN (SELECT day FROM long_days ORDER BY day DESC LIMIT $k)";
            cmd.Parameters.AddWithValue("$k", keep);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>One day's departures to 100 nm for an airport (gzipped JSON), or null.</summary>
    public byte[]? Departures(string icao, string day)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT data FROM deps WHERE icao = $i AND day = $d";
        cmd.Parameters.AddWithValue("$i", icao); cmd.Parameters.AddWithValue("$d", day);
        return cmd.ExecuteScalar() as byte[];
    }

    /// <summary>The days whose departures to 100 nm are kept.</summary>
    public HashSet<string> DepartureDays()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT day FROM dep_days";
        using var r = cmd.ExecuteReader();
        var res = new HashSet<string>();
        while (r.Read()) res.Add(r.GetString(0));
        return res;
    }

    /// <summary>Keeps the newest <paramref name="keep"/> days of departures to 100 nm.</summary>
    public void PruneDepartures(int keep)
    {
        lock (_write)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "DELETE FROM deps WHERE day NOT IN (SELECT day FROM dep_days ORDER BY day DESC LIMIT $k); DELETE FROM dep_days WHERE day NOT IN (SELECT day FROM dep_days ORDER BY day DESC LIMIT $k)";
            cmd.Parameters.AddWithValue("$k", keep);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>The days whose tracks keep the GPS heights (collected since 10 Dec).</summary>
    public HashSet<string> GeomDays()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT day FROM geom_days";
        using var r = cmd.ExecuteReader();
        var res = new HashSet<string>();
        while (r.Read()) res.Add(r.GetString(0));
        return res;
    }

    /// <summary>The days collected, newest first.</summary>
    public List<string> Days()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT day FROM days ORDER BY day DESC";
        using var r = cmd.ExecuteReader();
        var res = new List<string>();
        while (r.Read()) res.Add(r.GetString(0));
        return res;
    }

    public int AirportCount()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT COUNT(DISTINCT icao) FROM airport_days";
        return Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    public long SizeBytes()
    {
        long n = 0;
        foreach (var f in new[] { _path, _path + "-wal" }) if (File.Exists(f)) n += new FileInfo(f).Length;
        return n;
    }

    /// <summary>An airport's days, newest first.</summary>
    public List<AirportDay> AirportDays(string icao)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT day, tracks, landings FROM airport_days WHERE icao = $i ORDER BY day DESC";
        cmd.Parameters.AddWithValue("$i", icao);
        using var r = cmd.ExecuteReader();
        var res = new List<AirportDay>();
        while (r.Read())
        {
            Dictionary<int, int> land;
            try { land = JsonSerializer.Deserialize<Dictionary<int, int>>(r.GetString(2)) ?? new(); } catch { land = new(); }
            res.Add(new AirportDay(r.GetString(0), r.GetInt32(1), land));
        }
        return res;
    }

    public byte[]? Tracks(string icao, string day)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT data FROM tracks WHERE icao = $i AND day = $d";
        cmd.Parameters.AddWithValue("$i", icao);
        cmd.Parameters.AddWithValue("$d", day);
        return cmd.ExecuteScalar() as byte[];
    }

    /// <summary>Saves a collected day in one go (replacing it if it was collected before).</summary>
    /// <summary>The airports that have any day stored.</summary>
    public HashSet<string> AirportsWithDays()
    {
        using var c = Open();
        using var q = c.CreateCommand();
        q.CommandText = "SELECT DISTINCT icao FROM airport_days";
        using var r = q.ExecuteReader();
        var res = new HashSet<string>();
        while (r.Read()) res.Add(r.GetString(0));
        return res;
    }

    /// <summary>Some airports' tracks for a day already stored, added (or replaced) without touching the others'.</summary>
    public void AddAirports(string day, IReadOnlyList<Row> rows, IReadOnlyCollection<string> icaos)
    {
        lock (_write)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            foreach (var t in new[] { "airport_days", "tracks" })
                foreach (var i in icaos)
                {
                    using var del = c.CreateCommand();
                    del.Transaction = tx;
                    del.CommandText = $"DELETE FROM {t} WHERE day = $d AND icao = $i";
                    del.Parameters.AddWithValue("$d", day); del.Parameters.AddWithValue("$i", i);
                    del.ExecuteNonQuery();
                }
            foreach (var r in rows)
            {
                using var a = c.CreateCommand();
                a.Transaction = tx;
                a.CommandText = "INSERT INTO airport_days(icao, day, tracks, landings, bytes) VALUES($i, $d, $n, $l, $b)";
                a.Parameters.AddWithValue("$i", r.Icao); a.Parameters.AddWithValue("$d", day); a.Parameters.AddWithValue("$n", r.Tracks);
                a.Parameters.AddWithValue("$l", JsonSerializer.Serialize(r.Landings)); a.Parameters.AddWithValue("$b", r.Data.Length);
                a.ExecuteNonQuery();
                using var t2 = c.CreateCommand();
                t2.Transaction = tx;
                t2.CommandText = "INSERT INTO tracks(icao, day, data) VALUES($i, $d, $x)";
                t2.Parameters.AddWithValue("$i", r.Icao); t2.Parameters.AddWithValue("$d", day); t2.Parameters.AddWithValue("$x", r.Data);
                t2.ExecuteNonQuery();
            }
            tx.Commit();
        }
    }

    public void SaveDay(string day, IReadOnlyList<Row> rows, long aircraft, double seconds)
    {
        lock (_write)
        {
            using var c = Open();
            using var tx = c.BeginTransaction();
            foreach (var t in new[] { "airport_days", "tracks" })
            {
                using var del = c.CreateCommand();
                del.Transaction = tx;
                del.CommandText = $"DELETE FROM {t} WHERE day = $d";
                del.Parameters.AddWithValue("$d", day);
                del.ExecuteNonQuery();
            }
            using var a = c.CreateCommand();
            a.Transaction = tx;
            a.CommandText = "INSERT INTO airport_days(icao, day, tracks, landings, bytes) VALUES($i, $d, $n, $l, $b)";
            var ai = a.Parameters.Add("$i", SqliteType.Text); var ad = a.Parameters.Add("$d", SqliteType.Text);
            var an = a.Parameters.Add("$n", SqliteType.Integer); var al = a.Parameters.Add("$l", SqliteType.Text); var ab = a.Parameters.Add("$b", SqliteType.Integer);
            using var t2 = c.CreateCommand();
            t2.Transaction = tx;
            t2.CommandText = "INSERT INTO tracks(icao, day, data) VALUES($i, $d, $x)";
            var ti = t2.Parameters.Add("$i", SqliteType.Text); var td = t2.Parameters.Add("$d", SqliteType.Text); var tx2 = t2.Parameters.Add("$x", SqliteType.Blob);
            foreach (var r in rows)
            {
                ai.Value = r.Icao; ad.Value = day; an.Value = r.Tracks; al.Value = JsonSerializer.Serialize(r.Landings); ab.Value = r.Data.Length;
                a.ExecuteNonQuery();
                ti.Value = r.Icao; td.Value = day; tx2.Value = r.Data;
                t2.ExecuteNonQuery();
            }
            using var d = c.CreateCommand();
            d.Transaction = tx;
            d.CommandText = "INSERT OR REPLACE INTO days(day, done_utc, aircraft, seconds) VALUES($d, $u, $a, $s)";
            d.Parameters.AddWithValue("$d", day);
            d.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("O"));
            d.Parameters.AddWithValue("$a", aircraft);
            d.Parameters.AddWithValue("$s", seconds);
            d.ExecuteNonQuery();
            // Collected with the GPS heights kept (10 Dec).
            using var gd = c.CreateCommand();
            gd.Transaction = tx;
            gd.CommandText = "INSERT OR REPLACE INTO geom_days(day) VALUES($d)";
            gd.Parameters.AddWithValue("$d", day);
            gd.ExecuteNonQuery();
            tx.Commit();
        }
    }

    /// <summary>A day's real flights (TraceLegs, gzipped JSON), replacing any kept before.</summary>
    public void SaveLegs(string day, int flights, byte[] data)
    {
        lock (_write)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO legs(day, flights, data) VALUES($d, $n, $x)";
            cmd.Parameters.AddWithValue("$d", day); cmd.Parameters.AddWithValue("$n", flights); cmd.Parameters.AddWithValue("$x", data);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>The days whose flights are kept, newest first, with how many.</summary>
    public List<(string day, int flights)> LegDays()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT day, flights FROM legs ORDER BY day DESC";
        using var r = cmd.ExecuteReader();
        var res = new List<(string, int)>();
        while (r.Read()) res.Add((r.GetString(0), r.GetInt32(1)));
        return res;
    }

    public byte[]? Legs(string day)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT data FROM legs WHERE day = $d";
        cmd.Parameters.AddWithValue("$d", day);
        return cmd.ExecuteScalar() as byte[];
    }

    /// <summary>A day's real flight paths (PairRoutes, gzipped JSON), replacing any kept before.</summary>
    public void SavePaths(string day, int flights, byte[] data)
    {
        lock (_write)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO paths(day, flights, data) VALUES($d, $n, $x)";
            cmd.Parameters.AddWithValue("$d", day); cmd.Parameters.AddWithValue("$n", flights); cmd.Parameters.AddWithValue("$x", data);
            cmd.ExecuteNonQuery();
        }
    }

    /// <summary>The days whose flight paths are kept, newest first.</summary>
    public List<string> PathDays()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT day FROM paths ORDER BY day DESC";
        using var r = cmd.ExecuteReader();
        var res = new List<string>();
        while (r.Read()) res.Add(r.GetString(0));
        return res;
    }

    public byte[]? Paths(string day)
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT data FROM paths WHERE day = $d";
        cmd.Parameters.AddWithValue("$d", day);
        return cmd.ExecuteScalar() as byte[];
    }

    /// <summary>Only the newest flight paths are needed (the routes are built from the newest PathDays days): older ones are removed.</summary>
    public void PrunePaths(int keep)
    {
        var days = PathDays();
        if (days.Count <= keep) return;
        lock (_write)
        {
            using var c = Open();
            foreach (var d in days.Skip(keep))
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = "DELETE FROM paths WHERE day = $d";
                cmd.Parameters.AddWithValue("$d", d);
                cmd.ExecuteNonQuery();
            }
            Exec(c, "PRAGMA incremental_vacuum;");
        }
    }

    /// <summary>The airport pairs' real routes (PairRoutes), built from the newest days' paths.</summary>
    public void SavePairs(int routes, string days, byte[] data)
    {
        lock (_write)
        {
            using var c = Open();
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT OR REPLACE INTO pairs(id, built_utc, routes, days, data) VALUES(1, $u, $n, $d, $x)";
            cmd.Parameters.AddWithValue("$u", DateTime.UtcNow.ToString("O")); cmd.Parameters.AddWithValue("$n", routes);
            cmd.Parameters.AddWithValue("$d", days); cmd.Parameters.AddWithValue("$x", data);
            cmd.ExecuteNonQuery();
        }
    }

    public (string built, int routes, string days, byte[] data)? Pairs()
    {
        using var c = Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT built_utc, routes, days, data FROM pairs WHERE id = 1";
        using var r = cmd.ExecuteReader();
        if (!r.Read()) return null;
        return (r.GetString(0), r.GetInt32(1), r.GetString(2), (byte[])r.GetValue(3));
    }

    /// <summary>Removes days older than this many days (day names are yyyy.MM.dd); returns how many.</summary>
    public int Prune(int keepDays)
    {
        var cutoff = DateTime.UtcNow.Date.AddDays(-keepDays).ToString("yyyy.MM.dd", CultureInfo.InvariantCulture);
        lock (_write)
        {
            using var c = Open();
            int n;
            using (var cmd = c.CreateCommand())
            {
                cmd.CommandText = "SELECT COUNT(*) FROM days WHERE day < $c";
                cmd.Parameters.AddWithValue("$c", cutoff);
                n = Convert.ToInt32(cmd.ExecuteScalar(), CultureInfo.InvariantCulture);
            }
            if (n == 0) return 0;
            foreach (var t in new[] { "days", "airport_days", "tracks", "legs" })
            {
                using var cmd = c.CreateCommand();
                cmd.CommandText = $"DELETE FROM {t} WHERE day < $c";
                cmd.Parameters.AddWithValue("$c", cutoff);
                cmd.ExecuteNonQuery();
            }
            Exec(c, "PRAGMA incremental_vacuum;");
            Exec(c, "PRAGMA wal_checkpoint(TRUNCATE);");
            return n;
        }
    }
}
