using TNagy.PipelineRunner.Model;
using TNagy.PipelineRunner.Providers.Yaml;
using TNagy.PipelineRunner.Steps;
using YamlDotNet.RepresentationModel;

namespace TNagy.PipelineRunner.Providers.AzureDevOps;

/// <summary>Reads Azure Pipelines YAML files (<c>azure-pipelines.yml</c>).</summary>
public sealed class AzureDevOpsProvider : IPipelineProvider
{
    private static readonly string[] ScriptKeys = ["script", "bash", "pwsh", "powershell"];

    public string Name => "azure";

    public bool CanParse(string sourcePath, string content)
    {
        var root = YamlNodes.TryParseRoot(content);
        return root is not null
            && !root.Has("on")
            && (root.Has("stages") || root.Has("jobs") || root.Has("steps"));
    }

    public PipelineDefinition Parse(string sourcePath, string content)
    {
        var root = YamlNodes.ParseRoot(content);
        var pipeline = new PipelineDefinition
        {
            Name = root.Str("name") ?? Path.GetFileName(sourcePath),
            SourcePath = sourcePath,
            Provider = Name,
            Syntax = ExpressionSyntax.AzureMacros,
        };
        ReadVariables(root.Get("variables"), pipeline.Variables, pipeline.Warnings);

        if (root.Has("stages"))
        {
            ParseStages(root.Get("stages"), pipeline);
        }
        else if (root.Has("jobs"))
        {
            ParseJobs(root.Get("jobs").Items(), null, [], null, pipeline);
        }
        else
        {
            var job = new JobDefinition { Id = "default", DisplayName = "default" };
            ParseSteps(root.Get("steps"), job, pipeline.Warnings);
            pipeline.Jobs.Add(job);
        }

        return pipeline;
    }

    private static void ParseStages(YamlNode? stagesNode, PipelineDefinition pipeline)
    {
        var stageJobs = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        string? previousStage = null;
        var stageIndex = 0;

        foreach (var stageNode in stagesNode.Items())
        {
            stageIndex++;
            var stage = stageNode.Map();
            if (stage is null)
            {
                pipeline.Warnings.Add($"Stage {stageIndex} is not a mapping and was skipped.");
                continue;
            }

            var stageId = stage.Str("stage") ?? $"stage{stageIndex}";
            var dependsOn = stage.Get("dependsOn");
            var stageDependencies = new List<string>();
            if (dependsOn is null)
            {
                // Azure runs a stage after the previous one unless dependsOn says otherwise.
                if (previousStage is not null) stageDependencies.Add(previousStage);
            }
            else
            {
                stageDependencies.AddRange(dependsOn.ReadStrings());
            }

            var inherited = new List<string>();
            foreach (var dependency in stageDependencies)
            {
                if (stageJobs.TryGetValue(dependency, out var jobIds))
                    inherited.AddRange(jobIds);
                else
                    pipeline.Warnings.Add($"Stage '{stageId}' depends on unknown stage '{dependency}'.");
            }

            stageJobs[stageId] = ParseJobs(stage.Get("jobs").Items(), stageId, inherited, stage.Str("condition"), pipeline);
            previousStage = stageId;
        }
    }

    private static List<string> ParseJobs(
        IEnumerable<YamlNode> jobNodes,
        string? prefix,
        IReadOnlyList<string> inherited,
        string? stageCondition,
        PipelineDefinition pipeline)
    {
        var added = new List<string>();
        var localIds = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var pending = new List<(JobDefinition Job, List<string> LocalDependencies)>();
        var index = 0;

        foreach (var jobNode in jobNodes)
        {
            index++;
            var jobMap = jobNode.Map();
            if (jobMap is null)
            {
                pipeline.Warnings.Add($"Job {index} is not a mapping and was skipped.");
                continue;
            }
            if (jobMap.Has("template"))
            {
                pipeline.Warnings.Add($"Job template '{jobMap.Str("template")}' is not expanded and was skipped.");
                continue;
            }

            var localId = jobMap.Str("job") ?? jobMap.Str("deployment") ?? $"job{index}";
            var fullId = prefix is null ? localId : $"{prefix}.{localId}";
            if (added.Contains(fullId, StringComparer.OrdinalIgnoreCase)
                || pipeline.Jobs.Any(j => j.Id.Equals(fullId, StringComparison.OrdinalIgnoreCase)))
            {
                fullId = $"{fullId}_{index}";
            }
            localIds[localId] = fullId;

            var job = new JobDefinition
            {
                Id = fullId,
                DisplayName = jobMap.Str("displayName") ?? localId,
                Condition = jobMap.Str("condition") ?? stageCondition,
            };
            job.DependsOn.AddRange(inherited);
            ReadVariables(jobMap.Get("variables"), job.Variables, pipeline.Warnings);

            if (jobMap.Get("container") is { } container)
            {
                if (container is YamlMappingNode containerMap && containerMap.Str("image") is { } image)
                    job.ContainerImage = image;
                else
                    pipeline.Warnings.Add($"Job '{localId}': container resources are not resolved; the default backend is used.");
            }

            var strategy = jobMap.Get("strategy").Map();
            if (strategy.Has("matrix"))
                pipeline.Warnings.Add($"Job '{localId}': matrix strategy is not expanded; the job runs once.");

            var steps = jobMap.Get("steps")
                ?? strategy.Get("runOnce").Map().Get("deploy").Map().Get("steps");
            ParseSteps(steps, job, pipeline.Warnings);

            pending.Add((job, jobMap.Get("dependsOn").ReadStrings()));
            added.Add(fullId);
        }

        // Job-level dependsOn names refer to other jobs in the same stage, so resolve them last.
        foreach (var (job, localDependencies) in pending)
        {
            foreach (var dependency in localDependencies)
            {
                if (localIds.TryGetValue(dependency, out var fullDependency))
                    job.DependsOn.Add(fullDependency);
                else
                    pipeline.Warnings.Add($"Job '{job.Id}' depends on unknown job '{dependency}'.");
            }
        }

        pipeline.Jobs.AddRange(pending.Select(p => p.Job));
        return added;
    }

    private static void ParseSteps(YamlNode? stepsNode, JobDefinition job, List<string> warnings)
    {
        var index = 0;
        foreach (var node in stepsNode.Items())
        {
            index++;
            var map = node.Map();
            if (map is null)
            {
                warnings.Add($"Step {index} of job '{job.Id}' is not a mapping and was skipped.");
                continue;
            }
            if (map.Has("template"))
            {
                warnings.Add($"Step template in job '{job.Id}' is not expanded and was skipped.");
                continue;
            }

            var step = new StepDefinition
            {
                Id = map.Str("name") ?? $"step{index}",
                DisplayName = map.Str("displayName") ?? "",
                Condition = map.Str("condition"),
                ContinueOnError = map.Str("continueOnError") == "true",
                WorkingDirectory = map.Str("workingDirectory"),
            };
            map.Get("env").CopyStringPairs(step.Env);

            var scriptKey = ScriptKeys.FirstOrDefault(k => map.Has(k));
            if (scriptKey is not null)
            {
                step.Kind = StepKind.Script;
                step.Script = map.Str(scriptKey) ?? "";
                step.Shell = scriptKey is "script" or "bash" ? "bash" : "pwsh";
            }
            else if (map.Has("checkout"))
            {
                step.Kind = StepKind.Action;
                step.Reference = "checkout";
                step.Inputs["repository"] = map.Str("checkout") ?? "self";
            }
            else if (map.Str("task") is { } task)
            {
                map.Get("inputs").CopyStringPairs(step.Inputs);
                ConvertTask(task, step);
            }
            else
            {
                warnings.Add($"Step {index} of job '{job.Id}' has no supported action and was skipped.");
                continue;
            }

            job.Steps.Add(step);
        }
    }

    /// <summary>Inline Bash and PowerShell tasks are scripts; every other task is an action.</summary>
    private static void ConvertTask(string task, StepDefinition step)
    {
        step.Kind = StepKind.Action;
        step.Reference = task;

        var isBash = task.StartsWith("Bash@", StringComparison.OrdinalIgnoreCase);
        var isPowerShell = task.StartsWith("PowerShell@", StringComparison.OrdinalIgnoreCase);
        var inline = !step.Inputs.TryGetValue("targetType", out var targetType)
            || targetType.Equals("inline", StringComparison.OrdinalIgnoreCase);

        if ((isBash || isPowerShell) && inline && step.Inputs.TryGetValue("script", out var script))
        {
            step.Kind = StepKind.Script;
            step.Script = script;
            step.Shell = isBash ? "bash" : "pwsh";
            if (step.WorkingDirectory is null && step.Inputs.TryGetValue("workingDirectory", out var workingDirectory))
                step.WorkingDirectory = workingDirectory;
        }
    }

    private static void ReadVariables(YamlNode? node, IDictionary<string, string> target, List<string> warnings)
    {
        if (node is not YamlSequenceNode sequence)
        {
            node.CopyStringPairs(target);
            return;
        }

        // Azure also allows a list form: - name: X / value: Y
        foreach (var item in sequence.Children)
        {
            var map = item.Map();
            if (map is null) continue;
            if (map.Str("group") is { } group)
            {
                warnings.Add($"Variable group '{group}' is not resolved; supply its values with --var.");
            }
            else if (map.Str("name") is { } name)
            {
                target[name] = map.Str("value") ?? "";
            }
            else if (map.Has("template"))
            {
                warnings.Add("Variable template is not expanded.");
            }
        }
    }
}
