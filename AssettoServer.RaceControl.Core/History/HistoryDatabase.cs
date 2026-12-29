using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AssettoServer.RaceControl.Core.History;

// Shared by the game process (single background writer) and the dashboard.
// A run and its classification are one immutable document, replaced as late finishers arrive.
internal sealed record HistoryOptions(bool Enabled = false, bool Chat = false, bool HumanOnly = true,
    int MinimumHumans = 1, bool ShowBots = true, bool RankBots = false, bool Practice = true,
    bool Qualifying = true, bool Race = true, bool CleanOnly = true, bool Public = false,
    bool Personal = true, int RetentionDays = 0, bool HumanPositions = false,
    int BackupHours = 0, int KeepBackups = 7);

internal sealed record HistoryDriver(string Key, string Name, bool Bot, bool Disconnected, int Laps,
    uint[] Times);
internal sealed record HistoryEntry(int Slot, string Model, string Team, int Grid, int Position,
    uint Laps, uint Total, bool Finished, bool Dnf, HistoryDriver[] Drivers);
internal sealed record HistoryRun(Guid Id, string Season, DateTimeOffset Started, string Event,
    string Track, string Layout, string Kind, string Status, double Metres, HistoryEntry[] Entries);
internal sealed record HistoryChat(DateTimeOffset At, string Season, string Track, string Sender, string Message);
internal sealed record HistoryConfig(HistoryOptions Options, string Season, string[] Seasons,
    Dictionary<string, int[]>? Points = null)
{
    internal static HistoryConfig Default => new(new(), "Season 1", ["Season 1"]);
    internal int[] Scoring(string season) => Points?.GetValueOrDefault(season) ?? [25,18,15,12,10,8,6,4,2,1];
}

internal sealed partial class HistoryDatabase : IDisposable
{
    internal const string Variable = "ASRC_HISTORY_DATABASE";
    private readonly SqliteConnection _db;
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    internal HistoryDatabase(string file)
    {
        _db = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = file, Pooling = false, DefaultTimeout = 5
        }.ToString());
        try
        {
            _db.Open();
            Execute("""
                PRAGMA journal_mode=WAL;
                CREATE TABLE IF NOT EXISTS config(id INTEGER PRIMARY KEY, body TEXT NOT NULL);
                CREATE TABLE IF NOT EXISTS runs(id TEXT PRIMARY KEY, at INTEGER NOT NULL, body TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS runs_at ON runs(at);
                CREATE TABLE IF NOT EXISTS chat(id INTEGER PRIMARY KEY, at INTEGER NOT NULL, body TEXT NOT NULL);
                CREATE INDEX IF NOT EXISTS chat_at ON chat(at);
                """);
        }
        catch { _db.Dispose(); throw; }
    }

    private SqliteCommand Command(string sql, params object[] values)
    {
        var cmd = _db.CreateCommand();
        cmd.CommandText = sql;
        for (int i = 0; i < values.Length; i++) cmd.Parameters.AddWithValue("$p" + i, values[i]);
        return cmd;
    }

    private int Execute(string sql, params object[] values)
    {
        using var cmd = Command(sql, values);
        return cmd.ExecuteNonQuery();
    }

    private List<T> Read<T>(string sql, params object[] values)
    {
        using var cmd = Command(sql, values);
        using var rows = cmd.ExecuteReader();
        var result = new List<T>();
        while (rows.Read())
            result.Add(JsonSerializer.Deserialize<T>(rows.GetString(0), Json) ?? throw new InvalidDataException());
        return result;
    }

    internal HistoryConfig Config => Read<HistoryConfig>("SELECT body FROM config WHERE id=1") is [var current]
        ? current : HistoryConfig.Default;

    internal void Save(HistoryRun run) => Execute("INSERT OR REPLACE INTO runs VALUES ($p0,$p1,$p2)",
        run.Id.ToString(), run.Started.ToUnixTimeSeconds(), JsonSerializer.Serialize(run, Json));

    internal void Save(HistoryChat line) => Execute("INSERT INTO chat(at,body) VALUES ($p0,$p1)",
        line.At.ToUnixTimeSeconds(), JsonSerializer.Serialize(line, Json));

    internal void Prune(int days)
    {
        if (days <= 0) return;
        long before = DateTimeOffset.UtcNow.AddDays(-days).ToUnixTimeSeconds();
        Execute("DELETE FROM runs WHERE at<$p0; DELETE FROM chat WHERE at<$p0", before);
    }

    public void Dispose() => _db.Dispose();
}
