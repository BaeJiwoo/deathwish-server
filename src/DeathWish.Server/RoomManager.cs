using System.Diagnostics.CodeAnalysis;
using DeathWish.Protocol;

namespace DeathWish.Server;

public sealed class RoomManager
{
    private readonly object _sync = new();
    private readonly SessionManager _sessions;
    private readonly Dictionary<int, Room> _rooms;
    private readonly Dictionary<Guid, Membership> _membership = new();
    private bool _accepting = true;

    /// <summary>Creates flat rooms with PhysicsLab in the last room. The server process passes ServerOptions.RoomMaps instead.</summary>
    public RoomManager(SessionManager sessions, int roomCount = ServerOptions.DefaultRoomCount)
        : this(sessions, roomCount, GameWorld.DEFAULT_ADMISSION_CAPACITY, GameWorld.DEFAULT_MAX_COMMANDS_PER_TICK) { }

    internal RoomManager(SessionManager sessions, int roomCount, int admissionCapacity, int maxCommandsPerTick,
        TimeProvider? timeProvider = null, float gravityMetersPerSecondSquared = ServerOptions.DEFAULT_GRAVITY_METERS_PER_SECOND_SQUARED,
        IReadOnlyList<byte>? roomMaps = null)
    {
        ArgumentNullException.ThrowIfNull(sessions);
        if (roomCount < 1) throw new ArgumentOutOfRangeException(nameof(roomCount));
        if (roomMaps is not null && roomMaps.Count != roomCount)
        {
            throw new ArgumentException("Expected one map per room.", nameof(roomMaps));
        }

        _sessions = sessions;
        _rooms = new Dictionary<int, Room>(roomCount);
        for (int index = 0; index < roomCount; index++)
        {
            int roomId = index + 1;
            // Without an explicit layout, keep the test layout: flat rooms and PhysicsLab last.
            byte mapId = roomMaps?[index] ?? (roomId == roomCount ? GameMaps.PHYSICS_LAB : GameMaps.FLAT);
            _rooms.Add(roomId, new Room(roomId, _sync, admissionCapacity, maxCommandsPerTick, timeProvider, gravityMetersPerSecondSquared, mapId));
        }
    }

    public bool TryGetRoom(int roomId, [NotNullWhen(true)] out Room? room)
        => _rooms.TryGetValue(roomId, out room);

    internal GameWorld[] GetWorlds()
        => _rooms.Values.OrderBy(room => room.RoomId).Select(room => room.World).ToArray();

    public int? GetRoomId(Guid sessionId)
    {
        lock (_sync) return _membership.TryGetValue(sessionId, out var membership) ? membership.Room.RoomId : null;
    }

    public RoomJoinResult Join(Guid sessionId, int roomId)
        => Join(sessionId, roomId, SnapshotMode.Positions);

    internal RoomJoinResult Join(Guid sessionId, int roomId, SnapshotMode mode)
    {
        if (!_sessions.TryGetSession(sessionId, out var session))
        {
            return RoomJoinResult.SessionUnavailable;
        }
        return Join(session, roomId, mode);
    }

    private RoomJoinResult Join(IWorldSession session, int roomId, SnapshotMode mode)
    {
        // Membership and room contents change together; disconnect cleanup uses the same lock.
        lock (_sync)
        {
            if (session.IsDisconnected)
                return RoomJoinResult.SessionUnavailable;
            if (!_accepting) return RoomJoinResult.WorldUnavailable;
            if (!_rooms.TryGetValue(roomId, out var room))
                return RoomJoinResult.RoomNotFound;
            if (!room.World.Commands.IsAccepting) return RoomJoinResult.WorldUnavailable;
            if (_membership.TryGetValue(session.SessionId, out var membership))
                return membership.Room == room ? RoomJoinResult.Success : RoomJoinResult.AlreadyInAnotherRoom;
            if (!room.World.Commands.TryEnqueueJoin(session, out var admission, mode))
                return RoomJoinResult.WorldUnavailable;

            room.Add(session.SessionId);
            _membership.Add(session.SessionId, new Membership(room, admission));
            return RoomJoinResult.Success;
        }
    }

    /// <summary>Adds the practice roster during server startup, before the world loop or listener starts.</summary>
    internal void StartPractice(int roomId, int? seed = null)
    {
        var match = new PracticeMatch();
        for (int index = 0; index < PracticeBrain.Count; index++)
        {
            var bot = new PracticeSession(new PracticeBrain(index, seed + index), match);
            RoomJoinResult result = Join(bot, roomId, SnapshotMode.Locomotion);
            if (result != RoomJoinResult.Success)
            {
                throw new InvalidOperationException($"Cannot admit practice bot to room {roomId}: {result}.");
            }
            bot.Movement = _membership[bot.SessionId].Admission.Movement;
        }
    }

    /// <summary>Associates input with the connection's current admission. Does not mutate player state.</summary>
    internal bool SubmitMovement(Guid sessionId, MoveInput input, AimAngles? aim = null)
    {
        input.Validate();
        return GetActiveMailbox(sessionId)?.TrySetInput(input, aim) ?? false;
    }

    internal MovementMailbox? GetActiveMailbox(Guid sessionId)
    {
        lock (_sync)
        {
            if (!_accepting || !_membership.TryGetValue(sessionId, out var membership) ||
                membership.Admission.IsDeparted || membership.Admission.Session.IsDisconnected)
            {
                return null;
            }

            return membership.Admission.Movement;
        }
    }

    public bool Leave(Guid sessionId)
    {
        lock (_sync)
        {
            if (!_membership.Remove(sessionId, out var membership)) return false;

            membership.Room.World.Commands.EnqueueLeave(membership.Admission);
            membership.Room.Remove(sessionId);
            return true;
        }
    }

    internal void StopAdmission()
    {
        lock (_sync) _accepting = false;
    }

    private sealed record Membership(Room Room, WorldAdmission Admission);
}
