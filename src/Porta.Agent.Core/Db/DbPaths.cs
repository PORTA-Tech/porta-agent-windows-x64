using Porta.Agent.Common.Runtime;

namespace Porta.Agent.Core.Db;

internal static class DbPaths
{
    internal static string GetCoreStateDbPath()
    {
        string directory = AgentDataPaths.GetRootDirectory();
        Directory.CreateDirectory(directory);
        return Path.Combine(directory, "core-state.db");
    }
}
