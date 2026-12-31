using TNagy.PipelineRunner.Model;
using TNagy.PipelineRunner.Steps;

namespace TNagy.PipelineRunner.Providers;

/// <summary>
/// Extension point for a CI/CD format. An implementation recognises its file format and
/// translates it into the provider-neutral <see cref="PipelineDefinition"/>. Providers may
/// also contribute <see cref="IStepHandler"/>s for their own action or task types.
/// </summary>
public interface IPipelineProvider
{
    /// <summary>Short name used on the command line, e.g. <c>github</c> or <c>azure</c>.</summary>
    string Name { get; }

    /// <summary>Returns true when the file content is in this provider's format.</summary>
    bool CanParse(string sourcePath, string content);

    /// <summary>Translates the file content. Unsupported constructs go to <see cref="PipelineDefinition.Warnings"/>.</summary>
    PipelineDefinition Parse(string sourcePath, string content);

    /// <summary>Step handlers for provider-specific actions or tasks.</summary>
    IEnumerable<IStepHandler> CreateStepHandlers() => [];
}
