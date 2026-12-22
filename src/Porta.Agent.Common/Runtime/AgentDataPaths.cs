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

    public static string GetPath(params string[] relativeSegments)
    {
        ArgumentNullException.ThrowIfNull(relativeSegments);

        string root = GetRootDirectory();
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
}
