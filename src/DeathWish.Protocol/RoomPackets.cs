namespace DeathWish.Protocol;

public readonly struct JoinAck
{
    public int RoomId { get; }
    public long PlayerId { get; }
    public long ServerTick { get; }
    public float X { get; }
    public float Y { get; }
    public float Z { get; }

    /// <summary>Room map from <see cref="GameMaps"/>; FLAT when the room has no map resource.</summary>
    public byte MapId { get; }

    /// <summary>Server-side <see cref="GameMaps.ComputeChecksum"/> of the map JSON, or zero when not provided.</summary>
    public uint MapChecksum { get; }

    public bool IsPhysicsLab => MapId == GameMaps.PHYSICS_LAB;

    public JoinAck(int roomId, long playerId, long serverTick, float x, float y, float z)
        : this(roomId, playerId, serverTick, x, y, z, GameMaps.FLAT, 0)
    {
    }

    public JoinAck(int roomId, long playerId, long serverTick, float x, float y, float z, byte mapId, uint mapChecksum)
    {
        MapId = mapId;
        MapChecksum = mapChecksum;
        RoomId = roomId;
        PlayerId = playerId;
        ServerTick = serverTick;
        X = x;
        Y = y;
        Z = z;
    }
}

public enum RoomJoinResult : byte
{
    Success = 0,
    SessionUnavailable = 1,
    RoomNotFound = 2,
    AlreadyInAnotherRoom = 3,
    WorldUnavailable = 4,
    RoomFull = 5,
    CharacterLocked = 6
}

public enum SnapshotMode : byte
{
    Positions = 0,
    BonePoses = 1,
    Gait = 2,
    AimedGait = 3,
    AimedGaitWithShots = 4,
    Combat = 5,
    Locomotion = 6,
    CombatFeedback = 7,
    ScoredCombat = 8
}

public readonly struct JoinRoomRequest
{
    public const int AUTO_ROOM_ID = 0;
    public const int TEAM_ROOM_ID = int.MaxValue;
    public const int TEAM_SIZE = 3;

    public int RoomId { get; }
    public SnapshotMode Mode { get; }
    public CharacterId? Character { get; }
    public bool ReceivesAnimation => Mode == SnapshotMode.BonePoses;

    public JoinRoomRequest(int roomId) : this(roomId, false)
    {
    }

    public JoinRoomRequest(int roomId, bool receivesAnimation)
    {
        RoomId = roomId;
        Mode = receivesAnimation ? SnapshotMode.BonePoses : SnapshotMode.Positions;
        Character = null;
    }

    public JoinRoomRequest(int roomId, SnapshotMode mode)
    {
        RoomId = roomId;
        Mode = mode;
        Character = null;
    }

    public JoinRoomRequest(int roomId, CharacterId character) : this(roomId, SnapshotMode.ScoredCombat)
    {
        Character = character;
    }
}

public readonly struct JoinRoomResponse
{
    public int RoomId { get; }
    public RoomJoinResult Result { get; }

    public JoinRoomResponse(int roomId, RoomJoinResult result)
    {
        RoomId = roomId;
        Result = result;
    }
}
