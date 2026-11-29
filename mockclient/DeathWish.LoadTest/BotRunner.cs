using System.Diagnostics;
using System.Numerics;
using DeathWish.MockClient.Core;
using DeathWish.Protocol;

namespace DeathWish.LoadTest;

internal sealed class BotResult
{
    public int BotId { get; init; }
    public int RoomId { get; init; }
    public int ConnectionAttempts { get; set; }
    public int Admissions { get; set; }
    public int ConnectionFailures { get; set; }
    public int PlannedDisconnects { get; set; }
    public int UnexpectedDisconnects { get; set; }
    public long InputsSent { get; set; }
    public long JumpsSent { get; set; }
    public long ShotsSent { get; set; }
    public long ShotResultsReceived { get; set; }
    public long RemoteShotsReceived { get; set; }
    public long MissedInputPeriods { get; set; }
    public string? Error { get; set; }
    public int? FailedPhaseIndex { get; set; }
    public bool IsCancelled { get; set; }
    public bool IsCompleted { get; set; }
}

internal sealed class BotRunner(Scenario scenario, string host, int port, int botId,
    Action<string> record)
{
    private const double CENTIDEGREES_PER_RADIAN = 18000 / Math.PI;
    // Snapshot positions represent feet; aim across the torso, clear of the floor.
    private const float BOT_SHOT_HEIGHT_METERS = 1.2f;
    private readonly Random _random = new(unchecked(scenario.Seed + botId));
    private readonly BotResult _result = new() { BotId = botId, RoomId = scenario.RoomIds[botId % scenario.RoomIds.Length] };
    private ConnectionTestClient? _client;
    private long _playerId;
    private uint _sequence;
    private bool _isAdmitted;

    public async Task<BotResult> RunAsync(CancellationToken cancellationToken)
    {
        int? activePhase = null;
        try
        {
            await Task.Delay(TimeSpan.FromMilliseconds((long)botId * scenario.ConnectIntervalMs), cancellationToken);
            await ConnectAsync(cancellationToken);
            for (int index = 0; index < scenario.Phases.Length; index++)
            {
                activePhase = index;
                await RunPhaseAsync(index, cancellationToken);
            }
            EnsureConnected();
            _result.IsCompleted = true;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _result.IsCancelled = true;
        }
        catch (Exception exception)
        {
            _result.Error = exception is OperationCanceledException
                ? $"Network operation exceeded the {scenario.RequestTimeoutMs} ms deadline."
                : exception.GetBaseException().Message;
            _result.FailedPhaseIndex = activePhase;
            if (!_isAdmitted)
            {
                _result.ConnectionFailures++;
            }
            else if (_client?.Disconnected.IsCompleted == true)
            {
                _result.UnexpectedDisconnects++;
            }
        }
        finally
        {
            DrainShotEvents();
            _client?.Dispose();
        }
        return _result;
    }

    private async Task ConnectAsync(CancellationToken cancellationToken)
    {
        _isAdmitted = false;
        _client = new ConnectionTestClient();
        _sequence = 0;
        _result.ConnectionAttempts++;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(scenario.RequestTimeoutMs);
        await _client.ConnectAsync(host, port, timeout.Token);
        var response = await _client.JoinShootingRoomAsync(_result.RoomId, timeout.Token);
        if (response.Result != RoomJoinResult.Success)
        {
            throw new IOException($"Room {_result.RoomId} rejected admission: {response.Result}");
        }
        var ack = await _client.WaitForAdmissionAsync(timeout.Token);
        _playerId = ack.PlayerId;
        _result.Admissions++;
        _isAdmitted = true;
    }

    private void EnsureConnected()
    {
        if (_client!.Disconnected.IsCompleted)
        {
            throw new IOException("Server connection closed.", _client.DisconnectError);
        }
    }

    private async Task RunPhaseAsync(int phaseIndex, CancellationToken cancellationToken)
    {
        Phase phase = scenario.Phases[phaseIndex];
        var clock = Stopwatch.StartNew();
        var schedule = new InputSchedule(phase.DurationSeconds, scenario.InputRateHz);
        double nextDirectionMs = 0, nextJumpMs = phase.JumpIntervalMs;
        double nextShotMs = 0, nextEchoMs = 0, nextReconnectMs = phase.ReconnectIntervalMs;
        var direction = Vector3.Zero;
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();
            EnsureConnected();
            double nowMs = clock.Elapsed.TotalMilliseconds;
            if (phase.Behavior == "reconnect" && nowMs >= nextReconnectMs && nowMs < phase.DurationSeconds * 1000)
            {
                DrainShotEvents();
                _client!.Dispose();
                _result.PlannedDisconnects++;
                await ConnectAsync(cancellationToken);
                nextReconnectMs = clock.Elapsed.TotalMilliseconds + phase.ReconnectIntervalMs;
                continue;
            }
            bool isInputDue = schedule.TryTake(nowMs, out long missedSlots);
            _result.MissedInputPeriods += missedSlots;
            if (!isInputDue)
            {
                if (nowMs >= phase.DurationSeconds * 1000)
                {
                    return;
                }
                double nextDeadlineMs = phase.Behavior == "reconnect"
                    ? Math.Min(schedule.NextDeadlineMs, nextReconnectMs)
                    : schedule.NextDeadlineMs;
                double delayMs = Math.Max(1, Math.Ceiling(nextDeadlineMs - nowMs));
                await Task.Delay(TimeSpan.FromMilliseconds(delayMs), cancellationToken);
                continue;
            }
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(scenario.RequestTimeoutMs);
            if (nowMs >= nextDirectionMs && phase.Behavior is "wander" or "combat")
            {
                double yaw = (_random.NextDouble() * 2 - 1) * Math.PI;
                direction = new Vector3((float)Math.Sin(yaw), 0, (float)Math.Cos(yaw));
                nextDirectionMs = nowMs + phase.ChangeDirectionEveryMs;
            }
            Vector3 aimDirection = direction == Vector3.Zero ? Vector3.UnitZ : direction;
            if (phase.Behavior == "combat" && phase.Target == "nearestPlayer")
            {
                aimDirection = FindTargetDirection(aimDirection);
            }
            var aim = new AimAngles((short)Math.Round(Math.Atan2(aimDirection.X, aimDirection.Z) * CENTIDEGREES_PER_RADIAN),
                (short)Math.Round(-Math.Asin(Math.Clamp(aimDirection.Y, -1, 1)) * CENTIDEGREES_PER_RADIAN));
            await _client!.SendAimedMoveAsync(new MoveInput(_sequence++, direction.X, direction.Z), aim, timeout.Token);
            _result.InputsSent++;
            if (phase.JumpIntervalMs > 0 && nowMs >= nextJumpMs)
            {
                await _client.SendJumpAsync(timeout.Token);
                _result.JumpsSent++;
                nextJumpMs = nowMs + phase.JumpIntervalMs;
            }
            if (phase.Behavior == "combat" && nowMs >= nextShotMs)
            {
                await _client.SendRayAsync(new CameraRay(Vector3.UnitY * BOT_SHOT_HEIGHT_METERS, aimDirection), timeout.Token);
                _result.ShotsSent++;
                nextShotMs = nowMs + phase.ShootIntervalMs;
            }
            DrainShotEvents();
            if (nowMs >= nextEchoMs)
            {
                long started = Stopwatch.GetTimestamp();
                await _client.EchoAsync($"load-{botId}", timeout.Token);
                double rttMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                var snapshots = _client.GetSnapshotStatistics();
                record(FormattableString.Invariant($"{DateTimeOffset.UtcNow:O},{botId},{_result.RoomId},{phaseIndex},{rttMs:F3},{snapshots.Count},{snapshots.LastIntervalMs:F3},{snapshots.MaxIntervalMs:F3},{_result.InputsSent},{_result.MissedInputPeriods}"));
                nextEchoMs = clock.Elapsed.TotalMilliseconds + scenario.EchoIntervalMs;
            }
        }
    }

    private void DrainShotEvents()
    {
        if (_client is null)
        {
            return;
        }
        while (_client.TryReadShotFired(out _))
        {
            _result.RemoteShotsReceived++;
        }
        while (_client.TryReadRaycastResult(out _))
        {
            _result.ShotResultsReceived++;
        }
    }

    private Vector3 FindTargetDirection(Vector3 fallback)
    {
        var snapshot = _client!.LatestSnapshot;
        if (snapshot is null)
        {
            return fallback;
        }
        SnapshotPlayer self = snapshot.Players.FirstOrDefault(player => player.PlayerId == _playerId);
        var origin = new Vector3(self.X, self.Y, self.Z);
        Vector3? nearest = null;
        float nearestDistance = float.MaxValue;
        foreach (SnapshotPlayer player in snapshot.Players)
        {
            var delta = new Vector3(player.X, player.Y, player.Z) - origin;
            float distance = delta.LengthSquared();
            if (player.PlayerId != _playerId && distance > 0 && distance < nearestDistance)
            {
                nearest = delta;
                nearestDistance = distance;
            }
        }
        return nearest.HasValue ? Vector3.Normalize(nearest.Value) : fallback;
    }
}
