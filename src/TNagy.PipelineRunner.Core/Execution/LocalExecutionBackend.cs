using TNagy.PipelineRunner.Logging;

namespace TNagy.PipelineRunner.Execution;

/// <summary>Runs jobs directly on the host, in the workspace directory.</summary>
public sealed class LocalExecutionBackend : IExecutionBackend
{
    public string Name => "local";

    public Task<IJobSession> StartJobAsync(JobEnvironment environment, CancellationToken cancellationToken)
    {
        IJobSession session = new LocalJobSession(Path.GetFullPath(environment.HostWorkspace));
        return Task.FromResult(session);
    }

    private sealed class LocalJobSession(string workspace) : IJobSession
    {
        public string WorkspacePath { get; } = workspace;

        public Task<int> RunScriptAsync(ScriptInvocation invocation, IRunLogger log, CancellationToken cancellationToken)
        {
            var directory = Path.GetFullPath(Path.Combine(WorkspacePath, invocation.WorkingDirectory));
            if (!Directory.Exists(directory))
            {
                log.Error($"Working directory '{directory}' does not exist.");
                return Task.FromResult(1);
            }

            var (fileName, arguments) = ShellCommand.Build(invocation.Shell, invocation.Script);
            return ProcessRunner.RunAsync(fileName, arguments, invocation.Environment, directory, log, cancellationToken);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
