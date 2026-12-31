namespace TNagy.PipelineRunner.Execution;

/// <summary>Builds <c>docker</c> command lines. Kept free of side effects so it can be unit tested.</summary>
public static class DockerCommandBuilder
{
    /// <summary>Path where the workspace is mounted inside the container.</summary>
    public const string ContainerWorkspace = "/workspace";

    /// <summary>Starts a container that stays alive until it is removed.</summary>
    public static IReadOnlyList<string> RunDetached(string containerName, string hostWorkspace, string image) =>
    [
        "run", "-d",
        "--name", containerName,
        "--volume", $"{hostWorkspace}:{ContainerWorkspace}",
        "--workdir", ContainerWorkspace,
        "--entrypoint", "sh",
        image,
        "-c", "while :; do sleep 3600; done",
    ];

    public static IReadOnlyList<string> Exec(
        string containerName,
        string containerWorkingDirectory,
        IReadOnlyDictionary<string, string> environment,
        string shellFileName,
        IEnumerable<string> shellArguments)
    {
        var args = new List<string> { "exec", "--workdir", containerWorkingDirectory };
        foreach (var (name, value) in environment)
        {
            args.Add("--env");
            args.Add($"{name}={value}");
        }
        args.Add(containerName);
        args.Add(shellFileName);
        args.AddRange(shellArguments);
        return args;
    }

    public static IReadOnlyList<string> Remove(string containerName) => ["rm", "-f", containerName];

    /// <summary>Maps a workspace-relative directory to its path inside the container.</summary>
    public static string ResolveWorkingDirectory(string relativeDirectory)
    {
        var path = (relativeDirectory ?? "").Replace('\\', '/').Trim();
        if (path.StartsWith('/')) return path;
        while (path.StartsWith("./", StringComparison.Ordinal)) path = path[2..];
        path = path.TrimEnd('/');
        return path.Length == 0 || path == "." ? ContainerWorkspace : $"{ContainerWorkspace}/{path}";
    }
}
