using Porta.Agent.Common.Runtime;

namespace Porta.Agent.Core.Tests.Runtime;

public sealed class AgentDataPathsTests
{
    [Fact]
    public void DefaultMode_PreservesExistingMachineWideMsiLocation()
    {
        string actual = AgentDataPaths.GetRootDirectory(
            runtimeMode: null,
            localApplicationDataRoot: @"C:\Users\tester\AppData\Local",
            commonApplicationDataRoot: @"C:\ProgramData");

        Assert.Equal(Path.GetFullPath(@"C:\ProgramData\PortaAgent"), actual);
    }

    [Fact]
    public void StoreMode_UsesPerUserApplicationDataLocation()
    {
        string actual = AgentDataPaths.GetRootDirectory(
            runtimeMode: "store",
            localApplicationDataRoot: @"C:\Users\tester\AppData\Local",
            commonApplicationDataRoot: @"C:\ProgramData");

        Assert.Equal(
            Path.GetFullPath(@"C:\Users\tester\AppData\Local\Reporta\AgentData"),
            actual);
    }

    [Fact]
    public void StoreMode_IsCaseInsensitiveAndIgnoresSurroundingWhitespace()
    {
        string actual = AgentDataPaths.GetRootDirectory(
            runtimeMode: " STORE ",
            localApplicationDataRoot: @"C:\Users\tester\AppData\Local",
            commonApplicationDataRoot: @"C:\ProgramData");

        Assert.Equal(
            Path.GetFullPath(@"C:\Users\tester\AppData\Local\Reporta\AgentData"),
            actual);
    }

    [Fact]
    public void ExplicitRoot_TakesPrecedenceOverRuntimeMode()
    {
        string actual = AgentDataPaths.GetRootDirectory(
            runtimeMode: "store",
            localApplicationDataRoot: @"C:\Users\tester\AppData\Local",
            commonApplicationDataRoot: @"C:\ProgramData",
            explicitRoot: @"D:\ReportaTestData");

        Assert.Equal(Path.GetFullPath(@"D:\ReportaTestData"), actual);
    }

    [Fact]
    public void LegacyFileMigration_CopiesExistingFileWithoutRemovingSource()
    {
        string root = Path.Combine(Path.GetTempPath(), "reporta-path-migration-tests", Guid.NewGuid().ToString("N"));
        string legacyRoot = Path.Combine(root, "legacy");
        string destinationRoot = Path.Combine(root, "store");
        string legacyFile = Path.Combine(legacyRoot, "security", "settings.json");
        string destinationFile = Path.Combine(destinationRoot, "security", "settings.json");
        Directory.CreateDirectory(Path.GetDirectoryName(legacyFile)!);
        File.WriteAllText(legacyFile, """{"port":17887}""");

        try
        {
            AgentDataPaths.TryMigrateLegacyFile(
                destinationFile,
                legacyRoot,
                new[] { "security", "settings.json" });

            Assert.Equal(File.ReadAllText(legacyFile), File.ReadAllText(destinationFile));
            Assert.True(File.Exists(legacyFile));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public void LegacyFileMigration_DoesNotOverwriteExistingStoreFile()
    {
        string root = Path.Combine(Path.GetTempPath(), "reporta-path-migration-tests", Guid.NewGuid().ToString("N"));
        string legacyRoot = Path.Combine(root, "legacy");
        string destinationRoot = Path.Combine(root, "store");
        string legacyFile = Path.Combine(legacyRoot, "settings.json");
        string destinationFile = Path.Combine(destinationRoot, "settings.json");
        Directory.CreateDirectory(legacyRoot);
        Directory.CreateDirectory(destinationRoot);
        File.WriteAllText(legacyFile, "legacy");
        File.WriteAllText(destinationFile, "store");

        try
        {
            AgentDataPaths.TryMigrateLegacyFile(destinationFile, legacyRoot, new[] { "settings.json" });
            Assert.Equal("store", File.ReadAllText(destinationFile));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

}
