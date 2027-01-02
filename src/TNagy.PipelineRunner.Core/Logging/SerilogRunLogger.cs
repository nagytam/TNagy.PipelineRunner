using Serilog;
using Serilog.Context;

namespace TNagy.PipelineRunner.Logging;

/// <summary>
/// Sends run messages to a Serilog logger. Scopes become Serilog log-context properties, so sinks
/// can filter or index by <c>JobId</c>, <c>StepName</c>, <c>ExitCode</c> and so on.
/// Requires <c>Enrich.FromLogContext()</c> on the logger configuration to be included in events.
/// </summary>
public sealed class SerilogRunLogger(ILogger logger) : IRunLogger
{
    // Script output is the highest-volume message, so its logger is created once instead of for every line.
    private readonly ILogger _output = logger.ForContext("IsOutput", true);

    public void Info(string message) => logger.Information("{Message:l}", message);

    public void Warn(string message) => logger.Warning("{Message:l}", message);

    public void Error(string message) => logger.Error("{Message:l}", message);

    public void Output(string line) => _output.Information("    | {Line:l}", line);

    public IDisposable BeginScope(IReadOnlyDictionary<string, object> properties)
    {
        var scopes = properties.Select(p => LogContext.PushProperty(p.Key, p.Value)).ToArray();
        return new CompositeScope(scopes);
    }

    private sealed class CompositeScope(IDisposable[] scopes) : IDisposable
    {
        public void Dispose()
        {
            // Pop in reverse order, as the log context is a stack.
            for (var i = scopes.Length - 1; i >= 0; i--) scopes[i].Dispose();
        }
    }
}
