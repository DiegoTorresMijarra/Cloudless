using System.Text.RegularExpressions;
using DeviceCloud.Agent.Pc.Core.Platform;

namespace DeviceCloud.Agent.Pc.Cli;

/// <summary>
/// The files the agent writes in its folders. Only these names are ever deleted, one by one and never a folder with its
/// content: the folders come from variables of the environment and may hold things of the user.
/// </summary>
internal static partial class AgentData
{
    [GeneratedRegex(@"^(state\.db(\.corrupt-[0-9]{8}T[0-9]{9}Z)?(-wal|-shm|-journal)?|commands\.signal|restore-[0-9a-f-]+\.jsonl(\.[A-Za-z0-9]+)?)$")]
    private static partial Regex StateFile();

    [GeneratedRegex(@"^(credential\.(json|bin)|\.credential-[0-9a-f]+\.tmp|ca\.pem(\.tmp)?)$")]
    private static partial Regex ConfigFile();

    [GeneratedRegex(@"^agent-[0-9]{8}(\.[0-9]+)?\.log$")]
    private static partial Regex LogFile();

    /// <summary>Returns what could not be deleted. The instance lock must be held.</summary>
    public static List<string> Delete(AgentPaths paths)
    {
        var left = new List<string>();
        // A linked logs folder is not the one the agent made: it is not entered.
        if (new DirectoryInfo(paths.Logs.Value).LinkTarget is null)
            DeleteFiles(paths.Logs.Value, LogFile(), left);
        DeleteFiles(paths.State.Value, StateFile(), left);
        DeleteFiles(paths.Config.Value, ConfigFile(), left);
        return left;
    }

    /// <summary>After releasing the lock: its file, and the folders that are left empty.</summary>
    public static void DeleteEmptyFolders(AgentPaths paths)
    {
        Try(() => File.Delete(Path.Combine(paths.Config.Value, "agent.lock")));
        foreach (var folder in new[] { paths.Logs.Value, paths.State.Value, paths.Config.Value })
        {
            if (Path.IsPathFullyQualified(folder) && new DirectoryInfo(folder) is { Exists: true, LinkTarget: null })
                Try(() => Directory.Delete(folder, recursive: false));
        }
    }

    private static void DeleteFiles(string folder, Regex names, List<string> left)
    {
        // A relative folder would be resolved from wherever the command runs.
        if (!Path.IsPathFullyQualified(folder) || !Directory.Exists(folder))
            return;
        foreach (var file in Directory.EnumerateFiles(folder))
        {
            // Deleting a link removes the link, never what it points to.
            if (names.IsMatch(Path.GetFileName(file)) && !Try(() => File.Delete(file)))
                left.Add(file);
        }
    }

    private static bool Try(Action action)
    {
        try
        {
            action();
            return true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}
