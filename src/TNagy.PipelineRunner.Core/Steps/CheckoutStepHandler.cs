using TNagy.PipelineRunner.Model;

namespace TNagy.PipelineRunner.Steps;

/// <summary>
/// Handles checkout actions (<c>actions/checkout</c>, Azure <c>checkout:</c>). The pipeline runs
/// against the local workspace, so the checkout is acknowledged rather than performed.
/// </summary>
public sealed class CheckoutStepHandler : IStepHandler
{
    public bool CanHandle(StepDefinition step) =>
        step.Kind == StepKind.Action && ActionName(step.Reference) is "actions/checkout" or "checkout";

    public Task<StepOutcome> ExecuteAsync(StepContext context, CancellationToken cancellationToken)
    {
        context.Log.Info($"Checkout skipped: the sources are already at '{context.Session.WorkspacePath}'.");
        return Task.FromResult(new StepOutcome(0));
    }

    /// <summary>Strips the version suffix: <c>actions/checkout@v4</c> becomes <c>actions/checkout</c>.</summary>
    private static string ActionName(string? reference) => (reference ?? "").Split('@')[0].Trim();
}
