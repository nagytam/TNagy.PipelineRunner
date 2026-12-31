using TNagy.PipelineRunner.Logging;

namespace TNagy.PipelineRunner.Tests;

internal static class TestSupport
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "tnpr-tests", Guid.NewGuid().ToString("N"));

    /// <summary>Creates an empty workspace folder that is removed when the test assembly finishes.</summary>
    public static string NewWorkspace()
    {
        var directory = Path.Combine(Root, Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        return directory;
    }

    public static void DeleteAll()
    {
        if (Directory.Exists(Root)) Directory.Delete(Root, recursive: true);
    }
}

[TestClass]
public sealed class AssemblyCleanup
{
    [AssemblyCleanup]
    public static void Cleanup() => TestSupport.DeleteAll();
}
