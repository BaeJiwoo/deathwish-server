using System;
using System.Buffers.Binary;
using System.IO;

namespace DeathWish.Protocol;

public enum SkillId : byte { Barrier, Dash, Recover }
public enum SkillAvailability : byte { Ready, CoolingDown, FullHealth, Crouched, Eliminated }

public sealed class SkillHudState
{
    public const int PAYLOAD_SIZE = 3 + 2 * sizeof(ushort);
    public CharacterId Character { get; }
    public SkillId Skill { get; }
    public SkillAvailability Availability { get; }
    public ushort RemainingTenths { get; }
    public ushort TotalTenths { get; }

    public SkillHudState(CharacterId character, SkillId skill, SkillAvailability availability, ushort remainingTenths, ushort totalTenths)
    {
        Characters.Validate(character);
        if (skill > SkillId.Recover || availability > SkillAvailability.Eliminated ||
            remainingTenths > totalTenths || (availability == SkillAvailability.CoolingDown) != (remainingTenths > 0) ||
            (remainingTenths == 0 && totalTenths != 0))
        {
            throw new InvalidDataException("Invalid skill HUD state.");
        }
        Character = character;
        Skill = skill;
        Availability = availability;
        RemainingTenths = remainingTenths;
        TotalTenths = totalTenths;
    }

    public static byte[] Subscribe() => new byte[] { 0, 0, (byte)MessageType.SubscribeSkillHud };

    public byte[] Encode()
    {
        var frame = new byte[PacketCodec.HEADER_SIZE + PAYLOAD_SIZE];
        frame[1] = PAYLOAD_SIZE;
        frame[2] = (byte)MessageType.SkillHudState;
        Span<byte> payload = frame.AsSpan(PacketCodec.HEADER_SIZE);
        payload[0] = (byte)Character;
        payload[1] = (byte)Skill;
        payload[2] = (byte)Availability;
        BinaryPrimitives.WriteUInt16BigEndian(payload.Slice(3), RemainingTenths);
        BinaryPrimitives.WriteUInt16BigEndian(payload.Slice(3 + sizeof(ushort)), TotalTenths);
        return frame;
    }

    public static SkillHudState Decode(byte[] payload)
    {
        if (payload.Length != PAYLOAD_SIZE)
        {
            throw new InvalidDataException("Invalid skill HUD payload length.");
        }
        return new SkillHudState((CharacterId)payload[0], (SkillId)payload[1], (SkillAvailability)payload[2],
            BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(3)), BinaryPrimitives.ReadUInt16BigEndian(payload.AsSpan(3 + sizeof(ushort))));
    }
}
