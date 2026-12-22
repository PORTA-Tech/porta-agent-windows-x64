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

    public static bool IsStoreRuntime =>
        string.Equals(
            System.Environment.GetEnvironmentVariable(RuntimeModeEnvironmentVariable)?.Trim(),
            StoreRuntimeMode,
            StringComparison.OrdinalIgnoreCase);

    public static string GetRootDirectory()
    {
        string? explicitRoot = System.Environment.GetEnvironmentVariable(DataRootEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(explicitRoot))
        {
            return Path.GetFullPath(explicitRoot);
        }

        string? runtimeMode = System.Environment.GetEnvironmentVariable(RuntimeModeEnvironmentVariable);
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
                System.Environment.GetFolderPath(System.System.Environment.SpecialFolder.LocalApplicationData),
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
