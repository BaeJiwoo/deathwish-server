namespace DeathWish.Server;

internal readonly record struct WorldLoopStatistics(
    long CompletedTickCount,
    long OverrunCount,
    TimeSpan LastTickDuration,
    TimeSpan MaxTickDuration,
    TimeSpan DroppedTime,
    WorldStageTimes StageTimes = default);

// The loop owns the mutable accumulator. Readers receive a copy at the last completed tick.
internal struct WorldStageTimes
{
    internal long LifecycleTicks;
    internal long SimulationTicks;
    internal long PhysicsTicks;
    internal long SnapshotTicks;
}
