using TNagy.PipelineRunner.Logging;

namespace TNagy.PipelineRunner.Execution;

/// <summary>
/// Where jobs run: directly on the host, in a container, or in something else a plugin provides.
/// </summary>
public interface IExecutionBackend
{
    /// <summary>Short name used on the command line, e.g. <c>local</c> or <c>docker</c>.</summary>
    string Name { get; }

    /// <summary>Prepares the environment for one job. The session is disposed when the job ends.</summary>
    Task<IJobSession> StartJobAsync(JobEnvironment environment, CancellationToken cancellationToken);
}

/// <param name="JobId">Job being started.</param>
/// <param name="HostWorkspace">Absolute path of the workspace on the host.</param>
/// <param name="Image">Container image requested by the job or the CLI, if any.</param>
public sealed record JobEnvironment(string JobId, string HostWorkspace, string? Image);

/// <summary>State that persists across the steps of one job (for example, one container).</summary>
public interface IJobSession : IAsyncDisposable
{
    /// <summary>The workspace path as seen from inside the job.</summary>
    string WorkspacePath { get; }

    /// <summary>Runs one script and returns its exit code.</summary>
    Task<int> RunScriptAsync(ScriptInvocation invocation, IRunLogger log, CancellationToken cancellationToken);
}

/// <param name="Name">Step label, for logs.</param>
/// <param name="Script">Script text with expressions already resolved.</param>
/// <param name="Shell">Shell name, e.g. <c>bash</c> or <c>pwsh</c>.</param>
/// <param name="WorkingDirectory">Path relative to the workspace ("" means the workspace).</param>
/// <param name="Environment">Environment variables for the script.</param>
public sealed record ScriptInvocation(
    string Name,
    string Script,
    string Shell,
    string WorkingDirectory,
    IReadOnlyDictionary<string, string> Environment);
