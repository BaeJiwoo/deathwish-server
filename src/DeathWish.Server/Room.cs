using DeathWish.Protocol;

namespace DeathWish.Server;

public sealed class Room
{
    private readonly object _sync;
    private readonly HashSet<Guid> _members = new();

    public int RoomId { get; }
    public GameWorld World { get; }
    public int MemberCount { get { lock (_sync) return _members.Count; } }
    // RoomManager owns this count under the shared membership lock.
    internal int ReservedSeats { get; set; }

    internal Room(int roomId, object sync, int admissionCapacity, int maxCommandsPerTick, TimeProvider? timeProvider = null,
        float gravityMetersPerSecondSquared = ServerOptions.DEFAULT_GRAVITY_METERS_PER_SECOND_SQUARED,
        byte mapId = GameMaps.FLAT, CharacterCatalog? characters = null)
    {
        RoomId = roomId;
        World = new GameWorld(roomId, admissionCapacity, maxCommandsPerTick, timeProvider, gravityMetersPerSecondSquared, mapId, characters);
        _sync = sync;
    }

    /// <summary>Returns a copy of the member IDs at the time of the call.</summary>
    public Guid[] GetMemberIds()
    {
        lock (_sync) return _members.ToArray();
    }

    // Only RoomManager mutates membership while holding the shared lock.
    internal void Add(Guid sessionId) => _members.Add(sessionId);
    internal void Remove(Guid sessionId) => _members.Remove(sessionId);
}
