using System.Globalization;
using System.Text.RegularExpressions;
using TNagy.PipelineRunner.Logging;
using TNagy.PipelineRunner.Model;

namespace TNagy.PipelineRunner.Expressions;

/// <summary>Replaces GitHub-style expressions and Azure-style macros in script text.</summary>
public static class ExpressionResolver
{
    private static readonly Regex GitHubExpression =
        new(@"\$\{\{\s*(.*?)\s*\}\}", RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex AzureMacro =
        new(@"\$\(([A-Za-z0-9_.\-]+)\)", RegexOptions.Compiled);

    public static string Resolve(string? input, ExpressionScope scope)
    {
        if (string.IsNullOrEmpty(input)) return "";

        var result = input;
        if (scope.Syntax.HasFlag(ExpressionSyntax.GitHub))
        {
            result = GitHubExpression.Replace(result, m => EvaluateValue(m.Groups[1].Value, scope));
        }
        if (scope.Syntax.HasFlag(ExpressionSyntax.AzureMacros))
        {
            // Unknown macros stay as written, as Azure Pipelines does.
            result = AzureMacro.Replace(result, m =>
                scope.Variables.TryGetValue(m.Groups[1].Value, out var value) ? value : m.Value);
        }
        return result;
    }

    /// <summary>Evaluates one expression: a literal, or a context reference such as <c>env.NAME</c>.</summary>
    public static string EvaluateValue(string expression, ExpressionScope scope)
    {
        var e = expression.Trim();
        if (e.Length >= 2 && e[0] == '\'' && e[^1] == '\'')
            return e[1..^1].Replace("''", "'");
        if (e is "true" or "false" || double.TryParse(e, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            return e;

        var dot = e.IndexOf('.');
        if (dot > 0)
        {
            var context = e[..dot];
            var key = e[(dot + 1)..];
            switch (context.ToLowerInvariant())
            {
                case "env":
                case "vars":
                    return Lookup(scope.Variables, key, e, scope.Log);
                case "secrets":
                    return Lookup(scope.Secrets, key, e, scope.Log);
                case "github" when key.Equals("workspace", StringComparison.OrdinalIgnoreCase):
                    return scope.Workspace;
                case "runner" when key.Equals("os", StringComparison.OrdinalIgnoreCase):
                    return "Linux";
            }
        }

        scope.Log.Warn($"Expression '{e}' is not supported and was replaced with an empty string.");
        return "";
    }

    private static string Lookup(IReadOnlyDictionary<string, string> values, string key, string expression, IRunLogger log)
    {
        if (values.TryGetValue(key, out var value)) return value;
        log.Warn($"'{expression}' is not defined; it was replaced with an empty string.");
        return "";
    }
}
