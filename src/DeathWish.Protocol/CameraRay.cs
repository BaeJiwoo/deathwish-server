using System;
using System.Buffers.Binary;
using System.IO;
using System.Numerics;

namespace DeathWish.Protocol;

/// <summary>The two published snapshot times and the point displayed between them, all on the server simulation clock.</summary>
public readonly struct ShotViewTime
{
    public long FromMicroseconds { get; }
    public long ToMicroseconds { get; }
    public long RenderMicroseconds { get; }

    public ShotViewTime(long fromMicroseconds, long toMicroseconds, long renderMicroseconds)
    {
        if (fromMicroseconds <= 0 || renderMicroseconds < fromMicroseconds || renderMicroseconds > toMicroseconds)
        {
            throw new InvalidDataException("Invalid shot render interval.");
        }
        FromMicroseconds = fromMicroseconds;
        ToMicroseconds = toMicroseconds;
        RenderMicroseconds = renderMicroseconds;
    }
}

public readonly struct CameraRay
{
    public const float BARREL_RADIUS_METERS = 0.035f;
    public const float MUZZLE_CLEARANCE_METERS = 0.08f;
    private const float MAX_CAMERA_OFFSET_METERS = 8f;
    private const float MAX_MUZZLE_OFFSET_METERS = 3f;
    public Vector3 Offset { get; }
    public Vector3 Direction { get; }
    public ShotViewTime? ViewTime { get; }
    public Vector3? MuzzleOffset { get; }

    public CameraRay(Vector3 offset, Vector3 direction) : this(offset, direction, null) { }

    public CameraRay(Vector3 offset, Vector3 direction, ShotViewTime? viewTime) : this(offset, direction, viewTime, null) { }

    /// <summary>Both offsets use world axes relative to the rendered feet. A captured muzzle requires a render time.</summary>
    public CameraRay(Vector3 offset, Vector3 direction, ShotViewTime? viewTime, Vector3 muzzleOffset)
        : this(offset, direction, viewTime, (Vector3?)muzzleOffset) { }

    internal CameraRay(Vector3 offset, Vector3 direction, ShotViewTime? viewTime, Vector3? muzzleOffset)
    {
        float length = direction.Length();
        if (!(offset.LengthSquared() <= MAX_CAMERA_OFFSET_METERS * MAX_CAMERA_OFFSET_METERS) ||
            !(length >= 0.99f && length <= 1.01f))
        {
            throw new InvalidDataException("Invalid camera offset or direction.");
        }
        Offset = offset;
        Direction = direction / length;
        if (viewTime.HasValue && viewTime.Value.FromMicroseconds <= 0)
        {
            throw new InvalidDataException("Invalid shot render interval.");
        }
        ViewTime = viewTime;
        if (muzzleOffset.HasValue && (!viewTime.HasValue ||
            !(muzzleOffset.Value.LengthSquared() <= MAX_MUZZLE_OFFSET_METERS * MAX_MUZZLE_OFFSET_METERS)))
        {
            throw new InvalidDataException("Invalid rendered muzzle offset or missing render time.");
        }
        MuzzleOffset = muzzleOffset;
    }
}

/// <summary>A single remote shot at world simulation time, on the same clock as an aimed gait snapshot.</summary>
public readonly struct ShotFired
{
    public long PlayerId { get; }
    public long ServerTimeMicroseconds { get; }

    public ShotFired(long playerId, long serverTimeMicroseconds)
    {
        PlayerId = playerId;
        ServerTimeMicroseconds = serverTimeMicroseconds;
    }

    internal void Validate()
    {
        if (PlayerId <= 0 || ServerTimeMicroseconds <= 0)
        {
            throw new InvalidDataException("Invalid shot player ID or simulation time.");
        }
    }
}

/// <summary>Incoming direction from the victim toward the shooter, in world yaw for the victim's indicated life.</summary>
public readonly struct DamageTaken
{
    private const short HALF_TURN_CENTIDEGREES = 18_000;
    public uint Life { get; }
    public short IncomingYawCentidegrees { get; }

    public DamageTaken(uint life, short incomingYawCentidegrees)
    {
        if (incomingYawCentidegrees < -HALF_TURN_CENTIDEGREES || incomingYawCentidegrees > HALF_TURN_CENTIDEGREES)
        {
            throw new InvalidDataException("Damage bearing exceeds a signed half-turn.");
        }
        Life = life;
        IncomingYawCentidegrees = incomingYawCentidegrees;
    }
}

public static class ActionCodec
{
    private const int VECTOR_SIZE = 3 * sizeof(float);
    private const int RAY_SIZE = 2 * VECTOR_SIZE;
    private const int RENDERED_RAY_SIZE = RAY_SIZE + 3 * sizeof(long);
    private const int MUZZLE_RAY_SIZE = RENDERED_RAY_SIZE + VECTOR_SIZE;

    private const int SHOT_EVENT_SIZE = 2 * sizeof(long);
    private const int DAMAGE_EVENT_SIZE = sizeof(uint) + sizeof(short);

    public static byte[] EncodeDamageTaken(DamageTaken damage)
    {
        var frame = new byte[PacketCodec.HEADER_SIZE + DAMAGE_EVENT_SIZE];
        frame[1] = DAMAGE_EVENT_SIZE;
        frame[2] = (byte)MessageType.DamageTaken;
        Span<byte> payload = frame.AsSpan(PacketCodec.HEADER_SIZE);
        BinaryPrimitives.WriteUInt32BigEndian(payload, damage.Life);
        BinaryPrimitives.WriteInt16BigEndian(payload.Slice(sizeof(uint)), damage.IncomingYawCentidegrees);
        return frame;
    }

    public static DamageTaken DecodeDamageTaken(byte[] payload)
    {
        if (payload.Length != DAMAGE_EVENT_SIZE)
        {
            throw new InvalidDataException("Invalid damage event length.");
        }
        return new DamageTaken(BinaryPrimitives.ReadUInt32BigEndian(payload),
            BinaryPrimitives.ReadInt16BigEndian(payload.AsSpan(sizeof(uint))));
    }

    public static byte[] EncodeShotFired(ShotFired shot)
    {
        shot.Validate();
        var frame = new byte[PacketCodec.HEADER_SIZE + SHOT_EVENT_SIZE];
        frame[1] = SHOT_EVENT_SIZE;
        frame[2] = (byte)MessageType.ShotFired;
        BinaryPrimitives.WriteInt64BigEndian(frame.AsSpan(PacketCodec.HEADER_SIZE), shot.PlayerId);
        BinaryPrimitives.WriteInt64BigEndian(frame.AsSpan(PacketCodec.HEADER_SIZE + sizeof(long)), shot.ServerTimeMicroseconds);
        return frame;
    }

    public static ShotFired DecodeShotFired(byte[] payload)
    {
        if (payload.Length != SHOT_EVENT_SIZE)
        {
            throw new InvalidDataException("Invalid shot event length.");
        }
        var shot = new ShotFired(BinaryPrimitives.ReadInt64BigEndian(payload),
            BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(sizeof(long))));
        shot.Validate();
        return shot;
    }

    public static byte[] EncodeJump() => new byte[] { 0, 0, (byte)MessageType.Jump };

    public static byte[] EncodeRay(CameraRay ray)
    {
        var validated = new CameraRay(ray.Offset, ray.Direction, ray.ViewTime, ray.MuzzleOffset);
        int size = ray.ViewTime.HasValue ? RENDERED_RAY_SIZE : RAY_SIZE;
        MessageType type = ray.ViewTime.HasValue ? MessageType.RenderedCameraRay : MessageType.CameraRay;
        if (ray.MuzzleOffset.HasValue)
        {
            size = MUZZLE_RAY_SIZE;
            type = MessageType.RenderedMuzzleRay;
        }
        var frame = new byte[PacketCodec.HEADER_SIZE + size];
        frame[1] = (byte)size;
        frame[2] = (byte)type;
        WriteVector(frame.AsSpan(PacketCodec.HEADER_SIZE), validated.Offset);
        WriteVector(frame.AsSpan(PacketCodec.HEADER_SIZE + VECTOR_SIZE), validated.Direction);
        if (ray.ViewTime is ShotViewTime time)
        {
            Span<byte> times = frame.AsSpan(PacketCodec.HEADER_SIZE + RAY_SIZE);
            BinaryPrimitives.WriteInt64BigEndian(times, time.FromMicroseconds);
            BinaryPrimitives.WriteInt64BigEndian(times.Slice(sizeof(long)), time.ToMicroseconds);
            BinaryPrimitives.WriteInt64BigEndian(times.Slice(2 * sizeof(long)), time.RenderMicroseconds);
        }
        if (ray.MuzzleOffset is Vector3 muzzle)
        {
            WriteVector(frame.AsSpan(PacketCodec.HEADER_SIZE + RENDERED_RAY_SIZE), muzzle);
        }
        return frame;
    }

    public static CameraRay DecodeRay(byte[] payload) => DecodeRay(MessageType.CameraRay, payload);

    public static CameraRay DecodeRay(MessageType type, byte[] payload)
    {
        ShotViewTime? time = null;
        Vector3? muzzle = null;
        if ((type == MessageType.RenderedCameraRay && payload.Length == RENDERED_RAY_SIZE) ||
            (type == MessageType.RenderedMuzzleRay && payload.Length == MUZZLE_RAY_SIZE))
        {
            ReadOnlySpan<byte> times = payload.AsSpan(RAY_SIZE);
            time = new ShotViewTime(BinaryPrimitives.ReadInt64BigEndian(times),
                BinaryPrimitives.ReadInt64BigEndian(times.Slice(sizeof(long))),
                BinaryPrimitives.ReadInt64BigEndian(times.Slice(2 * sizeof(long))));
            if (type == MessageType.RenderedMuzzleRay)
            {
                muzzle = ReadVector(payload.AsSpan(RENDERED_RAY_SIZE));
            }
        }
        else if (type != MessageType.CameraRay || payload.Length != RAY_SIZE)
        {
            throw new InvalidDataException("Invalid ray length.");
        }
        return new CameraRay(ReadVector(payload), ReadVector(payload.AsSpan(VECTOR_SIZE)), time, muzzle);
    }

    public static byte[] EncodeResult(string message)
    {
        byte[] payload = System.Text.Encoding.UTF8.GetBytes(message);
        if (payload.Length > PacketCodec.MAX_PAYLOAD_LENGTH)
        {
            throw new ArgumentOutOfRangeException(nameof(message));
        }
        var frame = new byte[PacketCodec.HEADER_SIZE + payload.Length];
        BinaryPrimitives.WriteUInt16BigEndian(frame, (ushort)payload.Length);
        frame[2] = (byte)MessageType.RaycastResult;
        payload.CopyTo(frame, PacketCodec.HEADER_SIZE);
        return frame;
    }

    private static void WriteVector(Span<byte> bytes, Vector3 value)
    {
        WriteFloat(bytes, value.X);
        WriteFloat(bytes.Slice(sizeof(float)), value.Y);
        WriteFloat(bytes.Slice(2 * sizeof(float)), value.Z);
    }

    private static void WriteFloat(Span<byte> bytes, float value) =>
        BinaryPrimitives.WriteInt32BigEndian(bytes, BitConverter.SingleToInt32Bits(value));

    private static Vector3 ReadVector(ReadOnlySpan<byte> bytes) =>
        new Vector3(ReadFloat(bytes), ReadFloat(bytes.Slice(sizeof(float))), ReadFloat(bytes.Slice(2 * sizeof(float))));

    private static float ReadFloat(ReadOnlySpan<byte> bytes) =>
        BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(bytes));
}
