using TNagy.PipelineRunner.Catalog;
using TNagy.PipelineRunner.Engine;
using TNagy.PipelineRunner.Execution;
using TNagy.PipelineRunner.Expressions;
using TNagy.PipelineRunner.Logging;
using TNagy.PipelineRunner.Model;
using TNagy.PipelineRunner.Providers;
using TNagy.PipelineRunner.Steps;

namespace TNagy.PipelineRunner.Tests;

[TestClass]
public sealed class PipelineEngineTests
{
    private static async Task<RunResult> RunAsync(
        string content,
        string workspace,
        CollectingRunLogger log,
        RunnerCatalog? catalog = null,
        string? provider = null,
        string? jobId = null,
        bool dryRun = false,
        IDictionary<string, string>? variables = null,
        IDictionary<string, string>? secrets = null,
        IExecutionBackend? backend = null,
        string? defaultImage = null)
    {
        catalog ??= RunnerCatalog.CreateDefault();
        var pipeline = catalog.Parse("pipeline.yml", content, provider);
        var options = new RunOptions
        {
            Backend = backend ?? new LocalExecutionBackend(),
            Workspace = workspace,
            DefaultImage = defaultImage,
            JobId = jobId,
            DryRun = dryRun,
            Variables = new Dictionary<string, string>(variables ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase),
            Secrets = new Dictionary<string, string>(secrets ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase),
        };
        return await catalog.CreateEngine(log).RunAsync(pipeline, options);
    }

    private static string Read(string workspace, string name) =>
        File.ReadAllText(Path.Combine(workspace, name)).Trim();

    [TestMethod]
    public async Task RunsStepsInTheWorkspaceInOrder()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              build:
                steps:
                  - run: echo first > first.txt
                  - run: cat first.txt > second.txt
            """;

        var result = await RunAsync(yaml, workspace, new CollectingRunLogger());

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual("first", Read(workspace, "second.txt"));
    }

    [TestMethod]
    public async Task FailedStepStopsLaterStepsOfTheJob()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              build:
                steps:
                  - run: exit 3
                  - run: touch never.txt
            """;

        var result = await RunAsync(yaml, workspace, new CollectingRunLogger());

        Assert.IsFalse(result.Succeeded);
        var job = result.Jobs.Single();
        Assert.AreEqual(RunStatus.Failed, job.Status);
        Assert.AreEqual(3, job.Steps[0].ExitCode);
        Assert.AreEqual(RunStatus.Skipped, job.Steps[1].Status);
        Assert.IsFalse(File.Exists(Path.Combine(workspace, "never.txt")));
    }

    [TestMethod]
    public async Task ContinueOnErrorKeepsTheJobGoing()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              build:
                steps:
                  - run: exit 1
                    continue-on-error: true
                  - run: touch ok.txt
            """;

        var result = await RunAsync(yaml, workspace, new CollectingRunLogger());

        Assert.IsTrue(result.Succeeded);
        Assert.IsTrue(File.Exists(Path.Combine(workspace, "ok.txt")));
    }

    [TestMethod]
    public async Task AlwaysStepRunsAfterAFailure()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              build:
                steps:
                  - run: exit 1
                  - run: touch cleanup.txt
                    if: ${{ always() }}
            """;

        var result = await RunAsync(yaml, workspace, new CollectingRunLogger());

        Assert.AreEqual(RunStatus.Failed, result.Jobs.Single().Status);
        Assert.IsTrue(File.Exists(Path.Combine(workspace, "cleanup.txt")));
    }

    [TestMethod]
    public async Task DependentJobsAreSkippedUnlessTheyAskForAlways()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              a:
                steps:
                  - run: exit 1
              b:
                needs: a
                steps:
                  - run: touch b.txt
              c:
                needs: a
                if: ${{ always() }}
                steps:
                  - run: touch c.txt
            """;

        var result = await RunAsync(yaml, workspace, new CollectingRunLogger());

        var statuses = result.Jobs.ToDictionary(j => j.JobId, j => j.Status);
        Assert.AreEqual(RunStatus.Failed, statuses["a"]);
        Assert.AreEqual(RunStatus.Skipped, statuses["b"]);
        Assert.AreEqual(RunStatus.Succeeded, statuses["c"]);
        Assert.IsFalse(File.Exists(Path.Combine(workspace, "b.txt")));
        Assert.IsTrue(File.Exists(Path.Combine(workspace, "c.txt")));
    }

    [TestMethod]
    public async Task JobFilterRunsOnlyTheJobAndItsDependencies()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              x:
                steps:
                  - run: touch x.txt
              y:
                needs: x
                steps:
                  - run: touch y.txt
              z:
                steps:
                  - run: touch z.txt
            """;

        var result = await RunAsync(yaml, workspace, new CollectingRunLogger(), jobId: "y");

        CollectionAssert.AreEqual(new[] { "x", "y" }, result.Jobs.Select(j => j.JobId).ToArray());
        Assert.IsFalse(File.Exists(Path.Combine(workspace, "z.txt")));
    }

    [TestMethod]
    public async Task DryRunPrintsThePlanAndRunsNothing()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              build:
                steps:
                  - run: touch planned.txt
            """;
        var log = new CollectingRunLogger();

        var result = await RunAsync(yaml, workspace, log, dryRun: true);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(RunStatus.Skipped, result.Jobs.Single().Status);
        Assert.IsFalse(File.Exists(Path.Combine(workspace, "planned.txt")));
        Assert.IsTrue(log.Messages.Any(m => m.Contains("touch planned.txt", StringComparison.Ordinal) || m.Contains("touch planned", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task CommandLineVariablesOverridePipelineVariables()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            env:
              GREETING: pipeline
            jobs:
              build:
                steps:
                  - run: echo ${{ env.GREETING }} > greeting.txt
            """;

        await RunAsync(yaml, workspace, new CollectingRunLogger(),
            variables: new Dictionary<string, string> { ["GREETING"] = "cli" });

        Assert.AreEqual("cli", Read(workspace, "greeting.txt"));
    }

    [TestMethod]
    public async Task SecretsAreResolvedFromTheSuppliedValues()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              build:
                steps:
                  - run: echo ${{ secrets.TOKEN }} > token.txt
            """;

        var result = await RunAsync(yaml, workspace, new CollectingRunLogger(),
            secrets: new Dictionary<string, string> { ["TOKEN"] = "abc123" });

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual("abc123", Read(workspace, "token.txt"));
    }

    [TestMethod]
    public async Task AzureMacrosAndPredefinedVariablesAreExpanded()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            variables:
              Config: Release
            steps:
            - script: echo $(Config) $(Build.SourcesDirectory) > macro.txt
            """;

        var result = await RunAsync(yaml, workspace, new CollectingRunLogger());

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual($"Release {Path.GetFullPath(workspace)}", Read(workspace, "macro.txt"));
    }

    [TestMethod]
    public async Task UnsupportedActionsAreSkippedWithAWarning()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              build:
                steps:
                  - uses: unknown/action@v1
                  - run: touch after.txt
            """;
        var log = new CollectingRunLogger();

        var result = await RunAsync(yaml, workspace, log);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual(RunStatus.Skipped, result.Jobs.Single().Steps[0].Status);
        Assert.IsTrue(File.Exists(Path.Combine(workspace, "after.txt")));
        Assert.IsTrue(log.Messages.Any(m => m.StartsWith("WARN", StringComparison.Ordinal) && m.Contains("unknown/action@v1", StringComparison.Ordinal)));
    }

    [TestMethod]
    public async Task CheckoutActionIsAcknowledgedWithoutCloning()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              build:
                steps:
                  - uses: actions/checkout@v4
            """;

        var result = await RunAsync(yaml, workspace, new CollectingRunLogger());

        Assert.AreEqual(RunStatus.Succeeded, result.Jobs.Single().Steps.Single().Status);
    }

    [TestMethod]
    public async Task AzureStageRunsAfterThePreviousStage()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            stages:
            - stage: Build
              jobs:
              - job: Compile
                steps:
                - script: echo built > build.txt
            - stage: Test
              jobs:
              - job: Check
                steps:
                - script: cat build.txt > test.txt
            """;

        var result = await RunAsync(yaml, workspace, new CollectingRunLogger());

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual("built", Read(workspace, "test.txt"));
    }

    [TestMethod]
    public async Task JobThatCannotStartIsReportedAsFailed()
    {
        var workspace = TestSupport.NewWorkspace();
        const string yaml = """
            on: push
            jobs:
              build:
                steps:
                  - run: echo hi
            """;
        var log = new CollectingRunLogger();

        var result = await RunAsync(yaml, workspace, log, backend: new DockerExecutionBackend());

        Assert.AreEqual(RunStatus.Failed, result.Jobs.Single().Status);
        Assert.IsTrue(log.Messages.Any(m => m.Contains("no container image", StringComparison.Ordinal)));
    }
}

[TestClass]
public sealed class ExtensibilityTests
{
    /// <summary>A line-based format invented for the test: "#tiny" header, "run ..." and "action ..." lines.</summary>
    private sealed class TinyProvider : IPipelineProvider
    {
        public string Name => "tiny";

        public bool CanParse(string sourcePath, string content) => content.StartsWith("#tiny", StringComparison.Ordinal);

        public PipelineDefinition Parse(string sourcePath, string content)
        {
            var pipeline = new PipelineDefinition
            {
                Name = "tiny",
                SourcePath = sourcePath,
                Provider = Name,
                Syntax = ExpressionSyntax.None,
            };
            var job = new JobDefinition { Id = "main", DisplayName = "main" };
            foreach (var line in content.Split('\n').Skip(1).Select(l => l.Trim()).Where(l => l.Length > 0))
            {
                if (line.StartsWith("run ", StringComparison.Ordinal))
                    job.Steps.Add(new StepDefinition { Kind = StepKind.Script, Script = line[4..], Shell = "bash" });
                else if (line.StartsWith("action ", StringComparison.Ordinal))
                    job.Steps.Add(new StepDefinition { Kind = StepKind.Action, Reference = line[7..] });
            }
            pipeline.Jobs.Add(job);
            return pipeline;
        }
    }

    /// <summary>A custom action handler, the way a plugin would add one.</summary>
    private sealed class HelloActionHandler : IStepHandler
    {
        public bool CanHandle(StepDefinition step) => step.Kind == StepKind.Action && step.Reference == "acme/hello";

        public Task<StepOutcome> ExecuteAsync(StepContext context, CancellationToken cancellationToken)
        {
            File.WriteAllText(Path.Combine(context.Session.WorkspacePath, "hello.txt"), "hello");
            return Task.FromResult(new StepOutcome(0, "hello action ran"));
        }
    }

    [TestMethod]
    public async Task NewProviderAndStepHandlerPlugIntoTheEngineWithoutChanges()
    {
        var workspace = TestSupport.NewWorkspace();
        var catalog = RunnerCatalog.CreateDefault()
            .RegisterProvider(new TinyProvider())
            .RegisterStepHandler(new HelloActionHandler());

        const string content = "#tiny\nrun echo tiny > tiny.txt\naction acme/hello\n";
        var pipeline = catalog.Parse("build.tiny", content);
        var options = new RunOptions { Backend = new LocalExecutionBackend(), Workspace = workspace };
        var log = new CollectingRunLogger();

        var result = await catalog.CreateEngine(log).RunAsync(pipeline, options);

        Assert.AreEqual("tiny", pipeline.Provider);
        Assert.IsTrue(result.Succeeded);
        Assert.IsTrue(File.Exists(Path.Combine(workspace, "tiny.txt")));
        Assert.IsTrue(File.Exists(Path.Combine(workspace, "hello.txt")));
        Assert.IsTrue(log.Messages.Any(m => m.Contains("hello action ran", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void MissingPluginFolderIsIgnored()
    {
        var catalog = RunnerCatalog.CreateDefault();
        var before = catalog.Providers.Count;
        catalog.LoadPlugins(Path.Combine(TestSupport.NewWorkspace(), "does-not-exist"), new CollectingRunLogger());
        Assert.AreEqual(before, catalog.Providers.Count);
    }
}

[TestClass]
public sealed class JobOrderingTests
{
    private static JobDefinition Job(string id, params string[] needs)
    {
        var job = new JobDefinition { Id = id };
        job.DependsOn.AddRange(needs);
        return job;
    }

    [TestMethod]
    public void OrdersDependenciesFirst()
    {
        var jobs = new[] { Job("deploy", "test"), Job("test", "build"), Job("build") };
        var ordered = JobOrdering.Plan(jobs, null).Select(j => j.Id).ToArray();
        CollectionAssert.AreEqual(new[] { "build", "test", "deploy" }, ordered);
    }

    [TestMethod]
    public void CycleIsRejected()
    {
        var jobs = new[] { Job("a", "b"), Job("b", "a") };
        var ex = Assert.Throws<InvalidOperationException>(() => JobOrdering.Plan(jobs, null));
        StringAssert.Contains(ex.Message, "cycle");
    }

    [TestMethod]
    public void UnknownDependencyIsRejected()
    {
        var jobs = new[] { Job("a", "ghost") };
        Assert.Throws<InvalidOperationException>(() => JobOrdering.Plan(jobs, null));
    }

    [TestMethod]
    public void DuplicateJobIdsAreRejected()
    {
        var jobs = new[] { Job("a"), Job("A") };
        Assert.Throws<InvalidOperationException>(() => JobOrdering.Plan(jobs, null));
    }

    [TestMethod]
    public void TargetKeepsOnlyTransitiveDependencies()
    {
        var jobs = new[] { Job("a"), Job("b", "a"), Job("c", "b"), Job("d") };
        var ordered = JobOrdering.Plan(jobs, "c").Select(j => j.Id).ToArray();
        CollectionAssert.AreEqual(new[] { "a", "b", "c" }, ordered);
    }

    [TestMethod]
    public void UnknownTargetIsRejected()
    {
        Assert.Throws<InvalidOperationException>(() => JobOrdering.Plan(new[] { Job("a") }, "zzz"));
    }
}

[TestClass]
public sealed class ShellCommandTests
{
    [TestMethod]
    public void BashGetsStrictModeAndCommandString()
    {
        var (file, args) = ShellCommand.Build("bash", "echo hi");
        Assert.AreEqual("bash", file);
        CollectionAssert.Contains(args, "pipefail");
        Assert.AreEqual("echo hi", args[^1]);
    }

    [TestMethod]
    public void CustomShellFormsUseTheFirstWord()
    {
        var (file, _) = ShellCommand.Build("bash -e {0}", "x");
        Assert.AreEqual("bash", file);
    }

    [TestMethod]
    public void PowerShellNamesMapToPwsh()
    {
        var (file, args) = ShellCommand.Build("powershell", "Write-Output 1");
        Assert.AreEqual("pwsh", file);
        CollectionAssert.Contains(args, "-Command");
    }
}
