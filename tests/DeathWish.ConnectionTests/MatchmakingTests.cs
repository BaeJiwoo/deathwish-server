using System.Collections.Concurrent;
using DeathWish.Protocol;
using DeathWish.Server;
using DotNetty.Buffers;
using DotNetty.Transport.Channels.Embedded;

internal static partial class MatchmakingTests
{
    private const int ROOM_SIZE = 10;
    private const int AUTO = JoinRoomRequest.AUTO_ROOM_ID;
    private const float TICK_SECONDS = 1f / 30;

    public static void Run()
    {
        VerifyConnectionOrderAndRelease();
        VerifyExplicitSelectionAndAdmission();
        VerifyReservationTimeout();
        VerifyConcurrentConnections();
        VerifyPracticeCapacity();
        VerifyCharacterSelection();
        Console.WriteLine("PASS automatic matchmaking: connection order, 10-seat cap, retry, timeout, concurrent accepts, practice bots and ordered admission");
    }

    private static void VerifyConnectionOrderAndRelease()
    {
        using var match = new Match(2);
        EmbeddedChannel[] firstRoom = Enumerable.Range(0, ROOM_SIZE).Select(_ => match.Connect()).ToArray();
        EmbeddedChannel later = match.Connect();
        Require(match.Rooms.GetWorlds().All(world => world.PlayerCount == 0 && world.Commands.PendingCount == 0),
            "TCP acceptance alone must not enqueue a world admission");
        ExpectJoin(later, AUTO, 2);
        firstRoom[0].CloseAsync().GetAwaiter().GetResult();
        firstRoom[0].RunPendingTasks();
        ExpectJoin(match.Connect(), AUTO, 1);
        foreach (EmbeddedChannel earlier in firstRoom.Skip(1).Reverse())
        {
            ExpectJoin(earlier, AUTO, 1);
        }
        match.Tick();
        Require(match.Rooms.GetWorlds().Select(world => world.PlayerCount).SequenceEqual(new[] { 10, 1 }),
            "Out-of-order join requests must honor reservations placed at connection time");
        byte[] admission = ReadFrame(later);
        Require((MessageType)admission[2] == MessageType.JoinAck && PacketCodec.DecodeJoinAck(admission[3..]).RoomId == 2,
            "Automatic admission must acknowledge the assigned room");
        byte[] initialScore = ReadFrame(later);
        Require(initialScore.SequenceEqual(CombatScoreCodec.Encode(new CombatScore(0, 0, 0))),
            "Automatic admission must negotiate scored combat and deliver the initial score after JoinAck");
    }

    private static void VerifyExplicitSelectionAndAdmission()
    {
        using var match = new Match(2);
        EmbeddedChannel redirected = match.Connect();
        ExpectJoin(redirected, 2, 2);
        ExpectJoin(redirected, AUTO, 2);
        ExpectJoin(redirected, 2, 2);
        ExpectJoin(redirected, 1, 1, RoomJoinResult.AlreadyInAnotherRoom);
        for (int i = 0; i < ROOM_SIZE; i++)
        {
            ExpectJoin(match.Connect(), AUTO, 1);
        }
        GameWorld[] worlds = match.Rooms.GetWorlds();
        Require(worlds[1].Commands.PendingCount == 1 && worlds[1].PlayerCount == 0, "Duplicate joins must not enqueue a second player");
        match.Tick();
        byte[] ack = ReadFrame(redirected);
        Require((MessageType)ack[2] == MessageType.JoinAck && PacketCodec.DecodeJoinAck(ack[3..]).RoomId == 2,
            "The positive assigned ID must be acknowledged after the join reply and server tick");
        Require(worlds[0].PlayerCount == ROOM_SIZE && worlds[1].PlayerCount == 1,
            "Explicitly selecting another room releases the original reservation");
    }

    private static void VerifyReservationTimeout()
    {
        using var match = new Match(1);
        for (int i = 0; i < ROOM_SIZE - 1; i++)
        {
            ExpectJoin(match.Connect(), AUTO, 1);
        }
        EmbeddedChannel idle = match.Connect();
        EmbeddedChannel waiting = match.Connect();
        ExpectJoin(waiting, AUTO, AUTO, RoomJoinResult.RoomFull);
        match.Clock.Advance(TimeSpan.FromMilliseconds(9999));
        ExpectJoin(waiting, AUTO, AUTO, RoomJoinResult.RoomFull);
        match.Clock.Advance(TimeSpan.FromMilliseconds(1));
        ExpectJoin(waiting, AUTO, 1);
        ExpectJoin(idle, AUTO, AUTO, RoomJoinResult.RoomFull);
        waiting.CloseAsync().GetAwaiter().GetResult();
        waiting.RunPendingTasks();
        match.Tick();
        ExpectJoin(idle, AUTO, 1);
    }

    private static void VerifyConcurrentConnections()
    {
        using var match = new Match(2);
        var clients = new EmbeddedChannel[2 * ROOM_SIZE + 4];
        Parallel.For(0, clients.Length, i => clients[i] = match.Connect());
        var responses = new JoinRoomResponse[clients.Length];
        Parallel.For(0, clients.Length, i => responses[i] = Join(clients[i], AUTO));
        foreach (int roomId in new[] { 1, 2 })
        {
            Require(responses.Count(r => r.RoomId == roomId && r.Result == RoomJoinResult.Success) == ROOM_SIZE,
                "Concurrent connections must fill exactly ten seats in each room");
        }
        Require(responses.Count(r => r.RoomId == AUTO && r.Result == RoomJoinResult.RoomFull) == 4,
            "All excess connections must receive an unassigned full result");
    }

    private static void VerifyPracticeCapacity()
    {
        using var match = new Match(2);
        match.Rooms.StartPractice(1, 17779);
        for (int i = 0; i < ROOM_SIZE; i++)
        {
            ExpectJoin(match.Connect(), AUTO, 2);
        }
        ExpectJoin(match.Connect(), AUTO, 1);
        ExpectJoin(match.Connect(), AUTO, AUTO, RoomJoinResult.RoomFull);
        ExpectJoin(match.Connect(), 1, 1, RoomJoinResult.RoomFull);
        match.Tick();
        Require(match.Rooms.GetWorlds().All(world => world.PlayerCount == ROOM_SIZE),
            "The practice room must count the nine bots alongside one human");
    }

    private static JoinRoomResponse Join(EmbeddedChannel channel, int requested)
    {
        var join = new JoinRoomRequest(requested, SnapshotMode.ScoredCombat);
        channel.WriteInbound(Unpooled.WrappedBuffer(PacketCodec.EncodeJoinRoomRequest(join)));
        byte[] reply = ReadFrame(channel);
        Require((MessageType)reply[2] == MessageType.JoinRoomResponse, "The first admission frame must be the room response");
        return PacketCodec.DecodeJoinRoomResponse(reply[3..]);
    }

    private static void ExpectJoin(EmbeddedChannel channel, int requested, int roomId, RoomJoinResult expected = RoomJoinResult.Success)
    {
        JoinRoomResponse reply = Join(channel, requested);
        Require(reply.RoomId == roomId && reply.Result == expected,
            $"Requested {requested}, expected {roomId}/{expected}, got {reply.RoomId}/{reply.Result}");
    }

    private static byte[] ReadFrame(EmbeddedChannel channel)
    {
        IByteBuffer buffer = channel.ReadOutbound<IByteBuffer>() ?? throw new InvalidOperationException("Missing admission frame");
        try
        {
            var bytes = new byte[buffer.ReadableBytes];
            buffer.ReadBytes(bytes);
            return bytes;
        }
        finally
        {
            buffer.Release();
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }

    private sealed class Match : IDisposable
    {
        private readonly ConcurrentBag<EmbeddedChannel> _channels = new();
        private readonly SessionManager _sessions = new();
        public ManualTimeProvider Clock { get; } = new();
        public RoomManager Rooms { get; }

        public Match(int roomCount, CharacterCatalog? characters = null, bool enableTeamMatch = false)
        {
            Rooms = new RoomManager(_sessions, roomCount, 64, 64, Clock, roomMaps: Enumerable.Repeat(GameMaps.FLAT, roomCount).ToArray(), characters: characters, enableTeamMatch: enableTeamMatch);
        }

        public EmbeddedChannel Connect()
        {
            var channel = new EmbeddedChannel(new GameChannelHandler(_sessions, Rooms));
            _channels.Add(channel);
            return channel;
        }

        public void Tick()
        {
            foreach (GameWorld world in Rooms.GetWorlds())
            {
                world.Tick(TICK_SECONDS);
            }
        }

        public void Dispose()
        {
            foreach (EmbeddedChannel channel in _channels)
            {
                channel.FinishAndReleaseAll();
            }
            foreach (GameWorld world in Rooms.GetWorlds())
            {
                world.Shutdown();
            }
        }
    }
}
