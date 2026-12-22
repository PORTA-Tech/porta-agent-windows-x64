using System.Security.Cryptography;
using System.Text;
using Porta.Agent.Core.Security;

namespace Porta.Agent.Core.Tests.Security;

public sealed class SecretsStoreDpapiMigrationTests
{
    [Fact]
    public void StoreRuntime_CanReadLegacyMachineProtectedSecret()
    {
        byte[] plaintext = RandomNumberGenerator.GetBytes(32);
        byte[] entropy = Encoding.UTF8.GetBytes("PORTA/install_secret/v1");
        byte[] legacyProtected = ProtectedData.Protect(
            plaintext,
            entropy,
            DataProtectionScope.LocalMachine);

        byte[] actual = Secrets.UnprotectWithCompatibleScope(
            legacyProtected,
            entropy,
            storeRuntime: true);

        Assert.Equal(plaintext, actual);
    }

    [Fact]
    public void StoreRuntime_ReadsCurrentUserProtectedSecretWithoutFallback()
    {
        byte[] plaintext = RandomNumberGenerator.GetBytes(32);
        byte[] entropy = Encoding.UTF8.GetBytes("PORTA/install_secret/v1");
        byte[] currentUserProtected = ProtectedData.Protect(
            plaintext,
            entropy,
            DataProtectionScope.CurrentUser);

        byte[] actual = Secrets.UnprotectWithCompatibleScope(
            currentUserProtected,
            entropy,
            storeRuntime: true);

        Assert.Equal(plaintext, actual);
    }
}
