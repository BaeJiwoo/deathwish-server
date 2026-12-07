using System.Numerics;
using DeathWish.Protocol;
using DeathWish.Server;
using DotNetty.Buffers;
using DotNetty.Transport.Channels.Embedded;

internal static partial class AnimationWorldTests
{
    internal static void VerifyCombatScores()
    {
        var sessions = new SessionManager();
        var rooms = new RoomManager(sessions, 1, 8, 8, new ManualTimeProvider(), roomMaps: [GameMaps.FLAT]);
        GameWorld world = rooms.GetWorlds()[0];
        EmbeddedChannel Open() => new(new GameChannelHandler(sessions, rooms));
        var victim = Open();
        var helper = Open();
        var killer = Open();
        var legacy = Open();
        var replacement = Open();
        try
        {
            JoinAck victimAck = Join(victim, world, SnapshotMode.ScoredCombat);
            JoinAck helperAck = Join(helper, world, SnapshotMode.ScoredCombat);
            JoinAck killerAck = Join(killer, world, SnapshotMode.ScoredCombat);
            Join(legacy, world, SnapshotMode.CombatFeedback);
            ExpectScore(victim, 0, 0, 0);
            ExpectScore(helper, 0, 0, 0);
            ExpectScore(killer, 0, 0, 0);

            void Shoot(EmbeddedChannel peer, JoinAck shooter)
            {
                Vector3 target = world.GetPlayers().Single(p => p.PlayerId == victimAck.PlayerId).Position;
                Vector3 source = world.GetPlayers().Single(p => p.PlayerId == shooter.PlayerId).Position;
                var ray = new CameraRay(Vector3.UnitY, Vector3.Normalize(target - source));
                peer.WriteInbound(Unpooled.WrappedBuffer(ActionCodec.EncodeRay(ray)));
                world.Tick(TICK_SECONDS);
            }

            Shoot(helper, helperAck);
            Shoot(helper, helperAck);
            while (world.GetPlayers().Single(p => p.PlayerId == victimAck.PlayerId).IsAlive)
            {
                Shoot(killer, killerAck);
            }
            ExpectScore(victim, 0, 1, 0);
            ExpectScore(killer, 1, 0, 0);
            ExpectScore(helper, 0, 0, 1);

            // Wait through respawn and spawn protection before damaging the second life.
            Tick(world, 250);
            Shoot(helper, helperAck);
            Tick(world, 160);
            while (world.GetPlayers().Single(p => p.PlayerId == victimAck.PlayerId).IsAlive)
            {
                Shoot(killer, killerAck);
            }
            ExpectScore(victim, 0, 2, 0);
            ExpectScore(killer, 2, 0, 0);
            Require(!ReadScores(helper).Any(), "Damage outside the five-second window earns no new assist");
            Require(!ReadScores(legacy).Any(), "Mode 7 receives no score packets");

            victim.CloseAsync().GetAwaiter().GetResult();
            world.Tick(TICK_SECONDS);
            Join(replacement, world, SnapshotMode.ScoredCombat);
            ExpectScore(replacement, 0, 0, 0);
            Console.WriteLine("PASS FFA K/D/A: two kills, two deaths, one distinct assist, expired contribution, respawn and fresh admission");
        }
        finally
        {
            replacement.FinishAndReleaseAll();
            legacy.FinishAndReleaseAll();
            killer.FinishAndReleaseAll();
            helper.FinishAndReleaseAll();
            victim.FinishAndReleaseAll();
            world.Shutdown();
        }
    }

    private static void ExpectScore(EmbeddedChannel peer, int kills, int deaths, int assists)
    {
        CombatScore value = ReadScores(peer).Single();
        Require((value.Kills, value.Deaths, value.Assists) == (kills, deaths, assists),
            $"Expected K/D/A {kills}/{deaths}/{assists}, received {value.Kills}/{value.Deaths}/{value.Assists}");
    }

    private static List<CombatScore> ReadScores(EmbeddedChannel channel)
    {
        var scores = new List<CombatScore>();
        while (channel.ReadOutbound<IByteBuffer>() is { } buffer)
        {
            byte[] frame = CopyFrame(buffer);
            if (frame[2] == (byte)MessageType.CombatScore)
            {
                scores.Add(CombatScoreCodec.Decode(frame[PacketCodec.HEADER_SIZE..]));
            }
        }
        return scores;
    }

}
