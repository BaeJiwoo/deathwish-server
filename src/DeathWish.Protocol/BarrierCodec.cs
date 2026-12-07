using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DeathWish.Protocol;

public readonly struct BarrierState
{
    public const float WIDTH_METERS = 3f;
    public const float HEIGHT_METERS = 2f;
    public const float DEPTH_METERS = 0.2f;
    public const float PLACEMENT_DISTANCE_METERS = 1.6f;
    public const long LIFETIME_MICROSECONDS = 5_000_000;

    public long OwnerId { get; }
    public float CenterX { get; }
    public float CenterY { get; }
    public float CenterZ { get; }
    public short YawCentidegrees { get; }
    public long ExpiresAtMicroseconds { get; }

    public BarrierState(long ownerId, float centerX, float centerY, float centerZ, short yawCentidegrees, long expiresAtMicroseconds)
    {
        OwnerId = ownerId;
        CenterX = centerX;
        CenterY = centerY;
        CenterZ = centerZ;
        YawCentidegrees = yawCentidegrees;
        ExpiresAtMicroseconds = expiresAtMicroseconds;
    }
}

public static class BarrierCodec
{
    private const int CENTER_X_OFFSET = sizeof(long);
    private const int CENTER_Y_OFFSET = CENTER_X_OFFSET + sizeof(float);
    private const int CENTER_Z_OFFSET = CENTER_Y_OFFSET + sizeof(float);
    private const int YAW_OFFSET = CENTER_Z_OFFSET + sizeof(float);
    private const int EXPIRY_OFFSET = YAW_OFFSET + sizeof(short);
    private const int RECORD_SIZE = EXPIRY_OFFSET + sizeof(long);
    private const int HALF_TURN_CENTIDEGREES = 18_000;
    public const int MAX_PAYLOAD_LENGTH = sizeof(ushort) + SnapshotCodec.MAX_PLAYERS * RECORD_SIZE;

    public static byte[] EncodeSubscribe() => new byte[] { 0, 0, (byte)MessageType.SubscribeBarriers };

    public static byte[] EncodeSummon(short yawCentidegrees) => EncodePress(MessageType.SummonBarrier, yawCentidegrees);

    public static byte[] EncodeEquippedSkill(short yawCentidegrees) => EncodePress(MessageType.UseEquippedSkill, yawCentidegrees);

    private static byte[] EncodePress(MessageType type, short yawCentidegrees)
    {
        ValidateYaw(yawCentidegrees);
        var frame = new byte[PacketCodec.HEADER_SIZE + sizeof(short)];
        frame[1] = sizeof(short);
        frame[2] = (byte)type;
        BinaryPrimitives.WriteInt16BigEndian(frame.AsSpan(PacketCodec.HEADER_SIZE), yawCentidegrees);
        return frame;
    }

    public static short DecodeSummon(byte[] payload)
    {
        if (payload.Length != sizeof(short))
        {
            throw new InvalidDataException("Invalid barrier request length.");
        }
        short yaw = BinaryPrimitives.ReadInt16BigEndian(payload);
        ValidateYaw(yaw);
        return yaw;
    }

    public static byte[] EncodeRoster(IReadOnlyList<BarrierState> barriers)
    {
        if (barriers.Count > SnapshotCodec.MAX_PLAYERS)
        {
            throw new InvalidDataException("Too many barriers in a room.");
        }
        int size = sizeof(ushort) + barriers.Count * RECORD_SIZE;
        var frame = new byte[PacketCodec.HEADER_SIZE + size];
        BinaryPrimitives.WriteUInt16BigEndian(frame, (ushort)size);
        frame[2] = (byte)MessageType.BarrierRoster;
        Span<byte> payload = frame.AsSpan(PacketCodec.HEADER_SIZE);
        BinaryPrimitives.WriteUInt16BigEndian(payload, (ushort)barriers.Count);
        var owners = new HashSet<long>();
        for (int index = 0; index < barriers.Count; index++)
        {
            BarrierState state = barriers[index];
            ValidateRecord(state, owners);
            Span<byte> record = payload.Slice(sizeof(ushort) + index * RECORD_SIZE);
            BinaryPrimitives.WriteInt64BigEndian(record, state.OwnerId);
            WriteFloat(record.Slice(CENTER_X_OFFSET), state.CenterX);
            WriteFloat(record.Slice(CENTER_Y_OFFSET), state.CenterY);
            WriteFloat(record.Slice(CENTER_Z_OFFSET), state.CenterZ);
            BinaryPrimitives.WriteInt16BigEndian(record.Slice(YAW_OFFSET), state.YawCentidegrees);
            BinaryPrimitives.WriteInt64BigEndian(record.Slice(EXPIRY_OFFSET), state.ExpiresAtMicroseconds);
        }
        return frame;
    }

    public static IReadOnlyList<BarrierState> DecodeRoster(byte[] payload)
    {
        if (payload.Length < sizeof(ushort))
        {
            throw new InvalidDataException("Missing barrier count.");
        }
        int count = BinaryPrimitives.ReadUInt16BigEndian(payload);
        if (count > SnapshotCodec.MAX_PLAYERS || payload.Length != sizeof(ushort) + count * RECORD_SIZE)
        {
            throw new InvalidDataException("Invalid barrier roster length.");
        }
        var barriers = new BarrierState[count];
        var owners = new HashSet<long>();
        for (int index = 0; index < count; index++)
        {
            ReadOnlySpan<byte> record = payload.AsSpan(sizeof(ushort) + index * RECORD_SIZE);
            var state = new BarrierState(BinaryPrimitives.ReadInt64BigEndian(record), ReadFloat(record.Slice(CENTER_X_OFFSET)),
                ReadFloat(record.Slice(CENTER_Y_OFFSET)), ReadFloat(record.Slice(CENTER_Z_OFFSET)), BinaryPrimitives.ReadInt16BigEndian(record.Slice(YAW_OFFSET)),
                BinaryPrimitives.ReadInt64BigEndian(record.Slice(EXPIRY_OFFSET)));
            ValidateRecord(state, owners);
            barriers[index] = state;
        }
        return Array.AsReadOnly(barriers);
    }

    private static void ValidateRecord(BarrierState state, HashSet<long> owners)
    {
        ValidateYaw(state.YawCentidegrees);
        if (state.OwnerId <= 0 || state.ExpiresAtMicroseconds <= 0 || !float.IsFinite(state.CenterX) ||
            !float.IsFinite(state.CenterY) || !float.IsFinite(state.CenterZ) || !owners.Add(state.OwnerId))
        {
            throw new InvalidDataException("Invalid or duplicate barrier record.");
        }
    }

    private static void ValidateYaw(short yawCentidegrees)
    {
        if (yawCentidegrees < -HALF_TURN_CENTIDEGREES || yawCentidegrees > HALF_TURN_CENTIDEGREES)
        {
            throw new InvalidDataException("Barrier yaw exceeds a signed half-turn.");
        }
    }

    private static void WriteFloat(Span<byte> bytes, float value) =>
        BinaryPrimitives.WriteInt32BigEndian(bytes, BitConverter.SingleToInt32Bits(value));

    private static float ReadFloat(ReadOnlySpan<byte> bytes) =>
        BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(bytes));
}
