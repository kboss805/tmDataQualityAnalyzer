using Xunit;

namespace TmDq.Core.Tests;

/// <summary>
/// <see cref="ProcessMemoryTests"/>' collection. A process's private memory is the whole process's, so any other test
/// allocating at the same moment (xunit runs classes in parallel) is counted as a leak: adding two unrelated tests once
/// made one of these fail every run. It does not run in parallel with anything, so xunit runs it after the parallel
/// collections have finished.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ProcessMemoryCollection
{
    public const string Name = "Process memory";
}
