using TNagy.PipelineRunner.Model;

namespace TNagy.PipelineRunner.Engine;

/// <summary>Validates job dependencies and orders jobs so that every job runs after its dependencies.</summary>
public static class JobOrdering
{
    /// <param name="jobs">All jobs of the pipeline, in file order.</param>
    /// <param name="targetJobId">If set, keep only this job and its transitive dependencies.</param>
    public static IReadOnlyList<JobDefinition> Plan(IReadOnlyList<JobDefinition> jobs, string? targetJobId)
    {
        var byId = new Dictionary<string, JobDefinition>(StringComparer.OrdinalIgnoreCase);
        foreach (var job in jobs)
        {
            if (!byId.TryAdd(job.Id, job))
                throw new InvalidOperationException($"Duplicate job id '{job.Id}'.");
        }
        foreach (var job in jobs)
        {
            foreach (var dependency in job.DependsOn)
            {
                if (!byId.ContainsKey(dependency))
                    throw new InvalidOperationException($"Job '{job.Id}' depends on unknown job '{dependency}'.");
            }
        }

        HashSet<string>? included = null;
        if (targetJobId is not null)
        {
            if (!byId.ContainsKey(targetJobId))
                throw new InvalidOperationException($"Job '{targetJobId}' does not exist in the pipeline.");
            included = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Collect(targetJobId, byId, included);
        }

        var candidates = jobs.Where(j => included is null || included.Contains(j.Id)).ToList();
        var emitted = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var ordered = new List<JobDefinition>(candidates.Count);

        while (ordered.Count < candidates.Count)
        {
            var next = candidates.FirstOrDefault(j =>
                !emitted.Contains(j.Id) && j.DependsOn.All(d => emitted.Contains(d)));
            if (next is null)
            {
                var stuck = candidates.Where(j => !emitted.Contains(j.Id)).Select(j => j.Id);
                throw new InvalidOperationException(
                    "Job dependencies form a cycle involving: " + string.Join(", ", stuck));
            }
            ordered.Add(next);
            emitted.Add(next.Id);
        }
        return ordered;
    }

    private static void Collect(string jobId, IReadOnlyDictionary<string, JobDefinition> byId, HashSet<string> included)
    {
        if (!included.Add(jobId)) return;
        foreach (var dependency in byId[jobId].DependsOn)
            Collect(dependency, byId, included);
    }
}
