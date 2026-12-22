using Microsoft.Data.Sqlite;
using Porta.Agent.Common.Runtime;

namespace Porta.Agent.Core.Db;

internal static class DbPaths
{
    internal static string GetCoreStateDbPath()
    {
        string directory = AgentDataPaths.GetRootDirectory();
        Directory.CreateDirectory(directory);
        string destinationPath = Path.Combine(directory, "core-state.db");

        if (AgentDataPaths.IsStoreRuntime
            && string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable(AgentDataPaths.DataRootEnvironmentVariable)))
        {
            string legacyPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "PortaAgent",
                "core-state.db");
            MigrateLegacyDatabaseIfNeeded(destinationPath, legacyPath);
        }

        return destinationPath;
    }

    /// <summary>
    /// Copies a live MSI database into the Store user's data root using SQLite's online
    /// backup API. This captures a transactionally consistent snapshot, including committed
    /// WAL content; a byte-for-byte File.Copy could omit data still held in the WAL.
    /// The source is never moved or modified.
    /// </summary>
    internal static void MigrateLegacyDatabaseIfNeeded(string destinationPath, string legacyPath)
    {
        if (File.Exists(destinationPath) || !File.Exists(legacyPath))
        {
            return;
        }

        string? directory = Path.GetDirectoryName(destinationPath);
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new InvalidOperationException("Database destination must have a parent directory.");
        }

        Directory.CreateDirectory(directory);
        string temporaryPath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".migration.tmp";

        try
        {
            var sourceBuilder = new SqliteConnectionStringBuilder
            {
                DataSource = legacyPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false
            };
            var destinationBuilder = new SqliteConnectionStringBuilder
            {
                DataSource = temporaryPath,
                Pooling = false
            };
            using (var source = new SqliteConnection(sourceBuilder.ToString()))
            using (var destination = new SqliteConnection(destinationBuilder.ToString()))
            {
                source.Open();
                destination.Open();
                source.BackupDatabase(destination);
            }

            using (var validation = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = temporaryPath,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false
                }.ToString()))
            {
                validation.Open();
                using var command = validation.CreateCommand();
                command.CommandText = "PRAGMA integrity_check;";
                string? result = command.ExecuteScalar()?.ToString();
                if (!string.Equals(result, "ok", StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException($"Migrated SQLite database failed integrity_check: {result ?? "no result"}.");
                }
            }

            try
            {
                File.Move(temporaryPath, destinationPath, overwrite: false);
            }
            catch (IOException) when (File.Exists(destinationPath))
            {
                // Another Store process completed the same first-run migration.
            }
        }
        finally
        {
            TryDelete(temporaryPath);
            TryDelete(temporaryPath + "-wal");
            TryDelete(temporaryPath + "-shm");
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch
        {
            // Cleanup is best-effort; the original MSI database remains untouched.
        }
    }
}
