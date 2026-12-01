using System;
using System.Buffers.Binary;
using System.IO;

namespace DeathWish.Protocol;

public readonly struct CombatScore
{
    public int Kills { get; }
    public int Deaths { get; }
    public int Assists { get; }

    public CombatScore(int kills, int deaths, int assists)
    {
        if (kills < 0 || deaths < 0 || assists < 0)
        {
            throw new InvalidDataException("Combat totals must be nonnegative.");
        }
        Kills = kills;
        Deaths = deaths;
        Assists = assists;
    }
}

public static class CombatScoreCodec
{
    private const int PAYLOAD_SIZE = 3 * sizeof(int);

    public static byte[] Encode(CombatScore score)
    {
        var frame = new byte[PacketCodec.HEADER_SIZE + PAYLOAD_SIZE];
        frame[1] = PAYLOAD_SIZE;
        frame[2] = (byte)MessageType.CombatScore;
        Span<byte> payload = frame.AsSpan(PacketCodec.HEADER_SIZE);
        BinaryPrimitives.WriteInt32BigEndian(payload, score.Kills);
        BinaryPrimitives.WriteInt32BigEndian(payload.Slice(sizeof(int)), score.Deaths);
        BinaryPrimitives.WriteInt32BigEndian(payload.Slice(2 * sizeof(int)), score.Assists);
        return frame;
    }

    public static CombatScore Decode(byte[] payload)
    {
        if (payload == null || payload.Length != PAYLOAD_SIZE)
        {
            throw new InvalidDataException("Expected three combat totals.");
        }
        return new CombatScore(BinaryPrimitives.ReadInt32BigEndian(payload),
            BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(sizeof(int))),
            BinaryPrimitives.ReadInt32BigEndian(payload.AsSpan(2 * sizeof(int))));
    }
}
