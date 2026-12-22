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
}
