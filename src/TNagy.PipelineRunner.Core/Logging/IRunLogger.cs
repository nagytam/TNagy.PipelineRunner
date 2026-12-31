namespace TNagy.PipelineRunner.Logging;

/// <summary>Receives progress, warnings and command output of a run.</summary>
public interface IRunLogger
{
    void Info(string message);
    void Warn(string message);
    void Error(string message);
    void Output(string line);
}

/// <summary>Keeps every message in memory; useful for tests and embedding.</summary>
public sealed class CollectingRunLogger : IRunLogger
{
    private readonly object _gate = new();
    private readonly List<string> _messages = [];

    public IReadOnlyList<string> Messages
    {
        get { lock (_gate) return _messages.ToList(); }
    }

    public void Info(string message) => Add("INFO", message);
    public void Warn(string message) => Add("WARN", message);
    public void Error(string message) => Add("ERROR", message);
    public void Output(string line) => Add("OUT", line);

    private void Add(string level, string text)
    {
        lock (_gate) _messages.Add($"{level} {text}");
    }
}
