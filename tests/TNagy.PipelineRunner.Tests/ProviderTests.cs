using TNagy.PipelineRunner.Catalog;
using TNagy.PipelineRunner.Model;
using TNagy.PipelineRunner.Providers.AzureDevOps;
using TNagy.PipelineRunner.Providers.GitHubActions;

namespace TNagy.PipelineRunner.Tests;

[TestClass]
public sealed class GitHubActionsProviderTests
{
    private const string Workflow = """
        name: CI
        on: [push]
        env:
          GREETING: hello
        defaults:
          run:
            shell: sh
        jobs:
          build:
            name: Build
            env:
              JOB_VAR: world
            steps:
              - name: Say
                run: echo "$GREETING $JOB_VAR"
              - uses: actions/checkout@v4
              - run: |
                  echo one
                  echo two
                shell: bash
                continue-on-error: true
              - uses: some/action@v1
                with:
                  key: value
          test:
            needs: build
            if: ${{ always() }}
            container: ubuntu:22.04
            steps:
              - run: echo test
            strategy:
              matrix:
                os: [a, b]
        """;

    [TestMethod]
    public void CanParseDetectsWorkflowsByOnAndJobs()
    {
        var provider = new GitHubActionsProvider();
        Assert.IsTrue(provider.CanParse("ci.yml", Workflow));
        Assert.IsFalse(provider.CanParse("azure-pipelines.yml", "trigger: [main]\nsteps:\n- script: echo"));
        Assert.IsFalse(provider.CanParse("broken.yml", "::: not yaml ["));
    }

    [TestMethod]
    public void ParsesJobsDependenciesAndSteps()
    {
        var pipeline = new GitHubActionsProvider().Parse("ci.yml", Workflow);

        Assert.AreEqual("CI", pipeline.Name);
        Assert.AreEqual("github", pipeline.Provider);
        Assert.AreEqual(ExpressionSyntax.GitHub, pipeline.Syntax);
        Assert.AreEqual("hello", pipeline.Variables["GREETING"]);
        Assert.AreEqual(2, pipeline.Jobs.Count);

        var build = pipeline.Jobs[0];
        Assert.AreEqual("build", build.Id);
        Assert.AreEqual("Build", build.DisplayName);
        Assert.AreEqual("world", build.Variables["JOB_VAR"]);
        Assert.AreEqual(4, build.Steps.Count);
        Assert.AreEqual("Say", build.Steps[0].Label);
        Assert.AreEqual("sh", build.Steps[0].Shell, "workflow defaults.run.shell applies to run steps");
        Assert.AreEqual(StepKind.Action, build.Steps[1].Kind);
        Assert.AreEqual("actions/checkout@v4", build.Steps[1].Reference);
        Assert.IsTrue(build.Steps[2].ContinueOnError);
        Assert.AreEqual("bash", build.Steps[2].Shell, "step shell overrides the default");
        Assert.AreEqual("value", build.Steps[3].Inputs["key"]);

        var test = pipeline.Jobs[1];
        Assert.AreEqual("build", test.DependsOn.Single());
        Assert.AreEqual("${{ always() }}", test.Condition);
        Assert.AreEqual("ubuntu:22.04", test.ContainerImage);
    }

    [TestMethod]
    public void ReportsUnsupportedConstructsAsWarnings()
    {
        var pipeline = new GitHubActionsProvider().Parse("ci.yml", Workflow);
        Assert.IsTrue(pipeline.Warnings.Any(w => w.Contains("matrix", StringComparison.Ordinal)));
    }
}

[TestClass]
public sealed class AzureDevOpsProviderTests
{
    private const string Pipeline = """
        name: azure-$(Build.BuildId)
        variables:
          - name: Config
            value: Release
          - group: shared-vars
        trigger: [main]
        stages:
        - stage: Build
          jobs:
          - job: Compile
            variables:
              Target: linux
            steps:
            - script: echo $(Config) $(Target)
              displayName: Compile
            - task: Bash@3
              inputs:
                targetType: inline
                script: echo inline
            - checkout: self
        - stage: Test
          jobs:
          - job: UnitTests
            steps:
            - pwsh: Write-Output hi
            - script: echo done
              condition: failed()
        - stage: Deploy
          dependsOn: Test
          jobs:
          - job: Deploy
            steps:
            - task: SomeTask@1
        """;

    [TestMethod]
    public void CanParseDetectsAzureFilesButNotWorkflows()
    {
        var provider = new AzureDevOpsProvider();
        Assert.IsTrue(provider.CanParse("azure-pipelines.yml", Pipeline));
        Assert.IsFalse(provider.CanParse("ci.yml", "on: push\njobs:\n  a:\n    steps: []"));
    }

    [TestMethod]
    public void FlattensStagesAndWiresDependencies()
    {
        var pipeline = new AzureDevOpsProvider().Parse("azure-pipelines.yml", Pipeline);

        Assert.AreEqual(ExpressionSyntax.AzureMacros, pipeline.Syntax);
        Assert.AreEqual("Release", pipeline.Variables["Config"]);
        CollectionAssert.AreEqual(new[] { "Build.Compile", "Test.UnitTests", "Deploy.Deploy" }, pipeline.Jobs.Select(j => j.Id).ToArray());

        // A stage without dependsOn follows the previous stage.
        Assert.AreEqual("Build.Compile", pipeline.Jobs[1].DependsOn.Single());
        Assert.AreEqual("Test.UnitTests", pipeline.Jobs[2].DependsOn.Single());
        Assert.IsTrue(pipeline.Warnings.Any(w => w.Contains("shared-vars", StringComparison.Ordinal)));
    }

    [TestMethod]
    public void ConvertsInlineBashTaskToScriptAndKeepsOtherTasksAsActions()
    {
        var compile = new AzureDevOpsProvider().Parse("azure-pipelines.yml", Pipeline).Jobs[0];
        Assert.AreEqual("linux", compile.Variables["Target"]);

        Assert.AreEqual(StepKind.Script, compile.Steps[0].Kind);
        Assert.AreEqual("bash", compile.Steps[0].Shell);
        Assert.AreEqual(StepKind.Script, compile.Steps[1].Kind, "inline Bash@3 becomes a script");
        Assert.AreEqual("echo inline", compile.Steps[1].Script);
        Assert.AreEqual(StepKind.Action, compile.Steps[2].Kind);
        Assert.AreEqual("checkout", compile.Steps[2].Reference);

        var unitTests = new AzureDevOpsProvider().Parse("azure-pipelines.yml", Pipeline).Jobs[1];
        Assert.AreEqual("pwsh", unitTests.Steps[0].Shell);
        Assert.AreEqual("failed()", unitTests.Steps[1].Condition);
    }

    [TestMethod]
    public void ParsesPlainStepsWithoutStages()
    {
        const string simple = "steps:\n- script: echo a\n- bash: echo b\n";
        var pipeline = new AzureDevOpsProvider().Parse("azure-pipelines.yml", simple);

        Assert.AreEqual(1, pipeline.Jobs.Count);
        Assert.AreEqual(2, pipeline.Jobs[0].Steps.Count);
    }
}

[TestClass]
public sealed class ProviderRegistryTests
{
    [TestMethod]
    public void DetectsProviderFromContent()
    {
        var catalog = RunnerCatalog.CreateDefault();
        var github = catalog.Parse("x.yml", "on: push\njobs:\n  a:\n    steps:\n      - run: echo\n");
        var azure = catalog.Parse("x.yml", "steps:\n- script: echo\n");

        Assert.AreEqual("github", github.Provider);
        Assert.AreEqual("azure", azure.Provider);
    }

    [TestMethod]
    public void ExplicitProviderOverridesDetection()
    {
        var catalog = RunnerCatalog.CreateDefault();
        var pipeline = catalog.Parse("x.yml", "steps:\n- script: echo\n", "azure");
        Assert.AreEqual("azure", pipeline.Provider);
    }

    [TestMethod]
    public void UnknownProviderOrFormatIsRejected()
    {
        var catalog = RunnerCatalog.CreateDefault();
        Assert.Throws<InvalidOperationException>(() => catalog.Parse("x.yml", "a: 1"));
        Assert.Throws<InvalidOperationException>(() => catalog.Parse("x.yml", "a: 1", "bogus"));
        // An explicitly named provider that cannot read the content reports its own format error.
        Assert.Throws<FormatException>(() => catalog.Parse("x.yml", "a: 1", "jenkins"));
    }

    [TestMethod]
    public void WorkspaceIsRepositoryRootForWorkflowFiles()
    {
        var root = Path.GetFullPath(Path.Combine("repo"));
        var workflow = Path.Combine(root, ".github", "workflows", "ci.yml");
        Assert.AreEqual(root, RunnerCatalog.ResolveDefaultWorkspace(workflow));
        Assert.AreEqual(root, RunnerCatalog.ResolveDefaultWorkspace(Path.Combine(root, "azure-pipelines.yml")));
    }
}
