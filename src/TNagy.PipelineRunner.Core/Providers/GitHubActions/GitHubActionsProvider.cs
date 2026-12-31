using TNagy.PipelineRunner.Model;
using TNagy.PipelineRunner.Providers.Yaml;
using TNagy.PipelineRunner.Steps;
using YamlDotNet.RepresentationModel;

namespace TNagy.PipelineRunner.Providers.GitHubActions;

/// <summary>Reads GitHub Actions workflow files (<c>.github/workflows/*.yml</c>).</summary>
public sealed class GitHubActionsProvider : IPipelineProvider
{
    public string Name => "github";

    public bool CanParse(string sourcePath, string content)
    {
        var root = YamlNodes.TryParseRoot(content);
        return root is not null && root.Has("on") && root.Has("jobs");
    }

    public PipelineDefinition Parse(string sourcePath, string content)
    {
        var root = YamlNodes.ParseRoot(content);
        var pipeline = new PipelineDefinition
        {
            Name = root.Str("name") ?? Path.GetFileName(sourcePath),
            SourcePath = sourcePath,
            Provider = Name,
            Syntax = ExpressionSyntax.GitHub,
        };
        root.Get("env").CopyStringPairs(pipeline.Variables);

        var workflowDefaults = ReadRunDefaults(root.Get("defaults").Map(), RunDefaults.None);
        var jobs = root.Get("jobs").Map() ?? throw new FormatException("The workflow does not define any jobs.");

        foreach (var (jobId, jobNode) in jobs.Entries())
        {
            var jobMap = jobNode.Map();
            if (jobMap is null)
            {
                pipeline.Warnings.Add($"Job '{jobId}' is not a mapping and was skipped.");
                continue;
            }
            if (jobMap.Has("uses"))
            {
                pipeline.Warnings.Add($"Job '{jobId}' calls a reusable workflow, which is not supported; skipped.");
                continue;
            }

            var job = new JobDefinition
            {
                Id = jobId,
                DisplayName = jobMap.Str("name") ?? jobId,
                Condition = jobMap.Str("if"),
            };
            job.DependsOn.AddRange(jobMap.Get("needs").ReadStrings());
            job.ContainerImage = jobMap.Get("container") switch
            {
                YamlScalarNode scalar => scalar.Value,
                YamlMappingNode map => map.Str("image"),
                _ => null,
            };
            jobMap.Get("env").CopyStringPairs(job.Variables);

            if (jobMap.Get("strategy").Map().Has("matrix"))
                pipeline.Warnings.Add($"Job '{jobId}': matrix strategy is not expanded; the job runs once.");
            if (jobMap.Has("services"))
                pipeline.Warnings.Add($"Job '{jobId}': services are not started and were ignored.");

            var jobDefaults = ReadRunDefaults(jobMap.Get("defaults").Map(), workflowDefaults);
            var index = 0;
            foreach (var stepNode in jobMap.Get("steps").Items())
            {
                index++;
                var step = ParseStep(stepNode, jobId, index, jobDefaults, pipeline.Warnings);
                if (step is not null) job.Steps.Add(step);
            }
            pipeline.Jobs.Add(job);
        }

        return pipeline;
    }

    private static StepDefinition? ParseStep(
        YamlNode node, string jobId, int index, RunDefaults defaults, List<string> warnings)
    {
        var map = node.Map();
        if (map is null)
        {
            warnings.Add($"Job '{jobId}' step {index} is not a mapping and was skipped.");
            return null;
        }

        var step = new StepDefinition
        {
            Id = map.Str("id") ?? $"step{index}",
            DisplayName = map.Str("name") ?? "",
            Condition = map.Str("if"),
            ContinueOnError = map.Str("continue-on-error") == "true",
        };
        map.Get("env").CopyStringPairs(step.Env);

        if (map.Str("run") is { } script)
        {
            step.Kind = StepKind.Script;
            step.Script = script;
            step.Shell = map.Str("shell") ?? defaults.Shell ?? "bash";
            step.WorkingDirectory = map.Str("working-directory") ?? defaults.WorkingDirectory;
        }
        else if (map.Str("uses") is { } uses)
        {
            step.Kind = StepKind.Action;
            step.Reference = uses;
            map.Get("with").CopyStringPairs(step.Inputs);
        }
        else
        {
            warnings.Add($"Job '{jobId}' step {index} has neither 'run' nor 'uses' and was skipped.");
            return null;
        }
        return step;
    }

    private static RunDefaults ReadRunDefaults(YamlMappingNode? defaults, RunDefaults parent)
    {
        var run = defaults.Get("run").Map();
        return new RunDefaults(
            run.Str("shell") ?? parent.Shell,
            run.Str("working-directory") ?? parent.WorkingDirectory);
    }

    private sealed record RunDefaults(string? Shell, string? WorkingDirectory)
    {
        public static readonly RunDefaults None = new(null, null);
    }
}
