using System.Diagnostics;

namespace DeathWish.Server;

internal static class PerformanceRecorder
{
    /// <summary>Opens a new CSV before reporting readiness. Await the returned task before disposing server state.</summary>
    internal static Task Start(string path, WorldLoop loop, GameWorld[] worlds,
        SessionManager sessions, CancellationToken cancellationToken)
    {
        string fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        var writer = new StreamWriter(new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.Read));
        try
        {
            writer.AutoFlush = true;
            writer.WriteLine("utc,ticks,overruns,lastTickMs,maxTickMs,droppedMs,sessions,players,rooms,lifecycleMsTotal,simulationMsTotal,physicsStepMsTotal,snapshotEnqueueMsTotal,cpuPercentOneCore,workingSetBytes,managedBytes,gc0,gc1,gc2");
            return SampleAsync(writer, loop, worlds, sessions, cancellationToken);
        }
        catch
        {
            writer.Dispose();
            throw;
        }
    }

    private static async Task SampleAsync(StreamWriter output, WorldLoop loop, GameWorld[] worlds,
        SessionManager sessions, CancellationToken cancellationToken)
    {
        using var writer = output;
        using var process = Process.GetCurrentProcess();
        var clock = Stopwatch.StartNew();
        double lastSeconds = 0;
        TimeSpan lastCpu = process.TotalProcessorTime;
        try
        {
            using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
            while (await timer.WaitForNextTickAsync(cancellationToken))
            {
                process.Refresh();
                var stats = loop.GetStatistics();
                double seconds = clock.Elapsed.TotalSeconds;
                TimeSpan cpu = process.TotalProcessorTime;
                double percent = (cpu - lastCpu).TotalSeconds / (seconds - lastSeconds) * 100;
                double scale = 1000d / Stopwatch.Frequency;
                WorldStageTimes stages = stats.StageTimes;
                writer.WriteLine(FormattableString.Invariant($"{DateTimeOffset.UtcNow:O},{stats.CompletedTickCount},{stats.OverrunCount},{stats.LastTickDuration.TotalMilliseconds:F3},{stats.MaxTickDuration.TotalMilliseconds:F3},{stats.DroppedTime.TotalMilliseconds:F3},{sessions.Count},{worlds.Sum(world => world.PlayerCount)},{worlds.Length},{stages.LifecycleTicks * scale:F3},{stages.SimulationTicks * scale:F3},{stages.PhysicsTicks * scale:F3},{stages.SnapshotTicks * scale:F3},{percent:F2},{process.WorkingSet64},{GC.GetTotalMemory(false)},{GC.CollectionCount(0)},{GC.CollectionCount(1)},{GC.CollectionCount(2)}"));
                lastSeconds = seconds;
                lastCpu = cpu;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }
}
