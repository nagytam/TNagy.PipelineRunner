using System.Text.RegularExpressions;
using TNagy.PipelineRunner.Model;

namespace TNagy.PipelineRunner.Providers.Jenkins;

/// <summary>
/// Reads declarative Jenkinsfiles (a top-level <c>pipeline { }</c> block). Stages run one after another, as Jenkins does.
/// Supported: <c>environment</c>, string and text <c>parameters</c> (their defaults), <c>agent { docker { image } }</c>,
/// <c>sh</c>, <c>echo</c> and <c>dir</c> steps. Scripted pipelines, <c>when</c>, <c>post</c>, <c>parallel</c> and
/// most other steps are reported as warnings.
/// </summary>
public sealed class JenkinsProvider : IPipelineProvider
{
    private static readonly Regex DeclarativeHeader = new(@"(^|\n)\s*pipeline\s*\{", RegexOptions.Compiled);

    public string Name => "jenkins";

    public bool CanParse(string sourcePath, string content) => DeclarativeHeader.IsMatch(content);

    public PipelineDefinition Parse(string sourcePath, string content)
    {
        var pipelineBlock = GroovySubsetParser.Parse(content)
            .FirstOrDefault(n => n.Name == "pipeline" && n.Block is not null)
            ?? throw new FormatException("Only declarative Jenkinsfiles are supported (a top-level 'pipeline { }' block).");

        var pipeline = new PipelineDefinition
        {
            Name = Path.GetFileName(sourcePath),
            SourcePath = sourcePath,
            Provider = Name,
            Syntax = ExpressionSyntax.None,
        };
        var block = pipelineBlock.Block!;

        var pipelineImage = ReadAgentImage(Find(block, "agent"), pipeline.Warnings, "pipeline");
        ReadEnvironment(Find(block, "environment"), pipeline.Variables, pipeline.Warnings);
        ReadParameters(Find(block, "parameters"), pipeline.Variables);

        foreach (var node in block)
        {
            switch (node.Name)
            {
                case "agent":
                case "environment":
                case "stages":
                case "parameters":
                case "tools":
                case "triggers":
                    break;
                case "post":
                    pipeline.Warnings.Add("The post block is not supported and was ignored.");
                    break;
                default:
                    pipeline.Warnings.Add($"The '{node.Name}' section is not supported and was ignored.");
                    break;
            }
        }

        var stages = Find(block, "stages")?.Block
            ?? throw new FormatException("The pipeline has no stages block.");

        string? previousJobId = null;
        var stageIndex = 0;
        foreach (var stage in stages.Where(n => n.Name == "stage" && n.Block is not null))
        {
            stageIndex++;
            var stageName = stage.Args.FirstOrDefault(a => a.Key is null)?.Value ?? $"stage{stageIndex}";
            var stageBlock = stage.Block!;

            var stageAgent = Find(stageBlock, "agent");
            var job = new JobDefinition
            {
                Id = UniqueJobId(pipeline, stageName),
                DisplayName = stageName,
                ContainerImage = stageAgent is null ? pipelineImage : ReadAgentImage(stageAgent, pipeline.Warnings, stageName),
            };
            if (previousJobId is not null) job.DependsOn.Add(previousJobId);

            ReadEnvironment(Find(stageBlock, "environment"), job.Variables, pipeline.Warnings);

            if (Find(stageBlock, "when") is not null)
                pipeline.Warnings.Add($"Stage '{stageName}': 'when' conditions are not evaluated; the stage runs.");
            if (Find(stageBlock, "parallel") is not null || Find(stageBlock, "stages") is not null)
                pipeline.Warnings.Add($"Stage '{stageName}': nested or parallel stages are not supported; they were skipped.");

            if (Find(stageBlock, "steps")?.Block is { } steps)
                AddSteps(steps, job, workingDirectory: null, stageName, pipeline.Warnings);

            pipeline.Jobs.Add(job);
            previousJobId = job.Id;
        }

        return pipeline;
    }

    private static void AddSteps(
        List<GroovyNode> nodes, JobDefinition job, string? workingDirectory, string stageName, List<string> warnings)
    {
        foreach (var node in nodes)
        {
            switch (node.Name)
            {
                case "sh":
                {
                    var script = ArgValue(node, "script") ?? Positional(node);
                    if (script is null)
                    {
                        warnings.Add($"Stage '{stageName}': an 'sh' step without a script was skipped.");
                        break;
                    }
                    job.Steps.Add(new StepDefinition
                    {
                        Kind = StepKind.Script,
                        Script = script,
                        Shell = "sh",
                        WorkingDirectory = workingDirectory,
                    });
                    break;
                }
                case "echo":
                {
                    var message = Positional(node) ?? "";
                    job.Steps.Add(new StepDefinition
                    {
                        Kind = StepKind.Script,
                        Script = "echo " + ShellQuote(message),
                        Shell = "sh",
                        WorkingDirectory = workingDirectory,
                    });
                    break;
                }
                case "dir":
                {
                    var path = Positional(node) ?? "";
                    var nested = workingDirectory is null ? path : $"{workingDirectory.TrimEnd('/')}/{path}";
                    AddSteps(node.Block ?? [], job, nested, stageName, warnings);
                    break;
                }
                case "bat":
                    warnings.Add($"Stage '{stageName}': 'bat' steps are Windows-only and were skipped.");
                    break;
                default:
                    warnings.Add($"Stage '{stageName}': the '{node.Name}' step is not supported and was skipped.");
                    break;
            }
        }
    }

    /// <summary>Returns the image of a docker agent. Other agent types use the default backend.</summary>
    private static string? ReadAgentImage(GroovyNode? agent, List<string> warnings, string where)
    {
        if (agent is null) return null;

        var docker = Find(agent.Block, "docker");
        if (docker is not null)
            return Find(docker.Block, "image") is { } imageNode ? Positional(imageNode) : Positional(docker);

        if (Find(agent.Block, "dockerfile") is not null)
            warnings.Add($"{where}: agent 'dockerfile' is not supported; the default backend is used.");
        else if (agent.Block is { Count: > 0 } block)
            warnings.Add($"{where}: agent type '{block[0].Name}' is not supported; the default backend is used.");
        return null;
    }

    private static void ReadEnvironment(GroovyNode? environment, IDictionary<string, string> target, List<string> warnings)
    {
        foreach (var entry in environment?.Block ?? [])
        {
            var value = Positional(entry);
            if (value is null) continue;
            if (value.EndsWith("()", StringComparison.Ordinal))
                warnings.Add($"Environment variable '{entry.Name}' uses '{value}', which is not supported; supply it with --var or --secret.");
            else
                target[entry.Name] = value;
        }
    }

    /// <summary>Uses the default value of string, text and boolean parameters as variables.</summary>
    private static void ReadParameters(GroovyNode? parameters, IDictionary<string, string> target)
    {
        foreach (var parameter in parameters?.Block ?? [])
        {
            if (parameter.Name is not ("string" or "text" or "booleanParam")) continue;
            var name = ArgValue(parameter, "name");
            var defaultValue = ArgValue(parameter, "defaultValue");
            if (name is not null && defaultValue is not null)
                target[name] = defaultValue;
        }
    }

    private static GroovyNode? Find(List<GroovyNode>? nodes, string name) =>
        nodes?.FirstOrDefault(n => n.Name == name);

    private static string? ArgValue(GroovyNode node, string key) =>
        node.Args.FirstOrDefault(a => a.Key == key)?.Value;

    private static string? Positional(GroovyNode node) =>
        node.Args.FirstOrDefault(a => a.Key is null)?.Value;

    private static string ShellQuote(string text) => "'" + text.Replace("'", "'\\''") + "'";

    private static string UniqueJobId(PipelineDefinition pipeline, string stageName)
    {
        var id = stageName;
        var suffix = 2;
        while (pipeline.Jobs.Any(j => j.Id.Equals(id, StringComparison.OrdinalIgnoreCase)))
            id = $"{stageName}_{suffix++}";
        return id;
    }
}
