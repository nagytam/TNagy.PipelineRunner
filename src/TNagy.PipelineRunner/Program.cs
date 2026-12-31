using TNagy.PipelineRunner;
using TNagy.PipelineRunner.Catalog;
using TNagy.PipelineRunner.Engine;
using TNagy.PipelineRunner.Execution;
using Serilog;
using Serilog.Events;
using Serilog.Formatting.Json;
using TNagy.PipelineRunner.Logging;
using TNagy.PipelineRunner.Model;

return await Cli.RunAsync(args);

/// <summary>Command-line entry point: parses options and wires the Core catalog to the console.</summary>
internal static class Cli
{
    private const string DefaultDockerImage = "ubuntu:24.04";

    public static async Task<int> RunAsync(string[] args)
    {
        Options options;
        try
        {
            options = Options.Parse(args);
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine($"error: {ex.Message}");
            PrintUsage();
            return 2;
        }

        if (options.ShowHelp)
        {
            PrintUsage();
            return 0;
        }

        using var serilog = CreateLogger(options);
        var log = new SerilogRunLogger(serilog);
        var catalog = RunnerCatalog.CreateDefault();
        catalog.LoadPlugins(options.PluginsDirectory ?? Path.Combine(AppContext.BaseDirectory, "plugins"), log);

        if (options.ListExtensions)
        {
            PrintExtensions(catalog);
            return 0;
        }
        if (options.PipelineFile is null)
        {
            PrintUsage();
            return 2;
        }

        PipelineDefinition pipeline;
        IExecutionBackend backend;
        try
        {
            pipeline = catalog.Load(options.PipelineFile, options.Provider);
            backend = catalog.GetBackend(options.Backend);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            log.Error(ex.Message);
            return 2;
        }

        var runOptions = new RunOptions
        {
            Backend = backend,
            Workspace = options.Workspace ?? RunnerCatalog.ResolveDefaultWorkspace(options.PipelineFile),
            DefaultImage = options.Image ?? (backend.Name == "docker" ? DefaultDockerImage : null),
            Variables = options.Variables,
            Secrets = options.Secrets,
            JobId = options.Job,
            DryRun = options.DryRun,
        };

        using var cancellation = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cancellation.Cancel();
        };

        try
        {
            var result = await catalog.CreateEngine(log).RunAsync(pipeline, runOptions, cancellation.Token);
            if (!options.DryRun)
            {
                Console.WriteLine();
                foreach (var job in result.Jobs)
                    Console.WriteLine($"  {job.Status,-9} {job.JobId}");
                Console.WriteLine(result.Succeeded ? "Pipeline succeeded." : "Pipeline failed.");
            }
            return result.Succeeded ? 0 : 1;
        }
        catch (OperationCanceledException)
        {
            log.Error("The run was cancelled.");
            return 130;
        }
        catch (Exception ex)
        {
            log.Error(ex.Message);
            return 1;
        }
    }

    /// <summary>
    /// Console output is a readable line per message. A log file, when requested, is JSON lines with the
    /// scope properties (JobId, StepName, ExitCode, ...), so runs can be searched and aggregated.
    /// </summary>
    private static Serilog.Core.Logger CreateLogger(Options options)
    {
        var configuration = new LoggerConfiguration()
            .MinimumLevel.Is(options.Verbose ? LogEventLevel.Debug : LogEventLevel.Information)
            .Enrich.FromLogContext()
            .WriteTo.Console(outputTemplate: "[{Timestamp:HH:mm:ss} {Level:u3}] {JobId} {StepName} {Message:lj}{NewLine}");
        if (options.LogFile is not null)
            configuration.WriteTo.File(new JsonFormatter(), options.LogFile);
        return configuration.CreateLogger();
    }

    private static void PrintExtensions(RunnerCatalog catalog)
    {
        Console.WriteLine("Pipeline providers: " + string.Join(", ", catalog.Providers.Select(p => p.Name)));
        Console.WriteLine("Execution backends: " + string.Join(", ", catalog.BackendNames));
        Console.WriteLine("Step handlers:      " + string.Join(", ", catalog.StepHandlers.Select(h => h.GetType().Name)));
    }

    private static void PrintUsage()
    {
        Console.WriteLine("""
            TNagy.PipelineRunner: run a GitHub Actions or Azure Pipelines file locally or in Docker.

            Usage:
              TNagy.PipelineRunner <pipeline-file> [options]

            Options:
              --provider <name>     github | azure | jenkins. Default: detected from the file content.
              --backend <name>      local | docker. Default: local.
              --image <image>       Container image for docker jobs. Default: ubuntu:24.04.
              --workspace <dir>     Repository root. Default: parent of .github/workflows, else the file's folder.
              --job <id>            Run only this job and the jobs it depends on.
              --var NAME=VALUE      Set a variable (repeatable). Overrides pipeline variables.
              --secret NAME=VALUE   Provide a value for ${{ secrets.NAME }} (repeatable).
              --dry-run             Print the execution plan without running it.
              --plugins <dir>      Folder of extension assemblies. Default: ./plugins next to the executable.
              --list                List the registered providers, backends and step handlers.
              --verbose             Also log debug messages.
              --log-file <path>     Also write every log event to a file as JSON lines.
              -h, --help            Show this help.

            Exit codes: 0 success, 1 pipeline failed, 2 usage or parse error, 130 cancelled.
            """);
    }

    private sealed class Options
    {
        public string? PipelineFile { get; private set; }
        public string? Provider { get; private set; }
        public string Backend { get; private set; } = "local";
        public string? Image { get; private set; }
        public string? Workspace { get; private set; }
        public string? Job { get; private set; }
        public string? PluginsDirectory { get; private set; }
        public bool DryRun { get; private set; }
        public bool ListExtensions { get; private set; }
        public bool ShowHelp { get; private set; }
        public bool Verbose { get; private set; }
        public string? LogFile { get; private set; }
        public Dictionary<string, string> Variables { get; } = new(StringComparer.OrdinalIgnoreCase);
        public Dictionary<string, string> Secrets { get; } = new(StringComparer.OrdinalIgnoreCase);

        public static Options Parse(string[] args)
        {
            var options = new Options();
            for (var i = 0; i < args.Length; i++)
            {
                var arg = args[i];
                string NextValue() => i + 1 < args.Length
                    ? args[++i]
                    : throw new ArgumentException($"{arg} needs a value.");

                switch (arg)
                {
                    case "-h":
                    case "--help":
                        options.ShowHelp = true;
                        break;
                    case "--provider":
                        options.Provider = NextValue();
                        break;
                    case "--backend":
                        options.Backend = NextValue();
                        break;
                    case "--image":
                        options.Image = NextValue();
                        break;
                    case "--workspace":
                        options.Workspace = NextValue();
                        break;
                    case "--job":
                        options.Job = NextValue();
                        break;
                    case "--plugins":
                        options.PluginsDirectory = NextValue();
                        break;
                    case "--var":
                        AddPair(options.Variables, NextValue(), arg);
                        break;
                    case "--secret":
                        AddPair(options.Secrets, NextValue(), arg);
                        break;
                    case "--dry-run":
                        options.DryRun = true;
                        break;
                    case "--list":
                        options.ListExtensions = true;
                        break;
                    case "--verbose":
                        options.Verbose = true;
                        break;
                    case "--log-file":
                        options.LogFile = NextValue();
                        break;
                    default:
                        if (arg.StartsWith('-'))
                            throw new ArgumentException($"unknown option '{arg}'.");
                        if (options.PipelineFile is not null)
                            throw new ArgumentException("only one pipeline file can be given.");
                        options.PipelineFile = arg;
                        break;
                }
            }
            return options;
        }

        private static void AddPair(IDictionary<string, string> target, string text, string option)
        {
            var separator = text.IndexOf('=');
            if (separator <= 0)
                throw new ArgumentException($"{option} expects NAME=VALUE, got '{text}'.");
            target[text[..separator]] = text[(separator + 1)..];
        }
    }
}
