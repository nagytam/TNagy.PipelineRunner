using System.Reflection;
using TNagy.PipelineRunner.Engine;
using TNagy.PipelineRunner.Execution;
using TNagy.PipelineRunner.Logging;
using TNagy.PipelineRunner.Model;
using TNagy.PipelineRunner.Providers;
using TNagy.PipelineRunner.Providers.AzureDevOps;
using TNagy.PipelineRunner.Providers.GitHubActions;
using TNagy.PipelineRunner.Providers.Jenkins;
using TNagy.PipelineRunner.Steps;

namespace TNagy.PipelineRunner.Catalog;

/// <summary>
/// Registry of everything the runner can use: pipeline providers, step handlers and execution backends.
/// Built-ins are registered by <see cref="CreateDefault"/>; plugins can add more from a folder of assemblies.
/// </summary>
public sealed class RunnerCatalog
{
    private readonly List<IPipelineProvider> _providers = [];
    private readonly List<IStepHandler> _stepHandlers = [];
    private readonly Dictionary<string, IExecutionBackend> _backends = new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyList<IPipelineProvider> Providers => _providers;
    public IReadOnlyList<IStepHandler> StepHandlers => _stepHandlers;
    public IEnumerable<string> BackendNames => _backends.Keys;

    public static RunnerCatalog CreateDefault()
    {
        var catalog = new RunnerCatalog();
        catalog.RegisterProvider(new GitHubActionsProvider());
        // Jenkinsfiles are recognised by their 'pipeline {' header, so this runs before the YAML formats.
        catalog.RegisterProvider(new JenkinsProvider());
        catalog.RegisterProvider(new AzureDevOpsProvider());
        catalog.RegisterStepHandler(new ScriptStepHandler());
        catalog.RegisterStepHandler(new CheckoutStepHandler());
        catalog.RegisterBackend(new LocalExecutionBackend());
        catalog.RegisterBackend(new DockerExecutionBackend());
        return catalog;
    }

    public RunnerCatalog RegisterProvider(IPipelineProvider provider)
    {
        _providers.Add(provider);
        _stepHandlers.AddRange(provider.CreateStepHandlers());
        return this;
    }

    public RunnerCatalog RegisterStepHandler(IStepHandler handler)
    {
        _stepHandlers.Add(handler);
        return this;
    }

    public RunnerCatalog RegisterBackend(IExecutionBackend backend)
    {
        _backends[backend.Name] = backend;
        return this;
    }

    public IExecutionBackend GetBackend(string name) =>
        _backends.TryGetValue(name, out var backend)
            ? backend
            : throw new InvalidOperationException(
                $"Unknown backend '{name}'. Available: {string.Join(", ", _backends.Keys)}.");

    /// <summary>Parses pipeline text. Uses the named provider, or the first one that recognises the content.</summary>
    public PipelineDefinition Parse(string sourcePath, string content, string? providerName = null)
    {
        if (providerName is not null)
        {
            var named = _providers.FirstOrDefault(p => p.Name.Equals(providerName, StringComparison.OrdinalIgnoreCase))
                ?? throw new InvalidOperationException(
                    $"Unknown provider '{providerName}'. Available: {string.Join(", ", _providers.Select(p => p.Name))}.");
            return named.Parse(sourcePath, content);
        }

        var provider = _providers.FirstOrDefault(p => p.CanParse(sourcePath, content))
            ?? throw new InvalidOperationException(
                $"No registered provider recognises '{sourcePath}'. Use --provider to choose one.");
        return provider.Parse(sourcePath, content);
    }

    public PipelineDefinition Load(string path, string? providerName = null) =>
        Parse(path, File.ReadAllText(path), providerName);

    public PipelineEngine CreateEngine(IRunLogger log) => new(_stepHandlers, log);

    /// <summary>
    /// Loads every assembly in <paramref name="directory"/> and registers the public, non-abstract types that
    /// implement <see cref="IPipelineProvider"/>, <see cref="IStepHandler"/> or <see cref="IExecutionBackend"/>.
    /// Types need a public parameterless constructor.
    /// </summary>
    public void LoadPlugins(string directory, IRunLogger log)
    {
        if (!Directory.Exists(directory)) return;

        foreach (var file in Directory.EnumerateFiles(directory, "*.dll"))
        {
            Assembly assembly;
            try
            {
                assembly = Assembly.LoadFrom(Path.GetFullPath(file));
            }
            catch (Exception ex)
            {
                log.Warn($"Could not load plugin '{Path.GetFileName(file)}': {ex.Message}");
                continue;
            }
            if (assembly == typeof(RunnerCatalog).Assembly) continue;

            foreach (var type in SafeGetTypes(assembly))
            {
                if (!type.IsClass || type.IsAbstract || !type.IsPublic) continue;
                if (!typeof(IPipelineProvider).IsAssignableFrom(type)
                    && !typeof(IStepHandler).IsAssignableFrom(type)
                    && !typeof(IExecutionBackend).IsAssignableFrom(type))
                    continue;

                try
                {
                    var instance = Activator.CreateInstance(type);
                    switch (instance)
                    {
                        case IPipelineProvider provider: RegisterProvider(provider); break;
                        case IStepHandler handler: RegisterStepHandler(handler); break;
                        case IExecutionBackend backend: RegisterBackend(backend); break;
                    }
                    log.Info($"Loaded plugin type {type.FullName} from {Path.GetFileName(file)}.");
                }
                catch (Exception ex)
                {
                    log.Warn($"Could not create plugin type {type.FullName}: {ex.Message}");
                }
            }
        }
    }

    /// <summary>
    /// The workspace is the repository root. For <c>.github/workflows/x.yml</c> that is three levels up;
    /// otherwise it is the folder containing the pipeline file.
    /// </summary>
    public static string ResolveDefaultWorkspace(string pipelinePath)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(pipelinePath))!;
        if (directory.Replace('\\', '/').EndsWith(".github/workflows", StringComparison.OrdinalIgnoreCase))
            return Path.GetFullPath(Path.Combine(directory, "..", ".."));
        return directory;
    }

    private static IEnumerable<Type> SafeGetTypes(Assembly assembly)
    {
        try
        {
            return assembly.GetTypes();
        }
        catch (ReflectionTypeLoadException ex)
        {
            return ex.Types.OfType<Type>();
        }
    }
}
