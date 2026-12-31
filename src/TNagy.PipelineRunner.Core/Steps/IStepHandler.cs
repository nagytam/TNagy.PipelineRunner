using TNagy.PipelineRunner.Execution;
using TNagy.PipelineRunner.Expressions;
using TNagy.PipelineRunner.Logging;
using TNagy.PipelineRunner.Model;

namespace TNagy.PipelineRunner.Steps;

/// <summary>
/// Executes one kind of step. Handlers are tried in registration order; the first whose
/// <see cref="CanHandle"/> returns true runs the step. Steps no handler accepts are skipped with a warning.
/// </summary>
public interface IStepHandler
{
    bool CanHandle(StepDefinition step);
    Task<StepOutcome> ExecuteAsync(StepContext context, CancellationToken cancellationToken);
}

public sealed record StepOutcome(int ExitCode, string? Message = null);

public sealed record StepContext(
    StepDefinition Step,
    JobDefinition Job,
    IJobSession Session,
    IReadOnlyDictionary<string, string> Variables,
    IReadOnlyDictionary<string, string> Secrets,
    ExpressionSyntax Syntax,
    IRunLogger Log)
{
    public ExpressionScope CreateScope(IReadOnlyDictionary<string, string>? variables = null) =>
        new(variables ?? Variables, Secrets, Session.WorkspacePath, Syntax, Log);
}
