using TNagy.PipelineRunner.Logging;

namespace TNagy.PipelineRunner.Execution;

/// <summary>
/// Runs each job in its own container. The workspace is bind-mounted at <c>/workspace</c>, and every
/// step runs with <c>docker exec</c>, so files written by one step are visible to the next.
/// </summary>
public sealed class DockerExecutionBackend : IExecutionBackend
{
    public string Name => "docker";

    /// <summary>Path or name of the docker client.</summary>
    public string DockerExecutable { get; init; } = "docker";

    public async Task<IJobSession> StartJobAsync(JobEnvironment environment, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(environment.Image))
            throw new InvalidOperationException(
                $"Job '{environment.JobId}' has no container image; pass --image or set the job's container.");

        var containerName = "tnpr-" + Guid.NewGuid().ToString("N")[..12];
        var (exitCode, _, stdErr) = await ProcessRunner.CaptureAsync(
            DockerExecutable,
            DockerCommandBuilder.RunDetached(containerName, environment.HostWorkspace, environment.Image),
            cancellationToken);

        if (exitCode != 0)
            throw new InvalidOperationException($"docker run failed (exit code {exitCode}): {stdErr.Trim()}");

        return new DockerJobSession(DockerExecutable, containerName);
    }

    private sealed class DockerJobSession(string dockerExecutable, string containerName) : IJobSession
    {
        public string WorkspacePath => DockerCommandBuilder.ContainerWorkspace;

        public Task<int> RunScriptAsync(ScriptInvocation invocation, IRunLogger log, CancellationToken cancellationToken)
        {
            var (fileName, arguments) = ShellCommand.Build(invocation.Shell, invocation.Script);
            var dockerArguments = DockerCommandBuilder.Exec(
                containerName,
                DockerCommandBuilder.ResolveWorkingDirectory(invocation.WorkingDirectory),
                invocation.Environment,
                fileName,
                arguments);
            return ProcessRunner.RunAsync(dockerExecutable, dockerArguments, null, null, log, cancellationToken);
        }

        public async ValueTask DisposeAsync()
        {
            // Cleanup must run even when the job was cancelled, so the token is not passed on.
            await ProcessRunner.CaptureAsync(dockerExecutable, DockerCommandBuilder.Remove(containerName), CancellationToken.None);
        }
    }
}
