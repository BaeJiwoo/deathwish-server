using System.Numerics;
using DeathWish.Protocol;
using DeathWish.Server;
using DotNetty.Buffers;
using DotNetty.Transport.Channels.Embedded;

internal static class PracticeRoomTests
{
    private const int BOT_COUNT = 9;
    private const int PRACTICE_ROOM = 2;
    private const int MATCH_SEED = 17779;
    private const int TICKS_PER_SECOND = 30;
    private const int MAX_SIMULATED_SECONDS = 60;
    private const float MIN_MOVEMENT_METERS = 0.04f;

    public static void Run()
    {
        var clock = new ManualTimeProvider();
        var sessions = new SessionManager();
        var rooms = new RoomManager(sessions, 2, 16, 16, clock, roomMaps: [GameMaps.FLAT, GameMaps.ATRIUM]);
        GameWorld[] worlds = rooms.GetWorlds();
        GameWorld world = worlds[PRACTICE_ROOM - 1];
        using var map = world.CreatePhysicsSimulation();
        var handler = new GameChannelHandler(sessions, rooms);
        var human = new EmbeddedChannel(handler);
        void Tick()
        {
            clock.Advance(TimeSpan.FromSeconds(1d / TICKS_PER_SECOND));
            world.Tick(1f / TICKS_PER_SECOND);
        }

        try
        {
            rooms.StartPractice(PRACTICE_ROOM, MATCH_SEED);
            Tick();
            HashSet<long> botIds = world.GetPlayers().Select(p => p.PlayerId).ToHashSet();
            Require(botIds.Count == BOT_COUNT && worlds[0].PlayerCount == 0, "Nine bots join only the selected room");

            human.WriteInbound(Unpooled.WrappedBuffer(PacketCodec.EncodeJoinRoomRequest(
                new JoinRoomRequest(PRACTICE_ROOM, SnapshotMode.ScoredCombat))));
            Tick();
            Require(world.PlayerCount == BOT_COUNT + 1, "A normal player joins the same world as the nine bots");
            long humanId = world.GetPlayers().Single(player => !botIds.Contains(player.PlayerId)).PlayerId;
            CombatScore humanScore = default;

            var shooters = new HashSet<long>();
            var movers = new HashSet<long>();
            var modes = new HashSet<LocomotionMode>();
            var previous = new Dictionary<long, PlayerState>();
            bool hasDamage = false;
            bool hasDeath = false;
            bool hasRespawn = false;
            bool hasCompleteSnapshot = false;
            bool hasHumanDamage = false;
            int shots = 0;
            int tick = 0;
            for (; tick < TICKS_PER_SECOND * MAX_SIMULATED_SECONDS; tick++)
            {
                if (tick % TICKS_PER_SECOND == 0)
                {
                    var heartbeat = new MoveInput((uint)tick, 0, 0);
                    human.WriteInbound(Unpooled.WrappedBuffer(PacketCodec.EncodeLocomotionInput(heartbeat, default)));
                }
                if (tick % 12 == 0 && (humanScore.Kills == 0 || humanScore.Assists == 0))
                {
                    PlayerState[] players = world.GetPlayers();
                    PlayerState self = players.Single(player => player.PlayerId == humanId);
                    var eye = Vector3.UnitY * 1.15f;
                    bool CanSee(PlayerState player)
                    {
                        Vector3 path = player.Position - self.Position;
                        float range = path.Length();
                        return range > 0.001f && !map.CastTerrainRay(self.Position + eye, path / range,
                            maxDistanceMeters: range).HasValue;
                    }
                    PlayerState opponent = players.Where(player => player.IsAlive && botIds.Contains(player.PlayerId) && CanSee(player))
                        .OrderBy(player => humanScore.Kills == 0 ? player.Health : -player.Health)
                        .ThenBy(player => Vector3.DistanceSquared(self.Position, player.Position)).FirstOrDefault();
                    Vector3 delta = opponent.Position - self.Position;
                    if (self.IsAlive && opponent.IsAlive && delta.LengthSquared() > 0.001f)
                    {
                        var ray = new CameraRay(eye, Vector3.Normalize(delta));
                        human.WriteInbound(Unpooled.WrappedBuffer(ActionCodec.EncodeRay(ray)));
                    }
                }
                Tick();
                foreach (PlayerState bot in world.GetPlayers().Where(p => botIds.Contains(p.PlayerId)))
                {
                    if (previous.TryGetValue(bot.PlayerId, out PlayerState last) && last.IsAlive && bot.IsAlive &&
                        last.Life == bot.Life && Vector2.Distance(new(last.Position.X, last.Position.Z),
                            new(bot.Position.X, bot.Position.Z)) > MIN_MOVEMENT_METERS)
                    {
                        movers.Add(bot.PlayerId);
                    }
                    hasDamage |= bot.Health is > 0 and < GaitPlayer.MAX_HEALTH;
                    hasDeath |= !bot.IsAlive;
                    hasRespawn |= bot.Life > 0;
                    previous[bot.PlayerId] = bot;
                }
                while (human.ReadOutbound<IByteBuffer>() is { } frame)
                {
                    try
                    {
                        var bytes = new byte[frame.ReadableBytes];
                        frame.ReadBytes(bytes);
                        switch ((MessageType)bytes[2])
                        {
                            case MessageType.CombatScore:
                                humanScore = CombatScoreCodec.Decode(bytes[PacketCodec.HEADER_SIZE..]);
                                break;
                            case MessageType.ShotFired:
                                shooters.Add(ActionCodec.DecodeShotFired(bytes[PacketCodec.HEADER_SIZE..]).PlayerId);
                                shots++;
                                break;
                            case MessageType.DamageTaken:
                                hasHumanDamage = true;
                                break;
                            case MessageType.LocomotionWorldSnapshot:
                                GaitWorldSnapshot snapshot = GaitSnapshotCodec.DecodeLocomotion(bytes[PacketCodec.HEADER_SIZE..]);
                                hasCompleteSnapshot |= snapshot.Players.Count == BOT_COUNT + 1 &&
                                    botIds.IsSubsetOf(snapshot.Players.Select(p => p.PlayerId));
                                foreach (GaitPlayer player in snapshot.Players.Where(p => p.Health > 0 && botIds.Contains(p.PlayerId)))
                                {
                                    modes.Add(player.Mode);
                                }
                                break;
                        }
                    }
                    finally
                    {
                        frame.Release();
                    }
                }
                if (humanScore.Kills > 0 && humanScore.Deaths > 0 && humanScore.Assists > 0 &&
                    hasRespawn && hasDeath && hasDamage && hasHumanDamage && hasCompleteSnapshot && movers.SetEquals(botIds) &&
                    shooters.SetEquals(botIds) && modes.Count == Enum.GetValues<LocomotionMode>().Length)
                {
                    break;
                }
            }
            Require(hasCompleteSnapshot, "A Unity-mode peer sees all ten players in the same snapshot");
            Require(humanScore.Kills > 0 && humanScore.Deaths > 0 && humanScore.Assists > 0,
                $"The player should earn all three stats in the nine-bot match: {humanScore.Kills}/{humanScore.Deaths}/{humanScore.Assists}");
            Require(hasHumanDamage, "The human receives damage feedback from an attacking bot");
            Require(movers.SetEquals(botIds) && shooters.SetEquals(botIds), "Every individual bot moves and fires");
            Require(modes.IsSupersetOf([LocomotionMode.Walk, LocomotionMode.Sprint, LocomotionMode.Crouch, LocomotionMode.Dash]),
                "Peers see walking, sprinting, crouching and dashing bots");
            Require(hasDamage && hasDeath && hasRespawn, "Server damage, death and respawn apply to practice bots");
            human.CloseAsync().GetAwaiter().GetResult();
            Tick();
            Require(botIds.SetEquals(world.GetPlayers().Select(p => p.PlayerId)), "After the human leaves, the original nine remain");
            Console.WriteLine($"PASS Atrium practice: roster 9 -> 10 -> 9, {movers.Count} moving bots, " +
                $"{shooters.Count} shooters, {shots} replicated shots, player K/D/A {humanScore.Kills}/{humanScore.Deaths}/{humanScore.Assists}, damage, death and respawn within {(tick + 1d) / TICKS_PER_SECOND:F1} simulated seconds");
        }
        finally
        {
            human.FinishAndReleaseAll();
            foreach (GameWorld item in worlds)
            {
                item.Shutdown();
            }
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new Exception(message);
        }
    }
}
