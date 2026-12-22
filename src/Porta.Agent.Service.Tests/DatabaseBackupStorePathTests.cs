using Porta.Agent.Service;

namespace Porta.Agent.Service.Tests;

public sealed class DatabaseBackupStorePathTests
{
    [Fact]
    public void StoreRuntime_UsesPerUserDataRootForBackups()
    {
        string root = Path.Combine(Path.GetTempPath(), "Reporta", Guid.NewGuid().ToString("N"));

        string actual = DatabaseBackupWorker.GetBackupDirectory(storeRuntime: true, storeDataRoot: root);

        Assert.Equal(Path.Combine(root, "backups"), actual);
    }
}
