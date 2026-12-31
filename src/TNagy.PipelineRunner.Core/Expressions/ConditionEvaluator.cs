using System.Text.RegularExpressions;

namespace TNagy.PipelineRunner.Expressions;

/// <summary>
/// Decides whether a job or step runs. Supports the status functions (<c>success()</c>,
/// <c>failure()</c>, <c>always()</c>, ...), literal <c>true</c>/<c>false</c>, and simple
/// <c>==</c>/<c>!=</c> comparisons. Anything else logs a warning and falls back to <c>success()</c>.
/// </summary>
public static class ConditionEvaluator
{
    private static readonly Regex Wrapper = new(@"^\$\{\{(.*)\}\}$", RegexOptions.Singleline);

    /// <param name="condition">The <c>if</c> / <c>condition</c> text; null or empty means <c>success()</c>.</param>
    /// <param name="priorFailure">True when a previous job or step has failed (or was skipped, for jobs).</param>
    /// <param name="scope">Used to resolve comparison operands.</param>
    /// <param name="where">Describes the job or step for warnings.</param>
    public static bool Evaluate(string? condition, bool priorFailure, ExpressionScope scope, string where)
    {
        if (string.IsNullOrWhiteSpace(condition)) return !priorFailure;

        var text = condition.Trim();
        var wrapped = Wrapper.Match(text);
        if (wrapped.Success) text = wrapped.Groups[1].Value.Trim();

        switch (text.Replace(" ", "").ToLowerInvariant())
        {
            case "success()":
            case "succeeded()":
                return !priorFailure;
            case "failure()":
            case "failed()":
                return priorFailure;
            case "always()":
            case "succeededorfailed()":
                return true;
            case "cancelled()":
            case "canceled()":
            case "false":
                return false;
            case "true":
                return true;
        }

        var equals = text.IndexOf("==", StringComparison.Ordinal);
        var notEquals = text.IndexOf("!=", StringComparison.Ordinal);
        if (equals > 0 || notEquals > 0)
        {
            var isEquality = notEquals < 0 || (equals >= 0 && equals < notEquals);
            var index = isEquality ? equals : notEquals;
            var left = ExpressionResolver.EvaluateValue(text[..index], scope);
            var right = ExpressionResolver.EvaluateValue(text[(index + 2)..], scope);
            var same = string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
            return isEquality ? same : !same;
        }

        scope.Log.Warn($"Condition '{condition}' on {where} is not supported; treating it as success().");
        return !priorFailure;
    }
}
