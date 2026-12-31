namespace TNagy.PipelineRunner.Model;

/// <summary>Provider-neutral representation of a CI/CD pipeline.</summary>
public sealed class PipelineDefinition
{
    public string Name { get; set; } = "";
    public string SourcePath { get; set; } = "";
    public string Provider { get; set; } = "";

    /// <summary>Expression syntaxes the provider uses inside scripts.</summary>
    public ExpressionSyntax Syntax { get; set; } = ExpressionSyntax.All;

    public Dictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<JobDefinition> Jobs { get; } = [];

    /// <summary>Constructs the parser could not translate (ignored, unsupported, not expanded).</summary>
    public List<string> Warnings { get; } = [];
}

public sealed class JobDefinition
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public List<string> DependsOn { get; } = [];
    public string? Condition { get; set; }
    public string? ContainerImage { get; set; }
    public Dictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
    public List<StepDefinition> Steps { get; } = [];
}

public enum StepKind
{
    /// <summary>A shell script (GitHub <c>run</c>, Azure <c>script</c>/<c>bash</c>/<c>pwsh</c>).</summary>
    Script,

    /// <summary>A reference to a named action or task (GitHub <c>uses</c>, Azure <c>task</c>/<c>checkout</c>).</summary>
    Action,
}

public sealed class StepDefinition
{
    public string Id { get; set; } = "";
    public string DisplayName { get; set; } = "";
    public StepKind Kind { get; set; }
    public string? Script { get; set; }
    public string? Shell { get; set; }
    public string? WorkingDirectory { get; set; }
    public string? Reference { get; set; }
    public string? Condition { get; set; }
    public bool ContinueOnError { get; set; }
    public Dictionary<string, string> Inputs { get; } = new(StringComparer.OrdinalIgnoreCase);
    public Dictionary<string, string> Env { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Human-readable name used in logs.</summary>
    public string Label => !string.IsNullOrWhiteSpace(DisplayName)
        ? DisplayName
        : Reference ?? FirstLine(Script);

    private static string FirstLine(string? text)
    {
        var line = (text ?? "").Trim().Split('\n')[0].Trim();
        return line.Length > 0 ? line : "(unnamed step)";
    }
}

[Flags]
public enum ExpressionSyntax
{
    None = 0,

    /// <summary><c>${{ env.NAME }}</c> style expressions (GitHub Actions).</summary>
    GitHub = 1,

    /// <summary><c>$(NAME)</c> macros (Azure Pipelines).</summary>
    AzureMacros = 2,

    All = GitHub | AzureMacros,
}
