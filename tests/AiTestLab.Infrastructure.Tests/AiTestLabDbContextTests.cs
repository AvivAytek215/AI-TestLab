using AiTestLab.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Metadata;
using Xunit;

namespace AiTestLab.Infrastructure.Tests;

/// <summary>Inspects the Npgsql model and generated DDL without opening a database connection.</summary>
public class AiTestLabDbContextTests
{
    private static AiTestLabDbContext CreateContext() =>
        new(new DbContextOptionsBuilder<AiTestLabDbContext>().UseNpgsql().Options);

    /// <summary>Both tables have the required columns, PostgreSQL types and application-assigned values.</summary>
    [Fact]
    public void Model_MapsRequiredColumnsWithoutValueGeneration()
    {
        using var context = CreateContext();
        var tables = context.Model.GetRelationalModel().Tables.ToDictionary(table => table.Name);
        Assert.Equal(2, tables.Count);
        AssertColumns(tables["test_runs"], new()
        {
            ["id"] = "uuid", ["device_id"] = "text",
            ["started_at_utc_ticks"] = "bigint", ["started_at_offset_minutes"] = "smallint"
        });
        AssertColumns(tables["measurements"], new()
        {
            ["test_run_id"] = "uuid", ["id"] = "uuid", ["position"] = "integer",
            ["type"] = "text", ["unit"] = "text", ["value"] = "double precision",
            ["allowed_min"] = "double precision", ["allowed_max"] = "double precision"
        });
        foreach (var entity in context.Model.GetEntityTypes())
            Assert.All(entity.GetProperties(), property => Assert.Equal(ValueGenerated.Never, property.ValueGenerated));
    }

    private static void AssertColumns(ITable table, Dictionary<string, string> expected)
    {
        Assert.Equal(expected.Count, table.Columns.Count());
        foreach (var column in table.Columns)
        {
            Assert.False(column.IsNullable);
            Assert.Equal(expected[column.Name], column.StoreType);
        }
    }

    /// <summary>Each run owns multiple readings with distinct identities and positions and restricted deletion.</summary>
    [Fact]
    public void Model_ScopesMeasurementKeysAndPositionsToRun()
    {
        using var context = CreateContext();
        var entities = context.Model.GetEntityTypes().ToDictionary(entity => entity.GetTableName()!);
        var run = entities["test_runs"];
        var reading = entities["measurements"];
        Assert.Equal("id", Assert.Single(run.FindPrimaryKey()!.Properties).GetColumnName());
        Assert.Equal(new[] { "test_run_id", "id" },
            reading.FindPrimaryKey()!.Properties.Select(property => property.GetColumnName()));

        var foreignKey = Assert.Single(reading.GetForeignKeys());
        Assert.Same(run.FindPrimaryKey(), foreignKey.PrincipalKey);
        Assert.Equal("test_run_id", Assert.Single(foreignKey.Properties).GetColumnName());
        Assert.True(foreignKey.IsRequired);
        Assert.False(foreignKey.IsUnique);
        Assert.Equal(DeleteBehavior.Restrict, foreignKey.DeleteBehavior);

        var index = Assert.Single(reading.GetIndexes(), index => index.IsUnique);
        Assert.Equal(new[] { "test_run_id", "position" },
            index.Properties.Select(property => property.GetColumnName()));
    }

    /// <summary>Checks that the provider emits the configured predicates, without testing server enforcement.</summary>
    [Fact]
    public void DesignModel_EmitsPostgreSqlChecks()
    {
        using var context = CreateContext();
        var entities = context.GetService<IDesignTimeModel>().Model.GetEntityTypes()
            .ToDictionary(entity => entity.GetTableName()!);
        var runs = entities["test_runs"].GetCheckConstraints().Select(check => check.Sql).ToArray();
        Assert.Contains("device_id ~ '[^[:space:]]'", runs);
        Assert.Contains("started_at_offset_minutes BETWEEN -840 AND 840", runs);
        Assert.Contains("started_at_utc_ticks BETWEEN 0 AND 3155378975999999999", runs);
        Assert.Contains("started_at_utc_ticks::numeric + started_at_offset_minutes::numeric * 600000000 " +
            "BETWEEN 0 AND 3155378975999999999", runs);

        var readings = entities["measurements"].GetCheckConstraints().Select(check => check.Sql).ToArray();
        Assert.Contains("position >= 0", readings);
        Assert.Contains("type ~ '[^[:space:]]'", readings);
        Assert.Contains("unit ~ '[^[:space:]]'", readings);
        Assert.Contains("allowed_min <= allowed_max", readings);
        foreach (var column in new[] { "value", "allowed_min", "allowed_max" })
            Assert.Contains($"{column} > '-Infinity'::float8 AND {column} < 'Infinity'::float8", readings);

        var script = context.Database.GenerateCreateScript();
        Assert.All(runs.Concat(readings), sql => Assert.Contains(sql, script));
    }
}
