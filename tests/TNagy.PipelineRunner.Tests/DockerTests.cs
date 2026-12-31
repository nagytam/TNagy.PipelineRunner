using System.Runtime.Versioning;
using TNagy.PipelineRunner.Catalog;
using TNagy.PipelineRunner.Engine;
using TNagy.PipelineRunner.Execution;
using TNagy.PipelineRunner.Logging;

namespace TNagy.PipelineRunner.Tests;

[TestClass]
public sealed class DockerCommandBuilderTests
{
    [TestMethod]
    public void RunDetachedMountsTheWorkspace()
    {
        var args = DockerCommandBuilder.RunDetached("tnpr-1", "/repo", "alpine:3.20");

        Assert.AreEqual("run", args[0]);
        var volume = args.ToList().IndexOf("--volume");
        Assert.AreEqual("/repo:/workspace", args[volume + 1]);
        CollectionAssert.Contains(args.ToList(), "alpine:3.20");
    }

    [TestMethod]
    public void ExecPassesEnvironmentWorkdirAndShellCommand()
    {
        var env = new Dictionary<string, string> { ["GREETING"] = "hello world" };
        var args = DockerCommandBuilder.Exec("tnpr-1", "/workspace/src", env, "bash", ["-c", "echo hi"]);

        CollectionAssert.AreEqual(
            new[] { "exec", "--workdir", "/workspace/src", "--env", "GREETING=hello world", "tnpr-1", "bash", "-c", "echo hi" },
            args.ToArray());
    }

    [TestMethod]
    [DataRow("", "/workspace")]
    [DataRow(".", "/workspace")]
    [DataRow("./src/app", "/workspace/src/app")]
    [DataRow("src\\app", "/workspace/src/app")]
    [DataRow("/opt/tool", "/opt/tool")]
    public void WorkingDirectoriesMapIntoTheContainer(string relative, string expected)
    {
        Assert.AreEqual(expected, DockerCommandBuilder.ResolveWorkingDirectory(relative));
    }

    [TestMethod]
    public void RemoveForcesDeletion()
    {
        CollectionAssert.AreEqual(new[] { "rm", "-f", "tnpr-1" }, DockerCommandBuilder.Remove("tnpr-1").ToArray());
    }
}

[TestClass]
public sealed class DockerBackendTests
{
    /// <summary>
    /// Replaces the docker client with a script that records its arguments, so the container lifecycle
    /// (run, exec, rm) can be verified on machines without a Docker daemon.
    /// </summary>
    [TestMethod]
    [SupportedOSPlatform("linux")]
    public async Task JobRunsThroughRunExecAndRemove()
    {
        if (!OperatingSystem.IsLinux())
            Assert.Inconclusive("The fake docker client is a POSIX shell script.");

        var folder = TestSupport.NewWorkspace();
        var workspace = Path.Combine(folder, "repo");
        Directory.CreateDirectory(workspace);
        var logFile = Path.Combine(folder, "docker.log");
        var fake = Path.Combine(folder, "fake-docker.sh");
        File.WriteAllText(fake,
            $"#!/bin/sh\necho \"$@\" >> '{logFile}'\n" +
            "if [ \"$1\" = run ]; then echo fake-container-id; fi\nexit 0\n");
        File.SetUnixFileMode(fake, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);

        const string yaml = """
            on: push
            jobs:
              build:
                container: alpine:3.20
                steps:
                  - run: echo hi
            """;
        var catalog = RunnerCatalog.CreateDefault();
        var pipeline = catalog.Parse("ci.yml", yaml);
        var log = new CollectingRunLogger();
        var options = new RunOptions
        {
            Backend = new DockerExecutionBackend { DockerExecutable = fake },
            Workspace = workspace,
        };

        var result = await catalog.CreateEngine(log).RunAsync(pipeline, options);

        Assert.IsTrue(result.Succeeded);
        var calls = File.ReadAllLines(logFile);
        Assert.IsTrue(calls.Any(c => c.StartsWith("run -d --name tnpr-", StringComparison.Ordinal)));
        Assert.IsTrue(calls.Any(c => c.Contains($"{Path.GetFullPath(workspace)}:/workspace", StringComparison.Ordinal)));
        Assert.IsTrue(calls.Any(c => c.StartsWith("exec --workdir /workspace", StringComparison.Ordinal) && c.EndsWith("echo hi", StringComparison.Ordinal)));
        Assert.IsTrue(calls.Any(c => c.StartsWith("rm -f tnpr-", StringComparison.Ordinal)));
    }
}
