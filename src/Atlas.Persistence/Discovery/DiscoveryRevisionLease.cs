namespace Atlas.Persistence.Discovery;

/// <summary>A bounded, process-local view of the committed SQL page revision.</summary>
public sealed class DiscoveryRevisionLease(TimeProvider clock)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(2);
    private sealed record Observation(long Revision, long StartedAt);
    private Observation? _latest;

    // A slow refresh consumes its own lease. Start time bounds the age even
    // when a write commits while the SQL check is in flight.
    public void Observe(long revision, long startedAt) =>
        Volatile.Write(ref _latest, new Observation(revision, startedAt));

    internal bool CanServe(long revision) =>
        Volatile.Read(ref _latest) is { } observation &&
        observation.Revision == revision &&
        clock.GetElapsedTime(observation.StartedAt) < Lifetime;
}
