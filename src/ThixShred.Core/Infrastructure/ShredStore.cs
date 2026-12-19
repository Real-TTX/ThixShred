using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using ThixShred.Core.Models;

namespace ThixShred.Core.Infrastructure;

/// <summary>
/// What ThixShred keeps of its own, on disk (SQLite, shred.db): the jobs (table WipeJob, the record as JSON), those that wait or run and those that are done, which are the log. Only the business layer
/// uses this class; the UI never sees a query.
///
/// The table follows the relational rules of the project: PascalCase names, a 64-bit key "Id", the audit columns CreateDate/CreateUserId/UpdateDate/UpdateUserId
/// and UpdateState (0 deleted, 1 created, 2 updated). Dates are Unix milliseconds (UTC). A deleted entry is really removed: nothing of it stays.
/// </summary>
internal static class ShredStore
{
    /// <summary>The one local user of a desktop installation (CreateUserId / UpdateUserId).</summary>
    public const long LocalUserId = 1;

    private const int SchemaVersion = 1;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private static readonly object Gate = new();
    private static SqliteConnection? _connection;
    private static string? _openedPath;

    /// <summary>Every job, the oldest first.</summary>
    public static List<WipeJob> LoadJobs()
    {
        lock (Gate)
        {
            using var command = NewCommand("SELECT Data FROM WipeJob WHERE UpdateState <> 0 ORDER BY Id");
            using var reader = command.ExecuteReader();
            var jobs = new List<WipeJob>();
            while (reader.Read())
            {
                try
                {
                    if (JsonSerializer.Deserialize<WipeJob>(reader.GetString(0), Json) is { } job)
                    {
                        jobs.Add(job);
                    }
                }
                catch (JsonException exception)
                {
                    Log.Warning($"A job could not be read ({exception.Message})");
                }
            }

            return jobs;
        }
    }

    public static void Save(IReadOnlyCollection<WipeJob> jobs)
    {
        if (jobs.Count == 0)
        {
            return;
        }

        lock (Gate)
        {
            using var transaction = Connection.BeginTransaction();
            foreach (var job in jobs)
            {
                using var command = NewCommand("""
                    INSERT INTO WipeJob (JobId, Data, CreateDate, CreateUserId, UpdateDate, UpdateUserId, UpdateState)
                    VALUES ($id, $data, $now, $user, $now, $user, 1)
                    ON CONFLICT (JobId) DO UPDATE SET Data = excluded.Data, UpdateDate = excluded.UpdateDate, UpdateUserId = excluded.UpdateUserId, UpdateState = 2;
                    """);
                command.Transaction = transaction;
                command.Parameters.AddWithValue("$id", job.Id.ToString("D"));
                command.Parameters.AddWithValue("$data", JsonSerializer.Serialize(job, Json));
                command.Parameters.AddWithValue("$now", AppClock.UtcNow.ToUnixTimeMilliseconds());
                command.Parameters.AddWithValue("$user", LocalUserId);
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public static void Delete(IReadOnlyCollection<Guid> ids)
    {
        lock (Gate)
        {
            using var transaction = Connection.BeginTransaction();
            foreach (var id in ids)
            {
                using var command = NewCommand("DELETE FROM WipeJob WHERE JobId = $id");
                command.Transaction = transaction;
                command.Parameters.AddWithValue("$id", id.ToString("D"));
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    /// <summary>Closes the database (exit, tests).</summary>
    public static void Close()
    {
        lock (Gate)
        {
            _connection?.Dispose();
            _connection = null;
            _openedPath = null;
            SqliteConnection.ClearAllPools();
        }
    }

    private static SqliteCommand NewCommand(string text)
    {
        var command = Connection.CreateCommand();
        command.CommandText = text;
        return command;
    }

    private static SqliteConnection Connection
    {
        get
        {
            var path = AppPaths.DatabaseFile;
            if (_connection is not null && _openedPath == path)
            {
                return _connection;
            }

            _connection?.Dispose();
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            _connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
            _connection.Open();
            _openedPath = path;
            using var command = _connection.CreateCommand();
            command.CommandText = $"""
                PRAGMA journal_mode = WAL;
                CREATE TABLE IF NOT EXISTS WipeJob (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    JobId TEXT NOT NULL UNIQUE,
                    Data TEXT NOT NULL,
                    CreateDate INTEGER NOT NULL,
                    CreateUserId INTEGER NOT NULL,
                    UpdateDate INTEGER NOT NULL,
                    UpdateUserId INTEGER NOT NULL,
                    UpdateState INTEGER NOT NULL DEFAULT 1
                );
                PRAGMA user_version = {SchemaVersion};
                """;
            command.ExecuteNonQuery();
            return _connection;
        }
    }
}
