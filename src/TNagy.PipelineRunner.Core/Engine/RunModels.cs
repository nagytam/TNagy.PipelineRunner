using TNagy.PipelineRunner.Execution;

namespace TNagy.PipelineRunner.Engine;

public enum RunStatus
{
    Succeeded,
    Failed,
    Skipped,
}

public sealed record StepResult(string Name, RunStatus Status, int? ExitCode);

public sealed record JobResult(string JobId, RunStatus Status, IReadOnlyList<StepResult> Steps);

public sealed record RunResult(IReadOnlyList<JobResult> Jobs)
{
    public bool Succeeded => Jobs.All(j => j.Status != RunStatus.Failed);
}

public sealed class RunOptions
{
    /// <summary>Where jobs run.</summary>
    public required IExecutionBackend Backend { get; init; }

    /// <summary>Workspace on the host (the repository root).</summary>
    public required string Workspace { get; init; }

    /// <summary>Container image for jobs that do not name one. Used by container backends.</summary>
    public string? DefaultImage { get; init; }

    /// <summary>Extra variables. They override pipeline and job variables.</summary>
    public IReadOnlyDictionary<string, string> Variables { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Values for <c>${{ secrets.NAME }}</c>.</summary>
    public IReadOnlyDictionary<string, string> Secrets { get; init; } =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

    /// <summary>Run only this job and the jobs it depends on.</summary>
    public string? JobId { get; init; }

    /// <summary>Print the plan without running anything.</summary>
    public bool DryRun { get; init; }
}
