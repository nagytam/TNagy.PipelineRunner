namespace TNagy.PipelineRunner.Execution;

/// <summary>Maps a shell name and script text to the program and arguments that run it.</summary>
public static class ShellCommand
{
    public static (string FileName, string[] Arguments) Build(string shell, string script)
    {
        // Custom forms such as "bash -e {0}" are reduced to the shell name.
        var name = shell.Trim().Split(' ')[0];
        return name switch
        {
            "bash" => ("bash", new[] { "--noprofile", "--norc", "-eo", "pipefail", "-c", script }),
            "sh" => ("sh", new[] { "-e", "-c", script }),
            "pwsh" or "powershell" => ("pwsh", new[] { "-NoProfile", "-NonInteractive", "-Command", script }),
            _ => (name, new[] { "-c", script }),
        };
    }
}
