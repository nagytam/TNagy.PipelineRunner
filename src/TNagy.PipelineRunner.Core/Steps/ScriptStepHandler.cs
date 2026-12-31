using TNagy.PipelineRunner.Execution;
using TNagy.PipelineRunner.Expressions;
using TNagy.PipelineRunner.Model;

namespace TNagy.PipelineRunner.Steps;

/// <summary>Runs <see cref="StepKind.Script"/> steps in the job's execution backend.</summary>
public sealed class ScriptStepHandler : IStepHandler
{
    public bool CanHandle(StepDefinition step) => step.Kind == StepKind.Script;

    public async Task<StepOutcome> ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        var step = context.Step;

        // Step-level env values may refer to pipeline variables, so they are resolved first.
        var environment = new Dictionary<string, string>(context.Variables, StringComparer.OrdinalIgnoreCase);
        foreach (var (name, value) in step.Env)
            environment[name] = ExpressionResolver.Resolve(value, context.CreateScope(environment));

        var scope = context.CreateScope(environment);
        var script = ExpressionResolver.Resolve(step.Script, scope);
        var workingDirectory = ExpressionResolver.Resolve(step.WorkingDirectory, scope);

        var invocation = new ScriptInvocation(
            step.Label,
            script,
            step.Shell ?? "bash",
            workingDirectory,
            environment);

        var exitCode = await context.Session.RunScriptAsync(invocation, context.Log, cancellationToken);
        return new StepOutcome(exitCode);
    }
}
