using TNagy.PipelineRunner.Logging;
using TNagy.PipelineRunner.Model;

namespace TNagy.PipelineRunner.Expressions;

/// <summary>Everything an expression may refer to while a step or job is evaluated.</summary>
/// <param name="Variables">Case-insensitive variable map (env values included).</param>
/// <param name="Secrets">Case-insensitive secret map (only reachable through expressions).</param>
/// <param name="Workspace">Workspace path as seen by the job.</param>
/// <param name="Syntax">Which expression syntaxes are active.</param>
/// <param name="Log">Receives warnings about unresolved references.</param>
public sealed record ExpressionScope(
    IReadOnlyDictionary<string, string> Variables,
    IReadOnlyDictionary<string, string> Secrets,
    string Workspace,
    ExpressionSyntax Syntax,
    IRunLogger Log);
