using TNagy.PipelineRunner.Logging;

namespace TNagy.PipelineRunner;

/// <summary>Writes run messages to the console, with colours for warnings and errors.</summary>
internal sealed class ConsoleRunLogger : IRunLogger
{
    private readonly object _gate = new();

    public void Info(string message) => Write(ConsoleColor.Gray, "", message);
    public void Warn(string message) => Write(ConsoleColor.Yellow, "warning: ", message);
    public void Error(string message) => Write(ConsoleColor.Red, "error: ", message);
    public void Output(string line) => Write(ConsoleColor.DarkGray, "    | ", line);

    private void Write(ConsoleColor color, string prefix, string text)
    {
        lock (_gate)
        {
            Console.ForegroundColor = color;
            Console.Out.WriteLine(prefix + text);
            Console.ResetColor();
        }
    }
}
