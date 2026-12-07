using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace DeathWish.Protocol;

public enum MatchPhase : byte { Waiting, Countdown, Playing, Finished }
public enum MatchTeam : byte { None, Blue, Red }

public sealed class TeamMatchState
{
    public const int CAPACITY = JoinRoomRequest.TEAM_SIZE * 2;
    private const int NOW_OFFSET = sizeof(long);
    private const int DEADLINE_OFFSET = NOW_OFFSET + sizeof(long);
    private const int PHASE_OFFSET = DEADLINE_OFFSET + sizeof(long);
    private const int WINNER_OFFSET = PHASE_OFFSET + sizeof(byte);
    private const int BLUE_SCORE_OFFSET = WINNER_OFFSET + sizeof(byte);
    private const int RED_SCORE_OFFSET = BLUE_SCORE_OFFSET + sizeof(int);
    private const int HEADER_BYTES = RED_SCORE_OFFSET + sizeof(int);
    public const int PAYLOAD_SIZE = HEADER_BYTES + CAPACITY * sizeof(long);
    public long MatchId { get; }
    public long NowMicroseconds { get; }
    public long DeadlineMicroseconds { get; }
    public MatchPhase Phase { get; }
    public MatchTeam Winner { get; }
    public int BlueScore { get; }
    public int RedScore { get; }
    public IReadOnlyList<long> Slots { get; }

    public TeamMatchState(long id, long now, long deadline, MatchPhase phase, MatchTeam winner,
        int blueScore, int redScore, long[] slots)
    {
        if (slots.Length != CAPACITY || id <= 0 || now < 0 || deadline < 0 ||
            phase > MatchPhase.Finished || winner > MatchTeam.Red || blueScore < 0 || redScore < 0)
        {
            throw new InvalidDataException("Invalid team match state.");
        }
        var occupied = new HashSet<long>();
        foreach (long playerId in slots)
        {
            if (playerId < 0 || (playerId > 0 && !occupied.Add(playerId)))
            {
                throw new InvalidDataException("Invalid team roster.");
            }
        }
        Slots = Array.AsReadOnly((long[])slots.Clone());
        MatchId = id;
        NowMicroseconds = now;
        DeadlineMicroseconds = deadline;
        Phase = phase;
        Winner = winner;
        BlueScore = blueScore;
        RedScore = redScore;
    }

    public MatchTeam TeamOf(long playerId)
    {
        for (int i = 0; playerId > 0 && i < CAPACITY; i++)
        {
            if (Slots[i] == playerId)
            {
                return i < JoinRoomRequest.TEAM_SIZE ? MatchTeam.Blue : MatchTeam.Red;
            }
        }
        return MatchTeam.None;
    }

    public byte[] Encode()
    {
        var frame = new byte[PacketCodec.HEADER_SIZE + PAYLOAD_SIZE];
        frame[1] = PAYLOAD_SIZE;
        frame[2] = (byte)MessageType.TeamMatchState;
        Span<byte> data = frame.AsSpan(PacketCodec.HEADER_SIZE);
        BinaryPrimitives.WriteInt64BigEndian(data, MatchId);
        BinaryPrimitives.WriteInt64BigEndian(data.Slice(NOW_OFFSET), NowMicroseconds);
        BinaryPrimitives.WriteInt64BigEndian(data.Slice(DEADLINE_OFFSET), DeadlineMicroseconds);
        data[PHASE_OFFSET] = (byte)Phase;
        data[WINNER_OFFSET] = (byte)Winner;
        BinaryPrimitives.WriteInt32BigEndian(data.Slice(BLUE_SCORE_OFFSET), BlueScore);
        BinaryPrimitives.WriteInt32BigEndian(data.Slice(RED_SCORE_OFFSET), RedScore);
        for (int i = 0; i < CAPACITY; i++)
        {
            BinaryPrimitives.WriteInt64BigEndian(data.Slice(HEADER_BYTES + i * sizeof(long)), Slots[i]);
        }
        return frame;
    }

    public static TeamMatchState Decode(byte[] payload)
    {
        if (payload.Length != PAYLOAD_SIZE)
        {
            throw new InvalidDataException("Unexpected team match state size.");
        }
        ReadOnlySpan<byte> data = payload;
        var slots = new long[CAPACITY];
        for (int i = 0; i < CAPACITY; i++)
        {
            slots[i] = BinaryPrimitives.ReadInt64BigEndian(data.Slice(HEADER_BYTES + i * sizeof(long)));
        }
        return new TeamMatchState(BinaryPrimitives.ReadInt64BigEndian(data), BinaryPrimitives.ReadInt64BigEndian(data.Slice(NOW_OFFSET)),
            BinaryPrimitives.ReadInt64BigEndian(data.Slice(DEADLINE_OFFSET)), (MatchPhase)data[PHASE_OFFSET], (MatchTeam)data[WINNER_OFFSET],
            BinaryPrimitives.ReadInt32BigEndian(data.Slice(BLUE_SCORE_OFFSET)), BinaryPrimitives.ReadInt32BigEndian(data.Slice(RED_SCORE_OFFSET)), slots);
    }
}
