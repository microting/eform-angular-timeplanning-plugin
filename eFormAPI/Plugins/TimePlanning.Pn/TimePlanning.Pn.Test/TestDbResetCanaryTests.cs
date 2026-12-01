using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.EntityFrameworkCore;
using Microting.eForm.Infrastructure.Data.Entities;
using Microting.TimePlanningBase.Infrastructure.Data.Entities;
using MySqlConnector;
using NUnit.Framework;

#nullable enable
namespace TimePlanning.Pn.Test;

/// <summary>
/// Guards the per-test database reset in <see cref="TestBaseSetup"/>: the first
/// test dirties both databases (adds rows, deletes seeded rows, creates a
/// table), the second asserts the reset put the live databases back to their
/// templates exactly — same tables, same columns, same row counts — and that
/// both run on the fully migrated schema, not a stale one.
/// </summary>
[TestFixture]
public class TestDbResetCanaryTests : TestBaseSetup
{
    private const int CanarySiteUid = 987_654;
    private const string ExtraTable = "canary_extra_table";

    [Test, Order(1)]
    public async Task Test1_DirtiesBothDatabases()
    {
        var core = await GetCore();
        var sdkDbContext = core.DbContextHelper.GetDbContext();

        await new Site { Name = "Canary", MicrotingUid = CanarySiteUid }.Create(sdkDbContext);
        await new AssignedSite
        {
            SiteId = CanarySiteUid,
            CreatedByUserId = 1,
            UpdatedByUserId = 1
        }.Create(TimePlanningPnDbContext!);

        foreach (var connectionString in new[] { PluginConnectionString, SdkConnectionString })
        {
            await ExecuteAsync(connectionString, $"CREATE TABLE `{ExtraTable}` (`Id` int PRIMARY KEY)");
        }
        // Seeded rows gone: the reset must put them back, not only remove additions.
        await ExecuteAsync(PluginConnectionString, "SET FOREIGN_KEY_CHECKS=0; DELETE FROM `Messages`");
        await ExecuteAsync(SdkConnectionString, "SET FOREIGN_KEY_CHECKS=0; DELETE FROM `Languages`");

        Assert.Multiple(() =>
        {
            Assert.That(sdkDbContext.Sites.Any(x => x.MicrotingUid == CanarySiteUid), Is.True);
            Assert.That(TimePlanningPnDbContext!.AssignedSites.Any(x => x.SiteId == CanarySiteUid), Is.True);
            Assert.That(TimePlanningPnDbContext!.Messages.Count(), Is.Zero);
        });
    }

    [Test, Order(2)]
    public async Task Test2_ResetRestoresTemplatesOnMigratedSchema()
    {
        var core = await GetCore();
        var sdkDbContext = core.DbContextHelper.GetDbContext();

        Assert.Multiple(() =>
        {
            Assert.That(sdkDbContext.Sites.Any(x => x.MicrotingUid == CanarySiteUid), Is.False);
            Assert.That(TimePlanningPnDbContext!.AssignedSites.Any(x => x.SiteId == CanarySiteUid), Is.False);
            Assert.That(TimePlanningPnDbContext!.Messages.Count(), Is.GreaterThan(0));
            Assert.That(sdkDbContext.Languages.Count(), Is.GreaterThan(0));

            // The SDK dump stops at a 2024 migration; a reset that replays it
            // without migrating leaves these non-empty (Workers.PhoneNumber missing).
            Assert.That(sdkDbContext.Database.GetPendingMigrations(), Is.Empty);
            Assert.That(TimePlanningPnDbContext!.Database.GetPendingMigrations(), Is.Empty);
        });

        foreach (var connectionString in new[] { PluginConnectionString, SdkConnectionString })
        {
            var liveDb = new MySqlConnectionStringBuilder(connectionString).Database;
            var templateDb = DbTemplate.TemplateNameFor(liveDb);

            var liveColumns = await GetColumnsAsync(connectionString, liveDb);
            var templateColumns = await GetColumnsAsync(connectionString, templateDb);
            var liveCounts = await GetRowCountsAsync(connectionString, liveDb);
            var templateCounts = await GetRowCountsAsync(connectionString, templateDb);

            Assert.Multiple(() =>
            {
                Assert.That(liveCounts.Keys, Does.Not.Contain(ExtraTable), liveDb);
                Assert.That(liveCounts.Keys, Does.Contain("__EFMigrationsHistory"), liveDb);
                Assert.That(liveColumns, Is.EqualTo(templateColumns), $"{liveDb}: columns differ from {templateDb}");
                Assert.That(DescribeDifferences(liveCounts, templateCounts), Is.Empty,
                    $"{liveDb}: row counts differ from {templateDb} (table: live vs template)");
            });
        }
    }

    private static List<string> DescribeDifferences(
        SortedDictionary<string, long> live, SortedDictionary<string, long> template) =>
        live.Keys.Union(template.Keys)
            .Where(t => live.GetValueOrDefault(t, -1) != template.GetValueOrDefault(t, -1))
            .Select(t => $"{t}: {live.GetValueOrDefault(t, -1)} vs {template.GetValueOrDefault(t, -1)}")
            .ToList();

    private static async Task ExecuteAsync(string connectionString, string sql)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<List<string>> GetColumnsAsync(string connectionString, string db)
    {
        var result = new List<string>();
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();
        await using var command = new MySqlCommand(
            "SELECT CONCAT_WS('|', TABLE_NAME, ORDINAL_POSITION, COLUMN_NAME, COLUMN_TYPE, IS_NULLABLE, " +
            "IFNULL(COLUMN_DEFAULT, '<null>'), IFNULL(COLLATION_NAME, '<null>'), EXTRA) " +
            "FROM information_schema.COLUMNS WHERE TABLE_SCHEMA = @db ORDER BY TABLE_NAME, ORDINAL_POSITION",
            connection);
        command.Parameters.AddWithValue("@db", db);
        await using var reader = await command.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(reader.GetString(0));
        }
        return result;
    }

    private static async Task<SortedDictionary<string, long>> GetRowCountsAsync(string connectionString, string db)
    {
        await using var connection = new MySqlConnection(connectionString);
        await connection.OpenAsync();

        var tables = new List<string>();
        await using (var command = new MySqlCommand(
                         "SELECT TABLE_NAME FROM information_schema.TABLES " +
                         "WHERE TABLE_SCHEMA = @db AND TABLE_TYPE = 'BASE TABLE'", connection))
        {
            command.Parameters.AddWithValue("@db", db);
            await using var reader = await command.ExecuteReaderAsync();
            while (await reader.ReadAsync())
            {
                tables.Add(reader.GetString(0));
            }
        }

        var counts = new SortedDictionary<string, long>(System.StringComparer.Ordinal);
        foreach (var table in tables)
        {
            await using var count = new MySqlCommand($"SELECT COUNT(*) FROM `{db}`.`{table}`", connection);
            counts[table] = (long)(await count.ExecuteScalarAsync())!;
        }
        return counts;
    }
}
