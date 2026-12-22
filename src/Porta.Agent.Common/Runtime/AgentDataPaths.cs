using System.Runtime.InteropServices;
using System.Text;

namespace Porta.Agent.Common.Runtime;

/// <summary>
/// Resolves the shared writable data root for the Windows agent processes.
/// MSI mode deliberately retains the historical ProgramData location. Store mode
/// uses a per-user location. An explicit root override is provided for tests and
/// controlled migration tooling.
/// </summary>
public static class AgentDataPaths
{
    public const string RuntimeModeEnvironmentVariable = "PORTA_RUNTIME_MODE";
    public const string DataRootEnvironmentVariable = "PORTA_DATA_ROOT";
    public const string StoreRuntimeMode = "store";

    private const int ErrorInsufficientBuffer = 122;

    public static bool IsStoreRuntime
    {
        get
        {
            if (string.Equals(
                System.Environment.GetEnvironmentVariable(RuntimeModeEnvironmentVariable)?.Trim(),
                StoreRuntimeMode,
                StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // MSIX does not provide a supported way to set arbitrary process
            // environment variables in its manifest. Detect package identity so
            // the Store build selects per-user paths even on its first launch.
            return IsPackagedProcess();
        }
    }

    private static bool IsPackagedProcess()
    {
        try
        {
            uint length = 0;
            int result = GetCurrentPackageFullName(ref length, null);
            return result == ErrorInsufficientBuffer || result == 0;
        }
        catch
        {
            // Keep unpackaged/MSI operation working on systems where the API
            // cannot be queried; the explicit runtime-mode override remains available.
            return false;
        }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int GetCurrentPackageFullName(
        ref uint packageFullNameLength,
        StringBuilder? packageFullName);

    public static string GetRootDirectory()
    {
        string? explicitRoot = System.Environment.GetEnvironmentVariable(DataRootEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            return Path.GetFullPath(explicitRoot);
        }

        string? runtimeMode = IsStoreRuntime ? StoreRuntimeMode : null;
        string localApplicationData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData);
        string commonApplicationData = System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData);

        return GetRootDirectory(runtimeMode, localApplicationData, commonApplicationData);
    }

    /// <summary>
    /// Pure resolver overload so runtime-mode selection can be tested without
    /// changing process-wide environment variables or touching real user data.
    /// </summary>
    public static string GetRootDirectory(
        string? runtimeMode,
        string localApplicationDataRoot,
        string commonApplicationDataRoot,
        string? explicitRoot = null)
    {
        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            return Path.GetFullPath(explicitRoot);
        }

        if (string.Equals(runtimeMode?.Trim(), StoreRuntimeMode, StringComparison.OrdinalIgnoreCase))
        {
            return Path.GetFullPath(Path.Combine(localApplicationDataRoot, "Reporta", "AgentData"));
        }

        // Preserve the existing MSI data location until its own migration path is implemented.
        return Path.GetFullPath(Path.Combine(commonApplicationDataRoot, "PortaAgent"));
    }

    /// <summary>
    /// Resolves per-user preference/log state. Store mode keeps it inside the Reporta
    /// per-user data root; the existing MSI channel retains its historical LocalAppData path.
    /// </summary>
    public static string GetUserPath(params string[] relativeSegments)
    {
        ArgumentNullException.ThrowIfNull(relativeSegments);

        string root = IsStoreRuntime
            ? GetRootDirectory()
            : Path.Combine(
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                "PortaAgent");

        string path = CombineValidated(root, relativeSegments);
        if (IsStoreRuntime && HasNoExplicitDataRootOverride())
        {
            string legacyRoot = Path.Combine(
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
                "PortaAgent");
            TryMigrateLegacyFile(path, legacyRoot, relativeSegments);
        }

        return path;
    }

    public static string GetPath(params string[] relativeSegments)
    {
        ArgumentNullException.ThrowIfNull(relativeSegments);

        string root = GetRootDirectory();
        string path = CombineValidated(root, relativeSegments);
        if (IsStoreRuntime && HasNoExplicitDataRootOverride())
        {
            string legacyRoot = Path.Combine(
                System.Environment.GetFolderPath(System.Environment.SpecialFolder.CommonApplicationData),
                "PortaAgent");
            TryMigrateLegacyFile(path, legacyRoot, relativeSegments);
        }

        return path;
    }

    private static string CombineValidated(string root, string[] relativeSegments)
    {
        string path = root;
        foreach (string segment in relativeSegments)
        {
            if (string.IsNullOrWhiteSpace(segment) || Path.IsPathRooted(segment))
            {
                throw new ArgumentException("Data path segments must be non-empty relative paths.", nameof(relativeSegments));
            }

            path = Path.Combine(path, segment);
        }

        return path;
    }

    private static bool HasNoExplicitDataRootOverride() =>
        string.IsNullOrWhiteSpace(System.Environment.GetEnvironmentVariable(DataRootEnvironmentVariable));

    internal static void TryMigrateLegacyFile(string destinationPath, string legacyRoot, string[] relativeSegments)
    {
        // Log files are append-only diagnostics, not durable product state. Avoid copying a
        // log while the MSI process may still be appending to it.
        if (relativeSegments.Length == 0
            || string.Equals(Path.GetExtension(relativeSegments[^1]), ".log", StringComparison.OrdinalIgnoreCase)
            || File.Exists(destinationPath)
            || Directory.Exists(destinationPath))
        {
            return;
        }

        string legacyPath = Path.Combine(new[] { legacyRoot }.Concat(relativeSegments).ToArray());
        if (!File.Exists(legacyPath))
        {
            return;
        }

        string? destinationDirectory = Path.GetDirectoryName(destinationPath);
        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            throw new InvalidOperationException("Migrated data file must have a parent directory.");
        }

        Directory.CreateDirectory(destinationDirectory);
        string temporaryPath = destinationPath + "." + Guid.NewGuid().ToString("N") + ".migration.tmp";
        try
        {
            bool copiedStableSnapshot = false;
            for (int attempt = 0; attempt < 3; attempt++)
            {
                var before = new FileInfo(legacyPath);
                long beforeLength = before.Length;
                DateTime beforeWriteUtc = before.LastWriteTimeUtc;

                File.Copy(legacyPath, temporaryPath, overwrite: true);

                var after = new FileInfo(legacyPath);
                if (beforeLength == after.Length && beforeWriteUtc == after.LastWriteTimeUtc)
                {
                    copiedStableSnapshot = true;
                    break;
                }

                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }

            if (!copiedStableSnapshot)
            {
                throw new IOException($"Legacy data file changed during migration: {legacyPath}");
            }

            try
            {
                File.Move(temporaryPath, destinationPath, overwrite: false);
            }
            catch (IOException) when (File.Exists(destinationPath))
            {
                // Another packaged process completed the same one-time copy.
            }
        }
        finally
        {
            try
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
            catch
            {
                // The original file remains intact; cleanup can be retried later.
            }
        }
    }
}
