using DeathWish.Protocol;

namespace DeathWish.Server;

/// <summary>Shared by the practice room's participants, exclusively on the world thread.</summary>
internal sealed class PracticeMatch
{
    private const long FIRST_REPORT_MICROSECONDS = 5_000_000;
    private const long REPORT_INTERVAL_MICROSECONDS = 30_000_000;
    private readonly HashSet<long> _bots = new();
    private readonly HashSet<long> _movingBots = new();
    private int _previousPlayerCount;
    private long _nextReportMicroseconds = FIRST_REPORT_MICROSECONDS;
    private long _shots;
    private long _hits;
    private byte[]? _previousFrame;
    private GaitWorldSnapshot? _snapshot;

    internal void Register(long playerId) => _bots.Add(playerId);

    internal void RecordShot(string result)
    {
        if (result.StartsWith("Raycast rejected", StringComparison.Ordinal))
        {
            return;
        }
        _shots++;
        if (result.StartsWith("Raycast hit player ", StringComparison.Ordinal) &&
            !result.EndsWith("[Protected]", StringComparison.Ordinal))
        {
            _hits++;
        }
    }

    internal GaitWorldSnapshot ReadSnapshot(byte[] frame)
    {
        // BroadcastSnapshot shares one immutable locomotion frame among all nine bots.
        if (ReferenceEquals(frame, _previousFrame))
        {
            return _snapshot!;
        }
        _snapshot = GaitSnapshotCodec.DecodeLocomotion(frame[PacketCodec.HEADER_SIZE..]);
        _previousFrame = frame;
        foreach (GaitPlayer player in _snapshot.Players)
        {
            if (player.IsWalking && _bots.Contains(player.PlayerId))
            {
                _movingBots.Add(player.PlayerId);
            }
        }
        int playerCount = _snapshot.Players.Count;
        bool isReportDue = _snapshot.ServerTimeMicroseconds >= _nextReportMicroseconds;
        if (isReportDue || _previousPlayerCount != playerCount)
        {
            Console.WriteLine($"[Practice] room={_snapshot.Positions.RoomId} bots={_bots.Count} players={playerCount} " +
                $"movedBots={_movingBots.Count} shots={_shots} damagingHits={_hits}");
            _previousPlayerCount = playerCount;
            if (isReportDue)
            {
                _nextReportMicroseconds = _snapshot.ServerTimeMicroseconds + REPORT_INTERVAL_MICROSECONDS;
            }
        }
        return _snapshot;
    }
}
