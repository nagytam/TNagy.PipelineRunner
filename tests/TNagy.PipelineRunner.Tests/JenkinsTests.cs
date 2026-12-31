using TNagy.PipelineRunner.Catalog;
using TNagy.PipelineRunner.Engine;
using TNagy.PipelineRunner.Execution;
using TNagy.PipelineRunner.Logging;
using TNagy.PipelineRunner.Model;
using TNagy.PipelineRunner.Providers.Jenkins;

namespace TNagy.PipelineRunner.Tests;

[TestClass]
public sealed class JenkinsProviderTests
{
    private const string Jenkinsfile = """
        // Declarative pipeline
        pipeline {
            agent none
            environment {
                GREETING = 'hello'
                TOKEN = credentials('token-id')
            }
            parameters {
                string(name: 'TARGET', defaultValue: 'debug', description: 'target')
            }
            options { timeout(time: 5, unit: 'MINUTES') }
            stages {
                stage('Build') {
                    agent { docker { image 'alpine:3.20' } }
                    environment { STAGE_VAR = "stage" }
                    steps {
                        sh 'echo "$GREETING $TARGET" > out.txt'
                        sh(script: 'mkdir -p sub', returnStdout: false)
                        dir('sub') {
                            sh '''
                                echo nested > nested.txt
                            '''
                        }
                        echo "it's done"
                        bat 'dir'
                    }
                }
                stage('Test') {
                    when { branch 'main' }
                    steps {
                        sh 'cat out.txt'
                    }
                }
            }
            post {
                always { echo 'finished' }
            }
        }
        """;

    [TestMethod]
    public void CanParseRecognisesDeclarativePipelines()
    {
        var provider = new JenkinsProvider();
        Assert.IsTrue(provider.CanParse("Jenkinsfile", Jenkinsfile));
        Assert.IsFalse(provider.CanParse("ci.yml", "on: push\njobs:\n  a:\n    steps: []\n"));
        Assert.IsFalse(provider.CanParse("Jenkinsfile", "node { sh 'scripted' }"));
    }

    [TestMethod]
    public void CatalogDetectsJenkinsfileWithoutProviderOption()
    {
        var pipeline = RunnerCatalog.CreateDefault().Parse("Jenkinsfile", Jenkinsfile);
        Assert.AreEqual("jenkins", pipeline.Provider);
    }

    [TestMethod]
    public void ParsesEnvironmentParametersAndStagesInSequence()
    {
        var pipeline = new JenkinsProvider().Parse("Jenkinsfile", Jenkinsfile);

        Assert.AreEqual(ExpressionSyntax.None, pipeline.Syntax);
        Assert.AreEqual("hello", pipeline.Variables["GREETING"]);
        Assert.AreEqual("debug", pipeline.Variables["TARGET"], "string parameter default becomes a variable");
        Assert.IsFalse(pipeline.Variables.ContainsKey("TOKEN"), "credentials() is not read as a value");

        CollectionAssert.AreEqual(new[] { "Build", "Test" }, pipeline.Jobs.Select(j => j.Id).ToArray());
        Assert.AreEqual("Build", pipeline.Jobs[1].DependsOn.Single(), "stages run one after another");
        Assert.AreEqual("alpine:3.20", pipeline.Jobs[0].ContainerImage);
        Assert.IsNull(pipeline.Jobs[1].ContainerImage);
        Assert.AreEqual("stage", pipeline.Jobs[0].Variables["STAGE_VAR"]);
    }

    [TestMethod]
    public void MapsShellEchoAndDirSteps()
    {
        var build = new JenkinsProvider().Parse("Jenkinsfile", Jenkinsfile).Jobs[0];

        Assert.AreEqual(4, build.Steps.Count, "bat is skipped");
        Assert.IsTrue(build.Steps.All(s => s.Kind == StepKind.Script && s.Shell == "sh"));
        Assert.AreEqual("echo \"$GREETING $TARGET\" > out.txt", build.Steps[0].Script);
        Assert.AreEqual("mkdir -p sub", build.Steps[1].Script, "named script argument");
        Assert.AreEqual("sub", build.Steps[2].WorkingDirectory, "dir() sets the working directory");
        Assert.IsTrue(build.Steps[2].Script!.Contains("echo nested > nested.txt", StringComparison.Ordinal), "triple-quoted script is kept");
        Assert.AreEqual("echo 'it'\\''s done'", build.Steps[3].Script, "echo message is shell-quoted");
    }

    [TestMethod]
    public void WarnsAboutUnsupportedConstructs()
    {
        var pipeline = new JenkinsProvider().Parse("Jenkinsfile", Jenkinsfile);

        var warnings = string.Join(" | ", pipeline.Warnings);
        StringAssert.Contains(warnings, "credentials()");
        StringAssert.Contains(warnings, "'when'");
        StringAssert.Contains(warnings, "'bat'");
        StringAssert.Contains(warnings, "post block");
        StringAssert.Contains(warnings, "'options'");
    }

    [TestMethod]
    public void PipelineAgentDockerImageAppliesToStagesWithoutAgent()
    {
        const string content = """
            pipeline {
                agent { docker 'node:22' }
                stages {
                    stage('One') { steps { sh 'true' } }
                }
            }
            """;

        var pipeline = new JenkinsProvider().Parse("Jenkinsfile", content);
        Assert.AreEqual("node:22", pipeline.Jobs.Single().ContainerImage);
    }

    [TestMethod]
    public void DuplicateStageNamesGetUniqueJobIds()
    {
        const string content = """
            pipeline {
                stages {
                    stage('Same') { steps { sh 'true' } }
                    stage('Same') { steps { sh 'true' } }
                }
            }
            """;

        var pipeline = new JenkinsProvider().Parse("Jenkinsfile", content);
        CollectionAssert.AreEqual(new[] { "Same", "Same_2" }, pipeline.Jobs.Select(j => j.Id).ToArray());
        Assert.AreEqual("Same", pipeline.Jobs[1].DependsOn.Single());
    }

    [TestMethod]
    public void ScriptedPipelineIsRejectedWithAClearMessage()
    {
        var ex = Assert.Throws<FormatException>(() => new JenkinsProvider().Parse("Jenkinsfile", "node { sh 'x' }"));
        StringAssert.Contains(ex.Message, "pipeline { }");
    }
}

[TestClass]
public sealed class JenkinsEngineTests
{
    [TestMethod]
    public async Task StagesRunInOrderAndShareTheWorkspace()
    {
        var workspace = TestSupport.NewWorkspace();
        const string content = """
            pipeline {
                environment { GREETING = 'hi' }
                stages {
                    stage('Build') {
                        steps {
                            sh 'echo "$GREETING" > out.txt'
                            sh 'mkdir -p sub'
                            dir('sub') { sh 'echo nested > nested.txt' }
                        }
                    }
                    stage('Test') {
                        steps {
                            sh 'cat out.txt > copy.txt'
                        }
                    }
                }
            }
            """;
        var catalog = RunnerCatalog.CreateDefault();
        var pipeline = catalog.Parse("Jenkinsfile", content);
        var options = new RunOptions { Backend = new LocalExecutionBackend(), Workspace = workspace };

        var result = await catalog.CreateEngine(new CollectingRunLogger()).RunAsync(pipeline, options);

        Assert.IsTrue(result.Succeeded);
        Assert.AreEqual("hi", File.ReadAllText(Path.Combine(workspace, "copy.txt")).Trim());
        Assert.AreEqual("nested", File.ReadAllText(Path.Combine(workspace, "sub", "nested.txt")).Trim());
    }

    [TestMethod]
    public async Task FailingStageSkipsTheLaterStage()
    {
        var workspace = TestSupport.NewWorkspace();
        const string content = """
            pipeline {
                stages {
                    stage('Build') { steps { sh 'exit 2' } }
                    stage('Test') { steps { sh 'touch ran.txt' } }
                }
            }
            """;
        var catalog = RunnerCatalog.CreateDefault();
        var options = new RunOptions { Backend = new LocalExecutionBackend(), Workspace = workspace };

        var result = await catalog.CreateEngine(new CollectingRunLogger()).RunAsync(catalog.Parse("Jenkinsfile", content), options);

        Assert.IsFalse(result.Succeeded);
        Assert.AreEqual(RunStatus.Skipped, result.Jobs[1].Status);
        Assert.IsFalse(File.Exists(Path.Combine(workspace, "ran.txt")));
    }
}
