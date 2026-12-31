using Serilog;
using Serilog.Core;
using Serilog.Events;
using TNagy.PipelineRunner.Catalog;
using TNagy.PipelineRunner.Engine;
using TNagy.PipelineRunner.Execution;
using TNagy.PipelineRunner.Logging;

namespace TNagy.PipelineRunner.Tests;

[TestClass]
public sealed class LoggingTests
{
    private sealed class CollectingSink : ILogEventSink
    {
        private readonly List<LogEvent> _events = [];

        public IReadOnlyList<LogEvent> Events
        {
            get { lock (_events) return _events.ToList(); }
        }

        public void Emit(LogEvent logEvent)
        {
            lock (_events) _events.Add(logEvent);
        }
    }

    private static Logger CreateSerilog(CollectingSink sink) =>
        new LoggerConfiguration()
            .MinimumLevel.Debug()
            .Enrich.FromLogContext()
            .WriteTo.Sink(sink)
            .CreateLogger();

    /// <summary>Returns the value of a scalar property, or null when the event does not have it.</summary>
    private static object? Property(LogEvent logEvent, string name) =>
        logEvent.Properties.TryGetValue(name, out var value) && value is ScalarValue scalar ? scalar.Value : null;

    [TestMethod]
    public void ScopesBecomeLogContextProperties()
    {
        var sink = new CollectingSink();
        var log = new SerilogRunLogger(CreateSerilog(sink));

        using (log.BeginScope(new Dictionary<string, object> { ["JobId"] = "build", ["StepName"] = "compile" }))
        {
            log.Info("inside");
        }
        log.Info("outside");

        var inside = sink.Events.Single(e => e.RenderMessage() == "inside");
        Assert.AreEqual("build", Property(inside, "JobId"));
        Assert.AreEqual("compile", Property(inside, "StepName"));

        var outside = sink.Events.Single(e => e.RenderMessage() == "outside");
        Assert.IsNull(Property(outside, "JobId"), "scope properties end with the scope");
    }

    [TestMethod]
    public async Task EveryStepIsLoggedWithItsJobStepAndExitCode()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              build:
                steps:
                  - name: say hi
                    run: echo hi
                  - name: boom
                    run: exit 3
                  - name: never
                    run: touch never.txt
            """;
        var sink = new CollectingSink();
        var catalog = RunnerCatalog.CreateDefault();
        var options = new RunOptions { Backend = new LocalExecutionBackend(), Workspace = workspace };

        var result = await catalog.CreateEngine(new SerilogRunLogger(CreateSerilog(sink))).RunAsync(catalog.Parse("ci.yml", yaml), options);

        Assert.IsFalse(result.Succeeded);
        var events = sink.Events;

        var success = events.Single(e => Property(e, "StepName") as string == "say hi" && e.RenderMessage().StartsWith("Step succeeded", StringComparison.Ordinal));
        Assert.AreEqual("build", Property(success, "JobId"));
        Assert.AreEqual(1, Property(success, "StepIndex"));
        Assert.IsTrue(success.RenderMessage().Contains("exit code 0", StringComparison.Ordinal));

        var failed = events.Single(e => Property(e, "StepName") as string == "boom" && e.RenderMessage().StartsWith("Step failed", StringComparison.Ordinal));
        Assert.AreEqual(LogEventLevel.Error, failed.Level);
        Assert.IsTrue(failed.RenderMessage().Contains("exit code 3", StringComparison.Ordinal));
        Assert.AreEqual(2, Property(failed, "StepIndex"));

        var skipped = events.Single(e => Property(e, "StepName") as string == "never" && e.RenderMessage().StartsWith("Step skipped", StringComparison.Ordinal));
        Assert.AreEqual(3, Property(skipped, "StepIndex"));
    }

    [TestMethod]
    public async Task RunEndsWithASummaryOfAllJobsAndSteps()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              first:
                steps:
                  - name: one
                    run: echo one
              second:
                needs: first
                steps:
                  - name: two
                    run: exit 1
              third:
                needs: second
                steps:
                  - name: three
                    run: echo three
            """;
        var sink = new CollectingSink();
        var catalog = RunnerCatalog.CreateDefault();
        var options = new RunOptions { Backend = new LocalExecutionBackend(), Workspace = workspace };

        await catalog.CreateEngine(new SerilogRunLogger(CreateSerilog(sink))).RunAsync(catalog.Parse("ci.yml", yaml), options);

        var messages = sink.Events.Select(e => e.RenderMessage()).ToList();
        var summaryStart = messages.IndexOf("Run summary:");
        Assert.IsTrue(summaryStart >= 0, "summary header is logged");

        var summary = messages.Skip(summaryStart).ToList();
        Assert.IsTrue(summary.Any(m => m.Contains("Job 'first': Succeeded", StringComparison.Ordinal)));
        Assert.IsTrue(summary.Any(m => m.Contains("Job 'second': Failed", StringComparison.Ordinal)));
        Assert.IsTrue(summary.Any(m => m.Contains("Job 'third': Skipped", StringComparison.Ordinal)));
        Assert.IsTrue(summary.Any(m => m.Contains("Step 'one': Succeeded", StringComparison.Ordinal)));
        Assert.IsTrue(summary.Any(m => m.Contains("Step 'two': Failed (exit code 1)", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task ScriptOutputIsMarkedAsOutput()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              build:
                steps:
                  - run: echo visible-line
            """;
        var sink = new CollectingSink();
        var catalog = RunnerCatalog.CreateDefault();
        var options = new RunOptions { Backend = new LocalExecutionBackend(), Workspace = workspace };

        await catalog.CreateEngine(new SerilogRunLogger(CreateSerilog(sink))).RunAsync(catalog.Parse("ci.yml", yaml), options);

        var output = sink.Events.Single(e => e.RenderMessage() == "    | visible-line");
        Assert.AreEqual(true, Property(output, "IsOutput"));
        Assert.AreEqual("build", Property(output, "JobId"));
    }
}
