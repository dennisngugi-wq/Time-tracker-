using System.Data.Common;
using Microsoft.EntityFrameworkCore;

namespace Prs.Api.Data;

/// <summary>
/// EnsureCreated only builds a brand-new database. This adds what later versions need to an existing one
/// (safe to run on every start): the agent_events and work_breaks tables and activities.InputSeconds.
/// </summary>
public static class SchemaUpgrade
{
    /// <summary>
    /// EnsureCreated, except on PostgreSQL hosts like Supabase that already have their own tables (auth, storage...):
    /// there EF would think the database exists and create nothing, so check for our own table instead.
    /// </summary>
    public static async Task EnsureCreatedAsync(PrsDbContext db, ILogger log)
    {
        if (!db.Database.IsNpgsql()) { await db.Database.EnsureCreatedAsync(); return; }
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();
        if (await ExistsAsync(conn, "SELECT COUNT(*) FROM information_schema.tables WHERE table_schema=current_schema() AND table_name='employees'")) return;
        await ExecAsync(conn, db.Database.GenerateCreateScript());
        log.LogInformation("Created the PRS tables in schema {Schema}.", conn.Database);
    }

    public static async Task RunAsync(PrsDbContext db, ILogger log)
    {
        var sqlite = db.Database.IsSqlite();
        var pg = db.Database.IsNpgsql();
        var conn = db.Database.GetDbConnection();
        if (conn.State != System.Data.ConnectionState.Open) await conn.OpenAsync();

        foreach (var table in new[] { "agent_events", "work_breaks", "task_sessions", "password_requests" })
            await EnsureTableAsync(db, conn, table, sqlite, pg, log);

        await EnsureColumnAsync(conn, "employees", "NightShift", sqlite, pg,
            sqlite ? "INTEGER NOT NULL DEFAULT 0" : pg ? "boolean NOT NULL DEFAULT false" : "tinyint(1) NOT NULL DEFAULT 0", log);

        await EnsureColumnAsync(conn, "employees", "EmploymentType", sqlite, pg,
            sqlite ? "TEXT NULL" : pg ? "character varying(12) NULL" : "varchar(12) NULL", log);
        // An earlier build added it as NOT NULL with a default; the type is optional now (empty until someone sets it).
        if (pg) await ExecAsync(conn, "ALTER TABLE employees ALTER COLUMN \"EmploymentType\" DROP NOT NULL, ALTER COLUMN \"EmploymentType\" DROP DEFAULT");
        else if (!sqlite) await ExecAsync(conn, "ALTER TABLE employees MODIFY EmploymentType varchar(12) NULL");

        if (!await ExistsAsync(conn, sqlite
                ? "SELECT COUNT(*) FROM pragma_table_info('activities') WHERE name='InputSeconds'"
                : pg ? "SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=current_schema() AND table_name='activities' AND column_name='InputSeconds'"
                : "SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='activities' AND COLUMN_NAME='InputSeconds'"))
        {
            await ExecAsync(conn, sqlite
                ? "ALTER TABLE activities ADD COLUMN InputSeconds INTEGER NOT NULL DEFAULT 0"
                : pg ? "ALTER TABLE activities ADD COLUMN \"InputSeconds\" integer NOT NULL DEFAULT 0"
                : "ALTER TABLE activities ADD COLUMN InputSeconds int NOT NULL DEFAULT 0");
            log.LogInformation("Schema upgrade: added activities.InputSeconds.");
        }
    }

    /// <summary>Creates a table added in a later version (and its indexes), with the exact DDL EF would use.</summary>
    private static async Task EnsureTableAsync(PrsDbContext db, DbConnection conn, string table, bool sqlite, bool pg, ILogger log)
    {
        if (await ExistsAsync(conn, sqlite
                ? $"SELECT COUNT(*) FROM sqlite_master WHERE type='table' AND name='{table}'"
                : pg ? $"SELECT COUNT(*) FROM information_schema.tables WHERE table_schema=current_schema() AND table_name='{table}'"
                : $"SELECT COUNT(*) FROM information_schema.TABLES WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='{table}'")) return;
        var script = db.Database.GenerateCreateScript();
        foreach (var stmt in script.Split(';').Select(x => x.Trim()).Where(x => x.Length > 0))
        {
            var firstLine = stmt.Split('\n')[0];
            if (!firstLine.StartsWith("CREATE", StringComparison.OrdinalIgnoreCase) || !firstLine.Contains(table)) continue; // CREATE TABLE / CREATE INDEX ... ON table
            await ExecAsync(conn, stmt);
        }
        log.LogInformation("Schema upgrade: created {Table}.", table);
    }

    private static async Task EnsureColumnAsync(DbConnection conn, string table, string column, bool sqlite, bool pg, string type, ILogger log)
    {
        if (await ExistsAsync(conn, sqlite
                ? $"SELECT COUNT(*) FROM pragma_table_info('{table}') WHERE name='{column}'"
                : pg ? $"SELECT COUNT(*) FROM information_schema.columns WHERE table_schema=current_schema() AND table_name='{table}' AND column_name='{column}'"
                : $"SELECT COUNT(*) FROM information_schema.COLUMNS WHERE TABLE_SCHEMA=DATABASE() AND TABLE_NAME='{table}' AND COLUMN_NAME='{column}'")) return;
        await ExecAsync(conn, pg ? $"ALTER TABLE {table} ADD COLUMN \"{column}\" {type}" : $"ALTER TABLE {table} ADD COLUMN {column} {type}");
        log.LogInformation("Schema upgrade: added {Table}.{Column}.", table, column);
    }

    private static async Task<bool> ExistsAsync(DbConnection c, string sql)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        return Convert.ToInt64(await cmd.ExecuteScalarAsync()) > 0;
    }

    private static async Task ExecAsync(DbConnection c, string sql)
    {
        await using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }
}
