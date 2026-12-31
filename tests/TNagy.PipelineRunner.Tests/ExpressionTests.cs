using TNagy.PipelineRunner.Expressions;
using TNagy.PipelineRunner.Logging;
using TNagy.PipelineRunner.Model;

namespace TNagy.PipelineRunner.Tests;

[TestClass]
public sealed class ExpressionResolverTests
{
    private static ExpressionScope Scope(ExpressionSyntax syntax, CollectingRunLogger log) =>
        new(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Name"] = "value", ["Config"] = "Release" },
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["TOKEN"] = "s3cret" },
            "/work",
            syntax,
            log);

    [TestMethod]
    public void ResolvesGitHubContexts()
    {
        var log = new CollectingRunLogger();
        var scope = Scope(ExpressionSyntax.GitHub, log);

        var text = ExpressionResolver.Resolve("${{ env.Name }}-${{secrets.TOKEN}}-${{ github.workspace }}", scope);

        Assert.AreEqual("value-s3cret-/work", text);
        Assert.AreEqual(0, log.Messages.Count);
    }

    [TestMethod]
    public void UndefinedGitHubReferenceBecomesEmptyWithWarning()
    {
        var log = new CollectingRunLogger();
        var text = ExpressionResolver.Resolve("[${{ env.Missing }}]", Scope(ExpressionSyntax.GitHub, log));

        Assert.AreEqual("[]", text);
        Assert.IsTrue(log.Messages.Any(m => m.StartsWith("WARN", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void ResolvesAzureMacrosAndLeavesUnknownOnes()
    {
        var log = new CollectingRunLogger();
        var text = ExpressionResolver.Resolve("echo $(Config) $(Unknown)", Scope(ExpressionSyntax.AzureMacros, log));

        Assert.AreEqual("echo Release $(Unknown)", text);
    }

    [TestMethod]
    public void SyntaxFlagsDecideWhatIsReplaced()
    {
        var log = new CollectingRunLogger();

        // $(...) is ordinary shell in GitHub workflows and must be left alone.
        Assert.AreEqual("echo $(Config)", ExpressionResolver.Resolve("echo $(Config)", Scope(ExpressionSyntax.GitHub, log)));
        Assert.AreEqual("${{ env.Name }}", ExpressionResolver.Resolve("${{ env.Name }}", Scope(ExpressionSyntax.AzureMacros, log)));
    }

    [TestMethod]
    public void NullInputGivesEmptyString()
    {
        Assert.AreEqual("", ExpressionResolver.Resolve(null, Scope(ExpressionSyntax.All, new CollectingRunLogger())));
    }
}

[TestClass]
public sealed class ConditionEvaluatorTests
{
    private static ExpressionScope Scope(CollectingRunLogger log) =>
        new(
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { ["Branch"] = "main" },
            new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase),
            "/work",
            ExpressionSyntax.All,
            log);

    [TestMethod]
    [DataRow(null, false, true)]
    [DataRow(null, true, false)]
    [DataRow("success()", false, true)]
    [DataRow("succeeded()", true, false)]
    [DataRow("failure()", true, true)]
    [DataRow("failure()", false, false)]
    [DataRow("always()", true, true)]
    [DataRow("${{ always() }}", false, true)]
    [DataRow("cancelled()", false, false)]
    [DataRow("false", false, false)]
    public void StatusFunctions(string? condition, bool priorFailure, bool expected)
    {
        var log = new CollectingRunLogger();
        Assert.AreEqual(expected, ConditionEvaluator.Evaluate(condition, priorFailure, Scope(log), "test"));
        Assert.AreEqual(0, log.Messages.Count, "status functions never warn");
    }

    [TestMethod]
    [DataRow("${{ env.Branch == 'main' }}", true)]
    [DataRow("${{ env.Branch == 'dev' }}", false)]
    [DataRow("${{ env.Branch != 'dev' }}", true)]
    [DataRow("${{ 'a' == 'A' }}", true)]
    public void SimpleComparisons(string condition, bool expected)
    {
        Assert.AreEqual(expected, ConditionEvaluator.Evaluate(condition, false, Scope(new CollectingRunLogger()), "test"));
    }

    [TestMethod]
    public void UnsupportedConditionWarnsAndFallsBackToSuccess()
    {
        var log = new CollectingRunLogger();
        Assert.IsTrue(ConditionEvaluator.Evaluate("contains(env.X, 'y')", false, Scope(log), "step 'x'"));
        Assert.IsFalse(ConditionEvaluator.Evaluate("contains(env.X, 'y')", true, Scope(log), "step 'x'"));
        Assert.AreEqual(2, log.Messages.Count(m => m.StartsWith("WARN", StringComparison.Ordinal)));
    }
}
