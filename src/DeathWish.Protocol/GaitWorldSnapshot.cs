using System;
using System.Buffers.Binary;
using System.Collections.ObjectModel;
using System.IO;

namespace DeathWish.Protocol;

public enum LocomotionMode : byte
{
    Walk = 0,
    Sprint = 1,
    Crouch = 2,
    Dash = 3
}

public readonly struct GaitPlayer
{
    public const int PHASE_UNITS_PER_CYCLE = 1 << 16;

    public const byte MAX_HEALTH = 100;
    public ushort MaxHealth { get; }
    public CharacterId Character { get; }
    public ushort Health { get; }
    public uint Life { get; }
    public long PlayerId { get; }
    public short YawCentidegrees { get; }
    public AimAngles Aim { get; }
    public bool IsWalking { get; }
    public LocomotionMode Mode { get; }
    /// <summary>Cumulative cycles in unsigned 16.16 fixed point; unsigned differences handle rollover.</summary>
    public uint CyclePhase { get; }

    public GaitPlayer(long playerId, short yawCentidegrees, bool isWalking, uint cyclePhase)
        : this(playerId, yawCentidegrees, isWalking, cyclePhase, new AimAngles(yawCentidegrees, 0))
    {
    }

    public GaitPlayer(long playerId, short yawCentidegrees, bool isWalking, uint cyclePhase, AimAngles aim)
        : this(playerId, yawCentidegrees, isWalking, cyclePhase, aim, MAX_HEALTH, 0)
    {
    }

    public GaitPlayer(long playerId, short yawCentidegrees, bool isWalking, uint cyclePhase, AimAngles aim, ushort health, uint life)
        : this(playerId, yawCentidegrees, isWalking, cyclePhase, aim, health, life, LocomotionMode.Walk)
    {
    }

    public GaitPlayer(long playerId, short yawCentidegrees, bool isWalking, uint cyclePhase, AimAngles aim,
        ushort health, uint life, LocomotionMode mode) : this(playerId, yawCentidegrees, isWalking, cyclePhase, aim, health, life, mode, CharacterId.Bob)
    {
    }

    public GaitPlayer(long playerId, short yawCentidegrees, bool isWalking, uint cyclePhase, AimAngles aim,
        ushort health, uint life, LocomotionMode mode, CharacterId character, ushort maxHealth = MAX_HEALTH)
    {
        Characters.Validate(character);
        Character = character;
        if (mode > LocomotionMode.Dash)
        {
            throw new InvalidDataException("Unknown locomotion mode.");
        }
        MaxHealth = maxHealth;
        if (maxHealth == 0 || health > maxHealth)
        {
            throw new InvalidDataException("Health exceeds the player maximum.");
        }
        Health = health;
        Life = life;
        Aim = aim;
        PlayerId = playerId;
        YawCentidegrees = yawCentidegrees;
        IsWalking = isWalking;
        Mode = mode;
        CyclePhase = cyclePhase;
    }
}

public sealed class GaitWorldSnapshot
{
    public WorldSnapshot Positions { get; }
    public long ServerTimeMicroseconds { get; }
    public ReadOnlyCollection<GaitPlayer> Players { get; }

    public GaitWorldSnapshot(WorldSnapshot positions, long serverTimeMicroseconds, GaitPlayer[] players)
    {
        Positions = positions;
        ServerTimeMicroseconds = serverTimeMicroseconds;
        Players = Array.AsReadOnly((GaitPlayer[])players.Clone());
    }
}

public static class GaitSnapshotCodec
{
    private const byte MOVING_FLAG = 1;
    private const int MODE_SHIFT = 1;
    private const int PLAYER_SIZE = sizeof(short) + sizeof(byte) + sizeof(uint);
    private const int MAX_YAW_CENTIDEGREES = 18_000;
    public const int MAX_PAYLOAD_LENGTH = SnapshotCodec.MAX_PAYLOAD_LENGTH + sizeof(long) +
        SnapshotCodec.MAX_PLAYERS * PLAYER_SIZE;

    public const int MAX_AIMED_PAYLOAD_LENGTH = MAX_PAYLOAD_LENGTH + SnapshotCodec.MAX_PLAYERS * AimAngles.WIRE_SIZE;

    private const int COMBAT_SIZE = sizeof(byte) + sizeof(uint);
    public const int MAX_COMBAT_PAYLOAD_LENGTH = MAX_AIMED_PAYLOAD_LENGTH + SnapshotCodec.MAX_PLAYERS * COMBAT_SIZE;

    public const int MAX_CHARACTER_PAYLOAD_LENGTH = MAX_COMBAT_PAYLOAD_LENGTH + 4 * SnapshotCodec.MAX_PLAYERS;

    public static byte[] EncodeCharacters(GaitWorldSnapshot snapshot) => Encode(snapshot, MessageType.CharacterWorldSnapshot);
    public static GaitWorldSnapshot DecodeCharacters(byte[] payload) => Decode(payload, MessageType.CharacterWorldSnapshot);

    public static byte[] Encode(GaitWorldSnapshot snapshot) => Encode(snapshot, false);

    public static byte[] Encode(GaitWorldSnapshot snapshot, bool includesAim) =>
        Encode(snapshot, includesAim ? MessageType.AimedGaitWorldSnapshot : MessageType.GaitWorldSnapshot);

    public static byte[] EncodeCombat(GaitWorldSnapshot snapshot) => Encode(snapshot, MessageType.CombatWorldSnapshot);

    public static byte[] EncodeLocomotion(GaitWorldSnapshot snapshot) => Encode(snapshot, MessageType.LocomotionWorldSnapshot);

    private static byte[] Encode(GaitWorldSnapshot snapshot, MessageType type)
    {
        bool includesAim = type != MessageType.GaitWorldSnapshot;
        bool includesCharacter = type == MessageType.CharacterWorldSnapshot;
        bool includesMode = includesCharacter || type == MessageType.LocomotionWorldSnapshot;
        bool includesHealth = includesMode || type == MessageType.CombatWorldSnapshot;
        SnapshotCodec.Validate(snapshot.Positions);
        int count = snapshot.Positions.Players.Count;
        if (snapshot.ServerTimeMicroseconds <= 0 || count != snapshot.Players.Count)
        {
            throw new InvalidDataException("Invalid gait snapshot metadata.");
        }
        int positionSize = SnapshotCodec.HEADER_SIZE + count * SnapshotCodec.PLAYER_SIZE;
        int playerSize = PLAYER_SIZE + (includesAim ? AimAngles.WIRE_SIZE : 0) + (includesHealth ? COMBAT_SIZE : 0) + (includesCharacter ? 4 : 0);
        int payloadSize = positionSize + sizeof(long) + count * playerSize;
        var frame = new byte[PacketCodec.HEADER_SIZE + payloadSize];
        BinaryPrimitives.WriteUInt16BigEndian(frame, checked((ushort)payloadSize));
        frame[2] = (byte)type;

        Span<byte> payload = frame.AsSpan(PacketCodec.HEADER_SIZE);
        SnapshotCodec.WritePayload(payload.Slice(0, positionSize), snapshot.Positions);
        BinaryPrimitives.WriteInt64BigEndian(payload.Slice(positionSize), snapshot.ServerTimeMicroseconds);
        Span<byte> records = payload.Slice(positionSize + sizeof(long));
        for (int index = 0; index < count; index++)
        {
            GaitPlayer gait = snapshot.Players[index];
            if (gait.PlayerId != snapshot.Positions.Players[index].PlayerId)
            {
                throw new InvalidDataException("Gait records must follow the position roster.");
            }
            ValidateYaw(gait.YawCentidegrees);
            BinaryPrimitives.WriteInt16BigEndian(records, gait.YawCentidegrees);
            int modeBits = includesMode ? (int)gait.Mode << MODE_SHIFT : 0;
            records[sizeof(short)] = (byte)(modeBits | (gait.IsWalking ? MOVING_FLAG : 0));
            BinaryPrimitives.WriteUInt32BigEndian(records.Slice(sizeof(short) + sizeof(byte)), gait.CyclePhase);
            if (includesAim)
            {
                gait.Aim.Write(records.Slice(PLAYER_SIZE));
            }
            if (includesHealth)
            {
                int healthOffset = PLAYER_SIZE + AimAngles.WIRE_SIZE;
                if (includesCharacter)
                {
                    BinaryPrimitives.WriteUInt16BigEndian(records.Slice(healthOffset), gait.Health);
                }
                else
                {
                    records[healthOffset] = (byte)Math.Ceiling(gait.Health * (double)GaitPlayer.MAX_HEALTH / gait.MaxHealth);
                }
                BinaryPrimitives.WriteUInt32BigEndian(records.Slice(healthOffset + (includesCharacter ? sizeof(ushort) : sizeof(byte))), gait.Life);
            }
            if (includesCharacter)
            {
                records[playerSize - 3] = (byte)gait.Character;
                BinaryPrimitives.WriteUInt16BigEndian(records.Slice(playerSize - 2), gait.MaxHealth);
            }
            records = records.Slice(playerSize);
        }
        return frame;
    }

    public static GaitWorldSnapshot Decode(byte[] payload) => Decode(payload, false);

    public static GaitWorldSnapshot Decode(byte[] payload, bool includesAim) =>
        Decode(payload, includesAim ? MessageType.AimedGaitWorldSnapshot : MessageType.GaitWorldSnapshot);

    public static GaitWorldSnapshot DecodeCombat(byte[] payload) => Decode(payload, MessageType.CombatWorldSnapshot);

    public static GaitWorldSnapshot DecodeLocomotion(byte[] payload) => Decode(payload, MessageType.LocomotionWorldSnapshot);

    private static GaitWorldSnapshot Decode(byte[] payload, MessageType type)
    {
        bool includesAim = type != MessageType.GaitWorldSnapshot;
        bool includesCharacter = type == MessageType.CharacterWorldSnapshot;
        bool includesMode = includesCharacter || type == MessageType.LocomotionWorldSnapshot;
        bool includesHealth = includesMode || type == MessageType.CombatWorldSnapshot;
        if (payload.Length < SnapshotCodec.HEADER_SIZE + sizeof(long))
        {
            throw new InvalidDataException("Incomplete gait snapshot header.");
        }
        int count = SnapshotCodec.ReadPlayerCount(payload);
        int positionSize = SnapshotCodec.HEADER_SIZE + count * SnapshotCodec.PLAYER_SIZE;
        int playerSize = PLAYER_SIZE + (includesAim ? AimAngles.WIRE_SIZE : 0) + (includesHealth ? COMBAT_SIZE : 0) + (includesCharacter ? 4 : 0);
        if (count > SnapshotCodec.MAX_PLAYERS || payload.Length != positionSize + sizeof(long) + count * playerSize)
        {
            throw new InvalidDataException("Invalid gait snapshot length.");
        }
        WorldSnapshot positions = SnapshotCodec.DecodePayload(payload.AsSpan(0, positionSize));
        long time = BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(positionSize));
        if (time <= 0)
        {
            throw new InvalidDataException("Invalid gait snapshot clock.");
        }
        var players = new GaitPlayer[count];
        ReadOnlySpan<byte> records = payload.AsSpan(positionSize + sizeof(long));
        for (int index = 0; index < count; index++)
        {
            short yaw = BinaryPrimitives.ReadInt16BigEndian(records);
            ValidateYaw(yaw);
            byte state = records[sizeof(short)];
            var mode = (LocomotionMode)(state >> MODE_SHIFT);
            if (mode > (includesMode ? LocomotionMode.Dash : LocomotionMode.Walk))
            {
                throw new InvalidDataException("Invalid gait state.");
            }
            uint phase = BinaryPrimitives.ReadUInt32BigEndian(records.Slice(sizeof(short) + sizeof(byte)));
            AimAngles aim = includesAim ? AimAngles.Read(records.Slice(PLAYER_SIZE)) : new AimAngles(yaw, 0);
            int healthOffset = PLAYER_SIZE + AimAngles.WIRE_SIZE;
            ushort health = includesCharacter ? BinaryPrimitives.ReadUInt16BigEndian(records.Slice(healthOffset)) :
                includesHealth ? records[healthOffset] : GaitPlayer.MAX_HEALTH;
            uint life = includesHealth ? BinaryPrimitives.ReadUInt32BigEndian(records.Slice(healthOffset + (includesCharacter ? sizeof(ushort) : sizeof(byte)))) : 0;
            players[index] = new GaitPlayer(positions.Players[index].PlayerId, yaw, (state & MOVING_FLAG) != 0, phase, aim, health, life, mode,
                includesCharacter ? (CharacterId)records[playerSize - 3] : CharacterId.Bob,
                includesCharacter ? BinaryPrimitives.ReadUInt16BigEndian(records.Slice(playerSize - 2)) : GaitPlayer.MAX_HEALTH);
            records = records.Slice(playerSize);
        }
        return new GaitWorldSnapshot(positions, time, players);
    }

    private static void ValidateYaw(short yawCentidegrees)
    {
        if (yawCentidegrees < -MAX_YAW_CENTIDEGREES || yawCentidegrees > MAX_YAW_CENTIDEGREES)
        {
            throw new InvalidDataException("Invalid gait heading.");
        }
    }
}
