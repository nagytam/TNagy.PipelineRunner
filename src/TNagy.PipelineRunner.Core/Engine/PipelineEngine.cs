using TNagy.PipelineRunner.Execution;
using TNagy.PipelineRunner.Expressions;
using TNagy.PipelineRunner.Logging;
using TNagy.PipelineRunner.Model;
using TNagy.PipelineRunner.Steps;

namespace TNagy.PipelineRunner.Engine;

/// <summary>Runs a provider-neutral pipeline: orders jobs, evaluates conditions, and dispatches steps to handlers.</summary>
public sealed class PipelineEngine
{
    private readonly IReadOnlyList<IStepHandler> _handlers;
    private readonly IRunLogger _log;

    public PipelineEngine(IEnumerable<IStepHandler> handlers, IRunLogger log)
    {
        _handlers = handlers.ToList();
        _log = log;
    }

    public async Task<RunResult> RunAsync(PipelineDefinition pipeline, RunOptions options, CancellationToken cancellationToken = default)
    {
        foreach (var warning in pipeline.Warnings)
            _log.Warn(warning);

        var jobs = JobOrdering.Plan(pipeline.Jobs, options.JobId);
        var workspace = Path.GetFullPath(options.Workspace);

        if (options.DryRun)
        {
            _log.Info($"Dry run of '{pipeline.Name}' ({pipeline.Provider}), backend '{options.Backend.Name}':");
            foreach (var job in jobs)
            {
                var image = job.ContainerImage ?? options.DefaultImage ?? "(none)";
                _log.Info($"  Job '{job.Id}' after [{string.Join(", ", job.DependsOn)}], image {image}");
                foreach (var step in job.Steps)
                    _log.Info($"    - {step.Label} ({step.Kind})");
            }
            return new RunResult(jobs.Select(j => new JobResult(j.Id, RunStatus.Skipped, [])).ToList());
        }

        var baseVariables = BuildBaseVariables(pipeline, options);
        var conditionScope = new ExpressionScope(baseVariables, options.Secrets, workspace, pipeline.Syntax, _log);
        var results = new Dictionary<string, JobResult>(StringComparer.OrdinalIgnoreCase);

        foreach (var job in jobs)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var dependencyFailed = job.DependsOn.Any(d => results[d].Status != RunStatus.Succeeded);
            if (!ConditionEvaluator.Evaluate(job.Condition, dependencyFailed, conditionScope, $"job '{job.Id}'"))
            {
                _log.Info($"Job '{job.Id}' skipped.");
                results[job.Id] = new JobResult(job.Id, RunStatus.Skipped, []);
                continue;
            }

            results[job.Id] = await RunJobAsync(pipeline, job, options, cancellationToken);
        }

        return new RunResult(jobs.Select(j => results[j.Id]).ToList());
    }

    private async Task<JobResult> RunJobAsync(
        PipelineDefinition pipeline, JobDefinition job, RunOptions options, CancellationToken cancellationToken)
    {
        var image = job.ContainerImage ?? options.DefaultImage;
        var workspace = Path.GetFullPath(options.Workspace);
        _log.Info($"Job '{job.DisplayName}' ({job.Id}) started on backend '{options.Backend.Name}'.");

        IJobSession session;
        try
        {
            session = await options.Backend.StartJobAsync(new JobEnvironment(job.Id, workspace, image), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Error($"Job '{job.Id}' could not start: {ex.Message}");
            return new JobResult(job.Id, RunStatus.Failed, []);
        }

        await using (session)
        {
            var variables = BuildJobVariables(pipeline, job, options, session.WorkspacePath);
            var steps = new List<StepResult>();
            var failed = false;

            foreach (var step in job.Steps)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var label = step.Label;

                var handler = _handlers.FirstOrDefault(h => h.CanHandle(step));
                if (handler is null)
                {
                    _log.Warn($"Step '{label}' has no registered handler and was skipped.");
                    steps.Add(new StepResult(label, RunStatus.Skipped, null));
                    continue;
                }

                var scope = new ExpressionScope(variables, options.Secrets, session.WorkspacePath, pipeline.Syntax, _log);
                if (!ConditionEvaluator.Evaluate(step.Condition, failed, scope, $"step '{label}'"))
                {
                    _log.Info($"Step '{label}' skipped.");
                    steps.Add(new StepResult(label, RunStatus.Skipped, null));
                    continue;
                }

                _log.Info($"Step '{label}' started.");
                var exitCode = await ExecuteStepAsync(handler, step, job, session, variables, options, pipeline.Syntax, cancellationToken);

                if (exitCode == 0)
                {
                    _log.Info($"Step '{label}' succeeded.");
                    steps.Add(new StepResult(label, RunStatus.Succeeded, 0));
                }
                else if (step.ContinueOnError)
                {
                    _log.Warn($"Step '{label}' failed with exit code {exitCode}; continuing because continue-on-error is set.");
                    steps.Add(new StepResult(label, RunStatus.Succeeded, exitCode));
                }
                else
                {
                    _log.Error($"Step '{label}' failed with exit code {exitCode}.");
                    steps.Add(new StepResult(label, RunStatus.Failed, exitCode));
                    failed = true;
                }
            }

            var status = failed ? RunStatus.Failed : RunStatus.Succeeded;
            _log.Info($"Job '{job.Id}' {(failed ? "failed" : "succeeded")}.");
            return new JobResult(job.Id, status, steps);
        }
    }

    private async Task<int> ExecuteStepAsync(
        IStepHandler handler,
        StepDefinition step,
        JobDefinition job,
        IJobSession session,
        IReadOnlyDictionary<string, string> variables,
        RunOptions options,
        ExpressionSyntax syntax,
        CancellationToken cancellationToken)
    {
        try
        {
            var context = new StepContext(step, job, session, variables, options.Secrets, syntax, _log);
            var outcome = await handler.ExecuteAsync(context, cancellationToken);
            if (outcome.Message is not null) _log.Info(outcome.Message);
            return outcome.ExitCode;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _log.Error($"Step '{step.Label}' threw an exception: {ex.Message}");
            return -1;
        }
    }

    private static Dictionary<string, string> BuildBaseVariables(PipelineDefinition pipeline, RunOptions options)
    {
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Merge(variables, pipeline.Variables);
        Merge(variables, options.Variables);
        return variables;
    }

    /// <summary>Predefined values, then pipeline, job and CLI variables, with the workspace path as seen by the job.</summary>
    private static Dictionary<string, string> BuildJobVariables(
        PipelineDefinition pipeline, JobDefinition job, RunOptions options, string workspacePath)
    {
        var variables = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Build.SourcesDirectory"] = workspacePath,
            ["Build.Repository.LocalPath"] = workspacePath,
            ["System.DefaultWorkingDirectory"] = workspacePath,
            ["Agent.BuildDirectory"] = workspacePath,
            ["Agent.OS"] = "Linux",
            ["Build.Reason"] = "Manual",
            ["CI"] = "true",
            ["TNAGY_PIPELINE_RUNNER"] = "true",
        };
        Merge(variables, pipeline.Variables);
        Merge(variables, job.Variables);
        Merge(variables, options.Variables);

        // Environment variable names cannot contain dots, so shell-friendly aliases are added as well.
        foreach (var (name, value) in variables.ToList())
        {
            if (name.Any(c => c is '.' or '-'))
                variables.TryAdd(name.Replace('.', '_').Replace('-', '_').ToUpperInvariant(), value);
        }
        return variables;
    }

    private static void Merge(Dictionary<string, string> target, IEnumerable<KeyValuePair<string, string>> source)
    {
        foreach (var (name, value) in source)
            target[name] = value;
    }
}
