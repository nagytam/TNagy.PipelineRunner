using System.Globalization;
using System.Text;
using Serilog.Core;
using Serilog.Events;

namespace TNagy.PipelineRunner;

/// <summary>
/// Console sink for the CLI. It writes the same lines as the Serilog console sink with the template
/// <c>[{Timestamp:HH:mm:ss} {Level:u3}] {JobId} {StepName} {Message:lj}</c>, but much faster: script output
/// is the bulk of the events, and the generic sink spends most of its time rendering templates and flushing
/// stdout once per line. Here the lines go to a buffered writer. Output lines are flushed every
/// <see cref="FlushInterval"/>, and structured messages (progress, warnings, errors) are flushed at once,
/// so a long-running step still shows its output as it happens.
/// </summary>
internal sealed class ConsoleLogSink : ILogEventSink, IDisposable
{
    private static readonly TimeSpan FlushInterval = TimeSpan.FromMilliseconds(50);

    private readonly object _gate = new();
    private readonly TextWriter _writer;
    private readonly bool _colors;
    private readonly Timer _flushTimer;
    private bool _pending;

    public ConsoleLogSink()
    {
        _writer = new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false), 64 * 1024)
        {
            AutoFlush = false,
        };
        _colors = !Console.IsOutputRedirected;
        _flushTimer = new Timer(_ => Flush(), null, FlushInterval, FlushInterval);
    }

    public void Emit(LogEvent logEvent)
    {
        var isOutput = logEvent.Properties.ContainsKey("IsOutput");
        var message = logEvent.RenderMessage();

        lock (_gate)
        {
            var line = new StringBuilder(message.Length + 48);
            line.Append('[')
                .Append(logEvent.Timestamp.ToString("HH:mm:ss", CultureInfo.InvariantCulture))
                .Append(' ');
            var (code, color) = LevelText(logEvent.Level);
            if (_colors && color is not null) line.Append(color);
            line.Append(code);
            if (_colors && color is not null) line.Append(Reset);
            line.Append("] ");
            AppendProperty(line, logEvent, "JobId");
            line.Append(' ');
            AppendProperty(line, logEvent, "StepName");
            line.Append(' ').Append(message).Append('\n');

            _writer.Write(line.ToString());
            if (isOutput)
            {
                _pending = true;
            }
            else
            {
                _writer.Flush();
                _pending = false;
            }
        }
    }

    public void Flush()
    {
        lock (_gate)
        {
            if (!_pending) return;
            _writer.Flush();
            _pending = false;
        }
    }

    public void Dispose()
    {
        _flushTimer.Dispose();
        lock (_gate)
        {
            _writer.Flush();
            _writer.Dispose();
        }
    }

    private const string Reset = "\u001b[0m";

    private static (string Code, string? Color) LevelText(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => ("VRB", null),
        LogEventLevel.Debug => ("DBG", null),
        LogEventLevel.Information => ("INF", null),
        LogEventLevel.Warning => ("WRN", "\u001b[33m"),
        LogEventLevel.Error => ("ERR", "\u001b[31m"),
        _ => ("FTL", "\u001b[31;1m"),
    };

    private static void AppendProperty(StringBuilder line, LogEvent logEvent, string name)
    {
        if (logEvent.Properties.TryGetValue(name, out var value) && value is ScalarValue { Value: var scalar })
            line.Append(scalar is IFormattable f ? f.ToString(null, CultureInfo.InvariantCulture) : scalar?.ToString());
    }
}
