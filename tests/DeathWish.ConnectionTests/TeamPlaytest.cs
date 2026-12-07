using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Numerics;
using DeathWish.MockClient.Core;
using DeathWish.Protocol;
using DeathWish.Server;

internal static class TeamPlaytest
{
    internal static async Task RunAsync(string? playerPath = null)
    {
        using var serverStop = new CancellationTokenSource();
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(7));
        CancellationToken token = timeout.Token;
        int port;
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new GameServer(new ServerOptions(port: port));
        Task running = server.RunAsync(serverStop.Token, () => ready.TrySetResult());
        try
        {
            await ready.Task.WaitAsync(token);
            if (playerPath == null)
            {
                await PlayAsync("127.0.0.1", port, TeamMatchState.CAPACITY, true, token);
            }
            else
            {
                await RunUnityPlayersAsync(Path.GetFullPath(playerPath), port, token);
            }
        }
        finally
        {
            serverStop.Cancel();
            await running;
        }
    }

    private static async Task RunUnityPlayersAsync(string playerPath, int port, CancellationToken token)
    {
        string output = Directory.CreateDirectory(Path.Combine("test-results", "team-playtest", Guid.NewGuid().ToString("N"))).FullName;
        Console.WriteLine($"Unity playtest evidence: {output}");
        var players = new List<Process>();
        var logs = new List<string>();
        try
        {
            for (int i = 0; i < 2; i++)
            {
                string prefix = Path.Combine(output, $"player-{i + 1}");
                string log = prefix + ".log";
                var start = new ProcessStartInfo(playerPath)
                {
                    UseShellExecute = false
                };
                foreach (string arg in new[] { "-screen-fullscreen", "0", "-screen-width", "960", "-screen-height", "540",
                    "-force-d3d11", "-team-playtest", port.ToString(), prefix, "-logFile", log })
                {
                    start.ArgumentList.Add(arg);
                }
                var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot start playtest player");
                players.Add(process);
                logs.Add(log);
                using var join = CancellationTokenSource.CreateLinkedTokenSource(token);
                join.CancelAfter(TimeSpan.FromSeconds(45));
                while (!process.HasExited && !HasJoined(log))
                {
                    await Task.Delay(250, join.Token);
                }
                if (process.HasExited)
                {
                    throw new InvalidOperationException($"Player exited before admission. See {log}");
                }
            }
            await PlayAsync("127.0.0.1", port, TeamMatchState.CAPACITY - players.Count, false, token);
            var results = new List<string>();
            foreach (var player in players)
            {
                await player.WaitForExitAsync(token);
                string log = logs[results.Count];
                string? result = File.ReadLines(log).FirstOrDefault(line => line.StartsWith("PASS team playtest "));
                if (player.ExitCode != 0 || result == null || File.ReadLines(log).Any(line => line.Contains("Exception:")))
                {
                    throw new InvalidOperationException($"Unity playtest failed. See {log}");
                }
                results.Add(result);
                Console.WriteLine(result);
            }
            if (!results[0].Contains("team=Blue") || !results[1].Contains("team=Red") ||
                results[0].Replace("team=Blue", "team=Red") != results[1])
            {
                throw new InvalidOperationException("Unity players disagree on the match or result");
            }
        }
        finally
        {
            foreach (var player in players)
            {
                if (!player.HasExited)
                {
                    player.Kill(entireProcessTree: true);
                }
                player.Dispose();
            }
        }
    }

    private static bool HasJoined(string path)
    {
        if (!File.Exists(path))
        {
            return false;
        }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Contains("Team playtest joined ");
    }

    internal static async Task RunSoloJudgeAsync(string playerPath)
    {
        const int JUDGE_PORT = 17779;
        const string LOOPBACK = "127.0.0.1";
        playerPath = Path.GetFullPath(playerPath);
        if (!File.Exists(playerPath))
        {
            throw new FileNotFoundException("Build the current Windows team player first.", playerPath);
        }

        using var stop = new CancellationTokenSource();
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var server = new GameServer(new ServerOptions(LOOPBACK, JUDGE_PORT));
        Task running = server.RunAsync(stop.Token, () => ready.TrySetResult());
        try
        {
            await await Task.WhenAny(ready.Task, running);
            if (running.IsCompleted)
            {
                throw new InvalidOperationException("Local game server stopped before startup.");
            }

            using var player = Process.Start(new ProcessStartInfo(playerPath) { UseShellExecute = false })
                ?? throw new InvalidOperationException("Cannot start Unity player.");
            try
            {
                Task closed = player.WaitForExitAsync();
                Task bots = PlayAsync(LOOPBACK, JUDGE_PORT, TeamMatchState.CAPACITY - 1, false, stop.Token);
                try
                {
                    Task first = await Task.WhenAny(closed, bots, running);
                    await first;
                    if (first == bots)
                    {
                        await closed;
                    }
                }
                finally
                {
                    stop.Cancel();
                    try
                    {
                        await bots;
                    }
                    catch (OperationCanceledException) when (stop.IsCancellationRequested)
                    {
                    }
                }
            }
            finally
            {
                if (!player.HasExited)
                {
                    player.Kill(entireProcessTree: true);
                }
            }
        }
        finally
        {
            stop.Cancel();
            await running;
        }
    }

    internal static async Task FillForUnityAsync(string host, int port)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(15));
        await PlayAsync(host, port, TeamMatchState.CAPACITY - 2, false, deadline.Token);
    }

    private static async Task PlayAsync(string host, int port, int count, bool requireBlueVictory, CancellationToken token)
    {
        var clients = Enumerable.Range(0, count).Select(_ => new ConnectionTestClient()).ToArray();
        try
        {
            var ids = new List<long>();
            for (int i = 0; i < clients.Length; i++)
            {
                var client = clients[i];
                await client.ConnectAsync(host, port, token);
                var reply = await client.JoinCharacterRoomAsync(JoinRoomRequest.TEAM_ROOM_ID, (CharacterId)(i % 3), token);
                if (reply.Result != RoomJoinResult.Success)
                {
                    throw new InvalidOperationException($"Join failed: {reply.Result}");
                }
                ids.Add((await client.WaitForAdmissionAsync(token)).PlayerId);
            }
            var timer = Stopwatch.StartNew();
            uint sequence = 0;
            while (!clients.All(c => c.LatestTeamMatch?.Phase == MatchPhase.Finished))
            {
                sequence++;
                for (int i = 0; i < clients.Length; i++)
                {
                    var client = clients[i];
                    while (client.TryReadDamageTaken(out _)) { }
                    while (client.TryReadShotFired(out _)) { }
                    while (client.TryReadRaycastResult(out _)) { }
                    TeamMatchState? state = client.LatestTeamMatch;
                    var snapshot = client.LatestSnapshot;
                    Vector3 movement = Vector3.Zero;
                    if (state?.Phase == MatchPhase.Playing && snapshot?.Players.Count == TeamMatchState.CAPACITY)
                    {
                        Vector3 position = Foot(snapshot.Players.Single(p => p.PlayerId == ids[i]));
                        var opponents = snapshot.Players.Where(p => state.TeamOf(p.PlayerId) != state.TeamOf(ids[i])).ToArray();
                        Vector3 target = Foot(opponents[(int)(sequence / 12 + i) % opponents.Length]);
                        Vector3 direction = target - position;
                        if (direction.LengthSquared() > 0.01f && (!requireBlueVictory || state.TeamOf(ids[i]) == MatchTeam.Blue))
                        {
                            await client.SendRayAsync(new CameraRay(Vector3.UnitY, Vector3.Normalize(direction)), token);
                        }
                        float angle = (float)timer.Elapsed.TotalSeconds * 0.35f + i;
                        var towardCenter = new Vector3(-position.X, 0, -position.Z);
                        if (towardCenter.LengthSquared() > 4f)
                        {
                            towardCenter = Vector3.Normalize(towardCenter);
                        }
                        movement = Vector3.Normalize(towardCenter + new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle)));
                    }
                    await client.SendMoveAsync(new MoveInput(sequence, movement.X, movement.Z), token);
                }
                await Task.Delay(160, token);
            }
            TeamMatchState result = clients[0].LatestTeamMatch!;
            if ((requireBlueVictory && (timer.Elapsed.TotalSeconds < 300 || result.Winner != MatchTeam.Blue || result.BlueScore <= 0)) ||
                clients.Any(c => c.LatestTeamMatch!.MatchId != result.MatchId || c.LatestTeamMatch.Winner != result.Winner ||
                    c.LatestTeamMatch.BlueScore != result.BlueScore || c.LatestTeamMatch.RedScore != result.RedScore ||
                    !c.LatestTeamMatch.Slots.SequenceEqual(result.Slots)))
            {
                throw new InvalidOperationException($"Inconsistent match result {result.BlueScore}-{result.RedScore} after {timer.Elapsed}");
            }
            Console.WriteLine($"PASS {clients.Length} live TCP clients, {timer.Elapsed.TotalSeconds:F1}s including countdown, Blue {result.BlueScore}-{result.RedScore} Red");
        }
        finally
        {
            foreach (var client in clients)
            {
                client.Dispose();
            }
        }
    }

    private static Vector3 Foot(SnapshotPlayer player) => new(player.X, player.Y, player.Z);
}
