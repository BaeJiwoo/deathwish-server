using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using DeathWish.LoadTest;
using DeathWish.Server;

static void Check(bool condition, string description)
{
    if (!condition)
    {
        throw new Exception(description);
    }
    Console.WriteLine($"PASS {description}");
}

string root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../"));
var schedule = new InputSchedule(1, 10);
Check(schedule.TryTake(0, out long missed) && missed == 0, "First input slot is due at phase start");
Check(!schedule.TryTake(99.9, out missed) && missed == 0, "Early timer wake does not send an extra input");
Check(schedule.TryTake(100, out missed) && missed == 0, "Input sent at its exact deadline");
Check(schedule.TryTake(450, out missed) && missed == 2, "Late wake drops expired slots without an immediate catch-up burst");
Check(!schedule.TryTake(450.5, out missed) && missed == 0, "A consumed slot cannot be sent twice");
Check(!schedule.TryTake(6000, out missed) && missed == 5, "A long operation counts only missed slots inside the phase");
Check(!schedule.TryTake(6100, out missed) && missed == 0, "Finished phase does not accumulate missed inputs");
var scenario = Scenario.Load(Path.Combine(root, "scenarios/smoke.json"));
foreach (Action<Scenario> invalidate in new Action<Scenario>[]
{
    value => value.BotCount = 0,
    value => value.RoomIds = [],
    value => value.RoomIds = [1, 1],
    value => value.BotCount = 1025,
    value => value.InputRateHz = 0,
    value => value.Phases[0].Behavior = "typo",
    value => value.Phases[0].DurationSeconds = double.NaN
})
{
    var invalid = Scenario.Load(Path.Combine(root, "scenarios/smoke.json"));
    invalidate(invalid);
    bool rejected = false;
    try { invalid.Validate(); }
    catch (InvalidDataException) { rejected = true; }
    Check(rejected, "Invalid scenario rejected before connection");
}

var reservation = new TcpListener(IPAddress.Loopback, 0);
reservation.Start();
int port = ((IPEndPoint)reservation.LocalEndpoint).Port;
reservation.Stop();
string output = Path.Combine(root, "test-results", "integration-" + Guid.NewGuid().ToString("N"));
Directory.CreateDirectory(output);
string metrics = Path.Combine(output, "server.csv");
string? previousMetrics = Environment.GetEnvironmentVariable("SERVER_METRICS_PATH");
Environment.SetEnvironmentVariable("SERVER_METRICS_PATH", metrics);
using var serverCancellation = new CancellationTokenSource();
Task serverTask = new GameServer(new ServerOptions(port: port)).RunAsync(serverCancellation.Token);
try
{
    using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
    while (true)
    {
        if (serverTask.IsCompleted)
        {
            await serverTask;
            throw new Exception("Server stopped before readiness.");
        }
        try
        {
            using var probe = new TcpClient();
            await probe.ConnectAsync(IPAddress.Loopback, port, deadline.Token);
            break;
        }
        catch (SocketException exception) when (exception.SocketErrorCode == SocketError.AccessDenied)
        {
            Console.Error.WriteLine("SKIP real TCP integration: environment denied loopback connection. This is not a passing integration test.");
            return 2;
        }
        catch (SocketException)
        {
            await Task.Delay(50, deadline.Token);
        }
    }
    var rows = new ConcurrentQueue<string>();
    var results = await Task.WhenAll(Enumerable.Range(0, scenario.BotCount).Select(id =>
        new BotRunner(scenario, "127.0.0.1", port, id, rows.Enqueue).RunAsync(deadline.Token)));
    Check(results.All(result => result.IsCompleted && result.Error == null), "Two bots complete all four phases over real TCP");
    Check(results.All(result => result.Admissions > 1 && result.PlannedDisconnects > 0), "Reconnect creates fresh admitted clients");
    Check(results.All(result => result.InputsSent > 0 && result.JumpsSent > 0 && result.ShotsSent > 0), "Movement, jump and shot packets sent");
    Check(results.All(result => result.ShotResultsReceived > 0 && result.RemoteShotsReceived > 0), "Server processed shots and replicated them to another bot");
    Check(rows.Any(row => long.Parse(row.Split(',')[5]) > 0), "Actual snapshot receives and Echo RTT recorded");

    var missingRoom = Scenario.Load(Path.Combine(root, "scenarios/smoke.json"));
    missingRoom.RoomIds = [999];
    var rejected = await new BotRunner(missingRoom, "127.0.0.1", port, 0, _ => { }).RunAsync(deadline.Token);
    Check(rejected.Error?.Contains("rejected") == true && !rejected.IsCompleted, "Room admission failure reported");
    using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(250));
    var cancelled = await new BotRunner(scenario, "127.0.0.1", port, 0, _ => { }).RunAsync(cancel.Token);
    Check(cancelled.IsCancelled && cancelled.Error == null, "Cancellation cleans up an active bot");
    var lines = File.ReadAllLines(metrics);
    Check(lines.Length > 1 && lines[0].Contains("physicsStepMsTotal"), "Server performance CSV populated");
    Check(lines.Skip(1).Any(line => double.Parse(line.Split(',')[11], System.Globalization.CultureInfo.InvariantCulture) > 0), "Physics cost measured");
    File.WriteAllLines(Path.Combine(output, "bots.csv"), rows);
}
finally
{
    await serverCancellation.CancelAsync();
    await serverTask;
    Environment.SetEnvironmentVariable("SERVER_METRICS_PATH", previousMetrics);
}
Check(serverTask.IsCompletedSuccessfully, "Instrumented server shuts down gracefully");
Console.WriteLine($"Results: {output}");
return 0;
