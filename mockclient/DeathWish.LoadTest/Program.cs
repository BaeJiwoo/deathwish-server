using System.Diagnostics;
using System.Text.Json;
using DeathWish.LoadTest;

if (args.Length is < 1 or > 4)
{
    Console.Error.WriteLine("Usage: DeathWish.LoadTest scenario.json [host|--validate] [port] [output-directory]");
    return 1;
}

try
{
    var scenario = Scenario.Load(args[0]);
    if (args.ElementAtOrDefault(1) == "--validate")
    {
        Console.WriteLine($"Valid: {scenario.Name}, {scenario.BotCount} bots, {scenario.Phases.Length} phases.");
        return 0;
    }
    string host = args.ElementAtOrDefault(1) ?? "127.0.0.1";
    if (!int.TryParse(args.ElementAtOrDefault(2) ?? "7777", out int port) || port is < 1 or > 65535)
    {
        throw new ArgumentException("Port must be 1..65535.");
    }
    string output = Path.GetFullPath(args.ElementAtOrDefault(3) ?? Path.Combine("test-results", DateTime.UtcNow.ToString("yyyyMMdd-HHmmss-fff")));
    if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any())
    {
        throw new IOException("Output directory must be empty; previous results will not be overwritten.");
    }
    Directory.CreateDirectory(output);
    File.WriteAllText(Path.Combine(output, "scenario.json"), JsonSerializer.Serialize(scenario, Scenario.JsonOptions));
    using var cancellation = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) =>
    {
        e.Cancel = true;
        cancellation.Cancel();
    };
    using var botCsv = new StreamWriter(Path.Combine(output, "bots.csv"));
    botCsv.WriteLine("utc,botId,roomId,phaseIndex,echoRttMs,connectionSnapshotCount,lastSnapshotIntervalMs,maxSnapshotIntervalMs,inputsSent,missedInputPeriods");
    object csvSync = new();
    void Record(string line)
    {
        lock (csvSync)
        {
            botCsv.WriteLine(line);
        }
    }
    using var samplingCancellation = new CancellationTokenSource();
    Task sampling = SampleProcessAsync(Path.Combine(output, "process.csv"), samplingCancellation.Token);
    DateTimeOffset started = DateTimeOffset.UtcNow;
    Console.WriteLine($"Running {scenario.Name}: {scenario.BotCount} local bots -> {host}:{port}. Results: {output}");
    BotResult[] results;
    try
    {
        results = await Task.WhenAll(Enumerable.Range(0, scenario.BotCount)
            .Select(id => new BotRunner(scenario, host, port, id, Record).RunAsync(cancellation.Token)));
    }
    finally
    {
        await samplingCancellation.CancelAsync();
        await sampling;
    }
    var summary = new
    {
        scenario.Name, Host = host, Port = port, StartedUtc = started, FinishedUtc = DateTimeOffset.UtcNow,
        ClientVersion = typeof(BotRunner).Assembly.GetName().Version?.ToString(),
        CompletedBots = results.Count(result => result.IsCompleted),
        FailedBots = results.Count(result => result.Error != null),
        CancelledBots = results.Count(result => result.IsCancelled), Results = results
    };
    File.WriteAllText(Path.Combine(output, "summary.json"), JsonSerializer.Serialize(summary, Scenario.JsonOptions));
    Console.WriteLine($"Completed={summary.CompletedBots}, failed={summary.FailedBots}, cancelled={summary.CancelledBots}");
    return summary.CancelledBots > 0 ? 130 : summary.FailedBots > 0 ? 1 : 0;
}
catch (Exception exception)
{
    Console.Error.WriteLine(exception.Message);
    return 1;
}

static async Task SampleProcessAsync(string path, CancellationToken cancellationToken)
{
    using var writer = new StreamWriter(path) { AutoFlush = true };
    writer.WriteLine("utc,cpuPercentOneCore,workingSetBytes,managedBytes,gc0,gc1,gc2");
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
            double seconds = clock.Elapsed.TotalSeconds;
            TimeSpan cpu = process.TotalProcessorTime;
            double percent = (cpu - lastCpu).TotalSeconds / (seconds - lastSeconds) * 100;
            writer.WriteLine(FormattableString.Invariant($"{DateTimeOffset.UtcNow:O},{percent:F2},{process.WorkingSet64},{GC.GetTotalMemory(false)},{GC.CollectionCount(0)},{GC.CollectionCount(1)},{GC.CollectionCount(2)}"));
            lastCpu = cpu;
            lastSeconds = seconds;
        }
    }
    catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
}
