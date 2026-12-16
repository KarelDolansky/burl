namespace Burl.Core.Tests.Infrastructure;

/// <summary>Tests that change process-wide state or measure time run after all others, one at a time.</summary>
[CollectionDefinition(nameof(RunsAlone), DisableParallelization = true)]
public sealed class RunsAlone;
