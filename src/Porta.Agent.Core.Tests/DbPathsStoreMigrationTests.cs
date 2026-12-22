using Microsoft.Data.Sqlite;
using Porta.Agent.Core.Db;

namespace Porta.Agent.Core.Tests;

public sealed class DbPathsStoreMigrationTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "reporta-db-migration-tests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Migration_CopiesConsistentDatabaseAndPreservesSource()
    {
        Directory.CreateDirectory(_root);
        string sourcePath = Path.Combine(_root, "legacy", "core-state.db");
        string destinationPath = Path.Combine(_root, "store", "core-state.db");
        Directory.CreateDirectory(Path.GetDirectoryName(sourcePath)!);

        using (var source = new SqliteConnection($"Data Source={sourcePath}"))
        {
            source.Open();
            using (var setup = source.CreateCommand())
            {
                setup.CommandText = "PRAGMA journal_mode=WAL; CREATE TABLE reports (id INTEGER PRIMARY KEY, title TEXT NOT NULL); INSERT INTO reports (title) VALUES ('existing report');";
                setup.ExecuteNonQuery();
            }

            // Keep the source connection open so the committed row remains in the WAL
            // during migration; the backup must include it without relying on close/checkpoint.
            DbPaths.MigrateLegacyDatabaseIfNeeded(destinationPath, sourcePath);
        }

        Assert.True(File.Exists(sourcePath));
        Assert.True(File.Exists(destinationPath));
        using var migrated = new SqliteConnection($"Data Source={destinationPath};Mode=ReadOnly");
        migrated.Open();
        using var query = migrated.CreateCommand();
        query.CommandText = "SELECT title FROM reports WHERE id = 1;";
        Assert.Equal("existing report", query.ExecuteScalar()?.ToString());
    }

    [Fact]
    public void Migration_DoesNotOverwriteAnExistingStoreDatabase()
    {
        Directory.CreateDirectory(_root);
        string sourcePath = Path.Combine(_root, "legacy.db");
        string destinationPath = Path.Combine(_root, "store.db");

        using (var source = new SqliteConnection($"Data Source={sourcePath}"))
        {
            source.Open();
            using var command = source.CreateCommand();
            command.CommandText = "CREATE TABLE marker (value TEXT); INSERT INTO marker VALUES ('legacy');";
            command.ExecuteNonQuery();
        }

        using (var destination = new SqliteConnection($"Data Source={destinationPath}"))
        {
            destination.Open();
            using var command = destination.CreateCommand();
            command.CommandText = "CREATE TABLE marker (value TEXT); INSERT INTO marker VALUES ('store');";
            command.ExecuteNonQuery();
        }

        DbPaths.MigrateLegacyDatabaseIfNeeded(destinationPath, sourcePath);

        using var check = new SqliteConnection($"Data Source={destinationPath};Mode=ReadOnly");
        check.Open();
        using var read = check.CreateCommand();
        read.CommandText = "SELECT value FROM marker;";
        Assert.Equal("store", read.ExecuteScalar()?.ToString());
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch
        {
        }
    }
}
