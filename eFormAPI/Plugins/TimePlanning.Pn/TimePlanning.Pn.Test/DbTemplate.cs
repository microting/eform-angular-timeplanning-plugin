using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MySqlConnector;

#nullable enable
namespace TimePlanning.Pn.Test;

/// <summary>
/// A snapshot of one database, kept as a sibling schema (<c>&lt;db&gt;_tpl</c>)
/// in the same server, that the live database can be put back to between tests.
/// Restoring copies rows server side and is far cheaper than what it replaces:
/// re-running every migration (plugin DB) or replaying the SDK SQL dump.
///
/// Each create/restore runs as ONE multi-statement command on ONE raw,
/// unpooled <see cref="MySqlConnection"/>. That matters because
/// <c>FOREIGN_KEY_CHECKS</c> and <c>sql_mode</c> are session variables: an EF
/// context could run the statements on different pooled connections, or replay
/// part of the batch on a fresh connection through EnableRetryOnFailure, and
/// the later statements would then run with foreign key checks back on.
/// </summary>
internal sealed class DbTemplate
{
    private const string Suffix = "_tpl";

    // FK checks are off so tables can be truncated and refilled in any order.
    // NO_AUTO_VALUE_ON_ZERO keeps a stored id of 0 as 0 instead of turning it
    // into the next auto-increment value (the SDK dump loads under that mode).
    private const string SessionPrelude =
        "SET FOREIGN_KEY_CHECKS=0;\nSET SESSION sql_mode=CONCAT(@@sql_mode, ',NO_AUTO_VALUE_ON_ZERO');\n";

    private const string SessionEpilogue = "SET FOREIGN_KEY_CHECKS=1;\n";

    private const int CommandTimeoutSeconds = 300;

    private readonly string _connectionString;
    private readonly IReadOnlyList<Table> _tables;

    private DbTemplate(string connectionString, string liveDb, IReadOnlyList<Table> tables)
    {
        _connectionString = connectionString;
        LiveDb = liveDb;
        _tables = tables;
    }

    private string LiveDb { get; }

    private string TemplateDb => TemplateNameFor(LiveDb);

    public static string TemplateNameFor(string liveDb) => liveDb + Suffix;

    /// <param name="ColumnList">Quoted, comma-separated non-generated columns.</param>
    /// <param name="HasRows">False skips the (no-op) INSERT on restore.</param>
    /// <param name="AutoIncrement">
    /// The live table's AUTO_INCREMENT when it is higher than what refilling
    /// the rows leaves behind (rows were deleted after their ids were handed
    /// out), so a restored table hands out the same next id as the original.
    /// </param>
    private sealed record Table(string Name, string ColumnList, bool HasRows, long? AutoIncrement);

    /// <summary>
    /// Copies every base table of <paramref name="liveDb"/> (schema and rows,
    /// <c>__EFMigrationsHistory</c> included) into a fresh <c>&lt;liveDb&gt;_tpl</c>.
    /// </summary>
    /// <param name="connectionString">A root connection string to <paramref name="liveDb"/>.</param>
    public static async Task<DbTemplate> CreateAsync(string connectionString, string liveDb)
    {
        var templateDb = TemplateNameFor(liveDb);
        await using var connection = await OpenAsync(connectionString);

        var liveAutoIncrements = await GetBaseTablesAsync(connection, liveDb);
        var columnLists = await GetColumnListsAsync(connection, liveDb);

        var sql = new StringBuilder(SessionPrelude);
        sql.Append($"DROP DATABASE IF EXISTS {Q(templateDb)};\n");
        sql.Append($"CREATE DATABASE {Q(templateDb)};\n");
        foreach (var name in liveAutoIncrements.Keys)
        {
            sql.Append($"CREATE TABLE {Q(templateDb)}.{Q(name)} LIKE {Q(liveDb)}.{Q(name)};\n");
            sql.Append($"INSERT INTO {Q(templateDb)}.{Q(name)} ({columnLists[name]}) " +
                       $"SELECT {columnLists[name]} FROM {Q(liveDb)}.{Q(name)};\n");
        }
        sql.Append(SessionEpilogue);
        await ExecuteAsync(connection, sql.ToString());

        // After the copy the template's AUTO_INCREMENT is max(id)+1, which is
        // exactly what TRUNCATE + refill leaves on the live table too.
        var templateAutoIncrements = await GetBaseTablesAsync(connection, templateDb);
        var rowCounts = await GetRowCountsAsync(connection, templateDb, templateAutoIncrements.Keys);

        var tables = liveAutoIncrements
            .Select(kv => new Table(
                kv.Key,
                columnLists[kv.Key],
                rowCounts[kv.Key] > 0,
                kv.Value > templateAutoIncrements[kv.Key] ? kv.Value : null))
            .ToList();

        return new DbTemplate(connectionString, liveDb, tables);
    }

    /// <summary>
    /// Puts the live database back to the template: tables a test created are
    /// dropped, every template table is truncated (resetting AUTO_INCREMENT)
    /// and refilled from the template, all in one batch on one connection.
    /// </summary>
    public async Task RestoreAsync()
    {
        await using var connection = await OpenAsync(_connectionString);

        var liveTables = (await GetBaseTablesAsync(connection, LiveDb)).Keys.ToHashSet();
        var templateTables = _tables.Select(t => t.Name).ToHashSet();

        var sql = new StringBuilder(SessionPrelude);
        foreach (var extra in liveTables.Where(t => !templateTables.Contains(t)))
        {
            sql.Append($"DROP TABLE {Q(LiveDb)}.{Q(extra)};\n");
        }
        foreach (var table in _tables)
        {
            if (!liveTables.Contains(table.Name))
            {
                // Only if a test dropped a table. LIKE does not copy foreign
                // keys, which the snapshot canary would not notice; no test does this today.
                sql.Append($"CREATE TABLE {Q(LiveDb)}.{Q(table.Name)} LIKE {Q(TemplateDb)}.{Q(table.Name)};\n");
            }
            sql.Append($"TRUNCATE TABLE {Q(LiveDb)}.{Q(table.Name)};\n");
            if (table.HasRows)
            {
                sql.Append($"INSERT INTO {Q(LiveDb)}.{Q(table.Name)} ({table.ColumnList}) " +
                           $"SELECT {table.ColumnList} FROM {Q(TemplateDb)}.{Q(table.Name)};\n");
            }
            if (table.AutoIncrement is { } autoIncrement)
            {
                sql.Append($"ALTER TABLE {Q(LiveDb)}.{Q(table.Name)} AUTO_INCREMENT = {autoIncrement};\n");
            }
        }
        sql.Append(SessionEpilogue);
        await ExecuteAsync(connection, sql.ToString());
    }

    private static async Task<MySqlConnection> OpenAsync(string connectionString)
    {
        // Unpooled: the session (and its FOREIGN_KEY_CHECKS / sql_mode) dies
        // with this connection instead of going back into a pool.
        var builder = new MySqlConnectionStringBuilder(connectionString) { Pooling = false };
        var connection = new MySqlConnection(builder.ConnectionString);
        await connection.OpenAsync();
        return connection;
    }

    private static async Task ExecuteAsync(MySqlConnection connection, string sql)
    {
        await using var command = new MySqlCommand(sql, connection);
        command.CommandTimeout = CommandTimeoutSeconds;
        await command.ExecuteNonQueryAsync();
    }

    /// <summary>Base table name → AUTO_INCREMENT (null when it has none).</summary>
    private static async Task<SortedDictionary<string, long?>> GetBaseTablesAsync(
        MySqlConnection connection, string db)
    {
        var result = new SortedDictionary<string, long?>(StringComparer.Ordinal);
        await using var command = new MySqlCommand(
            "SELECT TABLE_NAME, AUTO_INCREMENT FROM information_schema.TABLES " +
            "WHERE TABLE_SCHEMA = @db AND TABLE_TYPE = 'BASE TABLE'", connection);
        command.Parameters.AddWithValue("@db", db);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result[reader.GetString(0)] = reader.IsDBNull(1) ? null : Convert.ToInt64(reader.GetValue(1));
        }
        return result;
    }

    /// <summary>
    /// Table → quoted column list, generated columns left out (they cannot be
    /// inserted into and are recomputed anyway).
    /// </summary>
    private static async Task<Dictionary<string, string>> GetColumnListsAsync(
        MySqlConnection connection, string db)
    {
        var columns = new Dictionary<string, List<string>>();
        await using var command = new MySqlCommand(
            "SELECT TABLE_NAME, COLUMN_NAME FROM information_schema.COLUMNS " +
            "WHERE TABLE_SCHEMA = @db AND EXTRA NOT LIKE '%GENERATED%' " +
            "ORDER BY TABLE_NAME, ORDINAL_POSITION", connection);
        command.Parameters.AddWithValue("@db", db);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var table = reader.GetString(0);
            if (!columns.TryGetValue(table, out var list))
            {
                columns[table] = list = [];
            }
            list.Add(Q(reader.GetString(1)));
        }
        return columns.ToDictionary(kv => kv.Key, kv => string.Join(", ", kv.Value));
    }

    private static async Task<Dictionary<string, long>> GetRowCountsAsync(
        MySqlConnection connection, string db, IEnumerable<string> tables)
    {
        var result = new Dictionary<string, long>();
        var selects = tables
            .Select(t => $"SELECT {QuoteLiteral(t)}, COUNT(*) FROM {Q(db)}.{Q(t)}")
            .ToList();
        if (selects.Count == 0)
        {
            return result;
        }
        await using var command = new MySqlCommand(string.Join("\nUNION ALL\n", selects), connection);
        command.CommandTimeout = CommandTimeoutSeconds;
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result[reader.GetString(0)] = reader.GetInt64(1);
        }
        return result;
    }

    private static string Q(string identifier) => "`" + identifier.Replace("`", "``") + "`";

    private static string QuoteLiteral(string value) => "'" + value.Replace("\\", "\\\\").Replace("'", "''") + "'";
}
