using System.Data;
using Microsoft.EntityFrameworkCore;

namespace TapMood.Api.Data;

public static class DatabaseBootstrap
{
    public const string InitialMigrationId = "20260727043008_InitialCreate";

    public static async Task InitializeAsync(
        TapMoodDbContext db,
        IConfiguration configuration,
        IHostEnvironment environment,
        ILogger logger,
        CancellationToken cancellationToken = default)
    {
        if (!db.Database.IsRelational())
        {
            await db.Database.EnsureCreatedAsync(cancellationToken);
            return;
        }

        var mode = configuration["Database:MigrationMode"]?.Trim().ToLowerInvariant()
            ?? (environment.IsDevelopment() ? "auto" : "migrate");

        if (mode == "legacy-patch")
        {
            logger.LogWarning(
                "Database legacy-patch mode is deprecated. Adopt EF migrations as soon as possible.");
            await db.Database.EnsureCreatedAsync(cancellationToken);
            await TapMoodSchemaPatch.ApplyAsync(db);
            return;
        }

        if (mode == "auto" && await HasLegacySchemaWithoutHistoryAsync(db, cancellationToken))
        {
            logger.LogWarning(
                "Adopting an existing TapMood development schema into EF migration history.");
            await TapMoodSchemaPatch.ApplyAsync(db);
            await RecordInitialMigrationAsync(db, cancellationToken);
        }

        await db.Database.MigrateAsync(cancellationToken);
    }

    private static async Task<bool> HasLegacySchemaWithoutHistoryAsync(
        TapMoodDbContext db,
        CancellationToken cancellationToken)
    {
        var connection = db.Database.GetDbConnection();
        await EnsureOpenAsync(connection, cancellationToken);
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT to_regclass('"Users"') IS NOT NULL
               AND to_regclass('"Groups"') IS NOT NULL
               AND to_regclass('"__EFMigrationsHistory"') IS NULL;
            """;
        return await command.ExecuteScalarAsync(cancellationToken) is true;
    }

    private static async Task RecordInitialMigrationAsync(
        TapMoodDbContext db,
        CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlRawAsync(
            """
            CREATE TABLE IF NOT EXISTS "__EFMigrationsHistory" (
                "MigrationId" character varying(150) NOT NULL,
                "ProductVersion" character varying(32) NOT NULL,
                CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
            );
            INSERT INTO "__EFMigrationsHistory" ("MigrationId", "ProductVersion")
            VALUES ({0}, {1})
            ON CONFLICT ("MigrationId") DO NOTHING;
            """,
            [InitialMigrationId, "10.0.0"],
            cancellationToken);
    }

    private static async Task EnsureOpenAsync(
        System.Data.Common.DbConnection connection,
        CancellationToken cancellationToken)
    {
        if (connection.State != ConnectionState.Open)
        {
            await connection.OpenAsync(cancellationToken);
        }
    }
}
