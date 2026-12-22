using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Porta.Agent.LocalApi;
using Porta.Agent.Service;

namespace Porta.Agent.Service.Tests;

public sealed class AgentServiceStoreCompositionTests
{
    [Fact]
    public void StoreRuntime_ExcludesMachineOnlyWorkersAndKeepsUserModeBackup()
    {
        var services = new ServiceCollection();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var settings = new LocalApiRuntimeSettings(
            Port: 17887,
            AuthToken: "test-token",
            LocalApiAuthReady: true,
            LocalApiAuthError: null,
            CreatedAtUtc: now,
            UpdatedAtUtc: now);

        AgentService.ConfigureServices(services, settings, storeRuntime: true);

        string[] hostedServices = services
            .Where(descriptor => descriptor.ServiceType == typeof(IHostedService))
            .Select(descriptor => descriptor.ImplementationType?.Name ?? string.Empty)
            .ToArray();

        Assert.Contains("DatabaseBackupWorker", hostedServices);
        Assert.DoesNotContain("CurrentSessionUserAgentWatchdog", hostedServices);
        Assert.DoesNotContain("DefenderExclusionWorker", hostedServices);
        Assert.DoesNotContain("AgentUpdateWorker", hostedServices);
    }

    [Fact]
    public void MsiRuntime_RetainsExistingMachineOnlyWorkers()
    {
        var services = new ServiceCollection();
        DateTimeOffset now = DateTimeOffset.UtcNow;
        var settings = new LocalApiRuntimeSettings(
            Port: 17887,
            AuthToken: "test-token",
            LocalApiAuthReady: true,
            LocalApiAuthError: null,
            CreatedAtUtc: now,
            UpdatedAtUtc: now);

        AgentService.ConfigureServices(services, settings, storeRuntime: false);

        string[] hostedServices = services
            .Where(descriptor => descriptor.ServiceType == typeof(IHostedService))
            .Select(descriptor => descriptor.ImplementationType?.Name ?? string.Empty)
            .ToArray();

        Assert.Contains("CurrentSessionUserAgentWatchdog", hostedServices);
        Assert.Contains("DefenderExclusionWorker", hostedServices);
        Assert.Contains("AgentUpdateWorker", hostedServices);
    }
}
