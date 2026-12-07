using System;
using System.Buffers.Binary;
using System.IO;
using System.Text;

namespace DeathWish.Protocol;

public enum MessageType : byte
{
    EchoRequest = 1,
    EchoResponse = 2,
    JoinRoomRequest = 3,
    JoinRoomResponse = 4,
    JoinAck = 5,
    MoveInput = 6,
    WorldSnapshot = 7,
    Jump = 8,
    SubscribeBarriers = 27,
    SummonBarrier = 28,
    BarrierRoster = 29,
    CameraRay = 9,
    RaycastResult = 10,
    AnimatedWorldSnapshot = 17,
    GaitWorldSnapshot = 18,
    AimedMoveInput = 19,
    AimedGaitWorldSnapshot = 20,
    ShotFired = 21,
    CombatWorldSnapshot = 22,
    RenderedCameraRay = 23,
    LocomotionInput = 24,
    LocomotionWorldSnapshot = 25,
    DamageTaken = 26,
    CombatScore = 30,
    RenderedMuzzleRay = 31,
    CharacterWorldSnapshot = 32,
    UseEquippedSkill = 33,
    SubscribeSkillHud = 34,
    SkillHudState = 35,
    TeamMatchState = 36
}

public static class PacketCodec
{
    private const int JOIN_ACK_BASE_SIZE = 32;
    private const int JOIN_ROOM_ID_SIZE = sizeof(int);
    private const int JOIN_ACK_MAP_ID_SIZE = 1;
    private const int JOIN_ACK_MAP_CHECKSUM_SIZE = sizeof(uint);
    private const int JOIN_ACK_LEGACY_MAP_SIZE = JOIN_ACK_BASE_SIZE + JOIN_ACK_MAP_ID_SIZE;
    private const int JOIN_ACK_MAP_SIZE = JOIN_ACK_LEGACY_MAP_SIZE + JOIN_ACK_MAP_CHECKSUM_SIZE;
    private const int MOVE_INPUT_PAYLOAD_SIZE = 12;
    private const int MOVE_SEQUENCE_OFFSET = 0;
    private const int MOVE_X_OFFSET = 4;
    private const int MOVE_Z_OFFSET = 8;
    public const int HEADER_SIZE = 3;
    public const int MAX_PAYLOAD_LENGTH = 4096;
    private static readonly UTF8Encoding Encoding = new UTF8Encoding(false, true);

    public static byte[] EncodeEcho(MessageType type, string message)
    {
        if (message == null) throw new ArgumentNullException(nameof(message));
        if (type != MessageType.EchoRequest && type != MessageType.EchoResponse)
            throw new ArgumentException("Expected an Echo message type.", nameof(type));
        int length = Encoding.GetByteCount(message);
        if (length > MAX_PAYLOAD_LENGTH) throw new ArgumentException("Payload exceeds 4096 UTF-8 bytes.", nameof(message));

        byte[] frame = new byte[HEADER_SIZE + length];
        frame[0] = (byte)(length >> 8);
        frame[1] = (byte)length;
        frame[2] = (byte)type;
        Encoding.GetBytes(message, 0, message.Length, frame, HEADER_SIZE);
        return frame;
    }

    public static string DecodeEcho(byte[] payload) => Encoding.GetString(payload);

    public static byte[] EncodeMoveInput(MoveInput input) => EncodeMovement(input, null, MessageType.MoveInput);

    public static byte[] EncodeAimedMoveInput(MoveInput input, AimAngles aim) => EncodeMovement(input, aim, MessageType.AimedMoveInput);

    public static byte[] EncodeLocomotionInput(MoveInput input, AimAngles aim) => EncodeMovement(input, aim, MessageType.LocomotionInput);

    private static byte[] EncodeMovement(MoveInput input, AimAngles? aim, MessageType type)
    {
        input.Validate();
        bool includesButtons = type == MessageType.LocomotionInput;
        if (!includesButtons && input.Buttons != MovementButtons.None)
        {
            throw new InvalidDataException("Movement buttons require a locomotion input packet.");
        }
        int payloadSize = MOVE_INPUT_PAYLOAD_SIZE + (aim.HasValue ? AimAngles.WIRE_SIZE : 0) + (includesButtons ? 1 : 0);
        var frame = new byte[HEADER_SIZE + payloadSize];
        frame[1] = (byte)payloadSize;
        frame[2] = (byte)type;
        Span<byte> payload = frame.AsSpan(HEADER_SIZE);
        BinaryPrimitives.WriteUInt32BigEndian(payload.Slice(MOVE_SEQUENCE_OFFSET), input.Sequence);
        BinaryPrimitives.WriteInt32BigEndian(payload.Slice(MOVE_X_OFFSET), BitConverter.SingleToInt32Bits(input.X));
        BinaryPrimitives.WriteInt32BigEndian(payload.Slice(MOVE_Z_OFFSET), BitConverter.SingleToInt32Bits(input.Z));
        if (aim.HasValue)
        {
            aim.Value.Write(payload.Slice(MOVE_INPUT_PAYLOAD_SIZE));
        }
        if (includesButtons)
        {
            payload[MOVE_INPUT_PAYLOAD_SIZE + AimAngles.WIRE_SIZE] = (byte)input.Buttons;
        }
        return frame;
    }

    public static MoveInput DecodeMoveInput(byte[] payload)
    {
        ValidatePayloadLength(payload, MOVE_INPUT_PAYLOAD_SIZE);
        return ReadMovement(payload);
    }

    public static MoveInput DecodeAimedMoveInput(byte[] payload, out AimAngles aim)
    {
        ValidatePayloadLength(payload, MOVE_INPUT_PAYLOAD_SIZE + AimAngles.WIRE_SIZE);
        aim = AimAngles.Read(payload.AsSpan(MOVE_INPUT_PAYLOAD_SIZE));
        return ReadMovement(payload);
    }

    public static MoveInput DecodeLocomotionInput(byte[] payload, out AimAngles aim)
    {
        ValidatePayloadLength(payload, MOVE_INPUT_PAYLOAD_SIZE + AimAngles.WIRE_SIZE + 1);
        aim = AimAngles.Read(payload.AsSpan(MOVE_INPUT_PAYLOAD_SIZE));
        return ReadMovement(payload, (MovementButtons)payload[MOVE_INPUT_PAYLOAD_SIZE + AimAngles.WIRE_SIZE]);
    }

    private static MoveInput ReadMovement(byte[] payload, MovementButtons buttons = MovementButtons.None)
    {
        var input = new MoveInput(BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(MOVE_SEQUENCE_OFFSET)),
            BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(MOVE_X_OFFSET))),
            BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(MOVE_Z_OFFSET))), buttons);
        input.Validate();
        return input;
    }

    public static byte[] EncodeJoinRoomRequest(JoinRoomRequest request)
    {
        ValidateRequestedRoomId(request.RoomId);
        if (request.Mode > SnapshotMode.ScoredCombat)
        {
            throw new InvalidDataException("Unknown snapshot mode.");
        }
        int length = request.Mode == SnapshotMode.Positions ? JOIN_ROOM_ID_SIZE : JOIN_ROOM_ID_SIZE + 1;
        if (request.Character.HasValue)
        {
            Characters.Validate(request.Character.Value);
            length++;
        }
        byte[] frame = new byte[HEADER_SIZE + length];
        frame[1] = (byte)length;
        frame[2] = (byte)MessageType.JoinRoomRequest;
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(HEADER_SIZE, JOIN_ROOM_ID_SIZE), request.RoomId);
        if (request.Mode != SnapshotMode.Positions)
        {
            frame[HEADER_SIZE + JOIN_ROOM_ID_SIZE] = (byte)request.Mode;
        }
        if (request.Character.HasValue)
        {
            frame[HEADER_SIZE + JOIN_ROOM_ID_SIZE + 1] = (byte)request.Character.Value;
        }
        return frame;
    }

    public static JoinRoomRequest DecodeJoinRoomRequest(byte[] payload)
    {
        if (payload == null)
        {
            throw new ArgumentNullException(nameof(payload));
        }
        if (payload.Length == JOIN_ROOM_ID_SIZE + 2)
        {
            if (payload[JOIN_ROOM_ID_SIZE] != (byte)SnapshotMode.ScoredCombat)
            {
                throw new InvalidDataException("Character selection requires scored combat.");
            }
            int selectedRoom = BinaryPrimitives.ReadInt32BigEndian(payload);
            ValidateRequestedRoomId(selectedRoom);
            var character = (CharacterId)payload[JOIN_ROOM_ID_SIZE + 1];
            Characters.Validate(character);
            return new JoinRoomRequest(selectedRoom, character);
        }
        var mode = SnapshotMode.Positions;
        if (payload.Length == JOIN_ROOM_ID_SIZE + 1)
        {
            mode = (SnapshotMode)payload[JOIN_ROOM_ID_SIZE];
            if (mode < SnapshotMode.BonePoses || mode > SnapshotMode.ScoredCombat)
            {
                throw new InvalidDataException("Unknown snapshot mode.");
            }
        }
        else
        {
            ValidatePayloadLength(payload, JOIN_ROOM_ID_SIZE);
        }
        int roomId = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan());
        ValidateRequestedRoomId(roomId);
        return new JoinRoomRequest(roomId, mode);
    }

    public static byte[] EncodeJoinRoomResponse(JoinRoomResponse response)
    {
        ValidateJoinResponse(response.RoomId, response.Result);
        byte[] frame = new byte[HEADER_SIZE + 5];
        frame[1] = 5;
        frame[2] = (byte)MessageType.JoinRoomResponse;
        BinaryPrimitives.WriteInt32BigEndian(frame.AsSpan(HEADER_SIZE, 4), response.RoomId);
        frame[HEADER_SIZE + 4] = (byte)response.Result;
        return frame;
    }

    public static JoinRoomResponse DecodeJoinRoomResponse(byte[] payload)
    {
        ValidatePayloadLength(payload, 5);
        int roomId = BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(0, 4));
        var result = (RoomJoinResult)payload[4];
        ValidateJoinResponse(roomId, result);
        return new JoinRoomResponse(roomId, result);
    }

    public static byte[] EncodeJoinAck(JoinAck ack)
    {
        ValidateJoinAck(ack);
        bool hasMap = ack.MapId != GameMaps.FLAT;
        int payloadSize = hasMap ? JOIN_ACK_MAP_SIZE : JOIN_ACK_BASE_SIZE;
        byte[] frame = new byte[HEADER_SIZE + payloadSize];
        frame[1] = (byte)payloadSize;
        frame[2] = (byte)MessageType.JoinAck;
        Span<byte> payload = frame.AsSpan(HEADER_SIZE);
        if (hasMap)
        {
            payload[JOIN_ACK_BASE_SIZE] = ack.MapId;
            BinaryPrimitives.WriteUInt32BigEndian(payload.Slice(JOIN_ACK_LEGACY_MAP_SIZE), ack.MapChecksum);
        }
        BinaryPrimitives.WriteInt32BigEndian(payload, ack.RoomId);
        BinaryPrimitives.WriteInt64BigEndian(payload.Slice(4), ack.PlayerId);
        BinaryPrimitives.WriteInt64BigEndian(payload.Slice(12), ack.ServerTick);
        BinaryPrimitives.WriteInt32BigEndian(payload.Slice(20), BitConverter.SingleToInt32Bits(ack.X));
        BinaryPrimitives.WriteInt32BigEndian(payload.Slice(24), BitConverter.SingleToInt32Bits(ack.Y));
        BinaryPrimitives.WriteInt32BigEndian(payload.Slice(28), BitConverter.SingleToInt32Bits(ack.Z));
        return frame;
    }

    public static JoinAck DecodeJoinAck(byte[] payload)
    {
        if (payload == null)
        {
            throw new ArgumentNullException(nameof(payload));
        }
        byte mapId = GameMaps.FLAT;
        uint mapChecksum = 0;
        // 33 bytes is the older PhysicsLab-only extension, which carries no checksum.
        bool hasMap = payload.Length == JOIN_ACK_LEGACY_MAP_SIZE || payload.Length == JOIN_ACK_MAP_SIZE;
        if (hasMap)
        {
            mapId = payload[JOIN_ACK_BASE_SIZE];
            if (mapId == GameMaps.FLAT)
            {
                throw new InvalidDataException("A JoinAck map extension requires a nonzero map ID.");
            }
            if (payload.Length == JOIN_ACK_MAP_SIZE)
            {
                mapChecksum = BinaryPrimitives.ReadUInt32BigEndian(payload.AsSpan(JOIN_ACK_LEGACY_MAP_SIZE));
            }
        }
        else
        {
            ValidatePayloadLength(payload, JOIN_ACK_BASE_SIZE);
        }
        var ack = new JoinAck(BinaryPrimitives.ReadInt32BigEndian(payload),
            BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(4)),
            BinaryPrimitives.ReadInt64BigEndian(payload.AsSpan(12)),
            BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(20))),
            BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(24))),
            BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(28))), mapId, mapChecksum);
        ValidateJoinAck(ack);
        return ack;
    }

    private static void ValidateJoinAck(JoinAck ack)
    {
        ValidateRoomId(ack.RoomId);
        if (ack.PlayerId <= 0 || ack.ServerTick <= 0 ||
            float.IsNaN(ack.X) || float.IsInfinity(ack.X) ||
            float.IsNaN(ack.Y) || float.IsInfinity(ack.Y) ||
            float.IsNaN(ack.Z) || float.IsInfinity(ack.Z))
            throw new InvalidDataException("Invalid world admission state.");
    }

    private static void ValidatePayloadLength(byte[] payload, int expected)
    {
        if (payload == null) throw new ArgumentNullException(nameof(payload));
        if (payload.Length != expected) throw new InvalidDataException($"Expected {expected} payload bytes.");
    }

    private static void ValidateRoomId(int roomId)
    {
        if (roomId <= 0) throw new InvalidDataException("Room ID must be positive.");
    }

    private static void ValidateRequestedRoomId(int roomId)
    {
        if (roomId < JoinRoomRequest.AUTO_ROOM_ID)
        {
            throw new InvalidDataException("Room ID must be zero for matchmaking or positive for a specific room.");
        }
    }

    private static void ValidateJoinResponse(int roomId, RoomJoinResult result)
    {
        if (result > RoomJoinResult.CharacterLocked)
        {
            throw new InvalidDataException("Unknown room join result.");
        }
        if (result == RoomJoinResult.Success)
        {
            ValidateRoomId(roomId);
        }
        else
        {
            ValidateRequestedRoomId(roomId);
        }
    }

    internal static void ValidateType(MessageType type)
    {
        if (type != MessageType.EchoRequest && type != MessageType.EchoResponse &&
            type != MessageType.JoinRoomRequest && type != MessageType.JoinRoomResponse && type != MessageType.JoinAck &&
            type != MessageType.MoveInput && type != MessageType.WorldSnapshot && type != MessageType.Jump &&
            type != MessageType.SubscribeBarriers && type != MessageType.SummonBarrier && type != MessageType.BarrierRoster &&
            type != MessageType.CameraRay && type != MessageType.RenderedCameraRay && type != MessageType.RenderedMuzzleRay &&
            type != MessageType.RaycastResult &&
            type != MessageType.AnimatedWorldSnapshot && type != MessageType.GaitWorldSnapshot &&
            type != MessageType.AimedMoveInput && type != MessageType.AimedGaitWorldSnapshot && type != MessageType.ShotFired &&
            type != MessageType.CombatWorldSnapshot && type != MessageType.LocomotionInput && type != MessageType.LocomotionWorldSnapshot &&
            type != MessageType.DamageTaken && type != MessageType.CombatScore && type != MessageType.CharacterWorldSnapshot && type != MessageType.UseEquippedSkill &&
            type != MessageType.SubscribeSkillHud && type != MessageType.SkillHudState && type != MessageType.TeamMatchState)
            throw new InvalidDataException("Unknown message type.");
    }
}

/// <summary>Connection-owned decoder. Call sequentially. Callback receives an independently owned payload.</summary>
public sealed class PacketReader
{
    private readonly byte[] _header = new byte[PacketCodec.HEADER_SIZE];
    private int _headerLength;
    private byte[]? _payload;
    private int _payloadLength;
    private MessageType _type;

    public bool HasPartialFrame => _headerLength != 0;

    public void Feed(ReadOnlySpan<byte> bytes, Action<MessageType, byte[]> onPacket)
    {
        while (!bytes.IsEmpty)
        {
            if (_headerLength < _header.Length)
            {
                int count = Math.Min(_header.Length - _headerLength, bytes.Length);
                bytes.Slice(0, count).CopyTo(_header.AsSpan(_headerLength));
                _headerLength += count;
                bytes = bytes.Slice(count);
                if (_headerLength < _header.Length) return;

                int length = (_header[0] << 8) | _header[1];

                _type = (MessageType)_header[2];
                PacketCodec.ValidateType(_type);
                int maximum = _type switch
                {
                    MessageType.WorldSnapshot => SnapshotCodec.MAX_PAYLOAD_LENGTH,
                    MessageType.BarrierRoster => BarrierCodec.MAX_PAYLOAD_LENGTH,
                    MessageType.SubscribeSkillHud => 0,
                    MessageType.SkillHudState => SkillHudState.PAYLOAD_SIZE,
                    MessageType.TeamMatchState => TeamMatchState.PAYLOAD_SIZE,
                    MessageType.AnimatedWorldSnapshot => AnimatedSnapshotCodec.MAX_PAYLOAD_LENGTH,
                    MessageType.GaitWorldSnapshot => GaitSnapshotCodec.MAX_PAYLOAD_LENGTH,
                    MessageType.AimedGaitWorldSnapshot => GaitSnapshotCodec.MAX_AIMED_PAYLOAD_LENGTH,
                    MessageType.CharacterWorldSnapshot => GaitSnapshotCodec.MAX_CHARACTER_PAYLOAD_LENGTH,
                    MessageType.CombatWorldSnapshot or MessageType.LocomotionWorldSnapshot => GaitSnapshotCodec.MAX_COMBAT_PAYLOAD_LENGTH,
                    _ => PacketCodec.MAX_PAYLOAD_LENGTH
                };
                if (length > maximum)
                {
                    throw new InvalidDataException("Payload exceeds message limit.");
                }
                _payload = new byte[length];
            }

            int copied = Math.Min(_payload!.Length - _payloadLength, bytes.Length);
            bytes.Slice(0, copied).CopyTo(_payload.AsSpan(_payloadLength));
            _payloadLength += copied;
            bytes = bytes.Slice(copied);
            if (_payloadLength != _payload.Length) return;

            byte[] payload = _payload;
            MessageType type = _type;
            _headerLength = 0;
            _payloadLength = 0;
            _payload = null;
            onPacket(type, payload);
        }
    }
}
