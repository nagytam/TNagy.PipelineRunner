using System.ComponentModel;
using System.Diagnostics;
using TNagy.PipelineRunner.Logging;

namespace TNagy.PipelineRunner.Execution;

/// <summary>Starts external programs, streams their output to a logger, and kills them on cancellation.</summary>
public static class ProcessRunner
{
    /// <summary>Runs a program, streaming stdout and stderr to <paramref name="log"/>. Returns the exit code.</summary>
    public static async Task<int> RunAsync(
        string fileName,
        IEnumerable<string> arguments,
        IReadOnlyDictionary<string, string>? environment,
        string? workingDirectory,
        IRunLogger log,
        CancellationToken cancellationToken)
    {
        var startInfo = CreateStartInfo(fileName, arguments, workingDirectory);
        startInfo.RedirectStandardError = true;
        if (environment is not null)
        {
            foreach (var (name, value) in environment)
                startInfo.Environment[name] = value;
        }

        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) log.Output(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) log.Output(e.Data); };

        if (!TryStart(process, fileName, log))
            return 127;

        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var registration = cancellationToken.Register(() => Kill(process));
        await process.WaitForExitAsync(cancellationToken);
        return process.ExitCode;
    }

    /// <summary>Runs a program and captures its output. Used for short helper commands.</summary>
    public static async Task<(int ExitCode, string StandardOutput, string StandardError)> CaptureAsync(
        string fileName,
        IEnumerable<string> arguments,
        CancellationToken cancellationToken)
    {
        var startInfo = CreateStartInfo(fileName, arguments, null);
        startInfo.RedirectStandardError = true;

        using var process = new Process { StartInfo = startInfo };
        var log = new CollectingRunLogger();
        if (!TryStart(process, fileName, log))
            return (127, "", log.Messages.Count > 0 ? log.Messages[^1] : "");

        using var registration = cancellationToken.Register(() => Kill(process));
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        return (process.ExitCode, await stdout, await stderr);
    }

    private static ProcessStartInfo CreateStartInfo(string fileName, IEnumerable<string> arguments, string? workingDirectory)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = fileName,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
        };
        foreach (var argument in arguments)
            startInfo.ArgumentList.Add(argument);
        return startInfo;
    }

    private static bool TryStart(Process process, string fileName, IRunLogger log)
    {
        try
        {
            return process.Start();
        }
        catch (Win32Exception ex)
        {
            log.Error($"Could not start '{fileName}': {ex.Message}");
            return false;
        }
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception)
        {
            // The process may have exited between the check and the kill.
        }
    }
}
