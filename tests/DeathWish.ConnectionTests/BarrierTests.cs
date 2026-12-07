using System.Buffers.Binary;
using System.Numerics;
using BepuPhysics;
using DeathWish.Protocol;
using DeathWish.Server;
using DotNetty.Buffers;
using DotNetty.Transport.Channels.Embedded;

internal static partial class AnimationWorldTests
{
    private static void VerifyBarriers()
    {
        VerifyBarrierProtocol();
        VerifyBarrierLife();
        VerifyBarrierPassage();
        VerifyBarrierShots();
        VerifyBarrierPlacementAgainstTerrain();
    }

    private static void VerifyBarrierPassage()
    {
        var world = new GameWorld(1);
        using var physics = world.CreatePhysicsSimulation();
        var owner = physics.AddPlayer(new Vector3(0, 0, -2));
        var other = physics.AddPlayer(new Vector3(1, 0, 2));
        var pose = new RigidPose(new Vector3(0, 1, 0), Quaternion.Identity);
        Require(physics.TryAddBarrier(owner, pose, Vector3.UnitZ, out _), "Barrier placement succeeds");
        physics.SetHorizontalVelocity(owner, 0, 5);
        physics.SetHorizontalVelocity(other, 0, -5);
        for (int tick = 0; tick < 30; tick++)
        {
            physics.Step(TICK_SECONDS);
        }
        Require(physics.GetMotion(owner).FootPositionMeters.Z > 0.5f &&
            physics.GetMotion(other).FootPositionMeters.Z < -0.5f,
            "Both the owner and another player cross the active barrier in opposite directions");
        Console.WriteLine("PASS barrier passage for owner and other player");
        world.Shutdown();
    }

    private static void VerifyBarrierProtocol()
    {
        Require(BarrierCodec.EncodeSubscribe().SequenceEqual(Convert.FromHexString("00001B")), "Barrier subscription has no payload");
        Require(BarrierCodec.EncodeSummon(-9000).SequenceEqual(Convert.FromHexString("00021CDCD8")), "Summon carries a signed big-endian yaw");
        foreach (short yaw in new short[] { -18_000, 0, 18_000 })
        {
            Require(BarrierCodec.DecodeSummon(BarrierCodec.EncodeSummon(yaw)[PacketCodec.HEADER_SIZE..]) == yaw, "Yaw endpoints round trip");
        }
        byte[] expected = Convert.FromHexString("00201D000101020304050607083F800000C00000003F000000DCD80102030405060708");
        var state = new BarrierState(0x0102030405060708, 1, -2, .5f, -9000, 0x0102030405060708);
        Require(BarrierCodec.EncodeRoster([state]).SequenceEqual(expected), "One 30-byte barrier record uses network byte order");
        Require(BarrierCodec.EncodeRoster([]).SequenceEqual(Convert.FromHexString("00021D0000")), "An empty roster removes all barriers");
        var reader = new PacketReader();
        for (int index = 0; index < expected.Length - 1; index++)
        {
            reader.Feed(expected.AsSpan(index, 1), (_, _) => throw new Exception("Partial barrier roster dispatched"));
        }
        int received = 0;
        reader.Feed(expected.AsSpan(expected.Length - 1), (type, bytes) =>
        {
            Require(type == MessageType.BarrierRoster && BarrierCodec.DecodeRoster(bytes).Single().Equals(state),
                "Bytewise barrier frame restores owner, center, yaw and expiry");
            received++;
        });
        Require(received == 1, "A complete barrier frame is dispatched once");

        void Reject(Action parse)
        {
            try
            {
                parse();
            }
            catch (InvalidDataException)
            {
                return;
            }
            throw new Exception("Invalid barrier payload was accepted");
        }
        Reject(() => BarrierCodec.DecodeSummon([0]));
        Reject(() => BarrierCodec.DecodeSummon([0x46, 0x51]));
        Reject(() => BarrierCodec.DecodeRoster(expected[(PacketCodec.HEADER_SIZE + 1)..]));
        Reject(() => BarrierCodec.EncodeRoster([state, state]));
        byte[] invalid = expected[PacketCodec.HEADER_SIZE..];
        BinaryPrimitives.WriteInt32BigEndian(invalid.AsSpan(sizeof(ushort) + sizeof(long)), BitConverter.SingleToInt32Bits(float.NaN));
        Reject(() => BarrierCodec.DecodeRoster(invalid));
        Console.WriteLine("PASS barrier protocol: signed yaw, roster bytes, incremental framing and validation");
    }

    private static void VerifyBarrierLife()
    {
        var sessions = new SessionManager();
        var rooms = new RoomManager(sessions, 2, 8, 8, new ManualTimeProvider(), characters: EquippedCharacterFixture.Catalog);
        GameWorld world = rooms.GetWorlds()[0];
        GameWorld otherWorld = rooms.GetWorlds()[1];
        var caster = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        var observer = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        var outsider = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        try
        {
            JoinAck owner = Join(caster, world, SnapshotMode.Positions);
            Join(outsider, otherWorld, SnapshotMode.Combat);
            SubscribeBarriers(caster);
            SubscribeBarriers(outsider);
            Tick(world, TICKS_PER_SNAPSHOT);
            Tick(otherWorld, TICKS_PER_SNAPSHOT);
            Require(BarrierRosters(caster).Last().Length == 0 && BarrierRosters(outsider).Last().Length == 0,
                "Each subscriber starts with the current empty roster");
            Vector3 feet = world.GetPlayers().Single().Position;
            Summon(caster, 0);
            Tick(world, TICKS_PER_SNAPSHOT);
            BarrierState barrier = BarrierRosters(caster).Last().Single();
            Vector3 center = new(barrier.CenterX, barrier.CenterY, barrier.CenterZ);
            Require(barrier.OwnerId == owner.PlayerId && barrier.YawCentidegrees == 0 &&
                Vector3.Distance(center, feet + new Vector3(0, 1, 1.6f)) < .015f,
                "The authoritative wall appears upright in front of the caster");
            Require(barrier.ExpiresAtMicroseconds - BarrierTime(world.CurrentTick) is >= 4_899_999 and <= 5_000_001,
                "The new wall lasts five simulated seconds");

            Join(observer, world, SnapshotMode.Combat);
            Tick(world, TICKS_PER_SNAPSHOT);
            Require(BarrierRosters(observer).Count == 0, "Legacy mode receives no unsolicited barrier messages");
            SubscribeBarriers(observer);
            Tick(world, TICKS_PER_SNAPSHOT);
            Require(BarrierRosters(observer).Last().Single().Equals(barrier), "A late subscriber receives the active wall");
            Summon(caster, 9000);
            SendMovement(caster, 0, 0, 1);
            Tick(world, 30);
            Vector3 passed = world.GetPlayers().Single(p => p.PlayerId == owner.PlayerId).Position;
            Require(passed.Z > center.Z + .2f, "The caster walks through the active barrier");
            Require(BarrierRosters(caster).All(roster => roster.Length == 1 && roster[0].Equals(barrier)),
                "Recasting during the active wall neither rotates nor extends it");
            Tick(otherWorld, TICKS_PER_SNAPSHOT);
            Require(BarrierRosters(outsider).All(roster => roster.Length == 0), "Wall updates stay inside the casting room");

            while (BarrierTime(world.CurrentTick) < barrier.ExpiresAtMicroseconds + 201_000)
            {
                world.Tick(TICK_SECONDS);
            }
            Require(BarrierRosters(observer).Last().Length == 0 &&
                world.GetPlayers().Single(p => p.PlayerId == owner.PlayerId).Position.Z > center.Z + .1f,
                "At expiry the roster clears and the player walks through the former wall");
            SendMovement(caster, 1, 0, 0);
            Summon(caster, 9000);
            Tick(world, TICKS_PER_SNAPSHOT);
            BarrierState recast = BarrierRosters(observer).Last().Single();
            Require(recast.OwnerId == owner.PlayerId && recast.YawCentidegrees == 9000 &&
                recast.ExpiresAtMicroseconds > barrier.ExpiresAtMicroseconds, "Expiry permits a fresh cast with new yaw");
            caster.CloseAsync().GetAwaiter().GetResult();
            Tick(world, TICKS_PER_SNAPSHOT);
            Require(BarrierRosters(observer).Last().Length == 0, "Owner departure removes the wall for remaining observers");
            Console.WriteLine("PASS barrier lifecycle: late join, room isolation, movement, expiry, cooldown and departure");
        }
        finally
        {
            outsider.FinishAndReleaseAll();
            observer.FinishAndReleaseAll();
            caster.FinishAndReleaseAll();
            otherWorld.Shutdown();
            world.Shutdown();
        }
    }

    private static void VerifyBarrierShots()
    {
        var sessions = new SessionManager();
        var rooms = new RoomManager(sessions, 2, 8, 8, new ManualTimeProvider(), characters: EquippedCharacterFixture.Catalog);
        GameWorld world = rooms.GetWorlds()[0];
        var caster = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        var target = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        try
        {
            JoinAck a = Join(caster, world, SnapshotMode.Combat);
            JoinAck b = Join(target, world, SnapshotMode.Combat);
            SubscribeBarriers(caster);
            SubscribeBarriers(target);
            Vector3 TargetFeet() => world.GetPlayers().Single(p => p.PlayerId == b.PlayerId).Position;
            ushort Health() => world.GetPlayers().Single(p => p.PlayerId == b.PlayerId).Health;
            SendMovement(target, 0, 0, -1);
            Tick(world, 5);
            SendMovement(target, 1, 0, 0);
            Summon(caster, 0);
            Tick(world, TICKS_PER_SNAPSHOT);
            Require(BarrierRosters(caster).All(roster => roster.Length == 0), "Placement sweep rejects a wall through another player's body");
            SendMovement(target, 2, 0, 1);
            Tick(world, 18);
            SendMovement(target, 3, 0, 0);
            while (world.CurrentTick % TICKS_PER_SNAPSHOT != 0)
            {
                world.Tick(TICK_SECONDS);
            }
            ShotViewTime beforeCast = At(BarrierTime(world.CurrentTick));
            Vector3 direction = Vector3.Normalize(new Vector3(TargetFeet().X - a.X, 0, TargetFeet().Z - a.Z));
            Summon(caster, 0);
            Tick(world, TICKS_PER_SNAPSHOT);
            BarrierState wall = BarrierRosters(caster).Last().Single();
            ShotViewTime whileActive = At(BarrierTime(world.CurrentTick));
            string prior = FireRendered(world, caster, Vector3.UnitY, direction, beforeCast);
            Require(prior.StartsWith("Raycast hit player") && Health() == 75, "A shot rendered before spawn can reach the target");
            string shielded = FireRendered(world, caster, Vector3.UnitY, direction, whileActive,
                Vector3.UnitY * 1.4f + direction * 0.7f);
            Require(shielded.StartsWith("Raycast hit player") && Health() == 50, "The owner's rendered shot passes through their own wall");
            Vector3 offsetBeyondWall = Vector3.UnitY + 2.2f * direction;
            string shoulder = FireRendered(world, caster, offsetBeyondWall, direction, whileActive);
            Require(shoulder.StartsWith("Raycast hit player") && Health() == 25,
                "The owner's shoulder-camera shot also passes through their own wall");
            target.WriteInbound(Unpooled.WrappedBuffer(ActionCodec.EncodeRay(new CameraRay(Vector3.UnitY, -direction))));
            world.Tick(TICK_SECONDS);
            Require(world.GetPlayers().Single(p => p.PlayerId == a.PlayerId).Health == 100, "An opponent's current-time shot is blocked");
            BarrierRosters(caster);
            BarrierRosters(target);
            SendMovement(target, 4, 0, -1);
            Tick(world, 8);
            SendMovement(target, 5, 0, 0);
            Summon(target, 18_000);
            Tick(world, TICKS_PER_SNAPSHOT);
            Require(BarrierRosters(target).All(roster => roster.All(entry => entry.OwnerId == a.PlayerId)),
                "A second player's barrier cannot overlap the existing wall");
            direction = Vector3.Normalize(new Vector3(TargetFeet().X - a.X, 0, TargetFeet().Z - a.Z));
            var muzzleInShield = new Vector3(0, 1.4f, wall.CenterZ - TargetFeet().Z);
            const string OBSTRUCTED = "Raycast rejected: muzzle obstructed";
            ShotViewTime closeRange = At(BarrierTime(world.CurrentTick / TICKS_PER_SNAPSHOT * TICKS_PER_SNAPSHOT));
            string touching = FireRendered(world, target, Vector3.UnitY, -direction, closeRange, muzzleInShield);
            Require(touching == OBSTRUCTED, $"An opponent's muzzle inside the active barrier cannot fire: {touching}");
            while (BarrierTime(world.CurrentTick) < wall.ExpiresAtMicroseconds)
            {
                world.Tick(TICK_SECONDS);
            }
            long previousSnapshot = (world.CurrentTick - 1) / TICKS_PER_SNAPSHOT * TICKS_PER_SNAPSHOT;
            string recentlyEnded = FireRendered(world, target, Vector3.UnitY, -direction, At(BarrierTime(previousSnapshot)),
                Vector3.UnitY * 1.4f - direction * 0.7f);
            Require(recentlyEnded.StartsWith("Raycast hit terrain") && Health() == 25, "Expired barriers still block opponents' shots rendered before expiry");
            string touchingAtClick = FireRendered(world, target, Vector3.UnitY, -direction, At(BarrierTime(previousSnapshot)), muzzleInShield);
            Require(touchingAtClick == OBSTRUCTED, "A now-expired barrier still obstructs the rifle when present at click time");
            Tick(world, TICKS_PER_SNAPSHOT);
            ShotViewTime afterExpiry = At(BarrierTime(world.CurrentTick / TICKS_PER_SNAPSHOT * TICKS_PER_SNAPSHOT));
            string clear = FireRendered(world, caster, Vector3.UnitY, direction, afterExpiry);
            Require(clear.StartsWith("Raycast hit player") && Health() == 0, "Shots rendered after expiry reach the target again");
            Console.WriteLine("PASS barrier placement and shot occlusion before spawn, while active and across expiry");
        }
        finally
        {
            target.FinishAndReleaseAll();
            caster.FinishAndReleaseAll();
            world.Shutdown();
        }
    }

    private static void VerifyBarrierPlacementAgainstTerrain()
    {
        var sessions = new SessionManager();
        RoomManager rooms = CreateRoomWithWall(sessions, EquippedCharacterFixture.Catalog);
        GameWorld world = rooms.GetWorlds()[0];
        var caster = new EmbeddedChannel(new GameChannelHandler(sessions, rooms));
        try
        {
            Join(caster, world, SnapshotMode.Combat);
            SubscribeBarriers(caster);
            Summon(caster, 0);
            Tick(world, TICKS_PER_SNAPSHOT);
            Require(BarrierRosters(caster).Last().Length == 0, "A thin map wall blocks a summon even when the final placement is beyond it");
            Summon(caster, 18_000);
            Tick(world, TICKS_PER_SNAPSHOT);
            Require(BarrierRosters(caster).Last().Length == 1, "A rejected placement does not consume the ability");
            Console.WriteLine("PASS barrier sweep prevents casting through terrain");
        }
        finally
        {
            caster.FinishAndReleaseAll();
            world.Shutdown();
        }
    }

    private static long BarrierTime(long tick) => (long)Math.Round(tick * (double)TICK_SECONDS * 1_000_000);

    private static void Summon(EmbeddedChannel channel, short yaw) =>
        channel.WriteInbound(Unpooled.WrappedBuffer(BarrierCodec.EncodeSummon(yaw)));

    private static void SubscribeBarriers(EmbeddedChannel channel) =>
        channel.WriteInbound(Unpooled.WrappedBuffer(BarrierCodec.EncodeSubscribe()));

    private static List<BarrierState[]> BarrierRosters(EmbeddedChannel channel)
    {
        var rosters = new List<BarrierState[]>();
        while (channel.ReadOutbound<IByteBuffer>() is { } buffer)
        {
            byte[] frame = CopyFrame(buffer);
            if ((MessageType)frame[2] == MessageType.BarrierRoster)
            {
                rosters.Add(BarrierCodec.DecodeRoster(frame[PacketCodec.HEADER_SIZE..]).ToArray());
            }
        }
        return rosters;
    }
}
